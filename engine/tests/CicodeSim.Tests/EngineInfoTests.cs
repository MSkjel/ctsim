using System;
using System.IO;
using System.Linq;
using CicodeSim.Host;
using CicodeSim.Tests.World;
using CicodeSim.Values;
using Xunit;

namespace CicodeSim.Tests
{
    [Collection("Console")]
    public class EngineInfoTests
    {
        [Fact]
        public void HasAName() => Assert.Equal("cicode-sim", EngineInfo.Name);

        /// <summary>The engine folder these tests were built from.</summary>
        private static string Engine()
        {
            string? d = AppContext.BaseDirectory;
            while (d != null && !File.Exists(Path.Combine(d, "CicodeSim.sln")))
                d = Path.GetDirectoryName(d);
            return d ?? throw new InvalidOperationException("no engine folder above the tests");
        }

        [Fact]
        public void ABuildKnowsWhichOfItsFilesChanged()
        {
            using (var dir = new TempDir())
            {
                string from = Engine(),
                    to = Path.Combine(dir.Path, "engine");
                foreach (string f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
                {
                    string rel = f.Substring(from.Length + 1);
                    if (rel.StartsWith("tests") || rel.Contains("\\bin\\") || rel.Contains("\\obj\\"))
                        continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(to, rel))!);
                    File.Copy(f, Path.Combine(to, rel));
                }
                Directory.CreateDirectory(Path.Combine(dir.Path, "data"));
                File.Copy(
                    Path.Combine(from, "..", "data", "builtins_table.json"),
                    Path.Combine(dir.Path, "data", "builtins_table.json")
                );
                Assert.Empty(SourceState.Changed(to));

                // its time does not count, its text does; files that came and went
                File.SetLastWriteTimeUtc(
                    Path.Combine(to, "src", "ctsim", "Program.cs"),
                    DateTime.UtcNow.AddDays(1)
                );
                File.AppendAllText(Path.Combine(to, "src", "ctsim", "ServeCommand.cs"), "// changed\n");
                File.WriteAllText(Path.Combine(to, "src", "CicodeSim.Engine", "New.cs"), "");
                File.Delete(Path.Combine(to, "src", "CicodeSim.Engine", "EngineInfo.cs"));
                Directory.CreateDirectory(Path.Combine(to, "src", "ctsim", "obj"));
                File.WriteAllText(Path.Combine(to, "src", "ctsim", "obj", "Made.cs"), "");
                string[] want =
                {
                    "src/CicodeSim.Engine/EngineInfo.cs",
                    "src/CicodeSim.Engine/New.cs",
                    "src/ctsim/ServeCommand.cs",
                };
                Assert.Equal(want, SourceState.Changed(to));

                // the command
                var was = Console.Out;
                var text = new StringWriter();
                Console.SetOut(text);
                int code;
                try
                {
                    code = Program.Version(new[] { "--version", "--json", "--source", to });
                }
                finally
                {
                    Console.SetOut(was);
                }
                Assert.Equal(0, code);
                var v = JsonValue.Parse(text.ToString());
                Assert.False(v["current"].Bool);
                Assert.Equal(want, v["changed"].Items.Select(x => x.Str));
            }
        }
    }
}
