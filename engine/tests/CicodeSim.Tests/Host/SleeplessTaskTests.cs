using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using CicodeSim.Sim;
using CicodeSim.Tests.Compiler;
using CicodeSim.Tests.World;
using CicodeSim.Vm;
using CicodeSim.World;
using Xunit;
using static CicodeSim.Tests.World.WorldFixture;

namespace CicodeSim.Tests.Host
{
    /// <summary>Tasks that never sleep: simulated time keeps the speed it was asked for, a loop that
    /// only polls costs next to nothing and still sees every 10 ms, and a calculation keeps the
    /// processor.</summary>
    [Collection("ctsim server")]
    public sealed class SleeplessTaskTests : IDisposable
    {
        private const string Code =
            "INT gRuns = 0;\r\nINT gDue = 0;\r\nINT gCount = 0;\r\nINT gFlag = 0;\r\nINT gSeen = 0;\r\nINT gTicks = 0;\r\n"
            // work every 25 ms, polled for without a Sleep, through a function and an inner loop
            + "INT FUNCTION Due(INT nAt)\r\n\tINT i;\r\n\tFOR i = 0 TO 3 DO\r\n\t\tIF SysTime() >= nAt THEN RETURN 1; END\r\n\tEND\r\n\tRETURN 0;\r\nEND\r\n"
            + "FUNCTION Poller()\r\n\tgDue = SysTime();\r\n\tWHILE 1 DO\r\n\t\tIF Due(gDue) THEN\r\n\t\t\tgRuns = gRuns + 1;\r\n\t\t\tgDue = SysTime() + 25;\r\n\t\tEND\r\n\tEND\r\nEND\r\n"
            + "FUNCTION Watcher()\r\n\tWHILE 1 DO\r\n\t\tIF gFlag <> gSeen THEN gSeen = gFlag; END\r\n\tEND\r\nEND\r\n"
            + "FUNCTION Setter()\r\n\tINT t;\r\n\tWHILE 1 DO\r\n\t\tIF SysTime() <> t THEN t = SysTime(); gFlag = gFlag + 1; END\r\n\tEND\r\nEND\r\n"
            + "FUNCTION Counter()\r\n\tWHILE 1 DO\r\n\t\tgCount = gCount + 1;\r\n\tEND\r\nEND\r\n"
            + "INT FUNCTION Sum(INT n)\r\n\tINT i;\r\n\tINT s = 0;\r\n\tFOR i = 1 TO n DO\r\n\t\ts = (s + i) MOD 10007;\r\n\tEND\r\n\tRETURN s;\r\nEND\r\n"
            + "FUNCTION Ticker()\r\n\tWHILE 1 DO\r\n\t\tgTicks = gTicks + 1;\r\n\t\tSleepMS(10);\r\n\tEND\r\nEND\r\n";

        private readonly string _dir = CodegenReloadTests.NewProject(("a.ci", Code));

        public void Dispose() => CodegenReloadTests.Drop(_dir);

        private static CicodeTask Spawn(Simulation sim, string fn) =>
            sim.Invoke(() => sim.Scheduler.Spawn(fn, name: fn));

        private static long Var(Simulation sim, string name) =>
            sim.Invoke(() => sim.Vm.Variable(name)!.Get(0, out _).I);

        [ProjectFact]
        public void ALoopThatPollsRunsWhenTimeMovesAndOnlyThen()
        {
            using (var sim = SimTestUtil.Start(_dir))
            {
                Spawn(sim, "Poller");
                long moved = sim.Invoke(() => sim.StepClock(5000));
                Assert.Equal(5000, moved);
                // looked every 10 ms: work due after 25 ms runs after 30
                Assert.InRange(Var(sim, "gRuns"), 165, 168);
                long slices = sim.Invoke(() => sim.Scheduler.All.Single().Slices);
                Assert.InRange(slices, 1, 1200); // (hundreds of thousands when it runs all the time)
                Assert.Equal(1, sim.Invoke(() => sim.Scheduler.Parked));
                // the same again gives the same: no real time in it
                long before = Var(sim, "gRuns");
                sim.Invoke(() => sim.StepClock(3000));
                Assert.Equal(100, Var(sim, "gRuns") - before);
            }
        }

