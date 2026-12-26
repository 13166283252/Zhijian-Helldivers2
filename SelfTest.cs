using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Hd2Mod;

namespace QuickDeploy
{
    internal static class SelfTest
    {
        private const string Archive = "aabbccddeeff0011";

        private static Deployment OpenFixture(string game) => new Deployment(game, () => false);

        private static void Check(bool result, string step)
        {
            if (!result) throw new InvalidOperationException(step);
        }

        private static void Reject(Action action, string step)
        {
            try { action(); }
            catch (IOException) { return; }
            throw new InvalidOperationException(step);
        }

        private static void WritePatch(string path, byte payload)
        {
            var archive = new byte[0x48 + 80 + 1];
            void Put(int offset, byte[] value) => Array.Copy(value, 0, archive, offset, value.Length);
            Put(0, BitConverter.GetBytes(0xF0000011u));
            Put(8, BitConverter.GetBytes(1u));
            Put(0x48, BitConverter.GetBytes(123UL));
            Put(0x50, BitConverter.GetBytes(456UL));
            Put(0x58, BitConverter.GetBytes(0x48UL + 80));
            Put(0x80, BitConverter.GetBytes(1u));
            archive[archive.Length - 1] = payload;
            File.WriteAllBytes(path, archive);
        }

        private static void VerifyListActions(string root, string game, string data, string first, string next,
            string target, string external)
        {
            var library = new Library(Path.Combine(root, "list-actions")) { Game = game };
            Check(library.Add(first) && library.Add(next), "list action fixtures");
            var disabled = library.Mods[0];
            var enabled = library.Mods[1];
            enabled.Enabled = true;
            var files = Directory.EnumerateFiles(data).OrderBy(path => path).ToList();
            var externalHash = LocalFiles.Hash(external);
            ModDeletion.RemoveReference(library, disabled);
            Check(!File.Exists(target) && files.SequenceEqual(Directory.EnumerateFiles(data).OrderBy(path => path)) &&
                LocalFiles.Hash(external) == externalHash && Directory.Exists(first) &&
                new Library(library.Home).Mods.Single().Enabled, "list removal leaves game and external source unchanged");
            Reject(() => ModDeletion.ArchiveCopy(library, enabled), "external copy cannot be recycled");
            var deploy = OpenFixture(game);
            Check(deploy.ReadStatuses(library.Mods)[enabled.Path] == "Pending", "planned and deployed state differ");
            Check(deploy.Apply(library.Mods, deploy.Review(library.Mods)) == 1, "deploy single mod");
            Reject(() => ModDeletion.ReviewDiskDeletion(library, enabled), "deployed mod cannot be deleted from disk");
            enabled.Enabled = false;
            Check(deploy.ReadStatuses(library.Mods)[enabled.Path] == "Pending removal", "disabled deployed mod is pending uninstall");
            var empty = new List<Mod>();
            var uninstall = deploy.Review(empty, enabled.Path);
            Check(deploy.Apply(empty, uninstall) == 1 && !File.Exists(target) && File.Exists(external) &&
                library.Mods.Contains(enabled) && Directory.Exists(next), "uninstall preserves configuration and source");
        }

        private static void VerifyDiskDeletion(string root, string game, string zip)
        {
            var library = new Library(Path.Combine(root, "disk-deletion-profile")) { Game = game };
            var parent = Directory.CreateDirectory(Path.Combine(root, "disk-deletion-fixtures")).FullName;
            var source = Directory.CreateDirectory(Path.Combine(parent, "target-mod")).FullName;
            var nested = Directory.CreateDirectory(Path.Combine(source, "branch")).FullName;
            File.WriteAllText(Path.Combine(nested, Archive + ".patch_0"), "delete fixture");
            var sentinel = Path.Combine(parent, "keep.txt");
            File.WriteAllText(sentinel, "keep");
            Check(library.Add(source), "add dedicated external mod folder");
            var mod = library.Mods.Single();
            Check(library.Add(nested), "add shared child");
            Reject(() => ModDeletion.ReviewDiskDeletion(library, mod), "shared source cannot be deleted");
            ModDeletion.RemoveReference(library, library.Mods[1]);
            Reject(() => ModDeletion.DeleteFromDisk(library, mod, nested), "changed confirmation path cannot be deleted");
            Check(Directory.Exists(source) && library.Mods.Contains(mod), "rejected deletion preserves files and entry");
            var data = Path.Combine(game, "data");
            var patches = Directory.EnumerateFiles(data).ToDictionary(path => path, LocalFiles.Hash);
            ModDeletion.DeleteFromDisk(library, mod, ModDeletion.ReviewDiskDeletion(library, mod));
            Check(!Directory.Exists(source) && new Library(library.Home).Mods.Count == 0 &&
                File.ReadAllText(sentinel) == "keep" && Directory.GetFiles(data).Length == patches.Count &&
                patches.All(pair => LocalFiles.Hash(pair.Key) == pair.Value), "confirmed disk deletion respects its source scope");

            Check(library.ImportZip(zip), "add standalone extracted copy");
            library.Save();
            mod = library.Mods.Single();
            var copy = ModDeletion.ReviewDiskDeletion(library, mod);
            ModDeletion.DeleteFromDisk(library, mod, copy);
            Check(!Directory.Exists(copy) && File.Exists(zip) && new Library(library.Home).Mods.Count == 0,
                "delete extracted copy and preserve archive outside it");
        }

        private static void VerifyCustomLibraryAndShare(string root, string game, string input)
        {
            var fixture = Directory.CreateDirectory(Path.Combine(root, "share-fixture")).FullName;
            var library = new Library(Path.Combine(fixture, "profile")) { Game = game };
            Check(library.ImportZip(input), "import into default library");
            var oldPath = library.Mods.Single().Path;
            Reject(() => library.SetArchiveRoot(Path.Combine(game, "data")), "game data is not a mod library");
            var custom = Directory.CreateDirectory(Path.Combine(fixture, "自定义库")).FullName;
            library.SetArchiveRoot(custom);
            Check(library.ImportZip(input), "import into custom library");
            library.Save();
            library = new Library(library.Home);
            var selected = library.Mods.Last();
            Check(library.ArchiveRoot == custom && selected.ManagedArchiveRoot == custom &&
                ModDeletion.ContainsPath(custom, selected.Path) && library.Mods.First().Path == oldPath,
                "custom destination persists while old source stays in place");

            var manifest = Path.Combine(selected.Path, "manifest.json");
            var hash = LocalFiles.Hash(manifest);
            Reject(() => ModShare.Export(selected, Path.Combine(selected.Path, "inside.zip"), null),
                "export cannot include its own output");
            var shared = Path.Combine(fixture, "可分享.zip");
            ModShare.Export(selected, shared, null);
            Check(LocalFiles.Hash(manifest) == hash, "sharing does not alter the original");
            var recipient = new Library(Path.Combine(fixture, "recipient"));
            Check(recipient.ImportZip(shared), "exported ZIP can be imported by another profile");
            var received = recipient.Mods.Single();
            Check(File.ReadAllText(Path.Combine(received.Path, "A", Archive + ".patch_0")) == "A" &&
                File.ReadAllText(Path.Combine(received.Path, "B", Archive + ".patch_0")) == "B" &&
                LocalFiles.Hash(Path.Combine(received.Path, "manifest.json")) == hash, "export preserves branches and manifest");
            Reject(() => ModShare.Export(selected, shared, null), "unconfirmed overwrite preserves existing ZIP");

            var external = Directory.CreateDirectory(Path.Combine(fixture, "external")).FullName;
            var branch = Directory.CreateDirectory(Path.Combine(external, "战斗")).FullName;
            File.WriteAllText(Path.Combine(branch, Archive + ".patch_0"), "variant");
            var imported = new Mod
            {
                Path = external, Name = "外部库选项",
                Layout = new List<ManifestOption> { new ManifestOption { Name = "战斗", Include = new List<string> { "战斗" } } },
            };
            var optionZip = Path.Combine(fixture, "option.zip");
            ModShare.Export(imported, optionZip, null);
            Check(recipient.ImportZip(optionZip) && !File.Exists(Path.Combine(external, "manifest.json")) &&
                LocalFiles.ReadModManifest(recipient.Mods.Last()).Options.Single().Include.Single() == "战斗",
                "external option layout is portable without writing to the source");

            File.WriteAllText(Path.Combine(external, Archive + ".patch_1"), "loose");
            File.WriteAllText(Path.Combine(external, Archive + ".patch_1.stream"), "sidecar");
            File.WriteAllText(Path.Combine(external, "unrelated.txt"), "unrelated");
            imported.LooseOnly = true;
            var looseZip = Path.Combine(fixture, "loose.zip");
            ModShare.Export(imported, looseZip, null);
            using (var loose = ZipFile.OpenRead(looseZip))
                Check(loose.Entries.Select(entry => entry.Name).OrderBy(name => name).SequenceEqual(
                    new[] { Archive + ".patch_1", Archive + ".patch_1.stream" }), "loose export excludes other folders and files");

            var other = Directory.CreateDirectory(Path.Combine(fixture, "later-root")).FullName;
            library.SetArchiveRoot(other);
            library = new Library(library.Home);
            var recycled = ModDeletion.ArchiveCopy(library, library.Mods.Last());
            Check(ModDeletion.ContainsPath(library.RecycleFolder(custom), recycled) && Directory.Exists(oldPath),
                "changing import location preserves ownership and same-volume recycling for earlier imports");
        }

