using System.Collections.Generic;
using System.Linq;
using CicodeSim.Compiler.Semantics;
using CicodeSim.Compiler.Syntax;
using Xunit;

namespace CicodeSim.Tests.Compiler
{
    /// <summary>NameArgs: the string literals of a field that reach a built-in's page or tag
    /// argument, directly or through the functions that pass their parameter on.</summary>
    public class NameArgsTests
    {
        private static Func0Row Row(string name, string op, string type, string argc, string optargs = "")
        {
            var d = new Dictionary<string, string>
            {
                ["NAME"] = name,
                ["OP_CODE"] = op,
                ["TYPE"] = type,
                ["ARGC"] = argc,
                ["OPTARGS"] = optargs,
            };
            return Func0Rows.ParseRow(k => d.TryGetValue(k, out string? v) ? v : "")!;
        }

        private static readonly Func0Rows Func0 = new Func0Rows(
            new List<Func0Row>
            {
                Row("_PageDisplay", "39", "INT", "(STRING,STRING)", "(,\"\")"),
                Row("TagRead", "541", "STRING", "(STRING,INT,STRING)", "(,0,\"\")"),
                Row("Ass", "539", "INT", "(INT,STRING,STRING,INT,STRING)", "(,,,,\"\")"),
                Row("StrLength", "36", "INT", "(STRING)"),
                Row("IntToStr", "29", "STRING", "(LONG)"),
                Row("GetName", "900", "INT", "(var STRING)"),
                Row("TagInfo", "901", "STRING", "(STRING,STRING)"),
                Row("ErrSet", "902", "INT", "(INT)"),
                Row("TagWrite", "903", "INT", "(STRING,STRING)"),
            }
        );

        private static NameRole Roles(string builtin, int arg) =>
            builtin == "_PageDisplay" && arg == 0 ? NameRole.Page
            : (builtin == "TagRead" || builtin == "TagInfo" || builtin == "TagWrite") && arg == 0
                ? NameRole.Tag
            : builtin == "Ass" && arg == 2 ? NameRole.Tag
            : NameRole.None;

