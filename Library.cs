using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Hd2Mod
{
    public sealed class ArchivePasswordRequiredException : IOException
    {
        public bool WrongPassword { get; }

        public ArchivePasswordRequiredException(string message, bool wrongPassword = false) : base(message)
        {
            WrongPassword = wrongPassword;
        }
    }

    public sealed class Mod : System.ComponentModel.INotifyPropertyChanged
    {
        private string deploymentStatus = "Not checked";
        internal string Key = Guid.NewGuid().ToString("N");
        public string Note { get; internal set; } = "";
        internal string Cover;
        public string RowHint => string.Join("\n", new[] { Name, Note, TagText, Path }.Where(s => !string.IsNullOrWhiteSpace(s)));
        internal string ManagedArchive;
        internal string ManagedArchiveRoot;
        internal string[] PreviousPaths = Array.Empty<string>();
        internal IEnumerable<string> DeploymentPaths => PreviousPaths.Concat(new[] { Path });
        public string Name { get; set; }
        private string sourcePath;
        public string Path
        {
            get => sourcePath;
            set
            {
                var normalized = value?.Replace('/', '\\');
                sourcePath = normalized != null && normalized.Length > 3 && normalized[1] == ':' &&
                    normalized[2] == '\\' ? normalized.TrimEnd('\\') : normalized;
            }
        }
        public bool Enabled { get; set; }
        public bool LuaLoader;
        public bool LooseOnly;
        public List<OptionChoice> Options = new List<OptionChoice>();
        public List<ManifestOption> Layout = new List<ManifestOption>();
        public readonly List<string> Tags = new List<string>();
        internal ModAnalysis Analysis;
        internal bool AutoLua;
        internal string[] Categories = Array.Empty<string>();
        internal bool HideCategories;
        public string CheckNote { get; internal set; }
        public bool NeedsCheck => CheckNote != null;
        internal IEnumerable<string> VisibleTags => (AutoLua ? new[] { "Lua" } : Array.Empty<string>())
            .Union(HideCategories ? Array.Empty<string>() : Categories, Library.TagNames)
            .Union(Tags, Library.TagNames);
        internal IEnumerable<string> SearchTags => NeedsCheck ? VisibleTags.Concat(new[] { "Review" }) : VisibleTags;
        public string TagText => string.Join(" · ", VisibleTags.Where(tag => tag != "冲突" && !Library.TagNames.Equals(tag, "Conflict")));
        public bool HasConflictTag => Tags.Contains("冲突") || Tags.Contains("Conflict", Library.TagNames);
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
        public string DeploymentStatus
        {
            get => deploymentStatus;
            internal set
            {
                if (deploymentStatus == value) return;
                deploymentStatus = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(DeploymentStatus)));
            }
        }
    }

    public sealed class SubChoice
    {
        public string Name;
        public bool Enabled;
    }

    public sealed class OptionChoice
    {
        public string Name;
        public bool Enabled;
        public List<SubChoice> Subs = new List<SubChoice>();
    }

    public sealed class ManifestOption
    {
        public string Name;
        public string Image;
        public List<string> Include = new List<string>();
        public List<ManifestOption> SubOptions = new List<ManifestOption>();
    }

    public sealed partial class Manifest
    {
        public string Name;
        public string IconPath;
        internal Guid PackageId;
        internal string Description;
        public List<ManifestOption> Options = new List<ManifestOption>();

        internal static Manifest Read(string root)
        {
            var path = System.IO.Path.Combine(root, "manifest.json");
            if (!File.Exists(path)) return new Manifest();
            LocalFiles.CheckPath(path);
            if (new FileInfo(path).Length > 2 * 1024 * 1024)
                throw new IOException("manifest.json exceeds 2 MB.");
            var input = File.ReadAllText(path);
            var loose = Regex.Replace(input, @"^\s*//[^\n]*$", "", RegexOptions.Multiline);
            loose = Regex.Replace(loose, @",(\s*[}\]])", "$1");
            object parsed;
            try { parsed = Json.Parse(input); }
            catch (FormatException) { parsed = Json.Parse(loose); }
            if (!(parsed is Dictionary<string, object> raw)) throw new FormatException("Cannot read manifest.json.");
            var d = Normalize(raw);
            var targets = Json.List(d, "targets").OfType<string>().ToList();
            if (targets.Count > 0 && !targets.Contains("official", StringComparer.OrdinalIgnoreCase))
                throw new IOException("This mod does not list the Steam game folder as a supported target.");
            foreach (var required in Json.List(d, "requires").OfType<Dictionary<string, object>>())
            {
                if (Json.Bool(required, "optional")) continue;
                var name = Json.Str(required, "name") ?? Json.Str(required, "plugin");
                throw new IOException("Additional dependency required" + (name == null ? "." : " · " + name));
            }

            var manifest = new Manifest
            {
                Name = Json.Str(d, "name"),
                Description = Json.Str(d, "description"),
                PackageId = Guid.TryParse(Json.Str(d, "guid"), out var id) ? id : Guid.Empty,
                IconPath = Json.Str(d, "iconpath") ?? Json.Str(d, "icon") ?? Json.Str(d, "preview") ??
                    Json.Str(d, "thumbnail") ?? Json.Str(d, "image"),
            };
            var options = Json.List(d, "options");
            if (options.Count > 0 && options.All(o => o is string))
            {
                var folders = options.Cast<string>().Select(s => new ManifestOption
                {
                    Name = s,
                    Include = new List<string> { s },
                    SubOptions = new List<ManifestOption>(),
                }).ToList();
                manifest.Options.Add(new ManifestOption { Name = "安装选项", Include = new List<string>(), SubOptions = folders });
            }
            else manifest.Options = ReadOptions(options, 0);
            return manifest;
        }

        private static Dictionary<string, object> Normalize(Dictionary<string, object> input)
        {
            var output = new Dictionary<string, object>();
            foreach (var kv in input)
            {
                var key = kv.Key.Replace("_", "").Replace("-", "").ToLowerInvariant();
                if (kv.Value is List<object> list)
                    output[key] = list.Select(o => o is Dictionary<string, object> child ? Normalize(child) : o).ToList();
                else output[key] = kv.Value;
            }
            return output;
        }

        internal static List<ManifestOption> ReadOptions(List<object> list, int depth, string subsKey = "suboptions")
        {
            var options = new List<ManifestOption>();
            foreach (var item in list)
            {
                if (!(item is Dictionary<string, object> d) || depth > 1)
                    throw new FormatException("Unsupported install options format.");
                var name = Json.Str(d, "name");
                if (string.IsNullOrWhiteSpace(name) || options.Any(o => o.Name == name))
                    throw new FormatException("Missing or duplicate option name.");
                options.Add(new ManifestOption
                {
                    Name = name,
                    Image = Json.Str(d, "image") ?? Json.Str(d, "icon") ?? Json.Str(d, "preview") ?? Json.Str(d, "thumbnail"),
                    Include = Json.List(d, "include").OfType<string>().ToList(),
                    SubOptions = ReadOptions(Json.List(d, subsKey), depth + 1, subsKey),
                });
            }
            return options;
        }
    }

    public sealed partial class Library
    {
        public readonly List<Mod> Mods = new List<Mod>();
        public readonly List<string> Tags = new List<string>();
        internal static readonly StringComparer TagNames = StringComparer.OrdinalIgnoreCase;
        public string Game;
        public readonly string Home;
        internal const string CustomRecycleFolder = ".zhijian-recycled";
        internal string DefaultArchiveRoot => Path.Combine(Home, "mods");
        internal string ArchiveRoot { get; private set; }
        private string LibraryFile => Path.Combine(Home, "library.json");

        public Library(string home)
        {
            Home = LocalFiles.CheckPath(home);
            var saved = ReadProfile(LibraryFile);
            Game = Json.Str(saved, "game");
            Presets = Json.Obj(saved, "presets") ?? new Dictionary<string, object>();
            ArchiveRoot = Json.Str(saved, "archive_root") ?? DefaultArchiveRoot;
            foreach (var tag in ReadTags(saved)) AddTag(tag);
            Mods.AddRange(Json.List(saved, "mods").OfType<Dictionary<string, object>>().Select(DecodeMod));
            foreach (var mod in Mods) SetTags(mod, mod.Tags);
            MigrateLegacyPaths();
        }

        private static Dictionary<string, object> ReadProfile(string file)
        {
            var saved = LocalFiles.Read(file);
            if (File.Exists(file) && (!saved.TryGetValue("mods", out var entries) ||
                !(entries is List<object> list) || list.Any(item => !(item is Dictionary<string, object>))))
                throw new FormatException("Invalid mod list format.");
            return saved;
        }

        internal static bool RecoverProfile(string home, Func<string, bool> confirm)
        {
            var path = LocalFiles.CheckPath(Path.Combine(home, "library.json"));
            var backup = path + ".previous";
            void Validate(string file)
            {
                var saved = ReadProfile(file);
                foreach (var row in Json.List(saved, "mods").Cast<Dictionary<string, object>>()) DecodeMod(row);
            }
            if (!File.Exists(path)) return false;
            try { Validate(path); return false; }
            catch (FormatException)
            {
                if (!File.Exists(backup)) throw;
            }
            Validate(backup);
            var damaged = path + ".damaged-" + Guid.NewGuid().ToString("N");
            if (!confirm($"Cannot read the library. Restore the previous save ({File.GetLastWriteTime(backup):yyyy-MM-dd HH:mm})?\nOnly the library and profiles will be restored. Mod files and deployment will stay unchanged. The damaged file will be kept at\n{damaged}"))
                throw new OperationCanceledException();
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".restore";
            File.Copy(LocalFiles.CheckPath(backup), temp);
            try { Validate(temp); File.Replace(temp, path, damaged); }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return true;
        }

        private void MigrateLegacyPaths()
        {
            var legacy = AppPaths.LegacyHome;
            if (string.IsNullOrEmpty(legacy) ||
                string.Equals(Home.TrimEnd('\\'), legacy.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
            var prefix = legacy.TrimEnd('\\') + "\\";
            var changed = false;
            foreach (var mod in Mods)
            {
                if (mod.ManagedArchiveRoot != null || string.IsNullOrEmpty(mod.Path) ||
                    !mod.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                mod.Path = Home.TrimEnd('\\') + mod.Path.Substring(prefix.Length - 1);
                changed = true;
            }
            if (changed) Save();
        }

        private static Dictionary<string, object> EncodeMod(Mod m) => new Dictionary<string, object>
            {
                ["note"] = m.Note, ["cover"] = m.Cover,
                ["key"] = m.Key, ["hide_categories"] = m.HideCategories,
                ["name"] = m.Name, ["path"] = m.Path, ["enabled"] = m.Enabled, ["lua_loader"] = m.LuaLoader, ["loose"] = m.LooseOnly,
                ["managed_archive"] = m.ManagedArchive,
                ["managed_archive_root"] = m.ManagedArchiveRoot,
                ["previous_paths"] = m.PreviousPaths,
                ["layout"] = SaveLayout(m.Layout),
                ["tags"] = m.Tags,
                ["options"] = m.Options.Select(o => (object)new Dictionary<string, object>
                {
                    ["name"] = o.Name, ["enabled"] = o.Enabled,
                    ["subs"] = o.Subs.Select(s => (object)new Dictionary<string, object>
                    {
                        ["name"] = s.Name, ["enabled"] = s.Enabled,
                    }).ToList(),
                }).ToList(),
            };

        public void Save()
        {
            var entries = Mods.Select(m => (object)EncodeMod(m)).ToList();
            LocalFiles.Write(LibraryFile, new Dictionary<string, object>
            {
                ["presets"] = Presets,
                ["game"] = Game, ["mods"] = entries, ["tags"] = Tags,
                ["archive_root"] = TagNames.Equals(ArchiveRoot, DefaultArchiveRoot) ? null : ArchiveRoot,
            }, LibraryFile + ".previous");
        }

        internal void SetArchiveRoot(string folder)
        {
            var selected = LocalFiles.LocalPath(folder);
            if (!Directory.Exists(selected)) throw new DirectoryNotFoundException("Library folder not found.");
            folder = CheckArchiveRoot(LocalFiles.ResolveSourceDirectory(selected), Game);
            var previous = ArchiveRoot;
            ArchiveRoot = folder;
            try { Save(); }
            catch { ArchiveRoot = previous; throw; }
        }

        internal void RenameMod(Mod mod, string name)
        {
            if (!Mods.Contains(mod)) throw new IOException("This mod is no longer listed.");
            name = name?.Trim();
            if (string.IsNullOrEmpty(name) || name.Any(char.IsControl))
                throw new ArgumentException("Enter a valid display name.");
            var previous = mod.Name;
            if (name == previous) return;
            mod.Name = name;
            try { Save(); }
            catch { mod.Name = previous; throw; }
        }

        internal bool MoveMod(Mod mod, int destination)
        {
            var index = Mods.IndexOf(mod);
            if (index < 0 || destination < 0 || destination >= Mods.Count || destination == index) return false;
            Mods.RemoveAt(index);
            Mods.Insert(destination, mod);
            try { Save(); }
            catch
            {
                Mods.RemoveAt(destination);
                Mods.Insert(index, mod);
                throw;
            }
            return true;
        }

        internal void SetGame(string folder)
        {
            LocalFiles.DataDirectory(folder);
            CheckArchiveRoot(ArchiveRoot, folder);
            Game = folder;
        }

        internal string CheckArchiveRoot(string folder, string game)
        {
            var root = LocalFiles.CheckPath(folder);
            if (new DirectoryInfo(root).Parent == null || ModDeletion.ContainsPath(root, Home) ||
                TagNames.Equals(Path.GetFileName(root), CustomRecycleFolder))
                throw new IOException("Choose a dedicated library folder.");
            if (!string.IsNullOrEmpty(game) &&
                (ModDeletion.ContainsPath(game, root) || ModDeletion.ContainsPath(root, game)))
                throw new IOException("The library and game folders cannot overlap.");
            if (Mods.Any(mod => !mod.LooseOnly && ModDeletion.ContainsPath(mod.Path, root)))
                throw new IOException("The library cannot be inside a mod source folder.");
            return root;
        }

        internal string RecycleFolder(string archiveRoot) =>
            TagNames.Equals(archiveRoot, DefaultArchiveRoot)
                ? Path.Combine(Home, "recycled-mods")
                : Path.Combine(archiveRoot, CustomRecycleFolder);

        private static List<object> SaveLayout(IEnumerable<ManifestOption> options) => options
            .Select(o => (object)new Dictionary<string, object>
            {
                ["name"] = o.Name, ["include"] = o.Include, ["subs"] = SaveLayout(o.SubOptions), ["image"] = o.Image,
            }).ToList();

        private static Mod DecodeMod(Dictionary<string, object> m)
        {
            var path = Json.Str(m, "path");
            if (string.IsNullOrWhiteSpace(path)) throw new FormatException("Missing local mod path.");
            var mod = new Mod
            {
                Note = Json.Str(m, "note") ?? "",
                Cover = Guid.TryParseExact(Json.Str(m, "cover"), "N", out var cover) ? cover.ToString("N") : null,
                HideCategories = Json.Bool(m, "hide_categories"),
                Key = Json.Str(m, "key") ?? Guid.NewGuid().ToString("N"),
                Name = Json.Str(m, "name") ?? Path.GetFileName(path),
                Path = path, Enabled = Json.Bool(m, "enabled"), LuaLoader = Json.Bool(m, "lua_loader"), LooseOnly = Json.Bool(m, "loose"),
                ManagedArchive = Json.Str(m, "managed_archive"),
                ManagedArchiveRoot = Json.Str(m, "managed_archive_root"),
                PreviousPaths = Json.List(m, "previous_paths").OfType<string>().Where(p => !string.IsNullOrWhiteSpace(p))
                    .Distinct(TagNames).ToArray(),
                Layout = Manifest.ReadOptions(Json.List(m, "layout"), 0, "subs"),
                Options = Json.List(m, "options").OfType<Dictionary<string, object>>().Select(o => new OptionChoice
                {
                    Name = Json.Str(o, "name") ?? "", Enabled = Json.Bool(o, "enabled", true),
                    Subs = Json.List(o, "subs").OfType<Dictionary<string, object>>().Select(s => new SubChoice
                    {
                        Name = Json.Str(s, "name") ?? "", Enabled = Json.Bool(s, "enabled"),
                    }).ToList(),
                }).ToList(),
            };
            mod.Tags.AddRange(ReadTags(m));
            return mod;
        }

        private static IEnumerable<string> ReadTags(Dictionary<string, object> raw) =>
            Json.List(raw, "tags").OfType<string>().Select(t => t.Trim())
                .Where(t => t.Length > 0).Distinct(TagNames);

        public string AddTag(string value)
        {
            var tag = value?.Trim();
            if (string.IsNullOrEmpty(tag)) throw new ArgumentException("Enter a tag name.");
            var existing = Tags.Find(t => TagNames.Equals(t, tag));
            if (existing != null) return existing;
            Tags.Add(tag);
            return tag;
        }

        public void SetTags(Mod mod, IEnumerable<string> values)
        {
            var tags = values.Select(AddTag).Distinct(TagNames).ToList();
            mod.Tags.Clear();
            mod.Tags.AddRange(tags);
        }

        public string RenameTag(string current, string value)
        {
            var index = Tags.FindIndex(t => TagNames.Equals(t, current));
            if (index < 0) throw new ArgumentException("Select a tag to rename.");
            var replacement = value?.Trim();
            if (string.IsNullOrEmpty(replacement)) throw new ArgumentException("Enter a tag name.");
            if (Tags.Any(t => !TagNames.Equals(t, current) && TagNames.Equals(t, replacement)))
                throw new ArgumentException("Tag already exists.");
            Tags[index] = replacement;
            foreach (var mod in Mods)
            {
                var assigned = mod.Tags.FindIndex(t => TagNames.Equals(t, current));
                if (assigned >= 0) mod.Tags[assigned] = replacement;
            }
            return replacement;
        }

        public void RemoveTag(string tag)
        {
            Tags.RemoveAll(t => TagNames.Equals(t, tag));
            foreach (var mod in Mods) mod.Tags.RemoveAll(t => TagNames.Equals(t, tag));
        }

        public int ImportLibrary(string path, List<string> skipped)
        {
            var added = 0;
            var saved = LocalFiles.Read(path);
            foreach (var tag in ReadTags(saved)) AddTag(tag);
            var rawMods = Json.List(saved, "mods").OfType<Dictionary<string, object>>();
            foreach (var entry in rawMods)
            {
                var name = Json.Str(entry, "name") ?? "(Unnamed mod)";
                try
                {
                    var m = DecodeMod(entry);
                    if (Add(m.Path, false, m.Name, m.Options, m.Layout, m.Tags)) added++;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException
                    || e is FormatException || e is ArgumentException || e is NotSupportedException)
                {
                    skipped.Add(name + " · " + e.Message);
                }
            }
            return added;
        }

        /// <summary>Import either a 至简/Quick Deploy library or an HD2 Arsenal hd2a_data.json.
        /// Other managers can use their MOD directory through the normal folder/sync import.</summary>
        public int ImportForeignLibrary(string path, List<string> skipped)
        {
            path = LocalFiles.CheckPath(path);
            var saved = LocalFiles.Read(path);
            if (saved.ContainsKey("modsLibrary")) return ImportArsenal(saved, skipped);
            if (saved.ContainsKey("mods")) return ImportLibrary(path, skipped);
            throw new FormatException("Unsupported library. Select a Zhijian or Quick Deploy library.json or an HD2 Arsenal hd2a_data.json.");
        }

        private int ImportArsenal(Dictionary<string, object> saved, List<string> skipped)
        {
            var added = 0;
            foreach (var entry in Json.List(saved, "modsLibrary").OfType<Dictionary<string, object>>())
            {
                var name = Json.Str(entry, "label") ?? Json.Str(entry, "name") ?? "(Unnamed mod)";
                try
                {
                    var path = Json.Str(entry, "path");
                    if (string.IsNullOrWhiteSpace(path)) throw new FormatException("Missing local mod path.");
                    var options = new List<OptionChoice>();
                    var layout = new List<ManifestOption>();
                    ReadArsenalOptions(entry, options, layout);
                    if (Add(path, false, name, options.Count > 0 ? options : null,
                        layout.Count > 0 ? layout : null, ReadTags(entry))) added++;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException
                    || e is FormatException || e is ArgumentException || e is NotSupportedException)
                {
                    skipped.Add(name + " · " + e.Message);
                }
            }
            return added;
        }

        private static void ReadArsenalOptions(Dictionary<string, object> entry,
            List<OptionChoice> choices, List<ManifestOption> layout)
        {
            foreach (var optionRaw in Json.List(entry, "options").OfType<Dictionary<string, object>>())
            {
                var include = Json.List(optionRaw, "include").OfType<string>().ToList();
                var option = new ManifestOption
                {
                    Name = Json.Str(optionRaw, "name") ?? "",
                    Include = include,
                };
                var choice = new OptionChoice
                {
                    Name = option.Name,
                    Enabled = Json.Bool(optionRaw, "enabled", true),
                };
                var safe = include.All(path => !string.IsNullOrWhiteSpace(path) && !Path.IsPathRooted(path));
                foreach (var subRaw in Json.List(optionRaw, "suboptions").OfType<Dictionary<string, object>>())
                {
                    var subInclude = Json.List(subRaw, "include").OfType<string>().ToList();
                    safe = safe && subInclude.All(path => !string.IsNullOrWhiteSpace(path) && !Path.IsPathRooted(path));
                    var subName = Json.Str(subRaw, "name") ?? "";
                    option.SubOptions.Add(new ManifestOption { Name = subName, Include = subInclude });
                    choice.Subs.Add(new SubChoice
                    {
                        Name = subName,
                        Enabled = Json.Bool(subRaw, "enabled", false),
                    });
                }
                // Arsenal can store absolute include paths. The manifest inside the MOD is
                // authoritative in that case; do not feed unsafe paths into the deployment planner.
                if (!safe) continue;
                layout.Add(option);
                choices.Add(choice);
            }
        }

        public bool Add(string path, bool looseOnly = false, string name = null, List<OptionChoice> options = null,
            List<ManifestOption> layout = null, IEnumerable<string> tags = null)
        {
            path = LocalFiles.ResolveSourceDirectory(path);
            var existing = Mods.Find(m => string.Equals(m.Path, path, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                if (tags != null) SetTags(existing, existing.Tags.Concat(tags));
                return false;
            }
            if (!Directory.Exists(path)) throw new DirectoryNotFoundException("Mod folder not found.");
            var m = new Mod { Path = path, LooseOnly = looseOnly, Options = options ?? new List<OptionChoice>(),
                Layout = layout ?? new List<ManifestOption>() };
            var manifest = LocalFiles.ReadModManifest(m);
            m.Name = name ?? manifest.Name ?? Path.GetFileName(path);
            var possible = new List<string>();
            if (!looseOnly) Deploy.Walk(path, possible);
            if (looseOnly ? !Deploy.HasPatch(path) : possible.Count == 0)
                throw new IOException("No deployable patches found.");
            if (tags != null) SetTags(m, tags);
            Mods.Add(m);
            return true;
        }

        public int SyncFolder(string root, List<string> skipped)
        {
            root = LocalFiles.ResolveSourceDirectory(root);
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Selected folder not found.");
            if (LocalFiles.HasManifestOrRestriction(root))
                return Add(root) ? 1 : 0;
            var count = Deploy.HasPatch(root) && Add(root, true) ? 1 : 0;
            foreach (var folder in Directory.EnumerateDirectories(root).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                if (TagNames.Equals(Path.GetFileName(folder), CustomRecycleFolder)) continue;
                try
                {
                    if (Add(folder)) count++;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException
                    || e is FormatException || e is ArgumentException)
                {
                    skipped.Add(Path.GetFileName(folder) + " · " + e.Message);
                }
            }
            return count;
        }

        public bool ImportArchive(string path, string password = null)
        {
            path = LocalFiles.CheckPath(path);
            var extension = Path.GetExtension(path);
            if (extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)) return ImportZip(path);
            if (extension.Equals(".rar", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".7z", StringComparison.OrdinalIgnoreCase))
                return ImportForeignArchive(path, password);
            throw new FormatException("Only ZIP, RAR and 7Z archives are supported.");
        }

        public bool ImportZip(string path)
        {
            path = LocalFiles.CheckPath(path);
            var destination = NewArchiveFolder(Path.GetFileNameWithoutExtension(path));
            try
            {
                using (var zip = ZipFile.OpenRead(path))
                {
                    foreach (var entry in zip.Entries)
                    {
                        var target = LocalFiles.Inside(destination, entry.FullName);
                        if (entry.Name.Length == 0)
                            Directory.CreateDirectory(target);
                        else
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(target));
                            entry.ExtractToFile(target);
                        }
                    }
                }
                return AddExtractedArchive(destination, path);
            }
            catch
            {
                Directory.Delete(destination, true);
                throw;
            }
        }

        private bool ImportForeignArchive(string path, string password)
        {
            var destination = NewArchiveFolder(Path.GetFileNameWithoutExtension(path));
            try
            {
                var sevenZip = Find7Zip();
                var start = new ProcessStartInfo(sevenZip)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                var passwordArg = string.IsNullOrEmpty(password)
                    ? ""
                    : " -p\"" + password.Replace("\"", "\\\"") + "\"";
                start.Arguments = "x -y -bd -sccUTF-8" + passwordArg + " -o\"" + destination + "\" \"" + path + "\"";
                using (var process = Process.Start(start))
                {
                    if (process == null) throw new IOException("Could not start 7-Zip.");
                    var error = process.StandardError.ReadToEnd();
                    process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                    if (process.ExitCode != 0)
                    {
                        if (LooksLikePasswordFailure(error))
                            throw new ArchivePasswordRequiredException(
                                string.IsNullOrEmpty(password) ? "Password required." : "Incorrect archive password.",
                                !string.IsNullOrEmpty(password));
                        throw new IOException("7-Zip extraction failed · " + LastLine(error));
                    }
                }
                return AddExtractedArchive(destination, path);
            }
            catch (ArchivePasswordRequiredException)
            {
                if (Directory.Exists(destination)) Directory.Delete(destination, true);
                throw;
            }
            catch
            {
                if (Directory.Exists(destination)) Directory.Delete(destination, true);
                throw;
            }
        }

        private static bool LooksLikePasswordFailure(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            var lower = text.ToLowerInvariant();
            return lower.Contains("password") || lower.Contains("encrypted") || lower.Contains("break signaled");
        }

        private string NewArchiveFolder(string hint)
        {
            var archiveRoot = CheckArchiveRoot(ArchiveRoot, Game);
            Directory.CreateDirectory(archiveRoot);
            var stem = SafeFolderName(hint);
            var destination = Path.Combine(archiveRoot, stem + "_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            for (var suffix = 2; Directory.Exists(destination); suffix++)
                destination = Path.Combine(archiveRoot, stem + "_" + Guid.NewGuid().ToString("N").Substring(0, 8) + "-" + suffix);
            Directory.CreateDirectory(destination);
            return destination;
        }

        internal static string SafeFolderName(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "mod";
            var invalid = new HashSet<char>(Path.GetInvalidFileNameChars());
            var builder = new StringBuilder();
            var space = false;
            foreach (var ch in text.Trim())
            {
                if (invalid.Contains(ch) || char.IsControl(ch))
                {
                    if (!space && builder.Length > 0) builder.Append('_');
                    space = true;
                    continue;
                }
                if (char.IsWhiteSpace(ch))
                {
                    if (!space && builder.Length > 0) builder.Append(' ');
                    space = true;
                    continue;
                }
                builder.Append(ch);
                space = false;
            }
            var name = builder.ToString().Trim().TrimEnd('.');
            if (name.Length == 0) return "mod";
            if (name.Length > 48) name = name.Substring(0, 48).Trim().TrimEnd('.');
            if (name.Length == 0) return "mod";
            return name;
        }

        private bool AddExtractedArchive(string destination, string archivePath)
        {
            var dirs = Directory.GetDirectories(destination);
            var root = dirs.Length == 1 && Directory.GetFiles(destination).Length == 0 ? dirs[0] : destination;
            var manifest = LocalFiles.ReadModManifest(new Mod { Path = root });
            if (!Add(root, false, manifest.Name ?? Path.GetFileNameWithoutExtension(archivePath))) return false;
            var mod = Mods[Mods.Count - 1];
            mod.ManagedArchive = Path.GetFileName(destination);
            var archiveRoot = Path.GetDirectoryName(destination);
            if (!TagNames.Equals(archiveRoot, DefaultArchiveRoot)) mod.ManagedArchiveRoot = archiveRoot;
            return true;
        }

        private static string Find7Zip()
        {
            foreach (var candidate in new[]
            {
                @"C:\Program Files\7-Zip\7z.exe",
                @"C:\Program Files (x86)\7-Zip\7z.exe",
            })
            {
                if (File.Exists(candidate)) return candidate;
            }
            return "7z";
        }

        private static string LastLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "Unknown error";
            var lines = text.Trim().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            return lines.Length == 0 ? "Unknown error" : lines[lines.Length - 1];
        }
    }
}