        private static void VerifyMigrationAndPreview(string root, string game, string zip)
        {
            var fixture = Directory.CreateDirectory(Path.Combine(root, "move")).FullName;
            var library = new Library(Path.Combine(fixture, "cfg")) { Game = game };
            Check(library.ImportZip(zip), "prepare managed archive to migrate");
            var selected = library.Mods.Single();
            selected.Enabled = true;
            var manifest = LocalFiles.ReadModManifest(selected);
            selected.Options = Manifest.Merged(manifest, selected.Options);
            selected.Options[0].Subs[0].Enabled = false;
            selected.Options[0].Subs[1].Enabled = true;
            library.SetTags(selected, new[] { "保留标签" });
            var old = selected.Path;
            WritePreview(Path.Combine(old, "preview.png"));
            Check(MainWindow.LoadModPreview(old, selected.Layout, 88)?.IsFrozen == true, "local preview loads safely for a row");

            var external = Directory.CreateDirectory(Path.Combine(fixture, "external")).FullName;
            File.WriteAllText(Path.Combine(external, Archive + ".patch_0"), "external");
            Check(library.Add(external), "prepare external MOD");
            var deploy = OpenFixture(game);
            Check(deploy.Apply(library.Mods, deploy.Review(library.Mods)) == 1, "deploy before migration");
            var targetRoot = Directory.CreateDirectory(Path.Combine(fixture, "new-store")).FullName;
            library.SetArchiveRoot(targetRoot);
            var collision = Directory.CreateDirectory(Path.Combine(targetRoot, selected.ManagedArchive)).FullName;
            File.WriteAllText(Path.Combine(collision, "keep.txt"), "original destination");
            var moves = LibraryMigration.Review(library);
            Check(moves.Count == 1 && !Library.TagNames.Equals(moves[0].Target, collision), "migration avoids overwriting existing directory");
            Check(LibraryMigration.Apply(library, moves).Count == 0, "move and update paths in one operation");

            library = new Library(library.Home);
            selected = library.Mods[0];
            Check(!Directory.Exists(old) && ModDeletion.ContainsPath(targetRoot, selected.Path) && selected.Enabled &&
                selected.Tags.Contains("保留标签") && selected.Options[0].Subs[1].Enabled &&
                !selected.Options[0].Subs[0].Enabled && library.Mods[1].Path == external &&
                File.ReadAllText(Path.Combine(collision, "keep.txt")) == "original destination",
                "migration preserves options, enabled state, external MOD and colliding folder after restart");
            Check(MainWindow.LoadModPreview(selected.Path, selected.Layout, 88) != null &&
                MainWindow.LoadModPreview(external, selected.Layout, 88) == null, "migrated preview works and missing preview is harmless");
            Check(deploy.ReadStatuses(library.Mods)[selected.Path] == "Deployed", "migration keeps installed state via recorded former path");
            Reject(() => ModDeletion.ReviewDiskDeletion(library, selected), "migrated deployed source cannot be deleted");
            var empty = Array.Empty<Mod>();
            Check(deploy.Apply(empty, deploy.ReviewUninstall(selected)) == 1, "existing deployment can be uninstalled after migrating");
        }

