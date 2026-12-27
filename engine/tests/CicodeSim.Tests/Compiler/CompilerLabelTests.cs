using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CicodeSim.Compiled;
using CicodeSim.Compiler.Codegen;
using CicodeSim.Compiler.Semantics;
using CicodeSim.Tests.World;
using CicodeSim.Values;
using CicodeSim.Vm;
using Xunit;

namespace CicodeSim.Tests.Compiler
{
    /// <summary>The Include project's '$n' labels: each is the text CtCmp32 puts in its place.</summary>
    public class CompilerLabelTests
    {
        private static readonly (string, string)[] Labels =
        {
            ("__TIME__", "$0"),
            ("__DATE__", "$1"),
            ("__FILE__", "$2"),
            ("__LINE__", "$3"),
            ("__DB__", "$4"),
            ("__RECORD__", "$5"),
            ("__FIELD__", "$6"),
            ("GetVar(sTag,sField)", "$7"),
            ("GetVarStr(sTag,sField)", "$8"),
            ("IFDEF(sTag,sTrue,sFalse)", "$9"),
            ("GetVarDef(sTag,sField,sDefault)", "$10"),
            ("GetVarStrDef(sTag,sField,sDefault)", "$11"),
            ("VarToStr(sTag)", "$15"),
            ("VarToArrayIndex(sTag)", "$16"),
            ("Pulse(arg)", "IF arg = arg THEN Pulser(VarToStr(arg),\"\", VarToArrayIndex(arg)); END"),
        };