        [ProjectFact]
        public void AParkedLoopSeesWhatOtherCodeChanges()
        {
            using (var sim = SimTestUtil.Start(_dir))
            {
                Spawn(sim, "Watcher");
                SimTestUtil.Until(sim, () => sim.Scheduler.Parked == 1);
                // the clock stands still
                Spawn(sim, "Poller");
                sim.Invoke(() =>
                {
                    sim.Vm.Variable("gFlag")!.Set(0, CicodeSim.Values.Value.Long(7));
                });
                SimTestUtil.Until(sim, () => sim.Vm.Variable("gSeen")!.Get(0, out _).I == 7);
                SimTestUtil.Until(sim, () => sim.Scheduler.Parked == 2);
            }
        }

        [ProjectFact]
        public void ALoopThatWritesWhatATagAlreadyHoldsOnlyPolls()
        {
            WriteDbf(
                Path.Combine(_dir, "variable.dbf"),
                Variable,
                new[]
                {
                    WorldFixture.Var("Run_Flag", "INT"),
                    WorldFixture.Var("Last_Text", "STRING"),
                    WorldFixture.Var("Turns", "INT"),
                }
            );
            File.WriteAllText(
                Path.Combine(_dir, "b.ci"),
                "FUNCTION Writer()\r\n\tINT t;\r\n\tErrSet(1);\r\n\tWHILE (1) DO\r\n\t\tt = SysTime();\r\n"
                    + "\t\tIF EquipGetProperty(\"None.Such\", \"State\", 1) = \"\" THEN Last_Text = \"off\"; END\r\n"
                    + "\t\tIF Run_Flag THEN Turns = Turns + 1; SleepMS(10); END\r\n\tEND\r\nEND\r\n"
            );
            using (var sim = SimTestUtil.Start(_dir, compile: CicodeSim.Sim.CodeSource.All))
            {
                sim.Invoke(() => sim.Pages.EnsureAnimator()); // (the tags as they are once a page shows)
                Spawn(sim, "Writer");
                SimTestUtil.Until(sim, () => sim.Scheduler.Parked == 1);
                sim.Invoke(() => sim.StepClock(2000));
                Assert.InRange(sim.Invoke(() => sim.Scheduler.All.Single().Slices), 1, 500);
                Assert.Equal("off", sim.Invoke(() => sim.World.Tags.Get("Last_Text").S));
                sim.Invoke(() => sim.World.Tags.Set("Run_Flag", 1L));
                sim.Invoke(() => sim.StepClock(1000));
                Assert.InRange(sim.Invoke(() => sim.World.Tags.Get("Turns").I), 95, 101);
            }
        }

        [ProjectFact]
        public void AParkedLoopSeesTheValueOfARefusedWrite()
        {
            WriteDbf(
                Path.Combine(_dir, "variable.dbf"),
                Variable,
                new[] { WorldFixture.Var("Level", "INT", ("eng_zero", "0"), ("eng_full", "100")) }
            );
            File.WriteAllText(
                Path.Combine(_dir, "b.ci"),
                "INT gHigh = 0;\r\nFUNCTION LevelWatcher()\r\n\tWHILE 1 DO\r\n\t\tIF Level > 100 AND NOT gHigh THEN gHigh = 1; END\r\n\tEND\r\nEND\r\n"
                    + "FUNCTION LevelWriter()\r\n\tINT t = SysTime();\r\n\tWHILE 1 DO\r\n"
                    + "\t\tIF SysTime() <> t THEN t = SysTime(); Level = 150; END\r\n\tEND\r\nEND\r\n"
            );
            foreach (bool writerFirst in new[] { false, true })
                using (var sim = SimTestUtil.Start(_dir, compile: CicodeSim.Sim.CodeSource.All))
                {
                    sim.Invoke(() => sim.Pages.EnsureAnimator()); // (the tags as they are once a page shows)
                    Spawn(sim, writerFirst ? "LevelWriter" : "LevelWatcher");
                    Spawn(sim, writerFirst ? "LevelWatcher" : "LevelWriter");
                    SimTestUtil.Until(sim, () => sim.Scheduler.Parked == 2);
                    sim.Invoke(() => sim.StepClock(10));
                    // the clock stands still again, before the write comes back (a question to the
                    // simulation wakes every loop: one only, at the end)
                    Thread.Sleep(300);
                    Assert.True(Var(sim, "gHigh") == 1, "writer first: " + writerFirst);
                    Assert.InRange(sim.Invoke(() => sim.World.Tags.Get("Level").D), 0, 100);
                }
        }

