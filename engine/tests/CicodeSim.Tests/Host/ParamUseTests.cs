using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using CicodeSim.Host;
using CicodeSim.Sim;
using CicodeSim.Tests.World;
using CicodeSim.Values;
using Xunit;
using static CicodeSim.Tests.World.WorldFixture;

namespace CicodeSim.Tests.Host
{
    /// <summary>ctsim/params: the parameters Cicode read, where from and who read them;
    /// setParam changes what the next read gets (R2 Example, read only).</summary>
    [Collection("ctsim server")]
    public sealed class ParamUseTests
    {
        private static CallOutcome Run(Simulation sim, string text)
        {
            CallOutcome? o = null;
            var done = new ManualResetEventSlim(false);
            sim.Invoke(() => sim.StartCall(text, r =>
                {
                    o = r;
                    done.Set();
                }));
            Assert.True(done.Wait(30000), text);
            return o!;
        }

        private static void CompiledParams(
            string path,
            DateTime stamp,
            params (string Name, string Value)[] rows
        )
        {
            using (var w = new BinaryWriter(File.Create(path)))
            {
                void Field(string text) => w.Write(Encoding.ASCII.GetBytes(text.PadRight(32, '\0')));
                w.BaseStream.Position = 0x10a;
                w.Write((ushort)1);
                w.BaseStream.Position = 0x110 + 22;
                w.Write(0x130);
                w.BaseStream.Position = 0x130;
                Field("PARAM");
                w.Write((ushort)3);
                w.Write((ushort)96);
                w.Write(rows.Length * 96);
                w.Write(rows.Length);
                w.BaseStream.Position = 0x130 + 52;
                ushort offset = 0;
                foreach (string name in new[] { "SECTION", "NAME", "DATA" })
                {
                    Field(name);
                    w.Write((ushort)32);
                    w.Write(offset);
                    w.Write(2);
                    offset += 32;
                }
                foreach (var (name, value) in rows)
                {
                    Field("Probe");
                    Field(name);
                    Field(value);
                }
            }
            File.SetLastWriteTimeUtc(path, stamp);
        }

        [Fact]
        public void ParametersFollowRecompilesAndSourceEditsInsideTheRunningProject()
        {
            using var tmp = new TempDir();
            string main = MakeInstall(tmp.Path);
            string lib = Path.Combine(Path.GetDirectoryName(main)!, "Lib");
            string root = Path.Combine(main, "_PARAM.RDB");
            string child = Path.Combine(lib, "_PARAM.RDB");
            string dbf = Path.Combine(lib, "param.dbf");
            var time = DateTime.UtcNow.AddMinutes(1);
            CompiledParams(root, time, ("Mode", "main"), ("OnlyHere", "keep"));
            CompiledParams(child, time, ("Mode", "tied"));
            CompiledParams(Path.Combine(tmp.Path, "_PARAM.RDB"), time.AddHours(1), ("Mode", "outside"));

            using var sim = SimTestUtil.Start(lib);
            const string call = "ParameterGet(\"Probe\", \"Mode\", \"fallback\")";
            Assert.Equal("main", Run(sim, call).Result);
            Assert.Equal("keep", Run(sim, "ParameterGet(\"Probe\", \"OnlyHere\", \"\")").Result);
            JsonValue Poll() => sim.Invoke(() => sim.ParamsJson());
            JsonValue Mode(JsonValue body) => body["params"].Items.Single(x => x["name"].Str == "Mode");
            var initial = Poll();
            Assert.Equal(root, Mode(initial)["path"].Str);
            CompiledParams(child, time.AddSeconds(2), ("mode", "sub1"));
            var changed = Poll();
            Assert.True(changed["serial"].Long > initial["serial"].Long);
            Assert.Equal("sub1", Mode(changed)["value"].Str);
            Assert.Equal(child, Mode(changed)["path"].Str);
            Assert.Equal(1, Mode(changed)["reads"].Long);
            Assert.Equal(changed["serial"].Long, Poll()["serial"].Long);
            Assert.Equal("sub1", Run(sim, call).Result);
            Assert.Equal("keep", Run(sim, "ParameterGet(\"Probe\", \"OnlyHere\", \"\")").Result);

            File.Delete(child);
            Assert.Equal("sub1", Mode(Poll())["value"].Str);
            File.WriteAllText(child, "in progress");
            File.SetLastWriteTimeUtc(child, time.AddSeconds(3));
            Assert.Equal("sub1", Mode(Poll())["value"].Str);
            WriteDbf(dbf, Param, new[] { Row(("SECTION", "Probe"), ("NAME", "Mode"), ("DATA", "edited")) });
            File.SetLastWriteTimeUtc(dbf, time.AddSeconds(4));
            Assert.Equal(dbf, Mode(Poll())["path"].Str);
            Assert.Equal("edited", Run(sim, call).Result);
            CompiledParams(child, time.AddSeconds(5), ("Mode", "sub2"));
            Assert.Equal("sub2", Mode(Poll())["value"].Str);
            sim.Invoke(() => sim.SetParam("Probe", "Mode", "override"));
            CompiledParams(root, time.AddSeconds(6), ("Mode", "done"), ("OnlyHere", "keep"));
            Assert.Equal("override", Mode(Poll())["value"].Str);
            Assert.Equal("override", Run(sim, call).Result);
            var reset = sim.Invoke(() => sim.SetParam("Probe", "Mode", ""));
            Assert.Equal("done", Mode(reset)["value"].Str);
            Assert.Equal(root, Mode(reset)["path"].Str);
            Assert.Equal("done", Run(sim, call).Result);
        }

