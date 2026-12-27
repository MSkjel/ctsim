using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using CicodeSim.Compiler.Semantics;
using CicodeSim.Project;

namespace CicodeSim.Compiler.Codegen
{
    /// <summary>The times and sizes of the files a compile unit is made from: its projects' .ci
    /// files and the tables the compiler reads names from, and the project list.</summary>
    internal sealed class SourceStamps
    {
        private readonly Dictionary<string, (string Path, long Time, long Size)> _files = new Dictionary<
            string,
            (string, long, long)
        >(StringComparer.Ordinal);

        private static readonly HashSet<string> Tables = new HashSet<string>(
            CompileUnit.AlarmTables,
            StringComparer.OrdinalIgnoreCase
        )
        {
            "variable.dbf",
            "cluster.dbf",
            "locvar.dbf",
            "labels.dbf",
            "include.dbf",
        };

        public static SourceStamps Of(CompileUnit unit, string? userDir)
        {
            var s = new SourceStamps();
            var masters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(userDir))
                masters.Add(userDir!);
            foreach (var p in unit.Projects)
            {
                if (string.IsNullOrEmpty(p.Folder))
                    continue;
                masters.Add(WinPath.DirName(p.Folder!));
                try
                {
                    // (one listing gives each file's time and size)
                    foreach (var f in new DirectoryInfo(p.Folder!).EnumerateFiles())
                        if (
                            f.Extension.Equals(".ci", StringComparison.OrdinalIgnoreCase)
                            || Tables.Contains(f.Name)
                        )
                            s.Add(f);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    // a folder that cannot be listed has no files here, as for the compiler
                }
            }
            foreach (string m in masters)
            {
                var f = new FileInfo(WinPath.Join(m, "MASTER.DBF"));
                if (f.Exists)
                    s.Add(f);
            }
            return s;
        }

        private void Add(FileInfo f) =>
            _files[WinPath.CaseKey(f.FullName)] = (f.FullName, f.LastWriteTimeUtc.Ticks, f.Length);

        /// <summary>Take one file's entry from <paramref name="now"/>.</summary>
        public void Take(string path, SourceStamps now)
        {
            string k = WinPath.Key(path);
            if (now._files.TryGetValue(k, out var x))
                _files[k] = x;
            else
                _files.Remove(k);
        }

        public bool Same(SourceStamps o) => _files.Count == o._files.Count && Changed(o).Count == 0;

        /// <summary>The files of <paramref name="now"/> that are new or differ here.</summary>
        public List<string> Changed(SourceStamps now)
        {
            var r = new List<string>();
            foreach (var kv in now._files)
                if (!_files.TryGetValue(kv.Key, out var had) || had != kv.Value)
                    r.Add(kv.Value.Path);
            return r;
        }
    }

    /// <summary>The compile unit the checks read (ctsim/checkExpression, ctsim/checkFunctions): the
    /// project as its files are now. That is the running program's unit while the files are the
    /// ones it was made from; once tags or code changed on disk it is a unit of its own, and the
    /// running program stays as it is.</summary>
    public sealed class CheckSource
    {
        /// <summary>The files are looked at again after this long (real ms): a check of every field
        /// of a page is hundreds of requests.</summary>
        private const int LookMs = 200;

        private readonly LiveProgram _live;
        private readonly Stopwatch _sinceLook = new Stopwatch();
        private SourceLibrary? _own;
        private SourceStamps? _ownStamps;
        private int _ownTexts;
        private SourceLibrary? _current;

        // changed files that stayed held for the whole wait: later looks do not wait for them
        private readonly HashSet<string> _held = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public CheckSource(LiveProgram live)
        {
            _live = live;
        }

        /// <summary>The unit to check against, made again when files changed (any thread; the
        /// running program's state is read through <paramref name="onSimThread"/>). A changed file
        /// that cannot be read leaves the last unit in place: a table another program holds is not
        /// an empty table.</summary>
        public SourceLibrary Current(Func<Func<LiveSource>, LiveSource> onSimThread)
        {
            lock (_sinceLook)
            {
                var live = onSimThread(_live.SourceNow);
                if (_current != null && _sinceLook.IsRunning && _sinceLook.ElapsedMilliseconds < LookMs)
                    // (a reload since then may have put the running program ahead)
                    return ReferenceEquals(_current, _own) && _ownTexts == live.TextsVersion
                        ? _own!
                        : _current = live.Library;
                try
                {
                    return _current = Look(live);
                }
                finally
                {
                    _sinceLook.Restart();
                }
            }
        }

        private SourceLibrary Look(LiveSource live)
        {
            string? user = _live.UserDir ?? Install.Current.UserDir;
            bool ownCounts = _own != null && _ownTexts == live.TextsVersion;
            var lib = ownCounts ? _own! : live.Library;
            var stamps = ownCounts ? _ownStamps! : live.Stamps;
            var now = SourceStamps.Of(lib.Unit, user);
            bool readable = lib.Unit.NotRead.Exists(f => WinPath.CanRead(f.Path));
            if (!readable && live.Stamps.Same(now) && live.Library.Unit.NotRead.Count == 0)
            {
                _own = null;
                return live.Library;
            }
            if (!readable && stamps.Same(now))
                return lib;
            foreach (string f in stamps.Changed(now))
                if (!WinPath.CanRead(f, wait: !_held.Contains(f)))
                {
                    _held.Add(f);
                    return lib;
                }
            _held.Clear();
            _own = SourceLibrary.Open(_live.Project, _live.UserDir, live.Texts);
            _ownStamps = now;
            _ownTexts = live.TextsVersion;
            return _own;
        }
    }

    /// <summary>What <see cref="CheckSource"/> reads of the running program.</summary>
    public sealed class LiveSource
    {
        public readonly SourceLibrary Library;

        /// <summary>The unsaved texts of the program's reloads (a copy), and a number that moves
        /// with every reload.</summary>
        public readonly Dictionary<string, string> Texts;
        public readonly int TextsVersion;
        internal readonly SourceStamps Stamps;

        internal LiveSource(
            SourceLibrary library,
            SourceStamps stamps,
            Dictionary<string, string> texts,
            int textsVersion
        )
        {
            Library = library;
            Stamps = stamps;
            Texts = texts;
            TextsVersion = textsVersion;
        }
    }
}