        // Include's shapes: PageDisplay assigns its parameter only on the other branch,
        // AssWin passes its tags on through AssVarTags
        private const string Lib =
            "INT FUNCTION PageDisplay(STRING sPageName, STRING sCluster = \"\")\n"
            + "\tIF StrLength(IntToStr(0)) = 1 THEN\n\t\tRETURN _PageDisplay(sPageName, sCluster);\n"
            + "\tELSE\n\t\tsPageName = sCluster + \".\" + sPageName;\n\tEND\n\tRETURN 0;\nEND\n"
            + "FUNCTION AssVarTags(INT hWin, STRING sTag1 = \"\", STRING sTag2 = \"\")\n"
            + "\tAss(hWin, \"1\", sTag1, 0);\n\tAss(hWin, \"2\", sTag2, 0);\nEND\n"
            + "INT FUNCTION AssWin(STRING sPage, INT x = 0, STRING sTag1 = \"\", STRING sTag2 = \"\")\n"
            + "\tAssVarTags(-2, sTag1, sTag2);\n\tRETURN PageDisplay(sPage);\nEND\n"
            // the name is made before it is passed on: not followed
            + "INT FUNCTION Prefixed(STRING sPage)\n\tsPage = \"Mix_\" + sPage;\n\tRETURN _PageDisplay(sPage);\nEND\n"
            // a built-in's reference argument writes it
            + "INT FUNCTION Fetched(STRING sPage)\n\tGetName(sPage);\n\tRETURN _PageDisplay(sPage);\nEND\n"
            // a parameter of another use
            + "INT FUNCTION Length(STRING s)\n\tRETURN StrLength(s);\nEND\n"
            // what they do about a tag that is not there
            + "INT FUNCTION Has(STRING sTag)\n\tRETURN TagInfo(sTag, \"0\") <> \"\";\nEND\n"
            + "FUNCTION Careful(STRING sTag)\n"
            + "\tIF TagInfo(sTag, \"0\") <> \"\" THEN\n\t\tTagWrite(sTag, \"1\");\n\tEND\nEND\n"
            + "FUNCTION Leaves(STRING sTag)\n"
            + "\tIF StrLength(TagInfo(sTag, \"0\")) = 0 THEN\n\t\tRETURN;\n\tEND\n"
            + "\tTagWrite(sTag, \"1\");\nEND\n"
            + "STRING FUNCTION Quiet(STRING sTag)\n\tErrSet(1);\n\tRETURN TagRead(sTag);\nEND\n"
            + "FUNCTION Loud(STRING sTag)\n\tErrSet(1);\n\tErrSet(0);\n\tTagWrite(sTag, \"1\");\nEND\n"
            + "FUNCTION Both(STRING sTag)\n\tQuiet(sTag);\n\tLoud(sTag);\nEND\n"
            + "STRING FUNCTION QuietOn(STRING sTag)\n\tRETURN Quiet(sTag);\nEND\n"
            // what they do depends on another argument
            + "FUNCTION Enter(STRING sTag, STRING sType, INT iMeta = 0)\n"
            + "\tIF iMeta = 0 THEN\n\t\tIF sType = \"Set\" THEN\n\t\t\tTagWrite(sTag, \"1\");\n\t\tEND\n\tEND\nEND\n"
            + "FUNCTION EnterOn(STRING sTag, STRING sType, INT iMeta = 0)\n\tEnter(sTag, sType, iMeta);\nEND\n"
            + "FUNCTION Pick(STRING sTag, STRING sPage, INT n)\n\tSELECT CASE n\n\tCASE 1\n\t\tTagWrite(sTag, \"1\");\n"
            + "\tCASE 2\n\t\t_PageDisplay(sPage);\n\tEND SELECT\nEND\n"
            + "FUNCTION Changed(STRING sTag, INT n)\n\tn = n + 1;\n\tIF n = 1 THEN\n\t\tTagWrite(sTag, \"1\");\n\tEND\nEND\n";

