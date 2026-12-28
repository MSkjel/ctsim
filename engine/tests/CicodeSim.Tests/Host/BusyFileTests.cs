using System;
using System.IO;
using System.Linq;
using System.Text;
using CicodeSim.Compiler.Codegen;
using CicodeSim.Host;
using CicodeSim.Sim;
using CicodeSim.Tests.Compiler;
using CicodeSim.Values;
using Xunit;
using static CicodeSim.Tests.Host.ProtocolClient;
using static CicodeSim.Tests.World.WorldFixture;

namespace CicodeSim.Tests.Host
{
    /// <summary>Project files another program holds open, or that are damaged: each is named, with
    /// what is wrong, and nothing is lost when it reads again.</summary>
    [Collection("ctsim server")]
    public sealed class BusyFileTests : IDisposable
    {
        private readonly string _dir = CodegenReloadTests.NewProject(
            ("a.ci", CodegenReloadTests.A),
            ("b.ci", CodegenReloadTests.B)
        );

        private string A => Path.Combine(_dir, "a.ci");
        private string B => Path.Combine(_dir, "b.ci");

        public void Dispose() => CodegenReloadTests.Drop(_dir);

        private static FileStream Hold(string path) =>
            new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        private static void Later(FileStream held, int ms) =>
            new System.Threading.Thread(() =>
            {
                System.Threading.Thread.Sleep(ms);
                held.Dispose();
            }).Start();

        [ProjectFact]
        public void ALoadNamesASourceFileItCannotRead()
        {
            LiveProgram lp;
            using (Hold(A))
                lp = LiveProgram.Open(_dir, LiveProgram.All);
            Assert.Contains(lp.Errors, d => d.Name == "E2051" && d.File == A);
            Assert.Contains(lp.Notes, n => n.StartsWith("a.ci cannot be read (", StringComparison.Ordinal));
            // read again with the next reload, whichever file that is for
            var r = lp.Reload(B, CodegenReloadTests.B2);
            Assert.True(r.Compiled, r.Reason);
            Assert.Empty(lp.Errors);
            Assert.Equal("21", CodegenReloadTests.Run(lp.Program, "Fb"));
        }

        [ProjectFact]
        public void AFileHeldForAMomentIsWaitedFor()
        {
            Later(Hold(A), 300);
            var lp = LiveProgram.Open(_dir, LiveProgram.All);
            Assert.Empty(lp.Errors);
            Assert.Equal("11", CodegenReloadTests.Run(lp.Program, "Fb"));
        }

        [ProjectFact]
        public void AReloadOfAFileItCannotReadKeepsTheProgram()
        {
            var lp = LiveProgram.Open(_dir, LiveProgram.All);
            File.WriteAllText(A, CodegenReloadTests.A.Replace("gCount = 1", "gCount = 5"));
            using (Hold(A))
            {
                var r = lp.Reload(A);
                Assert.False(r.Compiled);
                var e = Assert.Single(r.Errors);
                Assert.Equal("E2051", e.Name);
                Assert.Equal(A, e.File);
                Assert.StartsWith("a.ci cannot be read (", r.Reason);
                Assert.Equal("11", CodegenReloadTests.Run(lp.Program, "Fb"));
                // another file is not blamed for it
                var other = lp.Reload(B, CodegenReloadTests.B2);
                Assert.True(other.Compiled, other.Reason);
                Assert.Equal("21", CodegenReloadTests.Run(lp.Program, "Fb"));
            }
            var later = lp.Reload(B, CodegenReloadTests.B2);
            Assert.True(later.Compiled, later.Reason);
            Assert.Equal("25", CodegenReloadTests.Run(lp.Program, "Fb"));
        }