        [ProjectFact]
        public void AParkedLoopSeesWhatAnotherChangedBeforeItWasParkedToo()
        {
            using (var sim = SimTestUtil.Start(_dir))
            {
                Spawn(sim, "Watcher");
                Spawn(sim, "Setter");
                SimTestUtil.Until(sim, () => sim.Scheduler.Parked == 2);
                sim.Invoke(() => sim.StepClock(1000));
                // the clock stands still again
                SimTestUtil.Until(sim, () =>
                    sim.Vm.Variable("gSeen")!.Get(0, out _).I == sim.Vm.Variable("gFlag")!.Get(0, out _).I
                );
                Assert.InRange(Var(sim, "gFlag"), 100, 103);
            }
        }

        [ProjectFact]
        public void TheAskedSpeedIsReachedWithEveryKindOfLoop()
        {
            using (var sim = SimTestUtil.Start(_dir))
            {
                Spawn(sim, "Poller");
                Spawn(sim, "Counter");
                Spawn(sim, "Ticker"); // (a wake-up every 10 ms simulated)
                foreach (double speed in new[] { 1.0, 10.0, 60.0 })
                {
                    long runs = 0,
                        ticks = 0,
                        ms = 0;
                    sim.Invoke(() =>
                    {
                        sim.SetSpeed(speed);
                        sim.SetClockMode("run");
                        runs = sim.Vm.Variable("gRuns")!.Get(0, out _).I;
                        ticks = sim.Vm.Variable("gTicks")!.Get(0, out _).I;
                        ms = sim.World.Clock.NowMs;
                    });
                    var sw = Stopwatch.StartNew();
                    Thread.Sleep(4000);
                    sim.Invoke(() =>
                    {
                        double real = sw.Elapsed.TotalSeconds,
                            simulated = (sim.World.Clock.NowMs - ms) / 1000.0;
                        Assert.InRange(simulated / real / speed, 0.95, 1.05);
                        Assert.InRange(sim.ClockState()["reachedSpeed"].Double / speed, 0.9, 1.1);
                        double perSecond = (sim.Vm.Variable("gRuns")!.Get(0, out _).I - runs) / simulated;
                        Assert.InRange(perSecond, 28, 41);
                        perSecond = (sim.Vm.Variable("gTicks")!.Get(0, out _).I - ticks) / simulated;
                        Assert.InRange(perSecond, 95, 101);
                        sim.SetClockMode("pause");
                        Assert.True(sim.ClockState()["reachedSpeed"].IsNull);
                    });
                }
                Assert.True(Var(sim, "gCount") > 100_000, "the calculation starved: " + Var(sim, "gCount"));
            }
        }

        [ProjectFact]
        public void ALongCalculationIsNotSlowedByRunningTime()
        {
            using (var sim = SimTestUtil.Start(_dir))
            {
                double Time(string mode)
                {
                    sim.Invoke(() => sim.SetClockMode(mode));
                    var sw = Stopwatch.StartNew();
                    var done = new ManualResetEventSlim(false);
                    sim.Invoke(() => sim.StartCall("Sum(3000000)", _ => done.Set()));
                    Assert.True(done.Wait(60_000));
                    return sw.Elapsed.TotalSeconds;
                }
                Time("pause");
                double still = Math.Min(Time("pause"), Time("pause"));
                Spawn(sim, "Ticker");
                double running = Math.Min(Time("run"), Time("run"));
                Assert.True(
                    running < still * 1.5 + 0.1,
                    still + " s, with the clock running " + running + " s"
                );
            }
        }

        [Fact]
        public void TimeAfterALongPauseGoesOnFromWhereItWas()
        {
            double wall = 100,
                left = 0;
            var c = new SimClock(0, mode: SimClock.Run, speed: 2.0, wall: () => wall);
            c.LeftOut += s => left += s;
            wall += 3;
            c.Poll();
            Assert.Equal(6.0, c.Now());
            wall += 3600; // the computer slept
            c.Poll();
            Assert.Equal(6.0, c.Now());
            Assert.Equal(3600.0, left, 3);
            wall += 1;
            c.Poll();
            Assert.Equal(8.0, c.Now());
            // a time shorter than the limit is caught up; a pause of the clock is no gap
            wall += 9;
            c.Poll();
            Assert.Equal(26.0, c.Now());
            c.Pause();
            wall += 500;
            c.RunMode();
            wall += 1;
            c.Poll();
            Assert.Equal(28.0, c.Now());
            Assert.Equal(3600.0, left, 3);
        }
    }
}
