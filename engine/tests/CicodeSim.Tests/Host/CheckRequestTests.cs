using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CicodeSim.Host;
using CicodeSim.Sim;
using CicodeSim.Tests.World;
using CicodeSim.Values;
using Xunit;
using static CicodeSim.Tests.Host.ProtocolClient;
using static CicodeSim.Tests.World.WorldFixture;

namespace CicodeSim.Tests.Host
{
    /// <summary>ctsim/checkExpression and ctsim/checkFunctions as an editor asks them, over a
    /// project Main that includes the project Lib.</summary>
    [Collection("ctsim server")]
    public sealed class CheckRequestTests : IDisposable
    {
        private readonly TempDir _tmp = new TempDir();
        private readonly string _user;

        public CheckRequestTests()
        {
            _user = Path.Combine(_tmp.Path, "User");
            foreach (string p in new[] { "Include", "Lib", "Main" })
                Directory.CreateDirectory(Dir(p));
            WriteDbf(
                Path.Combine(_user, "MASTER.DBF"),
                Master,
                new[] { "Include", "Lib", "Main" }.Select(p => Row(("NAME", p), ("PATH", Dir(p))))
            );
            WriteDbf(
                Path.Combine(Dir("Main"), "include.dbf"),
                WorldFixture.Names,
                new[] { Row(("NAME", "Lib")) }
            );
            WriteDbf(
                Path.Combine(Dir("Include"), "labels.dbf"),
                WorldFixture.Labels,
                new[]
                {
                    Row(("NAME", "IFDEF(sTag,sTrue,sFalse)"), ("EXPR", "$9")),
                    Row(("NAME", "_BLANK_"), ("EXPR", "")),
                    Row(("NAME", "Twice(iValue)"), ("EXPR", "(iValue + iValue)")),
                }
            );
            WriteDbf(
                Path.Combine(Dir("Main"), "variable.dbf"),
                Variable,
                new[] { Var("Level", "INT"), Var("Running", "DIGITAL") }
            );
        }

        public void Dispose() => _tmp.Dispose();

        private string Dir(string project) => Path.Combine(_user, project);

        private void Write(string project, string file, string text) =>
            File.WriteAllText(Path.Combine(Dir(project), file), text);