        [ProjectFact]
        public void ACompiledPageThatCannotBeReadSaysWhy()
        {
            string rdb = Path.Combine(_dir, "Held.RDB");
            File.WriteAllBytes(rdb, Encoding.ASCII.GetBytes("no compiled page"));
            using (var sim = SimTestUtil.Start(_dir))
            {
                var server = new SimServer(sim, "busy-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                string disc = Path.Combine(_dir, "disc");
                server.Listen(disc);
                try
                {
                    using (var c = Connect(server.Listener!.Address))
                    {
                        c.Ok("ctsim/hello", Args(("client", "busy")));
                        string Open()
                        {
                            var r = c.Request("ctsim/openPage", Args(("name", "Held")));
                            Assert.False(r["success"].Bool);
                            Assert.Equal(393, r["body"]["error"].Long);
                            return r["body"]["errorText"].Str;
                        }
                        using (Hold(rdb))
                        {
                            Assert.Equal("Held.RDB cannot be read (another program has it open)", Open());
                            var t = c.Request("ctsim/tags", Args(("page", "Held")));
                            Assert.False(t["success"].Bool);
                            Assert.Equal(
                                "Held.RDB cannot be read (another program has it open)",
                                t["message"].Str
                            );
                        }
                        Assert.Equal("Held.RDB is damaged: compile the project again", Open());
                        var d = c.Request("ctsim/tags", Args(("page", "Held")));
                        Assert.Equal("Held.RDB is damaged: compile the project again", d["message"].Str);
                    }
                }
                finally
                {
                    server.Dispose();
                }
            }
        }

        [ProjectFact]
        public void AScenarioSavedOverAHeldFileLeavesItAsItWas()
        {
            string outDir = Path.Combine(Path.GetDirectoryName(_dir)!, "saved");
            Directory.CreateDirectory(outDir);
            string file = Path.Combine(outDir, "one.json");
            using (var sim = SimTestUtil.Start(_dir))
            {
                var server = new SimServer(sim, "save-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                server.Listen(Path.Combine(outDir, "disc"));
                try
                {
                    using (var c = Connect(server.Listener!.Address))
                    {
                        c.Ok("ctsim/hello", Args(("client", "save")));
                        var save = Args(("action", "save"), ("path", file));
                        c.Ok("ctsim/scenario", save);
                        File.WriteAllText(file, "mine");
                        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                        {
                            var r = c.Request("ctsim/scenario", save);
                            Assert.False(r["success"].Bool);
                            Assert.StartsWith("the scenario was not saved: ", r["message"].Str);
                        }
                        Assert.Equal("mine", File.ReadAllText(file));
                        Assert.Equal(new[] { file }, Directory.GetFiles(outDir));
                        c.Ok("ctsim/scenario", save);
                        Assert.Contains("ctsim-scenario/0", File.ReadAllText(file));
                        Assert.Equal(new[] { file }, Directory.GetFiles(outDir));
                    }
                }
                finally
                {
                    server.Dispose();
                }
            }
        }

        // ------------------------------------------------------------------ checks see changed files
        private static JsonValue Check(Simulation sim, string text) =>
            sim.Invoke(() => sim.CheckField(text, "expression", ""));

        [ProjectFact]
        public void ACheckSeesTheTagsAndFunctionsOfChangedFiles()
        {
            string tags = Path.Combine(_dir, "variable.dbf");
            WriteDbf(tags, Variable, new[] { Var("Old_Tag", "INT") });
            using (var sim = SimTestUtil.Start(_dir, compile: CodeSource.All))
            {
                Assert.Empty(Check(sim, "Old_Tag + Fa()")["warnings"].Items);
                Assert.Single(Check(sim, "New_Tag")["warnings"].Items);
                Assert.Single(Check(sim, "TagRead(\"New_Tag\")")["warnings"].Items);
                Assert.False(Check(sim, "Fnew()")["ok"].Bool);
                var program = sim.Invoke(() => sim.Library);
                WriteDbf(tags, Variable, new[] { Var("Old_Tag", "INT"), Var("New_Tag", "INT") });
                File.WriteAllText(
                    Path.Combine(_dir, "c.ci"),
                    "INT FUNCTION Fnew()\r\n\tRETURN 3;\r\nEND\r\n"
                );
                SimTestUtil.Until(sim, () => sim.CheckField("Fnew()", "expression", "")["ok"].Bool, 5000);
                Assert.Empty(Check(sim, "New_Tag")["warnings"].Items);
                Assert.Empty(Check(sim, "TagRead(\"New_Tag\")")["warnings"].Items);
                // the running program is the one it was
                Assert.Same(program, sim.Invoke(() => sim.Library));
                Assert.Null(sim.Invoke(() => sim.Library.Function("Fnew")));
                Assert.False(sim.Invoke(() => sim.World.Tags.Resolve("New_Tag", "", "", "").Found));
                // a table another program holds is not an empty one
                File.SetLastWriteTimeUtc(tags, DateTime.UtcNow.AddMinutes(1));
                using (Hold(tags))
                {
                    System.Threading.Thread.Sleep(1200);
                    Assert.Empty(Check(sim, "Old_Tag + New_Tag")["warnings"].Items);
                }
            }
        }

        [ProjectFact]
        public void ACheckTakesThePagesFromThePageList()
        {
            // renamed since the last compile: the .RDB of the old name is still there
            WriteDbf(Path.Combine(_dir, "pages.dbf"), F(16, "NAME"), new[] { Row(("NAME", "Renamed")) });
            File.WriteAllText(Path.Combine(_dir, "Before.RDB"), "x");
            using (var sim = SimTestUtil.Start(_dir, compile: CodeSource.All))
            {
                Assert.Empty(Check(sim, "_PageDisplay(\"Renamed\")")["warnings"].Items);
                var w = Assert.Single(Check(sim, "_PageDisplay(\"Before\")")["warnings"].Items);
                Assert.Equal("Before", w["name"].Str);
            }
        }

        [ProjectFact]
        public void AVeryLongExpressionIsChecked()
        {
            string sum = "1" + string.Concat(Enumerable.Repeat("+1", 300000));
            File.WriteAllText(
                Path.Combine(_dir, "long.ci"),
                "INT FUNCTION Flong()\r\n\tRETURN " + sum + ";\r\nEND\r\n"
            );
            using (var sim = SimTestUtil.Start(_dir, compile: CodeSource.All))
            {
                Assert.True(Check(sim, sum)["ok"].Bool);
                Assert.Empty(sim.Invoke(() => sim.CheckFunctions(""))["errors"].Items);
            }
        }

        [ProjectFact]
        public void NavigateToAWindowThatIsNotThereIsAnswered()
        {
            using (var sim = SimTestUtil.Start(_dir, clock: "run"))
            {
                var server = new SimServer(sim, "nav-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                server.Listen(Path.Combine(Path.GetDirectoryName(_dir)!, "disc"));
                try
                {
                    using (var c = Connect(server.Listener!.Address))
                    {
                        c.Ok("ctsim/hello", Args(("client", "nav")));
                        foreach (int w in new[] { -1, 5000 })
                        {
                            var r = c.Request(
                                "ctsim/navigate",
                                Args(("page", "Any"), ("window", w), ("how", "pageDisplay")),
                                5000
                            );
                            Assert.False(r["success"].Bool);
                            Assert.StartsWith("no window " + w, r["message"].Str);
                        }
                    }
                }
                finally
                {
                    server.Dispose();
                }
            }
        }
    }
}
