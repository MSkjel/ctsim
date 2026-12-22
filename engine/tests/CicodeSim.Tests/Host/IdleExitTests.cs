using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using CicodeSim.Host;
using CicodeSim.Tests.Compiler;
using CicodeSim.Values;
using Xunit;
using static CicodeSim.Tests.Host.ProtocolClient;

namespace CicodeSim.Tests.Host
{
    /// <summary>serve --exit-when-idle and --private: a server nobody uses any more ends by itself,
    /// and one that is private serves only the process that started it.</summary>
    [Collection("ctsim server")]
    public sealed class IdleExitTests : IDisposable
    {
        private readonly string _dir = CodegenReloadTests.NewProject(("a.ci", CodegenReloadTests.A));

        public void Dispose() => CodegenReloadTests.Drop(_dir);

        private string Arguments(string idle) =>
            "serve --project "
            + ServerProcess.Quote(_dir)
            + " --discovery "
            + ServerProcess.Quote(Path.Combine(_dir, "disc"))
            + " --exit-when-idle "
            + idle;

        [ProjectFact]
        public void AServerNobodyConnectsToEnds()
        {
            using (var s = new ServerProcess(Arguments("1")))
            {
                Assert.True(s.WaitExit(15000), "the idle server still runs");
                Assert.Equal(0, s.Process.ExitCode);
                Assert.Empty(Directory.GetFiles(Path.Combine(_dir, "disc")));
            }
        }

        [ProjectFact]
        public void AConnectedClientKeepsItAndItEndsAfterTheLastOne()
        {
            using (var s = new ServerProcess(Arguments("2")))
            {
                using (var c = Connect(s.Pipe))
                {
                    c.Ok("ctsim/hello", Args(("client", "idle")));
                    Thread.Sleep(4000);
                    c.Ok("ctsim/hello", Args(("client", "idle")));
                }
                Assert.True(s.WaitExit(15000), "the idle server still runs");
            }
        }

        /// <summary>A server started by a cmd.exe of its own: another process than this one.</summary>
        private static Process UnderCmd(string arguments, out JsonValue ready)
        {
            var psi = new ProcessStartInfo(
                "cmd.exe",
                "/d /s /c \"\"" + ServerProcess.Exe + "\" " + arguments + " & pause\""
            )
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardInput = true,
                CreateNoWindow = true,
            };
            var cmd = Process.Start(psi)!;
            ready = JsonValue.Parse(cmd.StandardOutput.ReadLine()!);
            return cmd;
        }

        [ProjectFact]
        public void ItEndsWhenTheProcessThatStartedItIsGone()
        {
            using (var cmd = UnderCmd(Arguments("600"), out var ready))
            using (var server = Process.GetProcessById((int)ready["pid"].Long))
                try
                {
                    // a client of another program keeps it until it leaves
                    using (var c = Connect(ready["pipe"].Str))
                    {
                        c.Ok("ctsim/hello", Args(("client", "other")));
                        cmd.Kill();
                        Assert.False(server.WaitForExit(3000), "a connected client was cut off");
                    }
                    Assert.True(server.WaitForExit(15000), "the server outlived its parent");
                }
                finally
                {
                    if (!server.HasExited)
                        server.Kill();
                }
        }

        private string Private =>
            "serve --private --project "
            + ServerProcess.Quote(_dir)
            + " --discovery "
            + ServerProcess.Quote(Path.Combine(_dir, "disc"));

        private int Listed() =>
            Discovery.List(Path.Combine(_dir, "disc")).Count;

        [ProjectFact]
        public void APrivateServerIsNotListedAndServesItsStarter()
        {
            using (var s = new ServerProcess(Private + " --exit-when-idle 2"))
            {
                Assert.Equal("", s.Ready["discovery"].Str);
                Assert.Equal(0, Listed());
                using (var c = Connect(s.Pipe))
                using (var second = Connect(s.Pipe))
                {
                    c.Ok("ctsim/hello", Args(("client", "starter")));
                    second.Ok("ctsim/hello", Args(("client", "starter too")));
                }
                Assert.True(s.WaitExit(15000), "the idle server still runs");
            }
        }

        [ProjectFact]
        public void APrivateServerRefusesOtherProgramsAndEndsWithItsStarter()
        {
            using (var cmd = UnderCmd(Private, out var ready))
            using (var server = Process.GetProcessById((int)ready["pid"].Long))
                try
                {
                    // this process did not start it: the connection is closed unanswered
                    using (var pipe = Listener.Connect(Listener.Pipe, ready["pipe"].Str))
                    {
                        var read = pipe.ReadAsync(new byte[1], 0, 1);
                        bool ended;
                        try
                        {
                            ended = read.Wait(10000) && read.Result == 0;
                        }
                        catch (AggregateException e) when (e.InnerException is IOException)
                        {
                            ended = true;
                        }
                        Assert.True(ended, "another program was let in");
                    }
                    Assert.False(server.HasExited);
                    cmd.Kill();
                    Assert.True(server.WaitForExit(15000), "the server outlived its parent");
                }
                finally
                {
                    if (!server.HasExited)
                        server.Kill();
                }
        }

        [ProjectFact]
        public void TheTimeMustBeSeconds()
        {
            foreach (string bad in new[] { "0", "-1", "soon", "NaN" })
            {
                var psi = new ProcessStartInfo(ServerProcess.Exe, Arguments(bad))
                {
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                };
                using (var p = Process.Start(psi)!)
                {
                    string err = p.StandardError.ReadToEnd();
                    Assert.True(p.WaitForExit(15000));
                    Assert.Equal(2, p.ExitCode);
                    Assert.Contains("--exit-when-idle takes seconds above 0: " + bad, err);
                }
            }
        }
    }
}