        private static void WritePreview(string path)
        {
            var pixels = new byte[16 * 16 * 4];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = 180;
                pixels[i + 1] = 180;
                pixels[i + 2] = 40;
                pixels[i + 3] = 255;
            }
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(16, 16, 96, 96,
                System.Windows.Media.PixelFormats.Bgra32, null, pixels, 64)));
            using (var stream = File.Create(path)) png.Save(stream);
        }

        private static System.Windows.Controls.ToolTip FindPreviewTip(DependencyObject element)
        {
            if (element is System.Windows.Controls.Button button && button.Content is System.Windows.Controls.Image &&
                button.ToolTip is System.Windows.Controls.ToolTip tip) return tip;
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(element); i++)
            {
                var found = FindPreviewTip(System.Windows.Media.VisualTreeHelper.GetChild(element, i));
                if (found != null) return found;
            }
            return null;
        }

        private static void VerifyHover(MainWindow window)
        {
            var tip = FindPreviewTip(window);
            Check(tip != null, "preview tooltip attached");
            tip.PlacementTarget = window;
            tip.IsOpen = true;
            bool Large() => tip.Content is System.Windows.Controls.Image image &&
                image.Source is BitmapImage bitmap && bitmap.DecodePixelWidth == 640;
            var frame = new DispatcherFrame();
            var watch = Stopwatch.StartNew();
            var poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
            poll.Tick += (s, e) => { if (Large() || watch.ElapsedMilliseconds > 4000) frame.Continue = false; };
            poll.Start();
            Dispatcher.PushFrame(frame);
            poll.Stop();
            Check(Large(), "hover loads higher resolution preview");
            tip.IsOpen = false;
            var closed = new DispatcherFrame();
            var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            wait.Tick += (s, e) => { if (tip.Content is string || watch.ElapsedMilliseconds > 5000) closed.Continue = false; };
            wait.Start();
            Dispatcher.PushFrame(closed);
            wait.Stop();
            Check(tip.Content is string, "hover releases large image");
        }

        private static bool HasRowPreview(DependencyObject element)
        {
            if (element is System.Windows.Controls.Button button &&
                button.Content is System.Windows.Controls.Image image && image.Source != null) return true;
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(element); i++)
                if (HasRowPreview(System.Windows.Media.VisualTreeHelper.GetChild(element, i))) return true;
            return false;
        }

        private static void VerifyOneClickUninstall(string root, string game, string data, string first, string next)
        {
            var deploy = OpenFixture(game);
            var firstMod = new Mod { Name = "Selected for removal", Path = first, Enabled = true };
            var laterMod = new Mod { Name = "Later patch", Path = next, Enabled = true };
            var mods = new[] { firstMod, laterMod };
            Check(deploy.Apply(mods, deploy.Review(mods)) == 3, "deploy same-archive test pair");
            firstMod.Enabled = false;
            laterMod.Enabled = false;
            var pending = Directory.CreateDirectory(Path.Combine(root, "pending-only")).FullName;
            var pendingName = "ddeeff0011223344.patch_0";
            File.WriteAllText(Path.Combine(pending, pendingName), "pending only");
            var pendingMod = new Mod { Name = "Pending only", Path = pending, Enabled = true };
            var unrelated = Path.Combine(data, Archive + ".patch_2");
            File.WriteAllText(unrelated, "other manager");
            Reject(() => deploy.Review(new[] { pendingMod }, firstMod.Path), "foreign higher slot blocks safe renumbering");
            Check(File.ReadAllText(unrelated) == "other manager", "foreign patch is preserved");
            File.Delete(unrelated);

            var plan = deploy.Review(new[] { pendingMod }, firstMod.Path);
            Check(plan.Changes.Count == 3 && deploy.Apply(new[] { pendingMod }, plan) == 3,
                "one-click uninstall compacts later installed slots only");
            var target = Path.Combine(data, Archive + ".patch_0");
            Check(File.ReadAllText(target) == "next" && HardLinks.Read(target).Links == 2 &&
                !File.Exists(target + ".stream") && !File.Exists(Path.Combine(data, Archive + ".patch_1")) &&
                !File.Exists(Path.Combine(data, pendingName)), "pending changes were not applied");
            Check(deploy.ReadStatuses(mods)[laterMod.Path] == "Pending removal" &&
                deploy.ReadStatuses(mods)[firstMod.Path] == "Not deployed", "compacted patch retains later mod ownership");
            deploy.Apply(Array.Empty<Mod>(), deploy.Review(Array.Empty<Mod>()));
        }

        private static void VerifySavedFingerprintsAndReuse(string root, string game, string data)
        {
            var directory = Directory.CreateDirectory(Path.Combine(root, "fingerprints")).FullName;
            var first = Directory.CreateDirectory(Path.Combine(directory, "first")).FullName;
            var second = Directory.CreateDirectory(Path.Combine(directory, "second")).FullName;
            var firstPatch = Path.Combine(first, Archive + ".patch_0");
            File.WriteAllText(firstPatch, "first");
            File.WriteAllText(Path.Combine(second, Archive + ".patch_0"), "other");
            var mods = new[]
            {
                new Mod { Name = "First", Enabled = true, Path = first },
                new Mod { Name = "Second", Enabled = true, Path = second },
            };
            var deploy = new Deployment(game, () => false, new FileFingerprints(directory));
            var reviewed = deploy.Review(mods);
            Check(File.Exists(Path.Combine(directory, "file-fingerprints-v1.json")), "fingerprints are saved in the profile");
            deploy = new Deployment(game, () => false, new FileFingerprints(directory));
            var write = File.GetLastWriteTimeUtc(firstPatch);
            File.WriteAllText(firstPatch, "alter");
            File.SetLastWriteTimeUtc(firstPatch, write);
            Reject(() => deploy.Apply(mods, reviewed), "saved fingerprint invalidates same-length edit with restored mtime");
            Check(deploy.Apply(mods, deploy.Review(mods)) == 2, "fresh review accepts the changed source");

            var left = Path.Combine(data, Archive + ".patch_0");
            var right = Path.Combine(data, Archive + ".patch_1");
            var leftFile = HardLinks.Read(left);
            var rightFile = HardLinks.Read(right);
            var store = Path.Combine(data, AppPaths.WorkspaceName, "objects");
            File.Delete(Path.Combine(store, leftFile.Hash));
            File.Delete(Path.Combine(store, rightFile.Hash));
            Array.Reverse(mods);
            Check(deploy.Apply(mods, deploy.Review(mods)) == 2, "ordinary deployment reorders owned payloads");
            Check(HardLinks.Read(left, false).Id == rightFile.Id && HardLinks.Read(right, false).Id == leftFile.Id,
                "reordering reuses the physically installed files even if their cache names are gone");
            deploy.Apply(Array.Empty<Mod>(), deploy.Review(Array.Empty<Mod>()));
        }

        private static void VerifySteamBuilds(string root, string source)
        {
            var apps = Path.Combine(root, "steam-fixture", "steamapps");
            var game = Path.Combine(apps, "common", "fixture-game");
            var data = Path.Combine(game, "data");
            Directory.CreateDirectory(data);
            Directory.CreateDirectory(Path.Combine(game, "bin"));
            File.WriteAllText(Path.Combine(game, "bin", "helldivers2.exe"), "fixture, never executed");
            var manifest = Path.Combine(apps, "appmanifest_553850.acf");
            void WriteBuild(string build, string flags = "4") => File.WriteAllText(manifest,
                "\"AppState\" { \"appid\" \"553850\" \"installdir\" \"fixture-game\" \"StateFlags\" \"" + flags +
                "\" \"buildid\" \"" + build + "\" }");
            var mod = new Mod { Name = "Build fixture", Path = source, Enabled = true };
            var mods = new[] { mod };
            var deploy = OpenFixture(game);
            WriteBuild("100");
            var review = deploy.Review(mods);
            WriteBuild("101");
            Reject(() => deploy.Apply(mods, review), "build changed after review");
            Check(!File.Exists(Path.Combine(data, Archive + ".patch_0")), "build change prevented patch writes");
            WriteBuild("101", "6");
            Reject(() => deploy.Review(mods), "Steam updating blocks review");
            WriteBuild("101");
            Check(deploy.Apply(mods, deploy.Review(mods)) == 2, "Steam build bound on first deploy");
            WriteBuild("102");
            review = deploy.Review(mods);
            Check(review.PreviousBuild == "101" && review.Build == "102" && review.NeedsConfirmation &&
                review.Changes.Count == 0, "exact files can migrate to a new build with confirmation");
            deploy.Apply(mods, review);

            var workspace = Path.Combine(data, AppPaths.WorkspaceName);
            var record = Path.Combine(workspace, "deployed.json");
            var old = LocalFiles.Read(record);
            old.Remove("build");
            old.Remove("game");
            old.Remove("sources");
            LocalFiles.Write(record, old);
            review = OpenFixture(game).Review(mods);
            Check(review.PreviousBuild == null && review.NeedsConfirmation && review.Changes.Count == 0,
                "existing legacy ownership can be explicitly bound");
            deploy.Apply(mods, review);

            var journal = Path.Combine(workspace, "pending.json");
            LocalFiles.Write(journal, new Dictionary<string, object> { ["token"] = Guid.NewGuid().ToString("N"), ["build"] = "102" });
            WriteBuild("103");
            Reject(() => OpenFixture(game).Recover(), "old build pending journal must not be recovered");
            Check(File.Exists(journal) && File.Exists(Path.Combine(data, Archive + ".patch_0")), "old journal and files preserved");
        }

        internal static void LeaveInterruptedFixture(string root)
        {
            var game = Path.Combine(root, "fake-game");
            var data = Path.Combine(game, "data");
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(Path.Combine(game, "bin"));
            Directory.CreateDirectory(data);
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(game, "bin", "helldivers2.exe"), "fixture, never executed");
            var patch = Archive + ".patch_0";
            File.WriteAllText(Path.Combine(source, patch), "before");
            var target = Path.Combine(data, patch);
            File.Copy(Path.Combine(source, patch), target);
            var before = HardLinks.Read(target);
            var workspace = Path.Combine(data, AppPaths.WorkspaceName);
            LocalFiles.Write(Path.Combine(workspace, "deployed.json"), new Dictionary<string, object>
            {
                ["token"] = Guid.NewGuid().ToString("N"), ["game"] = game,
                ["files"] = new Dictionary<string, object> { [patch] = before.Hash },
                ["sources"] = new Dictionary<string, object> { [patch] = source },
            });
            var token = Guid.NewGuid().ToString("N");
            var stage = Directory.CreateDirectory(Path.Combine(workspace, token)).FullName;
            var objects = Directory.CreateDirectory(Path.Combine(workspace, "objects")).FullName;
            var cache = Path.Combine(objects, before.Hash);
            File.Copy(target, cache);
            var replacement = Path.Combine(stage, patch + ".new");
            HardLinks.Create(replacement, cache);
            LocalFiles.Write(Path.Combine(workspace, "pending.json"), new Dictionary<string, object>
            {
                ["token"] = token, ["game"] = game, ["build"] = null,
                ["changes"] = new List<object>
                {
                    new Dictionary<string, object> { ["name"] = patch, ["before"] = before.Hash, ["after"] = before.Hash,
                        ["before_id"] = before.Id, ["after_id"] = HardLinks.Read(replacement, false).Id },
                },
            });
            File.Move(target, Path.Combine(stage, patch + ".old"));
            File.Move(replacement, target);
        }

        private static void VerifyCrossProcessRecovery(string root)
        {
            var child = Directory.CreateDirectory(Path.Combine(root, "recovery-child")).FullName;
            var executable = typeof(SelfTest).Assembly.Location;
            using (var process = Process.Start(new ProcessStartInfo(executable, "--self-test-interrupt \"" + child + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            }))
            {
                if (!process.WaitForExit(20000))
                {
                    process.Kill();
                    throw new IOException("recovery fixture child timed out");
                }
                Check(process.ExitCode == 86, "recovery fixture child exited after staging changes");
            }
            var game = Path.Combine(child, "fake-game");
            var target = Path.Combine(game, "data", Archive + ".patch_0");
            var deployment = OpenFixture(game);
            var current = HardLinks.Read(target);
            Check(deployment.RecoveryNeeded && current.Links == 2, "pending same-content hard-link migration visible after process exit");
            deployment.Recover();
            deployment.Recover();
            var restored = HardLinks.Read(target);
            Check(!deployment.RecoveryNeeded && restored.Hash == current.Hash && restored.Id != current.Id && restored.Links == 1,
                "cross-process recovery restores the original independent file with the same hash");
            var source = Path.Combine(child, "source");
            var mods = new[] { new Mod { Name = "Recovery fixture", Enabled = true, Path = source } };
            var migration = deployment.Review(mods);
            Check(migration.Changes.Single().Kind == "Link", "old copy migration needs explicit review");
            Check(deployment.Apply(mods, migration) == 1, "migrate old copy through deployment");
            var linked = HardLinks.Read(target);
            Check(linked.Hash == restored.Hash && linked.Links == 2 && !deployment.Review(mods).NeedsConfirmation,
                "migrated target is a verified hard link and repeat deploy is a no-op");
            File.WriteAllText(Path.Combine(source, Archive + ".patch_1"), "before");
            Check(deployment.Apply(mods, deployment.Review(mods)) == 1, "add another patch with identical bytes");
            var second = HardLinks.Read(Path.Combine(game, "data", Archive + ".patch_1"));
            Check(second.Id == linked.Id && second.Links == 3, "identical payloads share the same on-disk cache object");
        }

        private static void VerifyProfiles(string root)
        {
            var home = Path.Combine(root, "preset-library");
            var lib = new Library(home);
            var guid = Guid.NewGuid().ToString();
            Mod Package(string name, string id)
            {
                var source = Directory.CreateDirectory(Path.Combine(root, "fixture-" + name)).FullName;
                WritePatch(Path.Combine(source, Archive + ".patch_0"), (byte)name[0]);
                File.WriteAllText(Path.Combine(source, "manifest.json"), Json.Write(new Dictionary<string, object>
                {
                    ["Guid"] = id, ["Name"] = name, ["Options"] = new [] { "red", "blue" }
                }));
                var zip = Path.Combine(root, name + ".zip");
                ZipFile.CreateFromDirectory(source, zip);
                Check(lib.ImportArchive(zip), "archive imported");
                return lib.Mods.Last();
            }
            var a = Package("v1", guid);
            var b = Package("b", Guid.NewGuid().ToString());
            var c = Package("c", Guid.NewGuid().ToString());
            Check(lib.MatchUpdate(c) == null, "different GUID ignored");
            a.Name = "custom";
            a.LuaLoader = a.Enabled = true;
            a.Options = Manifest.Read(a.Path).Defaults();
            a.Options[0].Subs[0].Enabled = false;
            a.Options[0].Subs[1].Enabled = true;
            lib.SetTags(a, new[] { "UI" });
            lib.StorePreset("日常");
            var v2 = Package("v2", guid);
            Check(lib.MatchUpdate(v2) == a, "unique manifest ID");
            lib.ReplaceVersion(a, v2);
            Check(lib.Mods[0] == v2 && v2.Name == "custom" && v2.LuaLoader && v2.Enabled &&
                v2.Options[0].Subs[1].Enabled && v2.Tags.Contains("UI") &&
                v2.PreviousPaths.Contains(a.Path) && Directory.Exists(a.Path), "update keeps old files and choices");
            lib.Batch(new List<Mod> { c, v2 }, "bottom");
            Check(lib.Mods.SequenceEqual(new[] { b, v2, c }), "stable batch ordering");
            lib.Batch(new List<Mod> { c, v2 }, "off");
            v2.Options.Clear();
            v2.LuaLoader = false;
            var extra = Package("extra", Guid.NewGuid().ToString());
            extra.Enabled = true;
            lib.Save();
            lib = new Library(home);
            lib.LoadPreset("日常");
            Check(lib.Mods.First().Path == v2.Path && lib.Mods.First().Enabled && lib.Mods.First().LuaLoader &&
                lib.Mods.First().Options[0].Subs[1].Enabled && !lib.Mods.Last().Enabled, "preset follows update across restart");
            lib.LoadPreset(Library.UndoName);
            Check(lib.Mods.First().Path == b.Path && lib.Mods.Last().Enabled && !lib.Mods[1].Enabled, "undo preset");
            lib.StorePreset("日常", true);
            Check(!new Library(home).Presets.ContainsKey("日常"), "delete saved profile");
            var duplicate = Package("v3", guid);
            var ambiguous = Package("v4", guid);
            Check(lib.MatchUpdate(ambiguous) == null, "ambiguous update not offered");
            var output = Directory.CreateDirectory(Path.Combine(root, "batchshare")).FullName;
            foreach (var m in new[] { duplicate, ambiguous })
            {
                var file = Path.Combine(output, m.Name + ".zip");
                ModShare.Export(m, file, null);
                using (var z = ZipFile.OpenRead(file)) Check(z.GetEntry("manifest.json") != null, "shared manifest");
                ModDeletion.ReviewDiskDeletion(lib, m);
                Check(Directory.Exists(ModDeletion.ArchiveCopy(lib, m)), "recoverable batch recycle");
            }
        }

        private static void VerifyRecoveryAndRollback(string root)
        {
            var profile = Directory.CreateDirectory(Path.Combine(root, "profile-restore")).FullName;
            var file = Path.Combine(profile, "library.json");
            var lib = new Library(profile);
            lib.Mods.Add(new Mod { Path = Path.Combine(profile, "mod"), Name = "before", Enabled = true });
            lib.Save();
            lib.RenameMod(lib.Mods[0], "after");
            Check(!Library.RecoverProfile(profile, _ => true) && new Library(profile).Mods[0].Name == "after", "valid configuration unchanged");
            File.WriteAllText(file, "{");
            try { Library.RecoverProfile(profile, _ => false); throw new InvalidOperationException("restore declined"); }
            catch (OperationCanceledException) { }
            Check(File.ReadAllText(file) == "{", "cancel preserves broken profile");
            Check(Library.RecoverProfile(profile, _ => true) && new Library(profile).Mods[0].Name == "before" &&
                File.ReadAllText(Directory.GetFiles(profile, "*.damaged-*").Single()) == "{", "restore previous and preserve damaged profile");
            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Reject(() => lib.CommitList(() =>
                {
                    lib.Mods[0].Enabled = false;
                    lib.SetTags(lib.Mods[0], new[] { "new" });
                }), "locked configuration rejects save");
                Check(lib.Mods[0].Enabled && lib.Mods[0].Tags.Count == 0 && lib.Tags.Count == 0, "failed edits rolled back");
            }
            File.WriteAllText(file, "{}");
            File.WriteAllText(file + ".previous", "[]");
            try { Library.RecoverProfile(profile, _ => true); throw new InvalidOperationException("broken backup accepted"); }
            catch (FormatException) { }
            Check(File.ReadAllText(file) == "{}", "bad backup does not replace profile");
        }

        internal static void Run(string root)
        {
            VerifyRecoveryAndRollback(root);
            VerifyProfiles(root);
            Directory.CreateDirectory(root);
            var home = Path.Combine(root, "profile");
            var game = Path.Combine(root, "fake-game");
            var data = Path.Combine(game, "data");
            var bin = Path.Combine(game, "bin");
            Directory.CreateDirectory(bin);
            Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(bin, "helldivers2.exe"), "fixture, never executed");
            var mods = Path.Combine(root, "mod-folder");
            var first = Path.Combine(mods, "Alpha");
            var next = Path.Combine(mods, "Bravo");
            var restricted = Path.Combine(mods, "restricted");
            foreach (var path in new[] { first, next, restricted }) Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(first, Archive + ".patch_17"), "first");
            File.WriteAllText(Path.Combine(first, Archive + ".patch_17.stream"), "first stream");
            File.WriteAllText(Path.Combine(next, Archive + ".patch_17"), "next");
            File.WriteAllText(Path.Combine(restricted, "hd2_license.json"), "{}");
            File.WriteAllText(Path.Combine(restricted, Archive + ".patch_1"), "placeholder");
            var library = new Library(home) { Game = game };
            var skipped = new List<string>();
            Check(library.SyncFolder(mods, skipped) == 2 && skipped.Count == 1, "folder sync / protected folder");
            Check(library.SyncFolder(mods, new List<string>()) == 0, "sync idempotence");
            Check(library.Mods.All(m => !m.Enabled), "explicit enable");
            library.Mods.ForEach(m => m.Enabled = true);
            library.Save();
            library = new Library(home);
            Check(library.Game == game && library.Mods.Count == 2 && library.Mods.All(m => m.Enabled), "library persistence");
            library.SetTags(library.Mods[0], new[] { "Voice", "HUD", "hud" });
            library.SetTags(library.Mods[1], new[] { "hud" });
            Check(library.Tags.Count == 2 && library.Mods[0].Tags.Count == 2, "tags are case-insensitive");
            library.RenameTag("hud", "UI");
            library.RemoveTag("Voice");
            library.Save();
            library = new Library(home);
            Check(library.Tags.SequenceEqual(new[] { "UI" }) &&
                library.Mods.All(m => m.Tags.SequenceEqual(new[] { "UI" })), "rename, delete and persist tags");

            var previous = Path.Combine(root, "previous.json");
            LocalFiles.Write(previous, new Dictionary<string, object> { ["tags"] = new[] { "待分类" }, ["mods"] = new List<object>
            {
                new Dictionary<string, object>
                    { ["path"] = next, ["name"] = "old", ["enabled"] = true, ["tags"] = new[] { "媒体" } },
            }});
            var imported = new Library(Path.Combine(root, "other"));
            var originalHash = LocalFiles.Hash(previous);
            Check(imported.ImportLibrary(previous, new List<string>()) == 1 && !imported.Mods[0].Enabled &&
                originalHash == LocalFiles.Hash(previous), "read-only original library migration");
            Check(imported.Tags.Contains("待分类") && imported.Mods[0].Tags.Contains("媒体") &&
                imported.ImportLibrary(previous, new List<string>()) == 0 &&
                imported.Mods[0].Tags.Count == 1, "Quick Deploy tag migration and deduplication");

            var foreign = Path.Combine(data, "a1b2c3d4e5f60718.patch_0");
            File.WriteAllText(foreign, "external");
            var firstTarget = Path.Combine(data, Archive + ".patch_0");
            var secondTarget = Path.Combine(data, Archive + ".patch_1");
            var deploy = OpenFixture(game);
            Check(deploy.UnregisteredPatches().SequenceEqual(new[] { Path.GetFileName(foreign) }) &&
                File.ReadAllText(foreign) == "external" && !Directory.Exists(Path.Combine(data, AppPaths.WorkspaceName)),
                "external patch view performs no game writes");
            var launched = false;
            var guarded = new Deployment(game, () => launched);
            var beforeLaunch = guarded.Review(library.Mods);
            Reject(() => guarded.Apply(library.Mods, beforeLaunch, p =>
            {
                if (p.Phase == DeploymentPhase.Commit) launched = true;
            }), "late game launch defers recovery");
            Check(guarded.RecoveryNeeded, "interrupted deployment journal retained");
            Reject(() => guarded.Recover(), "cannot recover during game");
            launched = false;
            guarded.Recover();
            Check(!guarded.RecoveryNeeded && !File.Exists(firstTarget) && File.ReadAllText(foreign) == "external",
                "deferred rollback restores pre-deploy state after exit");
            var changes = deploy.Review(library.Mods);
            Check(changes.Changes.Count == 3 && changes.Changes.Any(c => c.Name == Archive + ".patch_0.stream"), "companion follows renumbered main");
            var source = Path.Combine(first, Archive + ".patch_17");
            var reviewedWriteTime = File.GetLastWriteTimeUtc(source);
            File.WriteAllText(source, "wrong");
            File.SetLastWriteTimeUtc(source, reviewedWriteTime);
            Reject(() => deploy.Apply(library.Mods, changes), "same-length change with preserved timestamp invalidates review");
            Check(!File.Exists(firstTarget), "stale review leaves game untouched");
            File.WriteAllText(source, "first");
            var progress = new List<DeploymentProgress>();
            Check(deploy.Apply(library.Mods, deploy.Review(library.Mods), progress.Add) == 3 &&
                File.ReadAllText(firstTarget) == "first" && File.ReadAllText(secondTarget) == "next", "ordered deploy alongside unrelated patch");
            Check(progress[0].Phase == DeploymentPhase.Verify && progress.Any(p => p.Phase == DeploymentPhase.Prepare) &&
                progress.Count(p => p.Phase == DeploymentPhase.ApplyFiles) == 3 &&
                progress.Last().Phase == DeploymentPhase.Commit &&
                progress.Last().CompletedSteps == progress.Last().TotalSteps - 1,
                "deployment reports actual preparation, file operations and commit");
            var installed = HardLinks.Read(firstTarget);
            var cachePath = Path.Combine(data, AppPaths.WorkspaceName, "objects", installed.Hash);
            Check(installed.Links == 2 && HardLinks.Read(cachePath, false).Id == installed.Id &&
                HardLinks.Read(source, false).Id != installed.Id, "game uses a real hard link and source stays independent");
            var originalLink = firstTarget + ".test-link";
            File.Move(firstTarget, originalLink);
            File.Copy(source, firstTarget);
            Reject(() => deploy.Review(library.Mods), "a byte-identical external replacement is not the original hard link");
            var reconnect = deploy.ReviewWithRepair(library.Mods);
            Check(reconnect.Changes.Single().Kind == "Repair link", "detached copy requires repair confirmation");
            Reject(() => deploy.ReviewWithRepair(Array.Empty<Mod>()), "never remove detached external copies");
            File.WriteAllText(firstTarget, "different");
            Reject(() => deploy.Apply(library.Mods, reconnect), "changed external file blocks repair after preview");
            Check(File.ReadAllText(firstTarget) == "different", "repair preserves unrelated content");
            File.Delete(firstTarget);
            File.Copy(source, firstTarget);
            var outside = Path.Combine(root, "outside-link");
            HardLinks.Create(outside, firstTarget);
            Reject(() => deploy.ReviewWithRepair(library.Mods), "third-party link cannot be adopted");
            File.Delete(outside);
            Check(deploy.Apply(library.Mods, deploy.ReviewWithRepair(library.Mods)) == 1 &&
                HardLinks.Read(firstTarget).Id == installed.Id, "same-content copy reconnected to original cache");
            File.Delete(originalLink);
            library.Mods[0].Path = library.Mods[0].Path.Replace('\\', '/') + "/";
            Check(!deploy.Review(library.Mods).NeedsConfirmation, "mixed separators do not trigger redundant deployment");
            Check(deploy.ReadStatuses(library.Mods).Values.All(status => status == "Deployed"), "verified deployed status");
            library.Mods.Reverse();
            var reorder = deploy.Review(library.Mods);
            deploy.Apply(library.Mods, reorder);
            Check(File.ReadAllText(firstTarget) == "next" && File.ReadAllText(secondTarget + ".stream") == "first stream", "reorder after deployment");

            var work = Path.Combine(data, AppPaths.WorkspaceName);
            var token = Guid.NewGuid().ToString("N");
            var stage = Path.Combine(work, token);
            Directory.CreateDirectory(stage);
            var before = LocalFiles.Hash(firstTarget);
            File.Move(firstTarget, Path.Combine(stage, Path.GetFileName(firstTarget) + ".old"));
            File.WriteAllText(firstTarget, "partial operation");
            LocalFiles.Write(Path.Combine(work, "pending.json"), new Dictionary<string, object> { ["token"] = token, ["changes"] = new List<object>
            {
                new Dictionary<string, object> { ["name"] = Path.GetFileName(firstTarget), ["before"] = before, ["after"] = LocalFiles.Hash(firstTarget) },
            }});
            Check(deploy.RecoveryNeeded, "interrupted transaction detected");
            OpenFixture(game).Recover();
            Check(!deploy.RecoveryNeeded && File.ReadAllText(firstTarget) == "next", "transaction restored");
            File.WriteAllText(firstTarget, "foreign replacement");
            Reject(() => deploy.Review(library.Mods), "modified owned file must be blocked");
            File.WriteAllText(firstTarget, "next");
            var empty = new List<Mod>();
            Check(deploy.Apply(empty, deploy.Review(empty)) == 3 && File.ReadAllText(foreign) == "external" &&
                !File.Exists(firstTarget) && !File.Exists(secondTarget), "uninstall preserves external file");
            Check(!File.Exists(cachePath) && File.ReadAllText(source) == "first", "uninstall releases unreferenced cache without changing source");

            File.WriteAllText(secondTarget, "foreign gap");
            Reject(() => deploy.Review(library.Mods), "same archive external patch must be blocked");
            Check(File.ReadAllText(secondTarget) == "foreign gap", "blocked external patch is unchanged");
            File.Delete(secondTarget);
            File.WriteAllText(firstTarget, "first");
            Reject(() => deploy.Review(library.Mods), "same-content external patch must not be claimed");
            File.Delete(firstTarget);
            VerifyListActions(root, game, data, first, next, firstTarget, foreign);
            VerifyOneClickUninstall(root, game, data, first, next);
            VerifySavedFingerprintsAndReuse(root, game, data);
            VerifySteamBuilds(root, first);
            VerifyCrossProcessRecovery(root);
            var zip = Path.Combine(root, "illegal.zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create)) archive.CreateEntry("../escaped.txt");
            Reject(() => library.ImportZip(zip), "zip traversal must fail");
            zip = Path.Combine(root, "valid.zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                foreach (var option in new[] { "A", "B" })
                    using (var output = new StreamWriter(archive.CreateEntry("wrapper/" + option + "/" + Archive + ".patch_0").Open()))
                        output.Write(option);
                using (var output = new StreamWriter(archive.CreateEntry("wrapper/manifest.json").Open()))
                    output.Write("{\"Options\":[\"A\",\"B\"]}");
            }
            Check(library.ImportZip(zip), "valid ZIP import");
            var variant = library.Mods.Last();
            VerifyDiskDeletion(root, game, zip);
            VerifyCustomLibraryAndShare(root, game, zip);
            VerifyMigrationAndPreview(root, game, zip);
            var archiveLibrary = new Library(Path.Combine(root, "archive-copy-profile"));
            Check(archiveLibrary.ImportZip(zip), "register local archive copy");
            archiveLibrary.Save();
            archiveLibrary = new Library(archiveLibrary.Home);
            var localCopy = archiveLibrary.Mods.Single();
            var archived = ModDeletion.ArchiveCopy(archiveLibrary, localCopy);
            Check(Directory.Exists(archived) && !Directory.Exists(localCopy.Path) && File.Exists(zip) &&
                new Library(archiveLibrary.Home).Mods.Count == 0, "local copy can be recovered from its archive");
            var manifest = LocalFiles.ReadModManifest(variant);
            variant.Options = Manifest.Merged(manifest, variant.Options);
            variant.Options[0].Subs[0].Enabled = false;
            variant.Options[0].Subs[1].Enabled = true;
            library.Mods.ForEach(m => m.Enabled = m == variant);
            library.Save();
            library = new Library(home);
            deploy.Apply(library.Mods, deploy.Review(library.Mods));
            Check(File.ReadAllText(firstTarget) == "B", "selected manifest variant survived reload");
            deploy.Apply(empty, deploy.Review(empty));

            var large = new Library(Path.Combine(root, "large-profile"));
            for (int i = 0; i < 135; i++)
            {
                var folder = Path.Combine(root, "large", i.ToString("D3"));
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, Archive + ".patch_17"), i.ToString());
                large.Add(folder);
            }
            large.Mods.ForEach(mod => mod.Enabled = true);
            Check(deploy.Apply(large.Mods, deploy.Review(large.Mods)) == 135 &&
                File.ReadAllText(Path.Combine(data, Archive + ".patch_134")) == "134", "135 MOD batch");
            Check(deploy.Apply(empty, deploy.Review(empty)) == 135 && File.ReadAllText(foreign) == "external",
                "135 MOD batch uninstall");

            var variantRoot = Path.Combine(root, "implicit-variants");
            foreach (var name in new[] { "red", "blue" })
            {
                var folder = Path.Combine(variantRoot, name);
                Directory.CreateDirectory(folder);
                WritePatch(Path.Combine(folder, Archive + ".patch_17"), (byte)name[0]);
            }
            var folderMod = new Mod { Name = "variants", Path = variantRoot, Enabled = true };
            var inferred = LocalFiles.ReadModManifest(folderMod);
            Check(inferred.Options.Count == 1 && inferred.Options[0].SubOptions.Count == 2 &&
                deploy.Review(new[] { folderMod }).Changes.Count == 1, "implicit overlapping folders become exclusive variants");
            var group = new[] { "red", "blue" }
                .Select(n => new Mod { Name = n, Path = Path.Combine(variantRoot, n), Enabled = true }).ToList();
            var groupReview = deploy.Review(group);
            Check(groupReview.Conflicts.Count == 1 && groupReview.Conflicts[0].Mods.Last() == "blue",
                "resource conflict follows load order");
            group.Reverse();
            Check(deploy.Review(group).Conflicts[0].Mods.Last() == "red", "reordering changes conflict winner");
            group[0].Name = group[1].Name;
            Check(deploy.Review(group).Conflicts[0].Mods.Count == 2, "display names do not merge distinct MOD conflicts");

            var luaRoot = Directory.CreateDirectory(Path.Combine(root, "auto-lua")).FullName;
            var luaFile = Path.Combine(luaRoot, Archive + ".patch_0");
            WritePatch(luaFile, 1);
            var script = new Mod { Path = luaRoot };
            Check(!Deploy.ContainsLua(script), "ordinary patch");
            var bytes = File.ReadAllBytes(luaFile);
            BitConverter.GetBytes(Deploy.LuaType).CopyTo(bytes, 0x50);
            File.WriteAllBytes(luaFile, bytes);
            File.SetLastWriteTimeUtc(luaFile, DateTime.UtcNow.AddMinutes(-1));
            script.AutoLua = Deploy.ContainsLua(script);
            Check(script.TagText == "Lua" && !Deploy.HasLoaderScript(luaFile), "ordinary Lua script without loader");
            script.Tags.AddRange(new[] { "lua", "Conflict", "HUD" });
            Check(script.TagText == "Lua · HUD" && script.HasConflictTag, "automatic Lua deduplication");

            var otherRoot = Directory.CreateDirectory(Path.Combine(root, "other-lua")).FullName;
            var otherFile = Path.Combine(otherRoot, Archive + ".patch_0");
            File.Copy(luaFile, otherFile);
            var scripts = new[] { script, new Mod { Path = otherRoot, Name = "other" } };
            script.Name = "first";
            foreach (var m in scripts) m.Enabled = true;
            Check(deploy.Review(scripts).Conflicts.Single().Category == "Identical", "same Lua payload");
            bytes[bytes.Length - 1]++;
            File.WriteAllBytes(otherFile, bytes);
            Check(deploy.Review(scripts).Conflicts.Single().Category == "Lua override", "different Lua payload");
            BitConverter.GetBytes(Deploy.LoaderScripts[0]).CopyTo(bytes, 0x48);
            File.WriteAllBytes(otherFile, bytes);
            bytes[bytes.Length - 1]++;
            File.WriteAllBytes(luaFile, bytes);
            foreach (var file in new[] { luaFile, otherFile }) File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-4));
            Check(deploy.Review(scripts).Conflicts.Single().Category == "Loader conflict", "different loaders");
            var depRoot = Directory.CreateDirectory(Path.Combine(root, "deps")).FullName;
            void Resource(string sub, ulong type, ulong id)
            {
                var dir = Directory.CreateDirectory(Path.Combine(depRoot, sub)).FullName;
                var file = Path.Combine(dir, Archive + ".patch_0");
                WritePatch(file, 1);
                var content = File.ReadAllBytes(file);
                BitConverter.GetBytes(type).CopyTo(content, 0x50);
                BitConverter.GetBytes(id).CopyTo(content, 0x48);
                File.WriteAllBytes(file, content);
            }
            Resource("client", Deploy.LuaType, 321);
            Resource("pack/loader", Deploy.LuaType, Deploy.LoaderScripts[0]);
            Resource("pack/hub", Deploy.LuaType, 0x774742D411CEA285);
            Resource("voice", 0x535A7BD3E650D799, 777);
            File.WriteAllText(Path.Combine(depRoot, "client", "manifest.json"),
                @"{""Name"":""RIGHUD"",""Description"":""Requires MDL3 dev.70 and HD2 Data Hub 0.7.5. Disable other mods.""}");
            File.WriteAllText(Path.Combine(depRoot, "pack", "manifest.json"),
                @"{""Name"":""MDL3.6"",""Options"":[{""Name"":""loader"",""Include"":[""loader""]},{""Name"":""hub"",""Include"":[""hub""]}]}");
            var client = new Mod { Path = Path.Combine(depRoot, "client"), Enabled = true, Name = "custom" };
            var pack = new Mod { Path = Path.Combine(depRoot, "pack"), Enabled = true, Name = "custom loader" };
            var deps = new[] { client, pack };
            pack.Options = Manifest.Read(pack.Path).Defaults();
            var scan = ModAnalysis.Scan(deps);
            Check(scan[0].Tags.Contains("UI") && scan[0].Requirement.EndsWith("0.7.5") && scan[0].Warning == null &&
                scan[1].Mdl && scan[1].Hub && deploy.Review(deps).Warnings.Count == 0, "bundled dependency detection");
            pack.Options[1].Enabled = false;
            Check(ModAnalysis.Scan(deps)[0].Warning.Contains("Data Hub") &&
                deploy.Review(deps).Warnings.Single().Contains("Data Hub"), "disabled Hub option");
            pack.Options[1].Enabled = true;
            pack.Options[0].Enabled = false;
            Check(deploy.Review(deps).Warnings.Count == 2, "Hub without MDL3");
            pack.Enabled = false;
            ModAnalysis.Check(deps, scan);
            Check(scan[0].Notes.Count == 2 && ModAnalysis.Scan(deps)[0].Notes.Count == 2, "disabled loader");
            pack.Enabled = true;
            ModAnalysis.Check(deps, scan);
            Check(scan[0].Notes.Count == 0 && scan[0].Warning == null, "reused dependency scan clears old warnings");
            var voice = new Mod { Path = Path.Combine(depRoot, "voice") };
            voice.Categories = ModAnalysis.Read(voice).Tags.ToArray();
            Check(voice.VisibleTags.Contains("Audio") && voice.Tags.Count == 0, "automatic resource tags");
            voice.HideCategories = true;
            voice.Tags.Add("收藏");
            Check(voice.TagText == "收藏", "manual category override");
            var tagFixture = new Library(home);
            var tagged = tagFixture.Mods[0];
            tagged.Note = "Blue variant";
            tagFixture.SetTags(tagged, tagged.Tags.Concat(new[] { "Conflict" }).ToList());
            WritePreview(Path.Combine(tagged.Path, "preview.png"));
            Check(tagged.HasConflictTag && !tagged.TagText.Contains("Conflict") && tagged.TagText.Contains("UI"),
                "conflict badge uses its own visual label and keeps ordinary tags");
            tagFixture.Save();
            var window = new MainWindow(home) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -2000, Top = -1400 };
            window.Show();
            window.UpdateLayout();
            Check(window.Rows.Items.Count == 3, "WPF library rows");
            window.Rows.SelectedItems.Add(window.Rows.Items[0]);
            window.Rows.SelectedItems.Add(window.Rows.Items[2]);
            Check(window.BatchButton.Content.ToString().Contains("2"), "multi-selection counter");
            window.BatchButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check(window.Rows.ContextMenu.IsOpen, "batch menu opens");
            window.Rows.ContextMenu.IsOpen = false;
            window.Rows.UnselectAll();
            window.PresetButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check(window.PresetButton.ContextMenu.IsOpen, "preset menu opens");
            window.PresetButton.ContextMenu.IsOpen = false;
            var frame = new DispatcherFrame();
            var elapsed = Stopwatch.StartNew();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += (sender, args) =>
            {
                if (elapsed.ElapsedMilliseconds >= 5000 ||
                    (HasRowPreview(window) &&
                     window.Rows.Items.OfType<Mod>().All(mod => mod.DeploymentStatus == (mod.Enabled ? "Pending" : "Not deployed"))))
                    frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
            Check(HasRowPreview(window), "WPF row shows and enables the local preview");
            Check(window.Rows.Items.OfType<Mod>().All(mod => mod.DeploymentStatus == (mod.Enabled ? "Pending" : "Not deployed")),
                "WPF startup distinguishes enabled and deployed");
            window.TagFilterButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var tagMenu = window.TagFilterButton.ContextMenu;
            var item = tagMenu.Items.OfType<System.Windows.Controls.MenuItem>().Single(menu => Equals(menu.Header, "UI"));
            tagMenu.IsOpen = false;
            item.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            Check(window.Rows.Items.Count == 2, "tag filter updates the WPF list");
            window.Search.Text = "Alpha";
            Check(window.Rows.Items.Count == 1, "tag filter combines with name search");
            window.Search.Text = "";
            window.TagFilterButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            tagMenu = window.TagFilterButton.ContextMenu;
            item = tagMenu.Items.OfType<System.Windows.Controls.MenuItem>().Single(menu => Equals(menu.Header, "All tags"));
            tagMenu.IsOpen = false;
            item.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            Check(window.Rows.Items.Count == 3, "tag filter can be cleared");
            window.Search.Text = "Blue variant";
            Check(window.Rows.Items.Count == 1 && ((Mod)window.Rows.Items[0]).Note == tagged.Note, "search stored notes");
            window.Search.Text = "";
            var steam = MainWindow.SteamLaunchInfo();
            Check(steam.UseShellExecute &&
                steam.FileName == "steam://rungameid/553850" && string.IsNullOrEmpty(steam.Arguments), "Steam launch request only");
            window.UpdateLayout();
            if (!HasRowPreview(window))
            {
                frame = new DispatcherFrame();
                elapsed.Restart();
                timer.Start();
                Dispatcher.PushFrame(frame);
                timer.Stop();
                Check(HasRowPreview(window), "thumbnail shown after filtering is reset");
            }
            VerifyHover(window);
            CaptureWindow(window, Path.Combine(root, "window.png"));
            var baseline = ((System.Windows.Media.SolidColorBrush)window.Background).Color;
            var baselineAccent = ((System.Windows.Media.SolidColorBrush)window.ApplyButton.Background).Color;
            Check(BrandUses(window, "logo.png", "app.ico"), "light mode uses the restored original brand");
            window.DarkThemeItem.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            window.UpdateLayout();
            var dark = ((System.Windows.Media.SolidColorBrush)window.Background).Color;
            Check(dark != baseline && ((System.Windows.Media.SolidColorBrush)window.ApplyButton.Background).Color != baselineAccent &&
                new ThemePreference(home).Current == Palette.Dark, "live dark switch repaints the window and persists preference");
            Check(BrandUses(window, "logo-dark.png", "app-dark.ico"), "switching to dark mode updates the brand images");
            window.Rows.SelectedIndex = 0;
            window.UpdateLayout();
            var rounded = window.ListViewport.Clip as System.Windows.Media.RectangleGeometry;
            Check(rounded != null && rounded.RadiusX > 0 &&
                !rounded.FillContains(new Point(0.1, 0.1)) &&
                rounded.FillContains(new Point(rounded.Rect.Width / 2, rounded.Rect.Height / 2)),
                "list colors are clipped to the rounded viewport");
            CaptureWindow(window, Path.Combine(root, "window-dark.png"));
            VerifyDeploymentAnimation(window, root);
            VerifyListEditing(window, home);
            Theme.Apply(Palette.Light);
            var reopened = new MainWindow(home);
            Check(((System.Windows.Media.SolidColorBrush)reopened.Background).Color == dark &&
                BrandUses(reopened, "logo-dark.png", "app-dark.ico"), "new window restores dark preference and dark branding");
            window.HelldiversThemeItem.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            window.UpdateLayout();
            Check(BrandUses(window, "logo-hd2.png", "logo-hd2.png") &&
                new ThemePreference(home).Current == Palette.Helldivers &&
                ((System.Windows.Media.SolidColorBrush)window.ApplyButton.Background).Color.ToString() == "#FFFFD328", "HD2 theme");
            CaptureWindow(window, Path.Combine(root, "window-hd2.png"));
            var normalHeight = ((FrameworkElement)window.Rows.ItemContainerGenerator.ContainerFromIndex(0)).ActualHeight;
            window.CompactItem.IsChecked = true;
            window.AnimationItem.IsChecked = false;
            window.HoverItem.IsChecked = false;
            window.CompactItem.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            window.UpdateLayout();
            var compactHeight = ((FrameworkElement)window.Rows.ItemContainerGenerator.ContainerFromIndex(0)).ActualHeight;
            Check(compactHeight < normalHeight && !new ThemePreference(home).Animation, "compact row height and animation setting");
            CaptureWindow(window, Path.Combine(root, "compact.png"));
            var coverMod = window.Rows.Items.OfType<Mod>().First(m => m.Path != tagged.Path);
            var sourceCover = Path.Combine(root, "user-cover.png");
            WritePreview(sourceCover);
            window.SaveCover(coverMod, sourceCover);
            var savedCover = new Library(home).Mods.Single(m => m.Path == coverMod.Path).Cover;
            File.Delete(sourceCover);
            Check(savedCover != null && File.Exists(Path.Combine(home, "covers", savedCover + ".img")), "independent custom cover");
            window.SaveCover(coverMod, null);
            Check(new Library(home).Mods.Single(m => m.Path == coverMod.Path).Cover == null &&
                !File.Exists(Path.Combine(home, "covers", savedCover + ".img")), "cover reset");
            window.LightThemeItem.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            Check(((System.Windows.Media.SolidColorBrush)window.Background).Color == baseline && new ThemePreference(home).Current == Palette.Light,
                "light switch restores both palette and preference");
            Check(BrandUses(window, "logo.png", "app.ico"), "switching back restores the light-mode brand images");
            var display = new ThemePreference(home);
            Check(display.Compact && !display.Hover && !display.Animation, "preferences retained across palette changes");
            Check(new Mod { Tags = { "冲突" } }.HasConflictTag, "Chinese library conflict tag retained");
            CaptureEnglishExamples(window, root);
            reopened.Close();
            window.Close();
            File.WriteAllText(Path.Combine(root, "result.txt"),
                "PASS: profile recovery, locked-save rollback, mid-operation game launch, hover loading and release, compact display, notes, cover persistence and reset, resource labels, MDL3 and Hub options, presets, undo, multi-select, updates, batch export and recycle, safe link repair, duplicate and Lua conflict categories, rounded list clipping, MOD rename and top/bottom order persistence, light/dark branding, deployment progress, migration, preview loading, ZIP sharing, fingerprints, uninstall, recovery, Steam builds and 135-MOD deployment.");
        }

        private static void CaptureEnglishExamples(MainWindow window, string root)
        {
            // Fictional, display-only library. Do not expose any real paths or mod names in examples.
            var samples = new List<Mod>();
            void Add(string name, string category, bool enabled, string note = "", string state = null)
            {
                var mod = new Mod { Name = name, Path = Path.Combine(root, "example-" + samples.Count),
                    Enabled = enabled, Note = note, DeploymentStatus = state ?? (enabled ? "Deployed" : "Not deployed") };
                mod.Tags.AddRange(category.Split('|'));
                samples.Add(mod);
            }
            Add("Frontier Ranger", "Armor|Textures", true, "Scout set");
            Add("Liberator · Carbon Finish", "Weapons|Textures", true);
            Add("High Visibility Supply Icons", "UI|Textures", true);
            Add("Amber Reticles", "UI|Conflict", false, "Alternate crosshair");
            Add("Arctic Patrol", "Armor|Models", true, "Winter loadout", "Pending");
            Add("Orbital Trails", "Particles", false);
            Add("Deep Space Ambience", "Audio", true);
            Add("Drop Zone Markers", "UI", false);
            Add("Field Radio", "Voice|Audio", true);
            Add("Signal Beacon", "Particles", true);
            Add("Mission Timers", "Lua|UI", true);
            Add("Script Loader", "Lua|Loader", true);
            window.Width = 1240;
            window.Height = 835;
            window.Rows.ItemsSource = samples;
            window.GamePath.Text = @"D:\SteamLibrary\steamapps\common\Helldivers 2";
            window.StatusLine.Text = "12 mods · 9 enabled";
            window.Rows.SelectedIndex = 2;
            void Click(System.Windows.Controls.MenuItem item) =>
                item.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            void Snap(string file)
            {
                window.UpdateLayout();
                CaptureWindow(window, Path.Combine(root, file + ".png"));
            }
            window.CompactItem.IsChecked = false;
            Click(window.CompactItem);
            Snap("01-Light");
            var uninstall = FindVisual<System.Windows.Controls.Button>(window.Rows,
                b => b.IsVisible && Equals(b.Content, "Uninstall"));
            Check(uninstall != null && uninstall.ActualWidth >= 68, "English uninstall button fits");
            Click(window.DarkThemeItem);
            Snap("02-Dark");
            Click(window.HelldiversThemeItem);
            window.CompactItem.IsChecked = true;
            Click(window.CompactItem);
            Snap("03-Helldivers-Compact");
            var report = window.DeployAnimation.Begin();
            report(new DeploymentProgress(DeploymentPhase.ApplyFiles, 7, 10, 3, 5, "Arctic Patrol"));
            WaitForUi(() => window.DeployAnimation.Percentage.Text == "70%");
            Snap("04-Deployment");
            window.DeployAnimation.Finish(5);
        }

        private static void VerifyListEditing(MainWindow window, string home)
        {
            window.Rows.SelectedIndex = 1;
            var mod = (Mod)window.Rows.SelectedItem;
            var path = mod.Path;
            var enabled = mod.Enabled;
            window.MoveToTopItem.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            Check(((Mod)window.Rows.Items[0]).Path == path && new Library(home).Mods.First().Path == path,
                "move to top changes and saves full order");
            window.MoveToBottomItem.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            Check(((Mod)window.Rows.Items[window.Rows.Items.Count - 1]).Path == path && new Library(home).Mods.Last().Path == path,
                "move to bottom changes and saves full order");

            Exception editFailure = null;
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var editorWindow = Application.Current.Windows.OfType<Window>().FirstOrDefault(child => child.Owner == window);
                try
                {
                    Check(editorWindow != null, "rename menu opens editor");
                    var editor = FindVisual<System.Windows.Controls.TextBox>(editorWindow, _ => true);
                    var save = FindVisual<System.Windows.Controls.Button>(editorWindow, button => Equals(button.Content, "Save"));
                    Check(editor != null && save != null, "rename editor and save controls exist");
                    editor.Text = " ";
                    save.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    Check(editorWindow.IsVisible, "empty rename keeps the editor open");
                    editor.Text = "  Test rename  ";
                    save.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                }
                catch (Exception error)
                {
                    editFailure = error;
                    editorWindow?.Close();
                }
            }));
            window.RenameModItem.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            Check(editFailure == null, "rename UI completes " + editFailure?.Message);
            var renamed = new Library(home).Mods.Single(entry => entry.Path == path);
            Check(mod.Name == "Test rename" && renamed.Name == mod.Name && renamed.Enabled == enabled,
                "rename preserves the source path and enabled state");
        }

        private static T FindVisual<T>(DependencyObject element, Func<T, bool> predicate) where T : DependencyObject
        {
            if (element is T found && predicate(found)) return found;
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(element); i++)
            {
                var child = FindVisual(System.Windows.Media.VisualTreeHelper.GetChild(element, i), predicate);
                if (child != null) return child;
            }
            return null;
        }

        private static bool BrandUses(MainWindow window, string logo, string icon) =>
            window.BrandMark.Source is BitmapImage brand && brand.UriSource.OriginalString.EndsWith("/" + logo, StringComparison.Ordinal) &&
            window.Icon is BitmapImage glyph && glyph.UriSource.OriginalString.EndsWith("/" + icon, StringComparison.Ordinal);

        private static void VerifyDeploymentAnimation(MainWindow window, string root)
        {
            var overlay = window.DeployAnimation;
            var report = overlay.Begin();
            var first = overlay.Artwork.Source;
            Check(first != null && overlay.Bar.IsIndeterminate && overlay.Visibility == Visibility.Visible,
                "animation opens with verified assets and indeterminate preflight");
            report(new DeploymentProgress(DeploymentPhase.ApplyFiles, 2, 5, 1, 3, "测试 MOD"));
            WaitForUi(() => !ReferenceEquals(first, overlay.Artwork.Source) && overlay.Percentage.Text == "40%");
            Check(overlay.Detail.Text.Contains("1 / 3 files"), "animation shows the measured file counters");
            CaptureWindow(window, Path.Combine(root, "deploy-running.png"));
            overlay.Finish(3);
            Check(overlay.Percentage.Text == "100%" && overlay.Heading.Text == "Deployment complete",
                "completion appears after successful commit");
            var paint = Stopwatch.StartNew();
            WaitForUi(() => paint.ElapsedMilliseconds >= 85);
            CaptureWindow(window, Path.Combine(root, "deploy-complete.png"));
            WaitForUi(() => overlay.Visibility == Visibility.Collapsed);
            overlay.Begin();
            overlay.Finish(0, "Game running");
            Check(overlay.Percentage.Text != "100%" && overlay.ErrorText.Text == "Game running" &&
                overlay.Dismiss.Visibility == Visibility.Visible, "failure displays the real error without a completion signal");
            overlay.Dismiss.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check(overlay.Visibility == Visibility.Collapsed, "failure can be dismissed");
        }

        private static void WaitForUi(Func<bool> condition)
        {
            var wait = Stopwatch.StartNew();
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
            timer.Tick += (sender, args) => { if (condition() || wait.ElapsedMilliseconds > 4000) frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
            Check(condition(), "deployment animation dispatcher advanced");
        }

        private static void CaptureWindow(Window window, string path)
        {
            var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96,
                System.Windows.Media.PixelFormats.Pbgra32);
            image.Render(window);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using (var stream = File.Create(path)) png.Save(stream);
        }
    }
}

