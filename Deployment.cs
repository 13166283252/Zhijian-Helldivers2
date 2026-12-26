using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Hd2Mod
{
    public sealed class Change
    {
        internal string Before, After, Source, BeforeId, AfterId;
        internal string ModPath;
        internal bool Repair;
        internal string RepairId;
        public string Name { get; internal set; }
        public string Mod { get; internal set; }
        public string Kind => Repair ? "Repair link" : Before == null ? "Add" : After == null ? "Remove" : Before == After ? "Link" : "Replace";
    }

    public sealed class DeploymentReview
    {
        internal string Game, Token, RemoveSource;
        internal string[] RemoveAliases;
        internal Dictionary<string, string> Files, Sources, Identities;
        internal Dictionary<string, (string Name, string Id)> Reusable;
        internal Dictionary<string, long> RemovalFloors;
        internal bool UpdateRecord, AllowRepair;
        internal List<string> Warnings = new List<string>();
        public string Build { get; internal set; }
        public string PreviousBuild { get; internal set; }
        public bool NeedsConfirmation => Changes.Count > 0 || UpdateRecord;
        public IReadOnlyList<Change> Changes { get; internal set; }
        public IReadOnlyList<Deploy.Clash> Conflicts { get; internal set; }
    }

    public sealed class Deployment
    {
        private readonly string data, workspace, state, journal, game, objects;
        private readonly Func<bool> gameRunning;
        private readonly FileFingerprints fingerprints;
        private static readonly Regex Digest = new Regex(@"^[A-F0-9]{64}$", RegexOptions.CultureInvariant);
        private static readonly Regex FileId = new Regex(@"^[A-F0-9]{24}$", RegexOptions.CultureInvariant);

        public Deployment(string game) : this(game, Deploy.GameRunning) { }

        internal Deployment(string game, Func<bool> gameRunning) : this(game, gameRunning, null) { }

        internal Deployment(string game, Func<bool> gameRunning, FileFingerprints fingerprints)
        {
            this.game = LocalFiles.CheckPath(game);
            this.gameRunning = gameRunning;
            this.fingerprints = fingerprints;
            data = LocalFiles.DataDirectory(this.game);
            workspace = AppPaths.Workspace(data);
            state = Path.Combine(workspace, "deployed.json");
            journal = Path.Combine(workspace, "pending.json");
            objects = Path.Combine(workspace, "objects");
        }

        private Dictionary<string, string> Owned(Dictionary<string, object> saved)
        {
            var files = Json.Obj(saved, "files");
            if (saved.Count > 0 && (files == null || !Guid.TryParseExact(Json.Str(saved, "token"), "N", out _)))
                throw new IOException("The deployment record is damaged.");
            var owned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (files == null) return owned;
            foreach (var entry in files)
            {
                if (!Deploy.Managed.IsMatch(entry.Key) || !(entry.Value is string hash) || !Digest.IsMatch(hash))
                    throw new IOException("Invalid file in the deployment record.");
                owned.Add(entry.Key, hash);
            }
            return owned;
        }

        private List<Wanted> WantedFiles(IEnumerable<Mod> mods)
        {
            var enabled = mods.Where(mod => mod.Enabled)
                .OrderBy(mod => mod.LuaLoader ? 1 : 0)
                .ToList();
            foreach (var mod in enabled)
            {
                var source = LocalFiles.CheckPath(mod.Path);
                if (source.Equals(game, StringComparison.OrdinalIgnoreCase) ||
                    source.StartsWith(game + "\\", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Import mods from outside the game folder · " + mod.Name);
                if (!Directory.Exists(source)) throw new IOException("Mod folder not found · " + mod.Name);
            }
            return Deploy.Planned(enabled);
        }

        private Dictionary<string, (string Hash, string Id)> VerifyOwned(Dictionary<string, string> owned,
            Dictionary<string, string> identities, bool requireAll, HardLinks.VerificationScope files = null, HashSet<string> repairs = null)
        {
            var current = new Dictionary<string, (string Hash, string Id)>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in owned)
            {
                var target = Path.Combine(data, entry.Key);
                var file = files == null ? HardLinks.Read(target) : files.Read(target, requireContent: requireAll);
                if (Directory.Exists(target) || ((file.Hash != null || requireAll) &&
                    !Matches(file, entry.Value, SourceFor(identities, entry.Key))))
                {
                    if (repairs == null || file.Hash != entry.Value || file.Links != 1 ||
                        !identities.TryGetValue(entry.Key, out var expected) ||
                        !Matches(files.Read(target, true), entry.Value, file.Id) ||
                        !Matches(files.Read(ObjectPath(entry.Value), true), entry.Value, expected))
                        throw new IOException("File identity or contents changed. The original was preserved. Check the other manager · " + target);
                    repairs.Add(entry.Key);
                }
                current.Add(entry.Key, (file.Hash, file.Id));
            }
            return current;
        }

        private void CheckExternal(IEnumerable<string> wanted, Dictionary<string, string> owned)
        {
            var archives = new HashSet<string>(wanted.Select(name => name.Substring(0, 16)), StringComparer.OrdinalIgnoreCase);
            if (archives.Count == 0) return;
            foreach (var path in Directory.EnumerateFileSystemEntries(data, "*.patch_*"))
            {
                var name = Path.GetFileName(path);
                if (Deploy.Managed.IsMatch(name) && archives.Contains(name.Substring(0, 16)) && !owned.ContainsKey(name))
                    throw new IOException("Another manager has patches for this archive. Check them first · " + path);
            }
        }

        private void Plan(IEnumerable<Mod> mods, Dictionary<string, string> owned, Dictionary<string, (string Hash, string Id)> current,
            Dictionary<string, string> oldSources, DeploymentReview review, bool reportConflicts, HardLinks.VerificationScope files)
        {
            var wanted = WantedFiles(mods);
            CheckExternal(wanted.Select(file => file.Name), owned);
            var changes = new List<Change>();
            var objectIds = new Dictionary<string, string>();
            foreach (var file in wanted)
            {
                if (file.Src.StartsWith(game + "\\", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Patch source is inside the game folder · " + file.Mod);
                var after = files.Read(file.Src).Hash;
                if (after == null) throw new IOException("Mod file disappeared during verification · " + file.Src);
                review.Files.Add(file.Name, after);
                review.Sources.Add(file.Name, file.ModPath);
                if (!current.TryGetValue(file.Name, out var before))
                {
                    var target = Path.Combine(data, file.Name);
                    if (File.Exists(target) || Directory.Exists(target))
                        throw new IOException("Another program manages this game file · " + file.Name);
                }
                string objectId = null;
                if (before.Hash == after && !objectIds.TryGetValue(after, out objectId))
                    objectIds[after] = objectId = HardLinks.Read(ObjectPath(after), false).Id;
                if (before.Hash == after && before.Id == objectId)
                    review.Identities.Add(file.Name, before.Id);
                else
                    changes.Add(new Change { Name = file.Name, Mod = file.Mod, Before = before.Hash, BeforeId = before.Id,
                        After = after, Source = file.Src, ModPath = file.ModPath });
            }
            foreach (var entry in current)
                if (entry.Value.Hash != null && !review.Files.ContainsKey(entry.Key))
                    changes.Add(new Change { Name = entry.Key, Before = entry.Value.Hash, BeforeId = entry.Value.Id,
                        ModPath = SourceFor(oldSources, entry.Key) });
            review.Changes = changes;
            if (reportConflicts) review.Warnings = ModAnalysis.PlannedWarnings(wanted);
            if (reportConflicts && changes.Any(change => change.After != null))
                review.Conflicts = fingerprints?.ReviewConflicts(wanted, review.Files) ??
                    Deploy.Clashes(wanted);
        }

        public bool RecoveryNeeded => LocalFiles.Read(journal).Count != 0;

        internal DeploymentReview ReviewWithRepair(IEnumerable<Mod> mods)
        {
            using (var files = new HardLinks.VerificationScope(fingerprints))
                return CreateReview(mods, null, true, files, allowRepair: true);
        }

        public DeploymentReview Review(IEnumerable<Mod> mods, string removeSource = null)
        {
            using (var files = new HardLinks.VerificationScope(fingerprints))
                return CreateReview(mods, removeSource, true, files);
        }

        internal DeploymentReview ReviewUninstall(Mod mod)
        {
            using (var files = new HardLinks.VerificationScope(fingerprints))
                return CreateReview(Array.Empty<Mod>(), mod.Path, false, files, mod.PreviousPaths);
        }

        private DeploymentReview CreateReview(IEnumerable<Mod> mods, string removeSource, bool reportConflicts,
            HardLinks.VerificationScope files, string[] aliases = null, bool allowRepair = false)
        {
            if (RecoveryNeeded) throw new IOException("Recover the interrupted deployment first.");
            var build = SteamBuild.ReadReady(game);
            var saved = LocalFiles.Read(state);
            CheckInstall(saved);
            var previousBuild = Json.Str(saved, "build");
            var bindingChanged = saved.Count > 0 && previousBuild != build;
            var owned = Owned(saved);
            var identities = Identities(saved, owned);
            var repairs = allowRepair && !bindingChanged && removeSource == null ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;
            var current = removeSource == null || bindingChanged ? VerifyOwned(owned, identities, bindingChanged, files, repairs) : null;
            var oldSources = Sources(saved, owned);
            var review = new DeploymentReview
            {
                AllowRepair = allowRepair, Game = game, Build = build, PreviousBuild = previousBuild, Token = Json.Str(saved, "token"),
                RemoveSource = removeSource, RemoveAliases = aliases ?? Array.Empty<string>(),
                Files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                Sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                Identities = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                Reusable = new Dictionary<string, (string Name, string Id)>(StringComparer.OrdinalIgnoreCase),
                Conflicts = Array.Empty<Deploy.Clash>(),
            };
            if (removeSource == null)
            {
                AddReusable(current, review);
                Plan(mods, owned, current, oldSources, review, reportConflicts, files);
                if (repairs != null && repairs.Count > 0)
                {
                    foreach (var change in review.Changes.Where(c => repairs.Contains(c.Name)))
                    {
                        if (change.Before != change.After || change.Source == null ||
                            !StringComparer.OrdinalIgnoreCase.Equals(change.ModPath, SourceFor(oldSources, change.Name)) ||
                            files.Read(change.Source, true).Hash != change.Before)
                            throw new IOException("The original patch differs from this setup. Repair is unavailable · " + change.Name);
                        change.Repair = true;
                        change.RepairId = identities[change.Name];
                        repairs.Remove(change.Name);
                    }
                    if (repairs.Count != 0) throw new IOException("Repair conditions changed. Preview again.");
                }
            }
            else PlanRemoval(removeSource, owned, oldSources, identities, review, files);
            review.UpdateRecord = bindingChanged || !Same(owned, review.Files) || !Same(oldSources, review.Sources) ||
                !Same(identities, review.Identities);
            if (SteamBuild.ReadReady(game) != build || RecoveryNeeded ||
                Json.Str(LocalFiles.Read(state), "token") != review.Token)
                throw new IOException("Game build or file ownership changed. Preview again.");
            return review;
        }

        private static string SourceFor(Dictionary<string, string> sources, string name) =>
            sources.TryGetValue(name, out var path) ? path : null;

        private static void AddReusable(Dictionary<string, (string Hash, string Id)> current, DeploymentReview review)
        {
            foreach (var entry in current)
                if (entry.Value.Hash != null && !review.Reusable.ContainsKey(entry.Value.Hash))
                    review.Reusable.Add(entry.Value.Hash, (entry.Key, entry.Value.Id));
        }

        private static bool Same(Dictionary<string, string> first, Dictionary<string, string> second) =>
            first.Count == second.Count && first.All(entry => SourceFor(second, entry.Key) == entry.Value);

        private static bool Matches((string Hash, string Id, uint Links) file, string hash, string id) =>
            file.Hash == hash && (id == null || file.Id == id);

        private string ObjectPath(string hash) => Path.Combine(objects, hash);

        private static Dictionary<string, string> Identities(Dictionary<string, object> saved, Dictionary<string, string> owned)
        {
            var identities = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var entries = Json.Obj(saved, "file_ids");
            if (entries == null)
            {
                if (saved.ContainsKey("file_ids")) throw new IOException("Damaged file IDs in the deployment record.");
                return identities;
            }
            foreach (var pair in entries)
            {
                if (!owned.ContainsKey(pair.Key) || !(pair.Value is string id) || !FileId.IsMatch(id))
                    throw new IOException("Invalid file ID in the deployment record.");
                identities.Add(pair.Key, id);
            }
            return identities;
        }

        private static Dictionary<string, string> Sources(Dictionary<string, object> saved, Dictionary<string, string> owned)
        {
            var raw = Json.Obj(saved, "sources") ?? new Dictionary<string, object>();
            var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in raw)
            {
                if (!owned.ContainsKey(pair.Key) || !(pair.Value is string path) || string.IsNullOrWhiteSpace(path))
                    throw new IOException("Invalid source in the deployment record.");
                sources.Add(pair.Key, LocalFiles.LocalPath(path));
            }
            return sources;
        }

        private void CheckInstall(Dictionary<string, object> record)
        {
            var recorded = Json.Str(record, "game");
            if (recorded != null && !string.Equals(recorded, game, StringComparison.OrdinalIgnoreCase))
                throw new IOException("This record belongs to another game installation.");
        }

        private static long PatchSlot(Match match)
        {
            if (!long.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var slot) ||
                slot.ToString(CultureInfo.InvariantCulture) != match.Groups[2].Value)
                throw new IOException("Cannot safely renumber patch · " + match.Value);
            return slot;
        }

        private static bool InRemovalRange(string name, Dictionary<string, long> floors)
        {
            var match = Deploy.Managed.Match(name);
            return match.Success && floors.TryGetValue(match.Groups[1].Value, out var start) && PatchSlot(match) >= start;
        }

        private void CheckRemovalConflicts(Dictionary<string, long> floors, Dictionary<string, string> owned)
        {
            if (floors.Count == 0) return;
            foreach (var path in Directory.EnumerateFileSystemEntries(data))
                if (InRemovalRange(Path.GetFileName(path), floors) && !owned.ContainsKey(Path.GetFileName(path)))
                    throw new IOException("An external patch blocks renumbering · " + path);
        }

        private void PlanRemoval(string source, Dictionary<string, string> owned, Dictionary<string, string> oldSources,
            Dictionary<string, string> identities, DeploymentReview review, HardLinks.VerificationScope files)
        {
            if (owned.Count != oldSources.Count)
                throw new IOException("Source paths are missing. Preview deployment to update the old record.");
            var sourcePaths = new HashSet<string>(review.RemoveAliases.Concat(new[] { source }), Library.TagNames);
            var selected = new HashSet<string>(oldSources.Where(entry => sourcePaths.Contains(entry.Value))
                .Select(entry => entry.Key), StringComparer.OrdinalIgnoreCase);
            var removedSlots = selected.Select(name => Deploy.Managed.Match(name))
                .GroupBy(match => match.Groups[1].Value, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Select(PatchSlot).Distinct().OrderBy(slot => slot).ToArray(),
                    StringComparer.OrdinalIgnoreCase);
            var floors = removedSlots.ToDictionary(entry => entry.Key, entry => entry.Value[0], StringComparer.OrdinalIgnoreCase);
            review.RemovalFloors = floors;
            CheckRemovalConflicts(floors, owned);

            var affected = owned.Where(entry => InRemovalRange(entry.Key, floors))
                .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase);
            var current = VerifyOwned(affected, identities, false, files);
            AddReusable(current, review);
            var incoming = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in owned)
            {
                if (selected.Contains(entry.Key)) continue;
                var name = entry.Key;
                if (affected.ContainsKey(name))
                {
                    if (current[name].Hash == null)
                        throw new IOException("Missing deployed patch for this archive · " + name);
                    var match = Deploy.Managed.Match(name);
                    var slot = PatchSlot(match);
                    var archive = match.Groups[1].Value;
                    if (removedSlots[archive].Contains(slot))
                        throw new IOException("Patch and companion files have different owners. Cannot uninstall separately · " + name);
                    var shifted = slot - removedSlots[archive].Count(removed => removed < slot);
                    name = archive + ".patch_" + shifted.ToString(CultureInfo.InvariantCulture) + match.Groups[3].Value;
                    if (!Library.TagNames.Equals(name, entry.Key)) incoming.Add(name, entry.Key);
                }
                review.Files.Add(name, entry.Value);
                review.Sources.Add(name, oldSources[entry.Key]);
                if (identities.TryGetValue(name, out var id) &&
                    (!incoming.ContainsKey(name) || (current.TryGetValue(name, out var existing) && existing.Hash == entry.Value)))
                    review.Identities.Add(name, id);
            }
            var changes = new List<Change>();
            foreach (var name in affected.Keys.Concat(incoming.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
            {
                current.TryGetValue(name, out var before);
                var after = SourceFor(review.Files, name);
                if (after == before.Hash) continue;
                changes.Add(new Change
                {
                    Name = name, Before = before.Hash, BeforeId = before.Id, After = after,
                    Source = after == null ? null : Path.Combine(data, incoming[name]),
                    ModPath = after == null ? SourceFor(oldSources, name) : review.Sources[name],
                });
            }
            review.Changes = changes;
        }

        internal Dictionary<string, string> ReadStatuses(IEnumerable<Mod> mods)
        {
            if (RecoveryNeeded) throw new IOException("The last deployment was interrupted.");
            var saved = LocalFiles.Read(state);
            CheckInstall(saved);
            var owned = Owned(saved);
            var sources = Sources(saved, owned);
            var identities = Identities(saved, owned);
            var hasLegacy = owned.Count != sources.Count || (saved.Count > 0 && Json.Str(saved, "build") != SteamBuild.ReadReady(game));
            var deployed = new HashSet<string>(sources.Values, StringComparer.OrdinalIgnoreCase);
            var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in sources)
            {
                var identity = HardLinks.Read(Path.Combine(data, pair.Key), false).Id;
                if (identity == null || !identities.TryGetValue(pair.Key, out var expected) || identity != expected)
                    changed.Add(pair.Value);
            }
            if (RecoveryNeeded || Json.Str(saved, "token") != Json.Str(LocalFiles.Read(state), "token"))
                throw new IOException("Deployment records are changing.");
            return mods.ToDictionary(mod => mod.Path, mod => hasLegacy || mod.DeploymentPaths.Any(changed.Contains) ? "Check files" :
                mod.DeploymentPaths.Any(deployed.Contains) ? (mod.Enabled ? "Deployed" : "Pending removal") :
                mod.Enabled ? "Pending" : "Not deployed", StringComparer.OrdinalIgnoreCase);
        }

        internal void RequireUndeployedSource(string source, IEnumerable<string> aliases = null)
        {
            if (RecoveryNeeded) throw new IOException("Recover the interrupted deployment before deleting source files.");
            var saved = LocalFiles.Read(state);
            CheckInstall(saved);
            var owned = Owned(saved);
            var sources = Sources(saved, owned);
            if (owned.Count != sources.Count)
                throw new IOException("Old deployment records lack source paths. Preview deployment or remove all deployed patches first.");
            var paths = (aliases ?? Enumerable.Empty<string>()).Concat(new[] { source }).ToList();
            if (sources.Values.Any(path => paths.Any(candidate => ModDeletion.ContainsPath(candidate, path) ||
                ModDeletion.ContainsPath(path, candidate))))
                throw new IOException("Uninstall this mod from the game before deleting its source files.");
        }

        /// <summary>List external patch files without taking ownership or moving them.</summary>
        public List<string> UnregisteredPatches()
        {
            var saved = LocalFiles.Read(state);
            CheckInstall(saved);
            var owned = Owned(saved);
            if (!Directory.Exists(data)) return new List<string>();
            return Directory.EnumerateFiles(data)
                .Select(Path.GetFileName)
                .Where(name => Deploy.Managed.IsMatch(name) && !owned.ContainsKey(name))
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public int Apply(IEnumerable<Mod> mods, DeploymentReview reviewed) => Apply(mods, reviewed, null);

        internal int Apply(IEnumerable<Mod> mods, DeploymentReview reviewed, Action<DeploymentProgress> progress)
        {
            progress?.Invoke(new DeploymentProgress(DeploymentPhase.Verify));
            CheckGameClosed();
            using (Lock())
            using (var files = new HardLinks.VerificationScope(fingerprints))
            {
                var plan = CreateReview(mods, reviewed.RemoveSource, false, files, reviewed.RemoveAliases, reviewed.AllowRepair);
                var changes = plan.Changes;
                if (reviewed.Game != game || plan.Build != reviewed.Build || plan.Token != reviewed.Token ||
                    !Same(plan.Files, reviewed.Files) || !Same(plan.Sources, reviewed.Sources) ||
                    !Same(plan.Identities, reviewed.Identities) ||
                    !changes.Select(Signature).SequenceEqual(reviewed.Changes.Select(Signature)))
                    throw new IOException("Files changed after preview. Review and confirm again.");
                if (!plan.NeedsConfirmation) return 0;

                var writes = changes.Where(change => change.Source != null).ToList();
                // Staging and writing are discrete file operations. The final step is committing ownership.
                var total = writes.Count + changes.Count + 1;
                var stagedFiles = 0;
                var appliedFiles = 0;
                var token = Guid.NewGuid().ToString("N");
                var staging = LocalFiles.CheckPath(Path.Combine(workspace, token));
                Directory.CreateDirectory(staging);
                var logged = false;
                var prepared = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var migrating = new HashSet<string>(changes.Where(change => change.Before == change.After)
                    .Select(change => change.BeforeId), StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (var c in writes)
                    {
                        progress?.Invoke(new DeploymentProgress(DeploymentPhase.Prepare, stagedFiles, total,
                            stagedFiles, writes.Count, c.Mod ?? c.Name));
                        if (!prepared.TryGetValue(c.After, out var id))
                            prepared.Add(c.After, id = PrepareObject(c, staging, files, plan.Reusable, migrating));
                        if (c.Repair && c.RepairId != id) throw new IOException("Repair cache changed. Preview again.");
                        var staged = StagePath(staging, c.Name, ".new");
                        HardLinks.Create(staged, ObjectPath(c.After));
                        if (HardLinks.Read(staged, false).Id != id)
                            throw new IOException("Staged link ID changed · " + c.Name);
                        c.AfterId = id;
                        plan.Identities.Add(c.Name, id);
                        stagedFiles++;
                    }
                    CheckGameClosed();
                    CheckBuild(plan.Build);
                    var saved = LocalFiles.Read(state);
                    if (RecoveryNeeded || Json.Str(saved, "token") != plan.Token)
                        throw new IOException("Ownership changed during staging. Review and confirm again.");
                    var owned = Owned(saved);
                    if (plan.RemoveSource == null) CheckExternal(plan.Files.Keys, owned);
                    else CheckRemovalConflicts(plan.RemovalFloors, owned);
                    // A retained file may have changed while other files were being staged.
                    var changedNames = new HashSet<string>(changes.Select(change => change.Name), StringComparer.OrdinalIgnoreCase);
                    foreach (var pair in plan.Files.Where(pair => !changedNames.Contains(pair.Key) &&
                        (plan.RemovalFloors == null || InRemovalRange(pair.Key, plan.RemovalFloors))))
                        if (!Matches(files.Read(Path.Combine(data, pair.Key)), pair.Value, SourceFor(plan.Identities, pair.Key)))
                            throw new IOException("Game file changed during staging · " + pair.Key);
                    CheckGameClosed();
                    CheckBuild(plan.Build);
                    if (changes.Count == 0)
                    {
                        progress?.Invoke(new DeploymentProgress(DeploymentPhase.Commit, 0, total));
                        WriteState(plan, token);
                        Directory.Delete(staging);
                        return 0;
                    }
                    LocalFiles.Write(journal, new Dictionary<string, object>
                    {
                        ["token"] = token,
                        ["game"] = game,
                        ["build"] = plan.Build,
                        ["changes"] = changes.Select(c => (object)new Dictionary<string, object>
                            { ["name"] = c.Name, ["before"] = c.Before, ["after"] = c.After,
                              ["before_id"] = c.BeforeId, ["after_id"] = c.AfterId }).ToList(),
                    });
                    logged = true;
                    var gamePoll = System.Diagnostics.Stopwatch.StartNew();
                    foreach (var c in changes)
                    {
                        progress?.Invoke(new DeploymentProgress(DeploymentPhase.ApplyFiles, stagedFiles + appliedFiles, total,
                            appliedFiles, changes.Count, c.Mod ?? c.Name));
                        if (appliedFiles == 0 || gamePoll.ElapsedMilliseconds >= 250)
                        {
                            CheckGameClosed();
                            gamePoll.Restart();
                        }
                        CheckBuild(plan.Build);
                        var target = Path.Combine(data, c.Name);
                        var prior = files.Read(target, requireContent: true);
                        if (Directory.Exists(target) || (c.Repair && prior.Links != 1) || !Matches(prior, c.Before, c.BeforeId))
                            throw new IOException("Game file changed during deployment · " + c.Name);
                        var staged = StagePath(staging, c.Name, ".new");
                        if (c.After != null && !Matches(files.Read(staged, requireContent: true, cacheable: false), c.After, c.AfterId))
                            throw new IOException("Staged hard link changed · " + c.Name);
                        if (c.Before != null) File.Move(target, StagePath(staging, c.Name, ".old"));
                        if (c.After != null) File.Move(staged, target);
                        appliedFiles++;
                    }
                    progress?.Invoke(new DeploymentProgress(DeploymentPhase.Commit, total - 1, total,
                        changes.Count, changes.Count));
                    CheckBuild(plan.Build);
                    if (fingerprints != null)
                    {
                        foreach (var c in changes.Where(change => change.After != null))
                            if (!Matches(files.Read(Path.Combine(data, c.Name)), c.After, c.AfterId))
                                throw new IOException("New link changed before commit · " + c.Name);
                    }
                    CheckGameClosed();
                    WriteState(plan, token);
                    files.Dispose();
                    Complete(staging, changes);
                    return changes.Count;
                }
                catch
                {
                    files.Dispose();
                    if (logged && RecoveryNeeded)
                    {
                        try { CheckGameClosed(); RecoverLocked(); }
                        catch (Exception recovery) { throw new IOException("Deployment interrupted. Recovery required · " + recovery.Message, recovery); }
                    }
                    else if (!logged)
                    {
                        RemoveStaging(staging);
                        PruneObjects(prepared.Keys);
                    }
                    throw;
                }
            }
        }

        private string PrepareObject(Change change, string staging, HardLinks.VerificationScope files,
            Dictionary<string, (string Name, string Id)> reusable, HashSet<string> migrating)
        {
            Directory.CreateDirectory(LocalFiles.CheckPath(objects));
            var path = ObjectPath(change.After);
            var existing = files.Read(path, requireContent: true);
            if (existing.Hash != null)
            {
                if (existing.Hash != change.After) throw new IOException("Deployment cache contents changed · " + path);
                return existing.Id;
            }

            if (reusable.TryGetValue(change.After, out var candidate) && !migrating.Contains(candidate.Id))
            {
                var installed = Path.Combine(data, candidate.Name);
                if (!Matches(files.Read(installed, requireContent: true), change.After, candidate.Id))
                    throw new IOException("File selected for reuse changed · " + candidate.Name);
                HardLinks.Create(path, installed);
                if (HardLinks.Read(path, false).Id != candidate.Id)
                    throw new IOException("Reused link ID mismatch · " + candidate.Name);
                return candidate.Id;
            }

            var incoming = StagePath(staging, "payload", ".tmp");
            using (var source = new FileStream(LocalFiles.CheckPath(change.Source), FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(incoming, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                source.CopyTo(output);
                output.Flush(true);
            }
            var file = files.Read(incoming, requireContent: true, cacheable: false);
            if (file.Hash != change.After)
                throw new IOException("Mod file changed while being read · " + change.Mod);
            File.Move(incoming, path);
            return file.Id;
        }

        private static string StagePath(string staging, string name, string suffix) =>
            LocalFiles.CheckPath(Path.Combine(staging, name + suffix));

        private void WriteState(DeploymentReview plan, string token)
        {
            LocalFiles.Write(state, new Dictionary<string, object>
            {
                ["token"] = token, ["game"] = game, ["build"] = plan.Build,
                ["files"] = plan.Files.ToDictionary(pair => pair.Key, pair => (object)pair.Value),
                ["sources"] = plan.Sources.ToDictionary(pair => pair.Key, pair => (object)pair.Value),
                ["file_ids"] = plan.Identities.ToDictionary(pair => pair.Key, pair => (object)pair.Value),
            });
        }

        private void CheckBuild(string expected)
        {
            if (SteamBuild.ReadReady(game) != expected)
                throw new IOException("Steam build changed. File operations paused.");
        }

        public void Recover()
        {
            CheckGameClosed();
            using (Lock()) RecoverLocked();
        }

        private void RecoverLocked()
        {
            var pending = LocalFiles.Read(journal);
            if (pending.Count == 0) return;
            CheckInstall(pending);
            var build = Json.Str(pending, "build");
            CheckBuild(build);
            var token = Json.Str(pending, "token");
            if (!Guid.TryParseExact(token, "N", out _)) throw new IOException("Damaged deployment journal.");
            var staging = LocalFiles.CheckPath(Path.Combine(workspace, token));
            var savedState = LocalFiles.Read(state);
            CheckInstall(savedState);
            var changes = ReadPending(pending);
            if (Json.Str(savedState, "token") == token)
            {
                CheckBuild(Json.Str(savedState, "build"));
                var owned = Owned(savedState);
                VerifyOwned(owned, Identities(savedState, owned), true);
                foreach (var change in changes)
                {
                    var target = Path.Combine(data, change.Name);
                    if (Directory.Exists(target) || !Matches(HardLinks.Read(target), change.After, change.AfterId))
                        throw new IOException("Committed file changed · " + change.Name);
                }
            }
            else
            {
                // Verify the entire transaction before restoring its first file.
                foreach (var change in changes) CanRestore(change, staging);
                foreach (var change in changes)
                {
                    CheckBuild(build);
                    if (!CanRestore(change, staging)) continue;
                    var target = Path.Combine(data, change.Name);
                    if (File.Exists(target)) File.Delete(target);
                    if (change.Before != null) File.Move(StagePath(staging, change.Name, ".old"), target);
                }
            }
            CheckBuild(build);
            Complete(staging, changes);
        }

        private static List<Change> ReadPending(Dictionary<string, object> pending)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var changes = new List<Change>();
            foreach (var entry in Json.List(pending, "changes"))
            {
                var fields = entry as Dictionary<string, object>;
                var change = new Change
                {
                    Name = Json.Str(fields, "name"), Before = Json.Str(fields, "before"), After = Json.Str(fields, "after"),
                    BeforeId = Json.Str(fields, "before_id"), AfterId = Json.Str(fields, "after_id"),
                };
                var usesIds = fields != null && (fields.ContainsKey("before_id") || fields.ContainsKey("after_id"));
                if (change.Name == null || !Deploy.Managed.IsMatch(change.Name) || !names.Add(change.Name) ||
                    (change.Before == change.After && change.BeforeId == change.AfterId) ||
                    !ValidFingerprint(change.Before, change.BeforeId, usesIds) ||
                    !ValidFingerprint(change.After, change.AfterId, usesIds))
                    throw new IOException("Invalid file in deployment journal.");
                changes.Add(change);
            }
            if (changes.Count == 0) throw new IOException("Missing change list in deployment journal.");
            return changes;
        }

        private static bool ValidFingerprint(string hash, string id, bool usesIds) =>
            hash == null ? id == null : Digest.IsMatch(hash) && (!usesIds || (id != null && FileId.IsMatch(id)));

        private bool CanRestore(Change change, string staging)
        {
            var target = Path.Combine(data, change.Name);
            var backup = StagePath(staging, change.Name, ".old");
            var actual = HardLinks.Read(target);
            var saved = HardLinks.Read(backup);
            var alreadyRestored = Matches(actual, change.Before, change.BeforeId);
            var savedBefore = Matches(saved, change.Before, change.BeforeId);
            if (Directory.Exists(target) || Directory.Exists(backup) ||
                (!alreadyRestored && actual.Hash != null && !Matches(actual, change.After, change.AfterId)) ||
                (!alreadyRestored && !savedBefore) || (saved.Hash != null && !savedBefore))
                throw new IOException("Check externally modified files before recovery · " + change.Name);
            return !alreadyRestored;
        }

        private FileStream Lock()
        {
            Directory.CreateDirectory(LocalFiles.CheckPath(workspace));
            return new FileStream(LocalFiles.CheckPath(Path.Combine(workspace, "lock")), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }

        private void Complete(string staging, IEnumerable<Change> changes)
        {
            // After recovery, both the tracked files and the persisted ownership are consistent.
            File.Delete(journal);
            RemoveStaging(staging);
            PruneObjects(changes.SelectMany(change => new[] { change.Before, change.After }));
        }

        private static void RemoveStaging(string staging)
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void PruneObjects(IEnumerable<string> digests)
        {
            foreach (var digest in digests.Where(value => value != null).Distinct())
            {
                try
                {
                    var path = ObjectPath(digest);
                    if (HardLinks.Read(path, false).Links == 1)
                    {
                        var info = HardLinks.Read(path);
                        if (info.Links == 1 && info.Hash == digest) File.Delete(path);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static string Signature(Change c) => c.RepairId + "|" + c.Name + "|" + c.Before + "|" + c.BeforeId + "|" + c.After + "|" + c.Source;

        private void CheckGameClosed()
        {
            if (gameRunning()) throw new IOException("Close the game before deploying or recovering.");
        }
    }
}

