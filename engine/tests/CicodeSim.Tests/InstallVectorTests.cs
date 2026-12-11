using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using CicodeSim.Project;
using CicodeSim.Values;
using Xunit;

namespace CicodeSim.Tests
{
    /// <summary>conformance/shared/install.json; ctgedit runs the same cases.</summary>
    public class InstallVectorTests
    {
        private static JsonValue Vectors([CallerFilePath] string here = "") =>
            JsonValue.Parse(
                File.ReadAllText(
                    Path.GetFullPath(
                        Path.Combine(
                            Path.GetDirectoryName(here)!,
                            "..",
                            "..",
                            "..",
                            "conformance",
                            "shared",
                            "install.json"
                        )
                    ),
                    Encoding.UTF8
                )
            );

        /// <summary>A vector path: one with a drive or a leading \\ as it is, else inside root.</summary>
        private static string At(string root, string p)
        {
            if ((p.Length >= 2 && p[1] == ':') || p.StartsWith("\\\\", StringComparison.Ordinal))
                return p;
            return Path.Combine(root, p.Replace('/', '\\'));
        }

        private static string Text(string root, string s) => s.Replace("{root}", root);

        private static void Build(string root, JsonValue tree)
        {
            if (tree.Get("dirs") is JsonValue dirs)
                foreach (var d in dirs.Items)
                    Directory.CreateDirectory(At(root, d.Str));
            if (tree.Get("files") is JsonValue files)
                foreach (var kv in files.Pairs)
                {
                    string p = At(root, kv.Key);
                    Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                    File.WriteAllBytes(p, TextCodec.Encode(Text(root, kv.Value.Str)));
                }
            if (tree.Get("master") is JsonValue master)
                foreach (var kv in master.Pairs)
                {
                    string user = At(root, kv.Key);
                    Directory.CreateDirectory(user);
                    World.WorldFixture.WriteDbf(
                        Path.Combine(user, "MASTER.DBF"),
                        World.WorldFixture.Master,
                        kv.Value.Items.Select(r =>
                            World.WorldFixture.Row(
                                ("NAME", r.Items[0].Str),
                                ("PATH", Text(root, r.Items[1].Str))
                            )
                        )
                    );
                }
            if (tree.Get("include") is JsonValue include)
                foreach (var kv in include.Pairs)
                {
                    string dir = At(root, kv.Key);
                    Directory.CreateDirectory(dir);
                    World.WorldFixture.WriteDbf(
                        Path.Combine(dir, "include.dbf"),
                        World.WorldFixture.Names,
                        kv.Value.Items.Select(n => World.WorldFixture.Row(("NAME", n.Str)))
                    );
                }
        }

        private static PathMap Maps(string root, JsonValue rules) =>
            new PathMap(rules.Items.Select(r => new PathRule(r.Items[0].Str, At(root, r.Items[1].Str))));

        private static string? Key(string? p) => p == null ? null : WinPath.Key(p);