        [Fact]
        public void AnUnreadableNewerTableKeepsTheValueUntilItIsWrittenAgain()
        {
            using var tmp = new TempDir();
            string main = MakeInstall(tmp.Path);
            string lib = Path.Combine(Path.GetDirectoryName(main)!, "Lib");
            string child = Path.Combine(lib, "_PARAM.RDB");
            string dbf = Path.Combine(lib, "param.dbf");
            var time = DateTime.UtcNow.AddMinutes(1);
            CompiledParams(Path.Combine(main, "_PARAM.RDB"), time, ("Mode", "main"));
            using var sim = SimTestUtil.Start(lib);
            const string call = "ParameterGet(\"Probe\", \"Mode\", \"fallback\")";
            Assert.Equal("main", Run(sim, call).Result);
            string Mode() =>
                sim.Invoke(() => sim.ParamsJson())["params"]
                    .Items.Single(x => x["name"].Str == "Mode")["value"]
                    .Str;
            // a newer table that is no parameter table: the value stays, every poll answers
            File.WriteAllBytes(child, new byte[0x200]);
            File.SetLastWriteTimeUtc(child, time.AddSeconds(2));
            Assert.Equal("main", Mode());
            Assert.Equal("main", Mode());
            // written again: read
            CompiledParams(child, time.AddSeconds(3), ("Mode", "sub"));
            Assert.Equal("sub", Mode());
            // two rows of one name in a param.dbf: the first, as the compiled table's lookup
            WriteDbf(
                dbf,
                Param,
                new[]
                {
                    Row(("SECTION", "Probe"), ("NAME", "Mode"), ("DATA", "first")),
                    Row(("SECTION", "Probe"), ("NAME", "Mode"), ("DATA", "second")),
                }
            );
            File.SetLastWriteTimeUtc(dbf, time.AddSeconds(4));
            Assert.Equal("first", Mode());
        }

        [Fact]
        public void NewlySavedParametersReplaceDefaultsAndStayInsideTheUnit()
        {
            using var tmp = new TempDir();
            string main = MakeInstall(tmp.Path);
            string lib = Path.Combine(Path.GetDirectoryName(main)!, "Lib");
            string dbf = Path.Combine(lib, "param.dbf");
            var time = DateTime.UtcNow.AddMinutes(1);
            CompiledParams(Path.Combine(tmp.Path, "_PARAM.RDB"), time, ("Mode", "outside"));
            using var sim = SimTestUtil.Start(main);
            const string call = "ParameterGet(\"Probe\", \"Mode\", \"fallback\")";
            Assert.Equal("fallback", Run(sim, call).Result);
            foreach (string value in new[] { "edit1", "edit2" })
            {
                WriteDbf(dbf, Param, new[] { Row(("SECTION", "Probe"), ("NAME", "Mode"), ("DATA", value)) });
                time = time.AddSeconds(2);
                File.SetLastWriteTimeUtc(dbf, time);
                var body = sim.Invoke(() => sim.ParamsJson());
                var mode = body["params"].Items.Single(x => x["name"].Str == "Mode");
                Assert.Equal("param.dbf", mode["source"].Str);
                Assert.Equal(value, mode["value"].Str);
                Assert.Equal(value, Run(sim, call).Result);
            }
        }

        [ProjectFact]
        public void ReadsAreListedAndSetParamChangesTheNext()
        {
            using (var sim = SimTestUtil.Start(SimCorpus.Example))
            {
                Assert.Equal("dflt", Run(sim, "ParameterGet(\"CtgeditTest\", \"Nothing\", \"dflt\")").Result);
                var p = sim.Invoke(() => sim.ParamsJson())["params"]
                    .Items.Single(x => x["name"].Str == "Nothing");
                Assert.Equal("default", p["source"].Str);
                Assert.Equal(1, p["reads"].Long);
                sim.Invoke(() => sim.SetParam("CtgeditTest", "Nothing", "42"));
                Assert.Equal("42", Run(sim, "ParameterGet(\"CtgeditTest\", \"Nothing\", \"dflt\")").Result);
                p = sim.Invoke(() => sim.ParamsJson())["params"]
                    .Items.Single(x => x["name"].Str == "Nothing");
                Assert.Equal("simulator", p["source"].Str);
                Assert.Equal(2, p["reads"].Long);
            }
        }
    }
}
