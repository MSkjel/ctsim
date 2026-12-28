using System.Linq;
using CicodeSim.Sim;
using CicodeSim.Values;
using Xunit;

namespace CicodeSim.Tests.Host
{
    /// <summary>ctsim/checkExpression's warnings (Simulation.CheckField): names taken for tags the
    /// project does not define, and fixed text that reaches a page or tag argument (through
    /// Include's PageDisplay, AssWin ...) naming no page / tag of the project.</summary>
    public class CheckFieldTests
    {
        private static JsonValue Check(Simulation sim, string text, string kind = "expression")
        {
            var r = sim.Invoke(() => sim.CheckField(text, kind, ""));
            Assert.True(r["ok"].Bool, r.ToString());
            return r;
        }

        private static string[] Warnings(Simulation sim, string text, string kind = "expression") =>
            Check(sim, text, kind)["warnings"]
                .Items.Select(w =>
                    w["kind"].Str
                    + " "
                    + w["name"].Str
                    + "@"
                    + w["line"].Long
                    + ":"
                    + w["column"].Long
                    + ": "
                    + w["message"].Str
                )
                .ToArray();

        private static string Page(int col, string name, int line = 1) =>
            "page "
            + name
            + "@"
            + line
            + ":"
            + col
            + ": the project has no page "
            + name
            + " (the runtime cannot display it)";

        private static string Tag(int col, string name, int line = 1) =>
            "tag "
            + name
            + "@"
            + line
            + ":"
            + col
            + ": the project does not define the tag "
            + name
            + " (the runtime raises error 424 for it)";

        [ProjectFact]
        public void FixedPageAndTagNamesThatTheProjectLacksAreWarnings()
        {
            using (var sim = SimTestUtil.Start(SimCorpus.Example, clock: "paused"))
            {
                // through Include's PageDisplay to _PageDisplay; a page the project has
                Assert.Equal(
                    new[] { Page(13, "NoSuchPage_q") },
                    Warnings(sim, "PageDisplay(\"NoSuchPage_q\")")
                );
                Assert.Empty(Warnings(sim, "PageDisplay(\"!About\")"));
                Assert.Equal(
                    new[] { Page(14, "NoSuchPage_q") },
                    Warnings(sim, "_PageDisplay(\"NoSuchPage_q\")")
                );
                // the identifier and the fixed text say the same
                Assert.Equal(new[] { Tag(9, "NoSuchTag_q") }, Warnings(sim, "TagRead(\"NoSuchTag_q\")"));
                Assert.Equal(new[] { Tag(1, "NoSuchTag_x") }, Warnings(sim, "NoSuchTag_x + 1"));
                Assert.Equal(
                    new[] { Tag(1, "NoSuchTag_x") },
                    Warnings(sim, "NoSuchTag_x + StrToInt(TagRead(\"NoSuchTag_x\"))")
                );
                Assert.Empty(Warnings(sim, "TagRead(\"Agitator_Cmd\")"));
                // in source order
                Assert.Equal(
                    new[] { Tag(1, "NoSuchTag_a"), Tag(32, "NoSuchTag_b"), Tag(50, "NoSuchTag_c") },
                    Warnings(
                        sim,
                        "NoSuchTag_a = StrToInt(TagRead(\"NoSuchTag_b\")) + NoSuchTag_c;",
                        "command"
                    )
                );
                // AssWin: the page to WinNewAt, the tags through AssVarTags to Ass; a ' literal,
                // a dotted name (an equipment: Ass's 289) and a trend tag's name are no tag
                Assert.Equal(
                    new[] { Page(8, "NoSuchPage_w"), Tag(33, "NoSuchTag_r") },
                    Warnings(
                        sim,
                        "AssWin(\"NoSuchPage_w\", 0, 0, 0, \"NoSuchTag_r\", \"'literal\", \"Some.Equip\", \"CPU\")"
                    )
                );
                // a command, in source order
                Assert.Equal(
                    new[] { Tag(10, "NoSuchTag_c"), Page(41, "NoSuchPage_c") },
                    Warnings(sim, "TagWrite(\"NoSuchTag_c\", 1); PageDisplay(\"NoSuchPage_c\");", "command")
                );
                // no lookup of the argument, or no fixed text
                Assert.Empty(Warnings(sim, "PageExists(\"NoSuchPage_z\")"));
                Assert.Empty(Warnings(sim, "MenuGetPageNode(\"NoSuchPage_m\")"));
                Assert.Empty(Warnings(sim, "PageDisplay(\"NoSuch\" + \"Page\")"));
                Assert.Empty(Warnings(sim, "PageDisplay(\"\")"));
                // a name an association completes
                Assert.Empty(Warnings(sim, "TagRead(\"?Unit?.NoSuchItem\")"));
                Assert.Empty(Warnings(sim, "?Unit?.NoSuchItem + ?Unit?..NoSuchItem"));
                Assert.Equal(new[] { Tag(9, ".NoSuchItem") }, Warnings(sim, "TagRead(\".NoSuchItem\")"));
                // the name trimmed
                Assert.Equal(
                    new[] { Page(13, "NoSuchPage_t") },
                    Warnings(sim, "PageDisplay(\" NoSuchPage_t \")")
                );
            }
        }