        [Fact]
        public void EveryCaseResolvesAsTheVectorsSay()
        {
            var bad = new List<string>();
            foreach (var c in Vectors()["cases"].Items)
            {
                using var tmp = new World.TempDir();
                string root = tmp.Path;
                Build(root, c["tree"]);
                var spec = new InstallSpec
                {
                    Folder = At(root, c["install"]["folder"].Str),
                    Maps = Maps(root, c["install"]["maps"]),
                };
                var inst = Install.Resolve(spec);
                var want = c["expect"];
                string name = c["name"].Str;
                string? wantIni = want["ini"].IsNull ? null : At(root, want["ini"].Str);
                if (Key(inst.IniPath) != Key(wantIni))
                    bad.Add($"{name}: ini {inst.IniPath} (want {wantIni})");
                string? wantUser = want["user"].IsNull ? null : At(root, want["user"].Str);
                if (Key(inst.UserDir) != Key(wantUser))
                    bad.Add($"{name}: user {inst.UserDir} (want {wantUser})");
                var wantMaps = want["maps"]
                    .Items.Select(r => Key(r.Items[0].Str) + ">" + Key(At(root, r.Items[1].Str)));
                var gotMaps = inst.Maps.Rules.Select(r => Key(r.From) + ">" + Key(r.To));
                if (!wantMaps.SequenceEqual(gotMaps))
                    bad.Add(
                        $"{name}: maps {string.Join(", ", gotMaps)} (want {string.Join(", ", wantMaps)})"
                    );
                if (want.Get("registered") is JsonValue reg && inst.UserDir != null)
                {
                    var got = inst.Registered(inst.UserDir).ToDictionary(p => CitectText.Lower(p.Name));
                    if (got.Count != reg.Count)
                        bad.Add($"{name}: {got.Count} registered projects (want {reg.Count})");
                    foreach (var kv in reg.Pairs)
                    {
                        if (!got.TryGetValue(kv.Key, out var p))
                        {
                            bad.Add($"{name}: {kv.Key} is not registered");
                            continue;
                        }
                        string written = Text(root, kv.Value.Items[0].Str),
                            folder = At(root, kv.Value.Items[1].Str);
                        if (p.Written != written)
                            bad.Add($"{name}: {kv.Key} written {p.Written} (want {written})");
                        if (Key(p.Folder) != Key(folder))
                            bad.Add($"{name}: {kv.Key} folder {p.Folder} (want {folder})");
                    }
                }
                if (want.Get("includes") is JsonValue incs)
                    foreach (var kv in incs.Pairs)
                    {
                        var got = Projects.IncludeSearchDirs(At(root, kv.Key), inst).Select(Key);
                        var exp = kv.Value.Items.Select(x => Key(At(root, x.Str)));
                        if (!got.SequenceEqual(exp))
                            bad.Add(
                                $"{name}: includes of {kv.Key}: {string.Join(", ", got)} (want {string.Join(", ", exp)})"
                            );
                    }
            }
            Assert.True(bad.Count == 0, string.Join("\n", bad));
        }

        [Fact]
        public void PathsMapAsTheVectorsSay()
        {
            var v = Vectors()["local"];
            var map = new PathMap(v["maps"].Items.Select(r => new PathRule(r.Items[0].Str, r.Items[1].Str)));
            var bad = new List<string>();
            foreach (var pair in v["pairs"].Items)
            {
                string got = map.Local(pair.Items[0].Str);
                if (got != pair.Items[1].Str)
                    bad.Add($"{pair.Items[0].Str}: {got} (want {pair.Items[1].Str})");
            }
            Assert.True(bad.Count == 0, string.Join("\n", bad));
        }