        /// <summary>Ask a server of Main.</summary>
        private void Serve(Action<ProtocolClient> ask)
        {
            using (var sim = SimTestUtil.Start(Dir("Main"), compile: CodeSource.All))
            {
                var server = new SimServer(sim, "check-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                server.Listen(Path.Combine(_tmp.Path, "disc"));
                try
                {
                    using (var c = Connect(server.Listener!.Address))
                    {
                        c.Ok("ctsim/hello", Args(("client", "check")));
                        ask(c);
                    }
                }
                finally
                {
                    server.Dispose();
                }
            }
        }

        /// <summary>'E2024@1:8' for an error, 'tag X@2:1' for a warning.</summary>
        private static string[] Found(JsonValue body) =>
            body["errors"]
                .Items.Select(e => e["name"].Str + At(e))
                .Concat(body["warnings"].Items.Select(w => w["kind"].Str + " " + w["name"].Str + At(w)))
                .ToArray();

        private static string At(JsonValue x) => "@" + x["line"].Long + ":" + x["column"].Long;

        private static JsonValue Check(ProtocolClient c, string text, string kind, params string[] inputs) =>
            c.Ok(
                "ctsim/checkExpression",
                Args(("text", text), ("kind", kind), ("inputs", ProtocolClient.Names(inputs)))
            );

        // ------------------------------------------------------------------ the inputs of a genie
        [ProjectFact]
        public void NothingIsSaidOfTheNamesAGeniesInputsMake()
        {
            Serve(c =>
            {
                string[] Of(string text, string kind, params string[] inputs) =>
                    Found(Check(c, text, kind, inputs));
                // a number, a text or a function: not known before the genie is placed
                Assert.Empty(Of("Gp___ + \"x\"", "expression", "Gp___"));
                Assert.Empty(Of("\"Level \" + Gp___PV", "display", "Gp___PV"));
                Assert.Empty(Of("IF Gp___.Run = \"On\" THEN Level = 1; END", "command", "Gp___"));
                Assert.Empty(Of("Level = 1;\nGp___(Gp_);", "command", "Gp___", "Gp_"));
                Assert.Empty(Of("OnEvent(5, Gp___);", "command", "Gp___"));
                Assert.Empty(Of("TagRead(\"Gp___PV\")", "expression", "Gp___PV"));
                Assert.Empty(Of("IFDEF(Gp___.Gp____, , \"none\")", "display", "Gp___", "Gp____"));
                Assert.Null(Check(c, "IFDEF(Gp___, 1, 0)", "expression", "Gp___").Get("alwaysTrue"));
                // it may stand for more than one argument, or for an operator
                Assert.Empty(Of("Message(Gp____);", "command", "Gp____"));
                Assert.Empty(Of("Level Gp__ 2", "expression", "Gp__"));
            });
        }

        [ProjectFact]
        public void WhatIsWrongBesideAnInputIsSaid()
        {
            Serve(c =>
            {
                string[] Of(string text, params string[] inputs) => Found(Check(c, text, "command", inputs));
                Assert.Equal(
                    new[] { "E2024@2:36" },
                    Of("IF Gp___ THEN\n  Message(\"Level\", \"Level \" + Level, 0);\nEND", "Gp___")
                );
                // an argument beside the input's
                Assert.Equal(
                    new[] { "E2024@1:34" },
                    Of("Message(\"Level\", \"Level \" + Level, Gp_);", "Gp_")
                );
                Assert.Equal(
                    new[] { "E2031@2:1" },
                    Of("Gp___________ = 1;\nNoFunction(1);", "Gp___________")
                );
                Assert.Equal(
                    new[] { "tag NoTag@2:1" },
                    Of("Gp___________ = 1;\nNoTag = 1;", "Gp___________")
                );
                Assert.Equal(new[] { "tag NoTag@2:1" }, Of("Gp___(1);\nNoTag = 1;", "Gp___"));
                // no input: a name like any other
                Assert.Equal(new[] { "tag Gp___@1:1" }, Of("Gp___ = 1;"));
            });
        }

        // ------------------------------------------------------------------ labels
        [ProjectFact]
        public void ALabelThatStandsForNothingLeavesTheFieldEmpty()
        {
            Serve(c =>
            {
                foreach (string kind in new[] { "expression", "display", "range", "command" })
                foreach (string no in new[] { "\"\"", "_BLANK_", "IFDEF(NoOther,,_BLANK_)" })
                {
                    string text = "IFDEF(NoPump.Run,," + no + ")";
                    var r = Check(c, text, kind);
                    Assert.True(r["ok"].Bool && Found(r).Length == 0, kind + " " + text);
                }
                Assert.Empty(Found(Check(c, "IFDEF(Level,,_BLANK_)", "expression")));
                // a value is wanted beside an operator, and as an argument
                Assert.Equal(
                    new[] { "E2041@1:5" },
                    Found(Check(c, "1 + IFDEF(NoTag,,_BLANK_)", "expression"))
                );
                Assert.NotEmpty(Found(Check(c, "IntToStr(IFDEF(NoTag,,_BLANK_))", "display")));
            });
        }

        // ------------------------------------------------------------------ CiVBA
        [ProjectFact]
        public void ACiVbaFieldIsMarkedAsNotChecked()
        {
            Serve(c =>
            {
                foreach (string kind in new[] { "command", "expression", "display" })
                {
                    // (text that Cicode cannot read)
                    var r = Check(c, "CiVBA\r\n' it's \"half\r\nPump_AN1.Value = NoTag & \"a^b\"", kind);
                    Assert.True(r["ok"].Bool, kind);
                    Assert.Empty(Found(r));
                    Assert.True(r["vba"].Bool);
                }
                Assert.Null(Check(c, "Level = 1;", "command").Get("vba"));
                Assert.NotEmpty(Found(Check(c, "Level = 1; CiVBA", "command")));
            });
        }

        // ------------------------------------------------------------------ the project's Cicode
        private static JsonValue CheckCode(ProtocolClient c, string project) =>
            c.Ok("ctsim/checkFunctions", Args(("project", project)));

        [ProjectFact]
        public void ATagTheProjectLacksIsFoundInItsCicode()
        {
            Write(
                "Main",
                "a.ci",
                "INT giCount;\r\n"
                    + "INT FUNCTION Fill(INT iBy)\r\n"
                    + "\tINT iNow = Level;\r\n"
                    + "\tNoTag = iBy + NoTag;\r\n"
                    + "\tTagWrite(\"NoTag\", iNow);\r\n"
                    + "\tNoPump.Run = giCount;\r\n"
                    + "\tRETURN Twice(NoTwice);\r\n"
                    + "END\r\n"
                    + "FUNCTION Guarded()\r\n"
                    + "\tIF TagInfo(\"Spare\", 0) <> \"\" THEN\r\n"
                    + "\t\tSpare = 1;\r\n"
                    + "\tEND\r\n"
                    + "END\r\n"
            );
            Write("Lib", "lib.ci", "FUNCTION LibF()\r\n\tLibNoTag = 1;\r\nEND\r\n");
            Serve(c =>
            {
                var r = CheckCode(c, "Main");
                Assert.Equal(
                    new[]
                    {
                        "tag NoTag@4:2",
                        "tag NoTag@4:16",
                        "tag NoTag@5:11",
                        "tag NoPump.Run@6:2",
                        "tag NoTwice@7:9",
                    },
                    Found(r)
                );
                var w = r["warnings"].Items[0];
                Assert.Equal(
                    ("Fill", "Main", "a.ci"),
                    (w["function"].Str, w["project"].Str, Path.GetFileName(w["file"].Str))
                );
                Assert.StartsWith("the project does not define the tag NoTag", w["message"].Str);
                Assert.Equal(new[] { "tag LibNoTag@2:2" }, Found(CheckCode(c, "Lib")));
            });
        }

        private const string LibCode =
            "GLOBAL STRING gsLib = \"a\";\r\n"
            + "STRING FUNCTION LibName(INT i)\r\n\tRETURN IntToStr(i);\r\nEND\r\n"
            + "{0}"
            + "STRING FUNCTION LibLast(INT i)\r\n\tRETURN IntToStr(i);\r\nEND\r\n"
            + "GLOBAL STRING gsLast = \"b\";\r\n";

        private static string? Included(JsonValue r) =>
            r.Get("included") is JsonValue e
                ? e["project"].Str + " " + Path.GetFileName(e["file"].Str) + " " + e["name"].Str + At(e)
                : null;

        [ProjectFact]
        public void AnIncludedProjectsErrorDoesNotHideTheProjects()
        {
            Broken("FUNCTION LibBad()\r\n\tBeep(1 + );\r\nEND\r\n", "E2041@6:11"); // in a body
            Broken("FUNCTION LibBad()\r\n\tNoLibF();\r\nEND\r\n", "E2031@6:2");
            Broken("INT FUNCTION LibName()\r\n\tRETURN 1;\r\nEND\r\n", "E2021@5:14"); // declared twice
            Broken("FUNCTION LibBad()\r\n\tIF 1 THEN Beep(1);\r\nEND\r\n", "E2076@8:8"); // an END too few
            Broken("/* not closed\r\n", "E2056@10:1");
        }

        private void Broken(string broken, string error)
        {
            Write("Lib", "lib.ci", string.Format(LibCode, broken));
            Write(
                "Main",
                "a.ci",
                "FUNCTION Good()\r\n"
                    + "\tSTRING s = LibName(1) + gsLib + LibLast(2) + gsLast;\r\n"
                    + "\tMessage(\"Lib\", s, 0);\r\n"
                    + "END\r\n"
                    + "FUNCTION Bad()\r\n"
                    + "\tNoTag = 1;\r\n"
                    + "\tNoFunction(1);\r\n"
                    + "END\r\n"
            );
            Serve(c =>
            {
                var r = CheckCode(c, "Main");
                Assert.Equal(new[] { "E2031@7:2", "tag NoTag@6:2" }, Found(r));
                Assert.Equal("Main", r["errors"].Items[0]["project"].Str);
                Assert.Equal("Lib lib.ci " + error, Included(r));
                // the project itself, and those that include it
                r = CheckCode(c, "Lib");
                Assert.Equal(error, Found(r)[0]);
                Assert.Null(Included(r));
            });
        }

        [ProjectFact]
        public void AnIncludedProjectThatCompilesHasNoError()
        {
            Write("Lib", "lib.ci", string.Format(LibCode, ""));
            Write("Main", "a.ci", "FUNCTION Bad()\r\n\tNoFunction(1);\r\nEND\r\n");
            Serve(c =>
            {
                Assert.Null(Included(CheckCode(c, "Main")));
                var r = CheckCode(c, "Lib");
                Assert.Empty(Found(r));
                Assert.Null(Included(r));
            });
        }
    }
}