        /// <summary>One simulation answers for every project it compiles.</summary>
        [ProjectFact]
        public void EveryProjectOfTheUnitIsChecked()
        {
            using (var sim = SimTestUtil.Start(SimCorpus.Example, clock: "paused"))
            {
                var unit = sim.World.Unit;
                var names = sim.CheckFunctions("")["warnings"].Items.Select(w => w["project"].Str).ToList();
                Assert.True(unit.Projects.Count > 2);
                foreach (var p in unit.Projects)
                {
                    foreach (string asked in new[] { p.Name, p.Name.ToUpperInvariant(), " " + p.Name })
                    {
                        // the root's tags and Include's functions, whatever the page's project
                        var r = sim.CheckField(
                            "PageDisplay(\"NoSuchPage_q\") + Agitator_Cmd",
                            "expression",
                            asked
                        );
                        Assert.True(r["ok"].Bool, p.Name + ": " + r);
                        Assert.Equal("NoSuchPage_q", Assert.Single(r["warnings"].Items)["name"].Str);
                    }
                    var f = sim.CheckFunctions(p.Name);
                    Assert.All(f["warnings"].Items, w => Assert.Equal(p.Name, w["project"].Str));
                    Assert.Equal(names.Count(n => n == p.Name), f["warnings"].Count);
                }
                var e = Assert.Throws<System.ArgumentException>(() =>
                    sim.CheckField("1", "expression", "NoSuchProject")
                );
                Assert.StartsWith(
                    "this simulation does not hold the project NoSuchProject: it runs ",
                    e.Message
                );
                Assert.Throws<System.ArgumentException>(() => sim.CheckFunctions("NoSuchProject"));
            }
        }

        [ProjectFact]
        public void TheLineOfTextOfManyLinesIsGiven()
        {
            using (var sim = SimTestUtil.Start(SimCorpus.Example, clock: "paused"))
            {
                Assert.Equal(
                    new[]
                    {
                        Page(14, "NoSuchPage_1", 2),
                        Tag(9, "NoSuchTag_2", 3),
                        Page(38, "NoSuchPage_3", 3),
                    },
                    Warnings(
                        sim,
                        "Sleep(0);\r\n_PageDisplay(\"NoSuchPage_1\");\nTagRead(\"NoSuchTag_2\"); _PageDisplay(\"NoSuchPage_3\");",
                        "command"
                    )
                );
                var bad = sim.Invoke(() => sim.CheckField("Sleep(0);\r\nIntToStr(1 + );", "command", ""));
                Assert.False(bad["ok"].Bool);
                var e = bad["errors"].Items.First();
                Assert.Equal("E2041", e["name"].Str);
                Assert.Equal(2, e["line"].Long);
                Assert.Equal(14, e["column"].Long);
            }
        }