        private static CompileUnit Unit(string lib = Lib)
        {
            var reg = new Registry(null);
            reg.Add(
                new SourceProject(
                    "Main",
                    null,
                    new List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>("lib.ci", lib),
                    },
                    new List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>("IFDEF(sTag,sTrue,sFalse)", "$9"),
                    },
                    new List<string>(),
                    new List<KeyValuePair<string, string>>(),
                    new Dictionary<string, int>()
                )
            );
            var (order, diags) = reg.CompileOrder("Main");
            var u = new CompileUnit(order, Func0, diags).Compile();
            Assert.DoesNotContain(u.CompilerView(), d => d.IsError);
            return u;
        }

        private static List<string> Uses(CompileUnit u, string text, string kind = "expression")
        {
            var res = u.CompileField(text, kind, "Main");
            Assert.Empty(res.Errors);
            return NameArgs
                .For(u, Roles)
                .Read(res.Node)
                .Literals.Select(x =>
                    x.Role + ":" + x.Literal.Value + "@" + res.Position(x.Literal).col + " via " + x.Primitive
                )
                .ToList();
        }

        [Fact]
        public void ALiteralIsFollowedThroughTheFunctionsThatPassItOn()
        {
            var u = Unit();
            Assert.Equal(new[] { "Page:Mix@14 via _PageDisplay" }, Uses(u, "_PageDisplay(\"Mix\")"));
            Assert.Equal(new[] { "Page:Mix@13 via _PageDisplay" }, Uses(u, "PageDisplay(\"Mix\")"));
            Assert.Equal(
                new[] { "Page:Pop@8 via _PageDisplay", "Tag:T1@18 via Ass", "Tag:T2@24 via Ass" },
                Uses(u, "AssWin(\"Pop\", 1, \"T1\", \"T2\")")
            );
            Assert.Equal(new[] { "Tag:Level@9 via TagRead" }, Uses(u, "TagRead(\"Level\") <> \"\""));
        }

        [Fact]
        public void OnlyFixedTextThatReachesTheArgumentUnchangedCounts()
        {
            var u = Unit();
            // computed, blank, made into another name, written by reference, another use
            Assert.Empty(Uses(u, "PageDisplay(\"Mi\" + \"x\")"));
            Assert.Empty(Uses(u, "PageDisplay(\"  \")"));
            Assert.Empty(Uses(u, "Prefixed(\"A\")"));
            Assert.Empty(Uses(u, "Fetched(\"A\")"));
            Assert.Empty(Uses(u, "Length(\"A\")"));
            // the cluster argument is no page
            Assert.Equal(new[] { "Page:A@13 via _PageDisplay" }, Uses(u, "PageDisplay(\"A\", \"C\")"));
        }

        [Fact]
        public void ACommandFieldGivesItsLiteralsInSourceOrder()
        {
            var u = Unit();
            Assert.Equal(
                new[] { "Tag:X@9 via TagRead", "Page:Y@27 via _PageDisplay", "Page:Z@50 via _PageDisplay" },
                Uses(u, "TagRead(\"X\"); PageDisplay(\"Y\"); IF 1 THEN AssWin(\"Z\"); END", "command")
            );
        }

        /// <summary>What a field makes of the tags No and Gone, which the project lacks.</summary>
        private static FieldNames Read(CompileUnit u, string text, string kind = "expression")
        {
            var res = u.CompileField(text, kind, "Main");
            Assert.Empty(res.Errors);
            return NameArgs.For(u, Roles).Read(res.Node, (prim, name) => name == "No" || name == "Gone");
        }

        private static string[] Faults(CompileUnit u, string text, string kind = "expression") =>
            Read(u, text, kind)
                .Literals.Where(x => x.Literal.Value != "Yes")
                .Select(x => x.Literal.Value + (x.Handled ? " handled" : ""))
                .ToArray();

        [Fact]
        public void ATagThatIsOnlyTestedForIsNoFault()
        {
            var u = Unit();
            Assert.Empty(Faults(u, "TagInfo(\"No\", \"0\") <> \"\""));
            Assert.Empty(Faults(u, "\"\" = TagInfo(\"No\", \"0\")"));
            Assert.Empty(Faults(u, "StrLength(TagInfo(\"No\", \"0\")) = 0"));
            Assert.Empty(Faults(u, "Has(\"No\")"));
            // its value is read
            Assert.Equal(new[] { "No" }, Faults(u, "TagRead(\"No\") <> \"\""));
        }

        [Fact]
        public void CodeThatDoesNotRunWithoutTheTagIsNoFault()
        {
            var u = Unit();
            Assert.Empty(
                Faults(u, "IF TagInfo(\"No\", \"0\") <> \"\" THEN TagWrite(\"No\", 1); END", "command")
            );
            Assert.Equal(
                new[] { "Gone" },
                Faults(
                    u,
                    "IF StrLength(TagInfo(\"No\", \"0\")) > 0 THEN TagWrite(\"No\", 1); "
                        + "ELSE TagWrite(\"Gone\", 1); END",
                    "command"
                )
            );
            // the function tests before it uses it
            Assert.Empty(Faults(u, "Careful(\"No\")", "command"));
            Assert.Empty(Faults(u, "Leaves(\"No\")", "command"));
            // a condition that depends on more keeps both ways
            Assert.Equal(
                new[] { "No" },
                Faults(u, "IF TagRead(\"Yes\") <> \"\" THEN TagWrite(\"No\", 1); END", "command")
            );
        }

        [Fact]
        public void ALookupWithErrorsOffIsHandled()
        {
            var u = Unit();
            Assert.Equal(new[] { "No handled" }, Faults(u, "TagInfo(\"No\", \"0\") = \"x\""));
            Assert.Equal(new[] { "No handled" }, Faults(u, "Quiet(\"No\") = \"x\""));
            Assert.Equal(new[] { "No handled" }, Faults(u, "QuietOn(\"No\") = \"x\""));
            Assert.Equal(new[] { "No" }, Faults(u, "Loud(\"No\")", "command"));
            // the worst use counts
            Assert.Equal(new[] { "No" }, Faults(u, "Both(\"No\")", "command"));
            Assert.Equal(
                new[] { "No handled", "Gone" },
                Faults(u, "ErrSet(1); TagWrite(\"No\", 1); ErrSet(0); TagWrite(\"Gone\", 1)", "command")
            );
        }

        [Fact]
        public void TheFixedArgumentsOfACallTellWhatRuns()
        {
            var u = Unit();
            Assert.Equal(new[] { "No" }, Faults(u, "Enter(\"No\", \"Set\")", "command"));
            Assert.Empty(Faults(u, "Enter(\"No\", \"Value\")", "command"));
            Assert.Empty(Faults(u, "Enter(\"No\", \"Set\", 1)", "command"));
            Assert.Empty(Faults(u, "Enter(\"No\", \"Set\", \"1\")", "command"));
            Assert.Equal(new[] { "No" }, Faults(u, "Enter(\"No\", TagRead(\"Yes\"))", "command"));
            // through another function
            Assert.Equal(new[] { "No" }, Faults(u, "EnterOn(\"No\", \"Set\", 0)", "command"));
            Assert.Empty(Faults(u, "EnterOn(\"No\", \"Value\", 0)", "command"));
            // SELECT CASE; a page as well as a tag
            Assert.Equal(new[] { "No" }, Faults(u, "Pick(\"No\", \"P\", 1)", "command"));
            Assert.Equal(new[] { "P" }, Faults(u, "Pick(\"No\", \"P\", 2)", "command"));
            Assert.Empty(Faults(u, "Pick(\"No\", \"P\", 3)", "command"));
            // a parameter that gets another value
            Assert.Equal(new[] { "No" }, Faults(u, "Changed(\"No\", 0)", "command"));
        }

        [Fact]
        public void AnExpressionThatIsAlwaysTrueIsKnown()
        {
            var u = Unit();
            Assert.True(Read(u, "1").AlwaysTrue);
            Assert.True(Read(u, "3 <> 2").AlwaysTrue);
            Assert.True(Read(u, "NOT 0").AlwaysTrue);
            Assert.True(Read(u, "StrLength(TagInfo(\"No\", \"0\")) = 0").AlwaysTrue);
            Assert.True(Read(u, "Length(\"a\") OR TagInfo(\"No\", \"0\") = \"\"").AlwaysTrue);
            Assert.False(Read(u, "0").AlwaysTrue);
            Assert.False(Read(u, "Length(\"a\")").AlwaysTrue);
            Assert.False(Read(u, "Length(\"a\") AND 1").AlwaysTrue);
            Assert.False(Read(u, "StrLength(TagInfo(\"Yes\", \"0\")) = 0").AlwaysTrue);
            // the Cicode compares text its own way
            Assert.False(Read(u, "\"a\" = \"A\"").AlwaysTrue);
        }

        [Fact]
        public void ATagNamedAsCodeIsGuardedByItsTest()
        {
            var u = Unit();
            Assert.True(Read(u, "IFDEF(\"No\", 0, 1)").AlwaysTrue);
            Assert.False(Read(u, "IFDEF(\"No\", 1, 0)").AlwaysTrue);
            const string test = "IF TagInfo(\"No\", \"0\") <> \"\" THEN No = 1; END";
            Assert.Equal(new[] { "No" }, Read(u, test, "command").Guarded.ToArray());
            // named outside of it too
            Assert.Empty(Read(u, test + " No = 2;", "command").Guarded);
        }

        [Fact]
        public void AnEditOfTheUnitIsSeen()
        {
            var u = Unit();
            Assert.Empty(Uses(u, "Length(\"A\")"));
            var edit = u.ReplaceFile(
                "lib.ci",
                Lib.Replace("RETURN StrLength(s);", "RETURN _PageDisplay(s);")
            );
            Assert.True(edit.Incremental, edit.Reason);
            Assert.Equal(new[] { "Page:A@8 via _PageDisplay" }, Uses(u, "Length(\"A\")"));
        }
    }
}
