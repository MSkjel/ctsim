using System;
using System.Collections.Generic;
using System.Text;
using CicodeSim.Values;

namespace CicodeSim.Project
{
    /// <summary>One path mapping: a folder as an install's files name it, and the folder this
    /// computer reaches it as.</summary>
    public sealed class PathRule
    {
        public string From { get; }
        public string To { get; }

        /// <summary>Made by the install (the folder above a shared install's USER=), not given.</summary>
        public bool Automatic { get; }

        public PathRule(string from, string to, bool automatic = false)
        {
            From = PathMap.Normal(from);
            To = PathMap.Normal(to);
            Automatic = automatic;
        }

        public override string ToString() => From + PathMap.Arrow + To;
    }

    /// <summary>Path mappings: the longest matching From wins, given rules before the automatic
    /// one; an unmatched path is kept.</summary>
    public sealed class PathMap
    {
        public const char Arrow = '>';
        public const char Between = '|';

        public static readonly PathMap None = new PathMap(Array.Empty<PathRule>());

        private readonly List<PathRule> _rules;

        public PathMap(IEnumerable<PathRule> rules)
        {
            var given = new List<PathRule>();
            var auto = new List<PathRule>();
            foreach (var r in rules)
                (r.Automatic ? auto : given).Add(r);
            _rules = StableByLength(given);
            _rules.AddRange(StableByLength(auto));
        }

        private static List<PathRule> StableByLength(List<PathRule> rules)
        {
            var idx = new List<int>();
            for (int i = 0; i < rules.Count; i++)
                idx.Add(i);
            idx.Sort(
                (a, b) =>
                {
                    int c = rules[b].From.Length.CompareTo(rules[a].From.Length);
                    return c != 0 ? c : a.CompareTo(b);
                }
            );
            var o = new List<PathRule>(rules.Count);
            foreach (int i in idx)
                o.Add(rules[i]);
            return o;
        }

        /// <summary>The rules, in the order they are tried.</summary>
        public IReadOnlyList<PathRule> Rules => _rules;

        public bool IsEmpty => _rules.Count == 0;

        /// <summary>The text form: 'from>to|from>to' (CICODESIM_PATH_MAP, --map).</summary>
        public static PathMap Parse(string? text)
        {
            var o = new List<PathRule>();
            if (string.IsNullOrEmpty(text))
                return None;
            foreach (string part in text!.Split(Between))
            {
                if (CitectText.IsBlank(part))
                    continue;
                o.Add(ParseRule(part));
            }
            return new PathMap(o);
        }

        /// <summary>One 'from>to' rule; FormatException when it is not one.</summary>
        public static PathRule ParseRule(string text)
        {
            int k = text.IndexOf(Arrow);
            if (k <= 0 || k == text.Length - 1 || text.IndexOf(Arrow, k + 1) >= 0)
                throw new FormatException("a path mapping is from" + Arrow + "to: " + text);
            string from = CitectText.Trim(text.Substring(0, k)),
                to = CitectText.Trim(text.Substring(k + 1));
            if (from.Length == 0 || to.Length == 0)
                throw new FormatException("a path mapping is from" + Arrow + "to: " + text);
            return new PathRule(from, to);
        }

        /// <summary>The given rules as text (the automatic one is the install's to make).</summary>
        public string Text
        {
            get
            {
                var sb = new StringBuilder();
                foreach (var r in _rules)
                {
                    if (r.Automatic)
                        continue;
                    if (sb.Length > 0)
                        sb.Append(Between);
                    sb.Append(r.ToString());
                }
                return sb.ToString();
            }
        }

        /// <summary>A path as paths are compared and mapped: cleaned ('/' as '\', '.' and '..'
        /// applied), no trailing separator but a drive root's.</summary>
        public static string Normal(string path)
        {
            string p = WinPath.Clean(path ?? "");
            WinPath.SplitDrive(p, out string drive, out string rest);
            string r = rest.TrimEnd('\\');
            if (r.Length == 0 && rest.Length > 0 && drive.Length == 2)
                return drive + "\\"; // 'C:\'
            return drive + r;
        }

        /// <summary>The part of <paramref name="path"/> inside <paramref name="folder"/> (both
        /// <see cref="Normal"/>): "" for the folder itself, null when it is outside.</summary>
        public static string? Inside(string path, string folder)
        {
            string p = CitectText.Lower(path),
                f = CitectText.Lower(folder);
            if (p == f)
                return "";
            string prefix = f.EndsWith("\\", StringComparison.Ordinal) ? f : f + "\\";
            return p.StartsWith(prefix, StringComparison.Ordinal) ? path.Substring(prefix.Length) : null;
        }