        /// <summary>ctsim/checkFunctions: the fixed text in the functions of the .ci files, every
        /// occurrence, with its file, function and project.</summary>
        [ProjectFact]
        public void FixedNamesInFunctionsAreFoundInTheirFiles()
        {
            using (var sim = SimTestUtil.Start(SimCorpus.ExampleSA, clock: "paused"))
            {
                string[] Found(string project) =>
                    sim.Invoke(() => sim.CheckFunctions(project))["warnings"]
                        .Items.Select(w =>
                            w["project"].Str
                            + " "
                            + System.IO.Path.GetFileName(w["file"].Str)
                            + ":"
                            + w["line"].Long
                            + ":"
                            + w["column"].Long
                            + " "
                            + w["function"].Str
                            + " "
                            + w["kind"].Str
                            + " "
                            + w["name"].Str
                        )
                        .ToArray();
                var all = Found("");
                // Include's _PageFile displays a page File the project lacks (directly, and through
                // PageDisplay); the project's own TagWrite / TagRead of tags it does not define
                Assert.Contains("Include citect.ci:368:17 _PageFile page File", all);
                Assert.Contains("Include citect.ci:369:15 _PageFile page !File", all);
                Assert.Equal(
                    new[]
                    {
                        "ExampleSA Bottling.ci:103:11 StartBottling tag Lol",
                        "ExampleSA Bottling.ci:104:10 StartBottling tag Lols",
                    },
                    Found("examplesa")
                );
                var r = sim.Invoke(() => sim.CheckFunctions("ExampleSA"));
                Assert.Empty(r["errors"].Items);
                var w0 = r["warnings"].Items.First();
                Assert.True(System.IO.Path.IsPathRooted(w0["file"].Str), w0["file"].Str);
                Assert.Equal(
                    "the project does not define the tag Lol (the runtime raises error 424 for it)",
                    w0["message"].Str
                );
                // simulating undefined tags does not hide them: each is marked
                Assert.Null(w0.Get("simulated"));
                sim.Invoke(() => sim.World.Tags.SimulateUndefined = true);
                Assert.Equal(2, Found("ExampleSA").Length);
                r = sim.Invoke(() => sim.CheckFunctions("ExampleSA"));
                Assert.All(r["warnings"].Items, w => Assert.True(w["simulated"].Bool));
            }
        }

        [ProjectFact]
        public void AnAlarmsPropertyIsNoUndefinedTag()
        {
            using (var sim = SimTestUtil.Start(SimCorpus.Example, clock: "paused"))
            {
                string alarm = sim.Invoke(() =>
                    sim
                        .World.Alarms.All()
                        .First(a => a.Kind == "digital" && sim.World.Tags.Find(a.Tag) == null)
                        .Tag
                );
                Assert.Empty(Warnings(sim, alarm + ".On"));
                Assert.NotEmpty(Warnings(sim, alarm + ".NoSuchProperty"));
            }
        }

        [ProjectFact]
        public void ATagsUnknownItemIsAnUndefinedTag()
        {
            using (var sim = SimTestUtil.Start(SimCorpus.Example, clock: "paused"))
            {
                var (tag, item) = sim.Invoke(() =>
                {
                    var t = sim
                        .World.Tags.Tables()
                        .SelectMany(x => Enumerable.Range(0, x.Count).Select(x.Definition))
                        .First(x => x.Equip.Length > 0 && x.Item.Length > 0);
                    return (t.Name, t.Equip + "." + t.Item);
                });
                foreach (string name in new[] { tag, item })
                {
                    foreach (string rest in new[] { "", ".V", ".Q", ".Field", ".Field.VT", ".OverrideMode" })
                        Assert.Empty(Warnings(sim, name + rest, "display"));
                    foreach (string rest in new[] { ".NoSuchItem", ".V.NoSuchItem", ".Field.NoSuchItem" })
                        Assert.Equal(new[] { Tag(1, name + rest) }, Warnings(sim, name + rest, "display"));
                }
            }
        }

        [ProjectFact]
        public void ARangeIsReadOnlyWhereTheFieldTakesOne()
        {
            using (var sim = SimTestUtil.Start(SimCorpus.Example, clock: "paused"))
            {
                JsonValue Of(string kind) => sim.Invoke(() => sim.CheckField("1 + 2^(0, 100)", kind, ""));
                Assert.True(Of("range")["ok"].Bool);
                Assert.True(Of("display")["ok"].Bool);
                Assert.False(Of("expression")["ok"].Bool);
            }
        }

        [ProjectFact]
        public void SimulatedUndefinedTagsAreWarnedAboutAndMarked()
        {
            using (var sim = SimTestUtil.Start(SimCorpus.Example, clock: "paused"))
            {
                sim.Invoke(() => sim.World.Tags.SimulateUndefined = true);
                const string text =
                    "TagRead(\"NoSuchTag_q\"); NoSuchTag_x = 1; PageDisplay(\"NoSuchPage_q\");";
                string[] want = { Tag(9, "NoSuchTag_q"), Tag(25, "NoSuchTag_x"), Page(54, "NoSuchPage_q") };
                Assert.Equal(want, Warnings(sim, text, "command"));
                var w = Check(sim, text, "command")["warnings"].Items;
                Assert.True(w[0]["simulated"].Bool && w[1]["simulated"].Bool);
                Assert.Null(w[2].Get("simulated"));
                // also once the simulator has made the tag
                sim.Invoke(() => sim.SetTag("NoSuchTag_x", JsonValue.Of(1L)));
                Assert.Equal(want, Warnings(sim, text, "command"));
            }
        }
    }
}