        [Fact]
        public void TheTextFormRoundTripsAndRefusesHalfARule()
        {
            var m = PathMap.Parse(@"D:\Projects>\\server\Projects|X:\Srv>Z:\");
            Assert.Equal(2, m.Rules.Count);
            Assert.Equal(@"\\server\Projects\A", m.Local(@"D:\Projects\A"));
            Assert.Equal(@"Z:\User", m.Local(@"X:\Srv\User"));
            Assert.Equal(m.Text, PathMap.Parse(m.Text).Text);
            Assert.True(PathMap.Parse("").IsEmpty);
            Assert.Throws<FormatException>(() => PathMap.Parse(@"D:\Projects"));
            Assert.Throws<FormatException>(() => PathMap.Parse(@">\\server\x"));
            Assert.Throws<FormatException>(() => PathMap.Parse(@"a>b>c"));
        }

        [Fact]
        public void TheOtherInstallsAreTheOnesBesideTheInstallFolder()
        {
            using var tmp = new World.TempDir();
            // two installs side by side: each lists the other, as the machine's do
            foreach (string i in new[] { "A", "B" })
            {
                string user = Path.Combine(tmp.Path, i, "User");
                Directory.CreateDirectory(user);
                World.WorldFixture.WriteDbf(
                    Path.Combine(user, "MASTER.DBF"),
                    World.WorldFixture.Master,
                    new Dictionary<string, string>[0]
                );
            }
            var inst = Install.Resolve(new InstallSpec { Folder = Path.Combine(tmp.Path, "A") });
            Assert.Equal(Install.FolderMode, inst.Mode);
            var others = inst.OtherUserDirs(inst.UserDir!);
            Assert.Single(others);
            Assert.Equal(WinPath.Key(Path.Combine(tmp.Path, "B", "User")), WinPath.Key(others[0]));
        }

        [Fact]
        public void TheCompilerWritesThePathAsMasterDbfHasIt()
        {
            using var tmp = new World.TempDir();
            string share = Path.Combine(tmp.Path, "share"),
                user = Path.Combine(share, "User"),
                server = @"Q:\ServerOnly\AVEVA";
            Directory.CreateDirectory(Path.Combine(user, "Plant"));
            Directory.CreateDirectory(Path.Combine(share, "Config"));
            File.WriteAllText(
                Path.Combine(share, "Config", "citect.ini"),
                "[CtEdit]\r\nUSER=" + server + "\\User\r\n"
            );
            World.WorldFixture.WriteDbf(
                Path.Combine(user, "MASTER.DBF"),
                World.WorldFixture.Master,
                new[] { World.WorldFixture.Row(("NAME", "Plant"), ("PATH", server + @"\User\Plant")) }
            );
            var inst = Install.Resolve(new InstallSpec { Folder = share });
            var p = inst.Registered(user).Single();
            Assert.Equal(server + @"\User\Plant", p.Written);
            Assert.Equal(WinPath.Key(Path.Combine(user, "Plant")), WinPath.Key(p.Folder));
        }

        [Fact]
        public void TheRequestIsWhatWasAskedAndTheResolvedOneCarriesIt()
        {
            using var tmp = new World.TempDir();
            Directory.CreateDirectory(Path.Combine(tmp.Path, "User"));
            var spec = new InstallSpec { Folder = tmp.Path, Maps = PathMap.Parse(@"D:\P>\\s\P") };
            var j = Install.Resolve(spec).ToJson();
            Assert.Equal(Install.FolderMode, j["mode"].Str);
            var req = j["request"];
            Assert.Equal(WinPath.Key(tmp.Path), WinPath.Key(req["folder"].Str));
            Assert.True(req["ini"].IsNull);
            Assert.Equal(@"D:\P", req["maps"].Items[0].Items[0].Str);
            Assert.Equal(@"\\s\P", req["maps"].Items[0].Items[1].Str);
        }

        [Fact]
        public void AClientJoinsOnlyAServerOfItsOwnInstallRequest()
        {
            using var tmp = new World.TempDir();
            Directory.CreateDirectory(Path.Combine(tmp.Path, "User"));
            var mine = new InstallSpec { Folder = tmp.Path, Maps = PathMap.Parse(@"D:\P>\\s\P|E:\Q>\\s\Q") };
            var entry = new CicodeSim.Host.ServerEntry { Installation = Install.Resolve(mine).ToJson() };
            // the same request: the folder in another case and form, the rules in another order
            Assert.True(
                entry.SameInstall(
                    new InstallSpec
                    {
                        Folder = tmp.Path.ToUpperInvariant() + "\\.",
                        Maps = PathMap.Parse(@"e:\q\>\\S\Q|D:\P>\\s\P"),
                    }
                )
            );
            Assert.False(entry.SameInstall(new InstallSpec { Folder = tmp.Path }));
            Assert.False(entry.SameInstall(new InstallSpec { Maps = mine.Maps }));
            Assert.False(
                entry.SameInstall(
                    new InstallSpec { Folder = tmp.Path, Maps = PathMap.Parse(@"D:\P>\\s\Other|E:\Q>\\s\Q") }
                )
            );
            // a server before revision 31: the machine's install, no rules
            var old = new CicodeSim.Host.ServerEntry();
            Assert.True(old.SameInstall(new InstallSpec()));
            Assert.False(old.SameInstall(new InstallSpec { Maps = PathMap.Parse(@"D:\P>\\s\P") }));
            Assert.False(old.SameInstall(mine));
            // what the entry holds survives its file
            var back = CicodeSim.Host.ServerEntry.FromJson(
                JsonValue.Parse(
                    new CicodeSim.Host.ServerEntry
                    {
                        Id = "1-a",
                        Pid = 1,
                        Installation = entry.Installation,
                    }
                        .ToJson()
                        .Dump()
                )
            );
            Assert.True(back!.SameInstall(mine));
        }
    }
}