        /// <summary>The path this computer reaches <paramref name="path"/> as.</summary>
        public string Local(string path)
        {
            string p = Normal(path);
            foreach (var r in _rules)
            {
                string? rest = Inside(p, r.From);
                if (rest != null)
                    return rest.Length == 0 ? r.To : Normal(WinPath.Join(r.To, rest));
            }
            return p;
        }

        /// <summary>Is <paramref name="path"/> taken by a given (not automatic) rule?</summary>
        public bool GivenRuleTakes(string path)
        {
            string p = Normal(path);
            foreach (var r in _rules)
                if (!r.Automatic && Inside(p, r.From) != null)
                    return true;
            return false;
        }

        public PathMap With(PathRule rule)
        {
            var all = new List<PathRule>(_rules) { rule };
            return new PathMap(all);
        }
    }

    /// <summary>One MASTER.DBF row: the project's name, PATH as written (the compiler writes it
    /// as it is) and the folder this computer reaches it as.</summary>
    public sealed class RegisteredProject
    {
        public string Name { get; }
        public string Written { get; }
        public string Folder { get; }

        public RegisteredProject(string name, string written, string folder)
        {
            Name = name;
            Written = written;
            Folder = folder;
        }
    }

    /// <summary>The install a client asks for.</summary>
    public sealed class InstallSpec
    {
        /// <summary>The folder that holds Config and User; null = the machine's own install.</summary>
        public string? Folder;

        /// <summary>A citect.ini given alone; "" = no install.</summary>
        public string? Ini;

        public PathMap Maps = PathMap.None;

        public const string FolderVariable = "CICODESIM_INSTALL";
        public const string MapVariable = "CICODESIM_PATH_MAP";

        public static InstallSpec FromEnvironment()
        {
            return new InstallSpec
            {
                Folder = Nonblank(Environment.GetEnvironmentVariable(FolderVariable)),
                Ini = Environment.GetEnvironmentVariable(CitectIni.IniOverrideVariable),
                Maps = PathMap.Parse(Environment.GetEnvironmentVariable(MapVariable)),
            };
        }

        private static string? Nonblank(string? s) => CitectText.IsBlank(s) ? null : CitectText.Trim(s);

        /// <summary>{folder, ini, maps}: a client joins a server only when this is the same.</summary>
        public JsonValue ToJson()
        {
            var o = JsonValue.NewObject();
            o.Set("folder", Folder != null ? JsonValue.Of(WinPath.Full(Folder)) : JsonValue.Null);
            o.Set(
                "ini",
                Ini != null ? JsonValue.Of(Ini.Length > 0 ? WinPath.Full(Ini) : "") : JsonValue.Null
            );
            var maps = JsonValue.NewArray();
            foreach (var r in Maps.Rules)
            {
                if (r.Automatic)
                    continue;
                var a = JsonValue.NewArray();
                a.Add(JsonValue.Of(r.From));
                a.Add(JsonValue.Of(r.To));
                maps.Add(a);
            }
            o.Set("maps", maps);
            return o;
        }

        public string Key =>
            (
                Folder != null ? "folder:" + WinPath.CaseKey(PathMap.Normal(Folder))
                : Ini != null ? "ini:" + WinPath.CaseKey(Ini)
                : "machine"
            )
            + "|"
            + CitectText.Lower(Maps.Text);
    }

    /// <summary>The install projects are read from (same model as ctgedit's infra/install.py).</summary>
    public sealed class Install
    {
        public const string Machine = "machine";
        public const string FolderMode = "folder";
        public const string NoInstall = "none";

        public string Mode { get; }

        /// <summary>The folder holding Config and User, when known.</summary>
        public string? Folder { get; }

        public string? IniPath { get; }
        public string? UserDir { get; }
        public PathMap Maps { get; }
        public InstallSpec Spec { get; }

        private Install(
            InstallSpec spec,
            string mode,
            string? folder,
            string? ini,
            string? user,
            PathMap maps
        )
        {
            Spec = spec;
            Mode = mode;
            Folder = folder;
            IniPath = ini;
            UserDir = user;
            Maps = maps;
        }

        private static readonly object Lock = new object();
        private static InstallSpec? _used;
        private static (string key, Install install)? _current;

        /// <summary>The install named by <see cref="Use"/>, else the environment, else the machine's.</summary>
        public static Install Current
        {
            get
            {
                InstallSpec spec;
                lock (Lock)
                    spec = _used ?? InstallSpec.FromEnvironment();
                string key = spec.Key + "|" + IniStamp(spec);
                lock (Lock)
                {
                    if (_current is { } c && c.key == key)
                        return c.install;
                }
                var inst = Resolve(spec);
                lock (Lock)
                    _current = (key, inst);
                return inst;
            }
        }

