using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CicodeSim.Compiled;
using CicodeSim.Project;

namespace CicodeSim.Builtins
{
    internal sealed class ParameterTable
    {
        private sealed class Input
        {
            /// <summary>A folder whose file took longer than this to look at (a slow or
            /// unreachable share) is not looked at again for <see cref="BackOff"/>.</summary>
            private static readonly long Slow = System.Diagnostics.Stopwatch.Frequency / 4;
            private static readonly long BackOff = System.Diagnostics.Stopwatch.Frequency * 30;

            private readonly string _dir,
                _name;
            private readonly bool _compiled;
            private bool _missing;
            private long _skipUntil;

            /// <summary>The version of the file that could not be read: not read again
            /// until the file changes.</summary>
            private (long mtime, long size)? _failed;
            internal string Path;
            internal (long mtime, long size)? Stamp;
            internal Dictionary<string, string>? Rows;

            internal Input(string dir, bool compiled)
            {
                _compiled = compiled;
                _dir = dir;
                _name = compiled ? "_PARAM.RDB" : "param.dbf";
                Path = WinPath.Join(dir, _name);
            }

            internal bool Update(long baseline)
            {
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                if (now < _skipUntil)
                    return false;
                var stamp = WinPath.Stat(Path);
                if (stamp == null && Environment.OSVersion.Platform != PlatformID.Win32NT)
                {
                    // (a case-sensitive file system: the table whatever its case)
                    string? found = TagScope.FindTable(_dir, _name);
                    if (found != null && found != Path)
                    {
                        Path = found;
                        stamp = WinPath.Stat(Path);
                    }
                }
                if (System.Diagnostics.Stopwatch.GetTimestamp() - now > Slow)
                    _skipUntil = System.Diagnostics.Stopwatch.GetTimestamp() + BackOff;
                // An atomic replacement can briefly leave no file at this path.
                if (stamp == null && Rows != null && !_missing)
                {
                    _missing = true;
                    return false;
                }
                _missing = false;
                if (stamp == null || stamp.Value.mtime <= baseline)
                {
                    if (Rows == null)
                        return false;
                    Rows = null;
                    Stamp = null;
                    return true;
                }
                if (stamp == Stamp || stamp == _failed)
                    return false;

                // Studio may still be replacing the table. Keep the previous rows and retry.
                try
                {
                    var rows = _compiled ? ReadCompiled(Path) : ReadSource(Path);
                    if (WinPath.Stat(Path) != stamp)
                        return false;
                    if (rows == null)
                    {
                        _failed = stamp;
                        return false;
                    }
                    Rows = rows;
                    Stamp = stamp;
                    return true;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    return false; // (being written: tried again)
                }
                catch (Exception e)
                {
                    EngineNotes.Swallowed("ParameterTable.Update", e);
                    _failed = stamp;
                    return false;
                }
            }
        }

        private readonly List<Input> _inputs = new List<Input>();
        private readonly Dictionary<string, (string Value, string Path)> _values = new(
            StringComparer.Ordinal
        );

        internal ParameterTable(Unit unit)
        {
            // Stable ties prefer the root RDB, then other compiled copies, then source.
            _inputs.Add(new Input(unit.RootDir, true));
            foreach (bool compiled in new[] { true, false })
                for (int i = unit.Projects.Count - 1; i >= 0; i--)
                    if (
                        !compiled
                        || !StringComparer.OrdinalIgnoreCase.Equals(unit.Projects[i].Dir, unit.RootDir)
                    )
                        _inputs.Add(new Input(unit.Projects[i].Dir, compiled));
            Refresh();
        }

        internal bool Refresh()
        {
            var root = _inputs[0];
            bool changed = root.Update(-1);
            long baseline = root.Stamp?.mtime ?? -1;
            for (int i = 1; i < _inputs.Count; i++)
                changed |= _inputs[i].Update(baseline);
            if (!changed)
                return false;

            _values.Clear();
            foreach (var input in _inputs.OrderByDescending(x => x.Stamp?.mtime))
                if (input.Rows != null && (input == root || input.Stamp?.mtime > baseline))
                    foreach (var pair in input.Rows)
                        if (!_values.ContainsKey(pair.Key))
                            _values.Add(pair.Key, (pair.Value, input.Path));
            return true;
        }

        private static string Key(string section, string name) => A.CLower(section) + "\0" + A.CLower(name);

        internal (string Value, string Path)? Find(string section, string name) =>
            _values.TryGetValue(Key(section, name), out var entry) ? entry : null;

        private static Dictionary<string, string>? ReadCompiled(string path)
        {
            var file = RdbFile.Open(path);
            if (!file.Sections.TryGetValue("PARAM", out var table) || table.IsPool)
                return null;
            var section = table.Fields.Find(f => f.Name == "SECTION");
            var name = table.Fields.Find(f => f.Name == "NAME");
            var data = table.Fields.Find(f => f.Name == "DATA");
            if (section == null || name == null || data == null)
                return null;
            if (
                (section.Type == RdbFile.FText || name.Type == RdbFile.FText || data.Type == RdbFile.FText)
                && !file.Sections.ContainsKey("TEXT")
            )
                return null;

            var rows = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (_, start) in file.RawRecords("PARAM"))
            {
                string Read(FieldDesc f) => file.DecodeField(f, start, table.RecSize) as string ?? "";
                string key = Key(Read(section), Read(name));
                if (!rows.ContainsKey(key))
                    rows[key] = Read(data);
            }
            return rows;
        }

        private static Dictionary<string, string>? ReadSource(string path)
        {
            var rows = new Dictionary<string, string>(StringComparer.Ordinal);
            var header = Project.Dbf.ForEach(path, row =>
            {
                string section = row.Get("SECTION"),
                    name = row.Get("NAME");
                // (the first of a name, as the compiled table's lookup finds it)
                if (section.Length != 0 && name.Length != 0 && !rows.ContainsKey(Key(section, name)))
                    rows[Key(section, name)] = row.Get("DATA");
            });
            if (
                header == null
                || header.IndexOf("SECTION") < 0
                || header.IndexOf("NAME") < 0
                || header.IndexOf("DATA") < 0
            )
                return null;
            return rows;
        }
    }
}
