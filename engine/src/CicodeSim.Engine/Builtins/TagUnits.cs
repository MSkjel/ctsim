using System;
using System.Collections.Generic;
using System.Globalization;
using CicodeSim.Compiled;
using CicodeSim.Project;
using CicodeSim.Values;
using CicodeSim.World;

namespace CicodeSim.Builtins
{
    /// <summary>What TagInfo and TagGetProperty answer of a tag's I/O device: its number, and what the
    /// compiler gave the tag there (_VARIABL.RDB; none for a project that is not compiled).</summary>
    internal sealed class TagUnits
    {
        private readonly struct Entry
        {
            public readonly int Unit,
                Type,
                Address,
                Record;

            public Entry(int unit, int type, int address, int record)
            {
                Unit = unit;
                Type = type;
                Address = address;
                Record = record;
            }
        }

        /// <summary>By name, and by 'cluster.name' (lower case); the first of a name wins.</summary>
        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(
            StringComparer.Ordinal
        );

        private static TagUnits Of(SimHost h)
        {
            var d = ProcessData.Of(h);
            if (d.TagUnits != null)
                return d.TagUnits;
            var o = new TagUnits();
            string path = WinPath.Join(h.World!.Unit.RootDir, "_VARIABL.RDB");
            if (WinPath.IsFile(path))
                try
                {
                    RdbFile.Read(path, o.Read);
                }
                catch (RdbError e)
                {
                    h.Log?.Invoke(e.Message);
                }
            return d.TagUnits = o;
        }

        private bool Read(RdbFile f)
        {
            var t = RdbTables.TableOf(f, "_VARIABL");
            if (t == null)
                return false;
            int At(string field) => t.Fields.Find(x => x.Name == field)?.Offset ?? -1;
            var tag = t.Fields.Find(x => x.Name == "Tag");
            var cluster = t.Fields.Find(x => x.Name == "Cluster");
            int unit = At("LogicalUni"),
                type = At("UnitType"),
                address = At("UnitAddres");
            if (tag == null || cluster == null || unit < 0 || type < 0 || address < 0)
                return false;
            for (int r = 0; r < t.NRec; r++)
            {
                int at = t.Data + r * t.RecSize;
                string name = CitectText.Lower(f.DecodeField(tag, at, t.RecSize) as string ?? "");
                string cl = CitectText.Lower(f.DecodeField(cluster, at, t.RecSize) as string ?? "");
                var e = new Entry(
                    BitConverter.ToInt16(f.Data, at + unit),
                    BitConverter.ToInt32(f.Data, at + type),
                    BitConverter.ToInt32(f.Data, at + address),
                    r
                );
                foreach (string k in new[] { name, cl + "." + name })
                    if (!_entries.ContainsKey(k))
                        _entries[k] = e;
            }
            return true;
        }

        /// <summary>TagInfo's 9 (the device's place in units.dbf), 12 (the tag's type there), 13 (its
        /// address), 15 (its record) and 21 (the device's number); null when there is none.</summary>
        public static string? Info(SimHost h, TagDef d, int kind)
        {
            if (d.Kind == TagDef.Local)
                return null;
            if (kind == 21)
                return Servers.IoDevice(h, d.UnitText, d.Cluster)?["NUMBER"];
            var all = Of(h)._entries;
            string name = CitectText.Lower(d.Name);
            if (
                !all.TryGetValue(CitectText.Lower(d.Cluster) + "." + name, out var e)
                && !all.TryGetValue(name, out e)
            )
                return null;
            int v =
                kind == 9 ? e.Unit
                : kind == 12 ? e.Type
                : kind == 13 ? e.Address
                : e.Record;
            return v.ToString(CultureInfo.InvariantCulture);
        }
    }
}