        /// <summary>Set this process's install; null = the environment's.</summary>
        public static void Use(InstallSpec? spec)
        {
            lock (Lock)
            {
                _used = spec;
                _current = null;
            }
        }

        public static void Forget()
        {
            lock (Lock)
                _current = null;
        }

        private static string IniStamp(InstallSpec spec)
        {
            string? ini =
                spec.Folder != null ? WinPath.Join(spec.Folder, "Config", "citect.ini")
                : spec.Ini != null ? spec.Ini
                : null;
            if (ini == null || ini.Length == 0)
                return "";
            var st = WinPath.Stat(ini);
            return st is { } s ? s.mtime + ":" + s.size : "-";
        }

        public static Install Resolve(InstallSpec spec)
        {
            if (spec.Folder != null)
                return ResolveFolder(spec, WinPath.Full(spec.Folder), null);
            if (spec.Ini != null)
            {
                if (spec.Ini.Length == 0 || !WinPath.IsFile(spec.Ini))
                    return new Install(spec, NoInstall, null, null, null, spec.Maps);
                string ini = WinPath.Full(spec.Ini);
                return ResolveFolder(spec, WinPath.DirName(WinPath.DirName(ini)), ini);
            }
            return ResolveMachine(spec);
        }

        private static Install ResolveFolder(InstallSpec spec, string folder, string? givenIni)
        {
            string? ini = givenIni;
            if (ini == null)
            {
                string cand = WinPath.Join(folder, "Config", "citect.ini");
                ini = WinPath.IsFile(cand) ? cand : null;
            }
            var maps = spec.Maps;
            string? raw = ini != null ? CitectIni.CteditUser(ini) : null;
            if (raw != null)
            {
                string user = PathMap.Normal(raw);
                string above = WinPath.DirName(user);
                if (
                    !maps.GivenRuleTakes(user)
                    && above.Length > 0
                    && WinPath.CaseKey(above) != WinPath.CaseKey(PathMap.Normal(folder))
                    && WinPath.IsDir(WinPath.Join(folder, WinPath.BaseName(user)))
                )
                    maps = maps.With(new PathRule(above, folder, automatic: true));
            }
            string? userDir = null;
            if (raw != null)
            {
                string local = maps.Local(raw);
                if (WinPath.IsDir(local))
                    userDir = local;
            }
            if (userDir == null)
            {
                string cand = WinPath.Join(folder, "User");
                if (WinPath.IsDir(cand))
                    userDir = cand;
            }
            return new Install(spec, FolderMode, folder, ini, userDir, maps);
        }

        private static Install ResolveMachine(InstallSpec spec)
        {
            string? ini = CitectIni.RegistryActiveIni();
            string? user = null;
            if (ini != null)
            {
                string? raw = CitectIni.CteditUser(ini);
                if (raw != null && WinPath.IsDir(spec.Maps.Local(raw)))
                    user = spec.Maps.Local(raw);
            }
            if (user == null)
                user = CitectIni.NewestInstallUser(spec.Maps);
            if (ini == null && user != null)
            {
                string cand = WinPath.Join(WinPath.DirName(user), "Config", "citect.ini");
                ini = WinPath.IsFile(cand) ? cand : null;
            }
            string? folder =
                ini != null ? WinPath.DirName(WinPath.DirName(ini))
                : user != null ? WinPath.DirName(user)
                : null;
            return new Install(spec, Machine, folder, ini, user, spec.Maps);
        }

        public string Local(string written) => Maps.Local(written);

        /// <summary>A blank PATH is User\NAME, a relative one is inside User; then mapped.</summary>
        public string RowFolder(string userDir, string name, string written)
        {
            string p = CitectText.Trim(written);
            if (p.Length == 0)
                p = CitectText.Trim(name);
            return Local(WinPath.Join(userDir, p));
        }

        /// <summary>MASTER.DBF of <paramref name="userDir"/>: lower-case NAME to the row (the first
        /// row of a name wins), in row order; empty when it is absent or cannot be read.</summary>
        public List<RegisteredProject> Registered(string userDir)
        {
            var o = new List<RegisteredProject>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? path = MasterOf(userDir);
            if (path == null)
                return o;
            List<string[]> rows;
            try
            {
                rows = Dbf.CitectRows(path, new[] { "NAME", "PATH" });
            }
            catch (Exception e)
            {
                EngineNotes.Swallowed("Install.Registered", e);
                return o;
            }
            foreach (var r in rows)
            {
                string name = CitectText.Trim(r[0]);
                if (name.Length == 0 || !seen.Add(CitectText.Lower(name)))
                    continue;
                string written = CitectText.Trim(r[1]);
                o.Add(new RegisteredProject(name, written, RowFolder(userDir, name, written)));
            }
            return o;
        }

