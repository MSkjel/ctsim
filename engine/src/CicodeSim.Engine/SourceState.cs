using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace CicodeSim
{
    /// <summary>Whether this build is of the source as it is now: the build keeps the list of its
    /// files with their hashes (the project file's StampSources; its patterns are the ones here).</summary>
    public static class SourceState
    {
        /// <summary>The files, relative to the engine's source folder <paramref name="engine"/>,
        /// that changed, came or went since this build.</summary>
        public static List<string> Changed(string engine)
        {
            var built = Built();
            var changed = new List<string>();
            foreach (string rel in Files(engine))
            {
                if (!built.TryGetValue(rel, out string? was) || was != Hash(Path.Combine(engine, rel)))
                    changed.Add(rel);
                built.Remove(rel);
            }
            changed.AddRange(built.Keys);
            changed.Sort(StringComparer.Ordinal);
            return changed;
        }

        /// <summary>Relative path to hash, as built.</summary>
        private static Dictionary<string, string> Built()
        {
            var o = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using var s =
                typeof(SourceState).Assembly.GetManifestResourceStream("CicodeSim.sources.txt")
                ?? throw new InvalidOperationException("the build has no list of its files");
            using var r = new StreamReader(s);
            for (string? line = r.ReadLine(); line != null; line = r.ReadLine())
            {
                int bar = line.LastIndexOf('|');
                if (bar > 0)
                    o[line.Substring(0, bar).Replace('\\', '/')] = line.Substring(bar + 1).ToLowerInvariant();
            }
            return o;
        }

        private static IEnumerable<string> Files(string engine)
        {
            foreach (string project in new[] { "CicodeSim.Engine", "ctsim" })
            {
                string dir = Path.Combine(engine, "src", project);
                if (!Directory.Exists(dir))
                    continue;
                foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    string rel = f.Substring(dir.Length + 1).Replace('\\', '/');
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if (
                        (ext == ".cs" || ext == ".csproj")
                        && !rel.StartsWith("bin/", StringComparison.OrdinalIgnoreCase)
                        && !rel.StartsWith("obj/", StringComparison.OrdinalIgnoreCase)
                    )
                        yield return "src/" + project + "/" + rel;
                }
            }
            foreach (string f in Directory.EnumerateFiles(Path.Combine(engine, "src"), "*.targets"))
                yield return "src/" + Path.GetFileName(f);
            foreach (string f in new[] { "Directory.Build.props", "../data/builtins_table.json" })
                if (File.Exists(Path.Combine(engine, f)))
                    yield return f;
        }

        private static string Hash(string path)
        {
            using var sha = SHA256.Create();
            using var f = File.OpenRead(path);
            var text = new StringBuilder(64);
            foreach (byte b in sha.ComputeHash(f))
                text.Append(b.ToString("x2"));
            return text.ToString();
        }
    }
}