        /// <summary>The unit of a project with the labels, a tag, a tag array and one file.</summary>
        private static CompileUnit Unit(string source)
        {
            using (var tmp = new TempDir())
            {
                string dir = Path.Combine(tmp.Path, "LbProj");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "lb.ci"), source);
                Table(
                    Path.Combine(dir, "labels.dbf"),
                    new[] { "NAME", "EXPR" },
                    Labels.Select(l => new[] { l.Item1, l.Item2 })
                );
                Table(
                    Path.Combine(dir, "variable.dbf"),
                    new[] { "NAME", "TYPE", "ADDR", "ENG_FULL", "ENG_UNITS", "EQUIP", "ITEM" },
                    new[]
                    {
                        new[] { "Level", "REAL", "R1", "12.5", "m3", "", "" },
                        new[] { "Steps", "INT", "I1[10]", "40", "", "", "" },
                        new[] { "Pump_Run", "INT", "I20", "", "", "Line1.Pump", "Run" },
                    }
                );
                Table(
                    Path.Combine(dir, "equip.dbf"),
                    new[] { "NAME" },
                    new[] { new[] { "Line1.Pump" }, new[] { "Line1" } }
                );
                Table(
                    Path.Combine(dir, "trend.dbf"),
                    new[] { "NAME", "EQUIP", "ITEM" },
                    new[] { new[] { "Pump_Flow", "Line1.Pump", "Flow" } }
                );
                Table(
                    Path.Combine(dir, "digalm.dbf"),
                    new[] { "TAG", "EQUIP", "ITEM" },
                    new[] { new[] { "Pump_Trip", "Line1.Pump", "Trip" } }
                );
                var unit = Units.ForProject(dir, tmp.Path);
                unit.CompiledAt = new DateTime(2026, 3, 9, 7, 5, 2);
                unit.Compile();
                TagsOf(unit); // (read before the folder goes)
                return unit;
            }
        }

        private static TagTable _tags = TagTable.Empty;

        private static void TagsOf(CompileUnit unit) => _tags = TagTable.For(unit);

        private static void Table(string path, string[] fields, IEnumerable<string[]> rows) =>
            WorldFixture.WriteDbf(
                path,
                fields.Select(f => (f, 80)).ToArray(),
                rows.Select(r => fields.Select((f, i) => (f, r[i])).ToDictionary(x => x.f, x => x.Item2))
            );

        /// <summary>The constants of function <paramref name="name"/>, in code order.</summary>
        private static List<object> Constants(CompileUnit unit, string name)
        {
            var o = new List<object>();
            var code = FunctionGen.Function(unit, _tags, unit.Public[name.ToLowerInvariant()]);
            // (after the first Line: what comes before is the parameters' defaults)
            foreach (var i in code.Code.Ins.SkipWhile(x => x.Op != Op.Line))
                if (i.Op == Op.Const)
                    o.Add(
                        i.A == 0x07 ? i.Ref!
                        : i.A == 0x02 ? i.D
                        : (object)i.L
                    );
            return o;
        }

        private static List<string> Errors(string source) =>
            Unit(source).CompilerView().Where(d => d.IsError).Select(d => d.Name).ToList();

        [Fact]
        public void ALabelIsTheTextTheCompilerPutsThere()
        {
            const string src =
                "FUNCTION Show(STRING s, REAL r)\r\nEND\r\n"
                + "FUNCTION Texts()\r\n\tShow(__TIME__, 0);\r\n\tShow(__DATE__, __LINE__);\r\n"
                + "\tShow(__FILE__, __RECORD__);\r\nEND\r\n"
                + "FUNCTION Fields()\r\n\tShow(GetVarStr(Level, ENG_FULL), GetVar(\"Level\", \"ENG_FULL\"));\r\n"
                + "\tShow(GetVarStrDef(None, ENG_FULL, n/a), GetVarDef(None, ENG_FULL, 7));\r\n"
                + "\tShow(GetVarStrDef(level, eng_units, x), GetVarDef(Steps, ENG_FULL, 7));\r\nEND\r\n"
                + "FUNCTION Names(INT n)\r\n\tShow(VarToStr(Steps[3]), VarToArrayIndex(Steps[3]));\r\n"
                + "\tShow(VarToStr(Level), VarToArrayIndex(Level));\r\nEND\r\n";
            var unit = Unit(src);
            Assert.Empty(unit.CompilerView());
            Assert.Equal(
                new object[] { "07:05:02", 0L, "09:03:26", 5L, "lb.ci", 0L },
                Constants(unit, "Texts")
            );
            Assert.Equal(new object[] { "12.5", 12.5, "n/a", 7L, "m3", 40L }, Constants(unit, "Fields"));
            Assert.Equal(new object[] { "Steps[3]", 3L, "Level", -1L }, Constants(unit, "Names"));
        }

        [Fact]
        public void PulseCallsPulserWithTheTagsNameAndIndex()
        {
            const string src =
                "FUNCTION Pulser(STRING s, STRING c = \"\", INT i = -1)\r\nEND\r\n"
                + "FUNCTION Push(INT n)\r\n\tPulse(Steps[n]);\r\nEND\r\n";
            var unit = Unit(src);
            Assert.Empty(unit.CompilerView());
            // (the index is the function's own variable, read where the label is)
            Assert.Equal(new object[] { "Steps[n]", "" }, Constants(unit, "Push"));
            var code = FunctionGen.Function(unit, _tags, unit.Public["push"]);
            Assert.Equal(3, code.Code.Ins.Count(i => i.Op == Op.LoadStack));
        }

        [Fact]
        public void AnIfdefBranchSeesTheFunctionsVariables()
        {
            const string src =
                "INT FUNCTION Pick(INT n)\r\n\tINT x = IFDEF(None, 1, n);\r\n\tIFDEF(None, x = 1, x = n);\r\n"
                + "\tRETURN x;\r\nEND\r\n";
            var unit = Unit(src);
            Assert.Empty(unit.CompilerView());
            var code = FunctionGen.Function(unit, _tags, unit.Public["pick"]);
            Assert.DoesNotContain(code.Code.Ins, i => i.Op == Op.Load);
            // (its statement has the line of the label)
            Assert.Equal(
                new long[] { 2, 3, 4, 5 },
                code.Code.Ins.Where(i => i.Op == Op.Line).Select(i => (long)i.L)
            );
        }

        /// <summary>The value IFDEF("tag", 1, 0) gives.</summary>
        private static long IsDefined(CompileUnit unit, string tag)
        {
            var node = unit.CompileField("IFDEF(\"" + tag + "\", 1, 0)", "expression", "LbProj").Node;
            var code = FunctionGen.PageField(unit, _tags, node, PageFieldKind.Expression);
            return code.Code.Ins.Single(i => i.Op == Op.Const).L;
        }

        [Fact]
        public void AnEquipmentReferenceIsDefinedWhenAVariableTagHasTheItem()
        {
            var unit = Unit("FUNCTION F()\r\nEND\r\n");
            Assert.Equal(1, IsDefined(unit, "Line1.Pump.Run"));
            Assert.Equal(1, IsDefined(unit, "Level"));
            // the reference itself, nothing after it
            Assert.Equal(0, IsDefined(unit, "line1.pump.run.Field"));
            Assert.Equal(0, IsDefined(unit, "Line1.Pump.Trip.Active"));
            Assert.Equal(0, IsDefined(unit, "Level.V"));
            Assert.Equal(0, IsDefined(unit, "Line1.Pump.Speed"));
            Assert.Equal(0, IsDefined(unit, "Line1.Pump.Flow"));
            Assert.Equal(0, IsDefined(unit, "Line1.Pump"));
            Assert.Equal(0, IsDefined(unit, "Line2.Pump.Run"));
        }

        [Fact]
        public void ADisplayedTagThatIsNotDefinedHasNoFormat()
        {
            var unit = Unit("FUNCTION F()\r\nEND\r\n");
            int Formats(string text) =>
                FunctionGen
                    .PageField(
                        unit,
                        _tags,
                        unit.CompileField(text, "expression", "LbProj").Node,
                        PageFieldKind.Display
                    )
                    .Code.Ins.Count(i => i.Op == Op.StringFmt);
            Assert.Equal(1, Formats("Line1.Pump.Run"));
            Assert.Equal(0, Formats("Line1.Pump.Speed"));
        }

        [Fact]
        public void ACallOfALabelIsCompiledWhereItIsRun()
        {
            string dir = CodegenReloadTests.NewProject(
                ("a.ci", CodegenReloadTests.A),
                ("b.ci", CodegenReloadTests.B)
            );
            try
            {
                Table(
                    Path.Combine(dir, "labels.dbf"),
                    new[] { "NAME", "EXPR" },
                    Labels.Select(l => new[] { l.Item1, l.Item2 })
                );
                using var sim = new CicodeSim.Sim.Simulation(
                    new CicodeSim.Sim.SimulationOptions
                    {
                        ProjectDir = dir,
                        Compile = CicodeSim.Sim.CodeSource.All,
                        StartAlarms = false,
                    }
                );
                sim.Start();
                var answers =
                    new System.Collections.Concurrent.BlockingCollection<CicodeSim.Sim.CallOutcome>();
                sim.Invoke(() => sim.StartCall("IfDef(\"None\", 1, 3 + 4)", answers.Add));
                Assert.True(answers.TryTake(out var o, 15000));
                Assert.Equal(("stop", "7"), (o!.State, o.Result));
            }
            finally
            {
                CodegenReloadTests.Drop(dir);
            }
        }

        [Fact]
        public void AMissingTagOrFieldIsAnError()
        {
            const string head = "REAL FUNCTION Bad()\r\n\tRETURN ";
            const string tail = ";\r\nEND\r\n";
            Assert.Equal(new[] { "E2001" }, Errors(head + "GetVar(None, ENG_FULL)" + tail));
            Assert.Equal(new[] { "E2005" }, Errors(head + "GetVar(Level, NOFIELD)" + tail));
            // the compiler has no database and field names to give
            Assert.NotEmpty(Errors(head + "__DB__" + tail));
            Assert.NotEmpty(Errors(head + "__FIELD__" + tail));
        }
    }
}