        /// <summary>MASTER.DBF of a folder (any case), null when it has none.</summary>
        public static string? MasterOf(string userDir)
        {
            var names = WinPath.ListDir(userDir);
            if (names == null)
                return null;
            foreach (string n in names)
                if (CitectText.Lower(n) == "master.dbf")
                    return WinPath.Join(userDir, n);
            return null;
        }

        /// <summary>Lower-case NAME to the folder of each MASTER.DBF row of <paramref name="userDir"/>.</summary>
        public Dictionary<string, string> MasterProjects(string userDir)
        {
            var o = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var p in Registered(userDir))
                o[CitectText.Lower(p.Name)] = p.Folder;
            return o;
        }

        /// <summary>The User folders of the installs beside this one.</summary>
        public List<string> OtherUserDirs(string userDir) => Projects.SiblingInstallUserDirs(userDir);

        /// <summary>The User folder that resolves the project's includes, or null.</summary>
        public string? UserDirOf(string projectDir)
        {
            string dir = WinPath.Full(projectDir);
            string parent = WinPath.DirName(dir);
            if (MasterOf(parent) != null)
                return parent;
            return RegistersHere(dir) ? UserDir : null;
        }

        /// <summary>The User folder the project compiles against, or null.</summary>
        public string? UnitUserDir(string projectDir)
        {
            string parent = WinPath.DirName(WinPath.Full(projectDir));
            return MasterOf(parent) != null ? parent : UserDir;
        }

        public string RequireUserDir() =>
            UserDir
            ?? throw new InvalidOperationException(
                "No Plant SCADA User folder was found. Name the install with --install <folder> or "
                    + InstallSpec.FolderVariable
                    + ", or the User folder itself."
            );

        /// <summary>Does this install's MASTER.DBF register the folder <paramref name="projectDir"/>?</summary>
        public bool RegistersHere(string projectDir)
        {
            if (UserDir == null)
                return false;
            string key = WinPath.Key(projectDir);
            foreach (var p in Registered(UserDir))
                if (WinPath.Key(p.Folder) == key)
                    return true;
            return false;
        }

        /// <summary>The User folders searched for a project's includes, in order.</summary>
        public List<string> UserDirsFor(string projectDir)
        {
            string dir = WinPath.Full(projectDir);
            string parent = WinPath.DirName(dir);
            var o = new List<string> { parent };
            o.AddRange(OtherUserDirs(parent));
            if (MasterOf(parent) == null && UserDir != null && RegistersHere(dir))
            {
                bool have = false;
                foreach (string u in o)
                    have |= WinPath.Key(u) == WinPath.Key(UserDir);
                if (!have)
                    o.Add(UserDir);
            }
            return o;
        }

        /// <summary>Equal keys read the same projects.</summary>
        public string Key
        {
            get
            {
                var sb = new StringBuilder();
                sb.Append(Mode).Append('|').Append(IniPath != null ? WinPath.Key(IniPath) : "");
                sb.Append('|').Append(UserDir != null ? WinPath.Key(UserDir) : "");
                foreach (var r in Maps.Rules)
                    sb.Append('|')
                        .Append(WinPath.CaseKey(r.From))
                        .Append(PathMap.Arrow)
                        .Append(WinPath.CaseKey(r.To));
                return sb.ToString();
            }
        }

        /// <summary>{mode, folder, ini, user, maps: [[from, to, automatic]], key} (hello, discovery).</summary>
        public JsonValue ToJson()
        {
            var o = JsonValue.NewObject();
            o.Set("mode", Mode);
            o.Set("folder", Folder ?? "");
            o.Set("ini", IniPath ?? "");
            o.Set("user", UserDir ?? "");
            var maps = JsonValue.NewArray();
            foreach (var r in Maps.Rules)
            {
                var a = JsonValue.NewArray();
                a.Add(JsonValue.Of(r.From));
                a.Add(JsonValue.Of(r.To));
                a.Add(JsonValue.Of(r.Automatic));
                maps.Add(a);
            }
            o.Set("maps", maps);
            o.Set("key", Key);
            o.Set("request", Spec.ToJson());
            return o;
        }
    }
}
