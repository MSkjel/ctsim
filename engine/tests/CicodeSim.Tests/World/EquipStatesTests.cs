using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CicodeSim.World;
using Xunit;
using WorldT = CicodeSim.World.World;

namespace CicodeSim.Tests.World
{
    /// <summary>The report server's equipment states: entry and repeat actions, EquipSetProperty's
    /// rules, and the equipment below one in MODE 2.</summary>
    [Collection("World")]
    public sealed class EquipStatesTests : IDisposable
    {
        private readonly TempDir _tmp = new TempDir();
        private readonly WorldT _w;
        private readonly EquipStates _s;
        private readonly List<string> _ran = new List<string>();

        public EquipStatesTests()
        {
            string root = WorldFixture.MakeInstall(_tmp.Path);
            string main = Path.Combine(_tmp.Path, "inst", "User", "Main");
            WorldFixture.WriteDbf(
                Path.Combine(main, "equip.dbf"),
                Fields("NAME", "CLUSTER", "TYPE", "SCHEDULED", "DEFSTATE"),
                new[]
                {
                    WorldFixture.Row(("NAME", "Line"), ("SCHEDULED", "TRUE"), ("DEFSTATE", "Idle")),
                    WorldFixture.Row(("NAME", "Line.Pump"), ("SCHEDULED", "TRUE"), ("DEFSTATE", "Idle")),
                    WorldFixture.Row(("NAME", "Line.Fan"), ("SCHEDULED", "TRUE"), ("DEFSTATE", "Low")),
                    WorldFixture.Row(("NAME", "Line.Lamp")),
                }
            );
            Dictionary<string, string> State(
                string e,
                string n,
                string dr = "",
                string delay = "",
                string rep = "",
                string per = ""
            ) =>
                WorldFixture.Row(
                    ("EQUIPMENT", e),
                    ("NAME", n),
                    ("DRMODE", dr),
                    ("ENTRY", n + dr),
                    ("DELAY", delay),
                    ("REPEAT", rep),
                    ("PERIOD", per)
                );
            WorldFixture.WriteDbf(
                Path.Combine(main, "eqstate.dbf"),
                Fields("NAME", "CLUSTER", "EQUIPMENT", "ENTRY", "DELAY", "REPEAT", "PERIOD", "DRMODE"),
                new[]
                {
                    State("Line", "Idle", delay: "0:00:02", rep: "again", per: "0:00:03"),
                    State("Line", "Run"),
                    State("Line", "Run", "2"),
                    State("Line.Pump", "Idle"),
                    State("Line.Pump", "Run"),
                    State("Line.Fan", "Low"),
                }
            );
            WorldT.ClearCaches();
            _w = new WorldT(root, start: WorldFixture.DefaultStart);
            _s = _w.Equipment.States;
            _s.Run = (e, action) => _ran.Add(e.Name + " " + action);
        }

        public void Dispose() => _tmp.Dispose();

        private static (string, int)[] Fields(params string[] names) => names.Select(n => (n, 40)).ToArray();

        private int Set(string e, string field, string value) => _s.Set(_w.Equipment.Get(e)!, field, value);

        private string All(string e)
        {
            var d = _w.Equipment.Get(e)!;
            return string.Join(",", new[] { "MODE", "STATE", "DRMODE" }.Select(f => _s.Get(d, f) ?? "-"));
        }

        /// <summary>One look at the time; what it ran.</summary>
        private string[] At(double t)
        {
            _ran.Clear();
            _s.Pass(t);
            return _ran.ToArray();
        }

        [Fact]
        public void AStateRunsItsEntryAfterItsDelayThenRepeats()
        {
            Assert.Equal(new[] { "Line.Pump Idle", "Line.Fan Low" }, At(0)); // no delay: at the first look
            Assert.Empty(At(1));
            Assert.Equal(new[] { "Line Idle" }, At(2));
            Assert.Equal(new[] { "Line again" }, At(3)); // the period counts from the state's start
            Assert.Empty(At(5));
            Assert.Equal(new[] { "Line again" }, At(6));
        }

        [Fact]
        public void TheEquipmentBelowFollowsAStateThatWasSet()
        {
            At(0);
            Assert.Equal(("0,Idle,0", "0,Idle,0"), (All("Line"), All("Line.Pump")));
            Assert.Equal(0, Set("Line", "MODE", "2"));
            Assert.Equal(("2,Idle,0", "1,Idle,0"), (All("Line"), All("Line.Pump")));
            Assert.Equal(0, Set("Line", "STATE", "Run"));
            Assert.Equal(("2,Run,0", "1,Run,0"), (All("Line"), All("Line.Pump")));
            Assert.Equal("1,Low,0", All("Line.Fan")); // it has no such state
            Assert.Equal(new[] { "Line Run", "Line.Pump Run" }, At(1));
            Assert.Equal(0, Set("Line", "DRMODE", "3"));
            Assert.Equal(("2,Run,3", "1,Run,3"), (All("Line"), All("Line.Pump")));
            Assert.Equal(new[] { "Line Run2" }, At(2)); // the row of the nearest level at or below it
            Assert.Equal(0, Set("Line", "MODE", "0"));
            Assert.Equal(("0,Idle,3", "0,Idle,3"), (All("Line"), All("Line.Pump")));
            Assert.Equal(new[] { "Line.Pump Idle" }, At(3)); // the line's own waits its delay again
            Assert.Equal(new[] { "Line Idle" }, At(5));
        }

        [Fact]
        public void EquipSetPropertyRefusesWhatTheServerDoes()
        {
            Assert.Equal(274, Set("Line", "STATE", "Run")); // not in MODE 2
            foreach (string mode in new[] { "", "1", "3", "2x" })
                Assert.Equal(274, Set("Line", "MODE", mode));
            foreach (string level in new[] { "", "-1", "x" })
                Assert.Equal(274, Set("Line", "DRMODE", level));
            Assert.Equal(0, Set("Line", "MODE", " 2"));
            Assert.Equal(289, Set("Line", "STATE", "Nope"));
            Assert.Equal(289, Set("Line.Lamp", "MODE", "2")); // not scheduled
            Assert.Equal("-,-,-", All("Line.Lamp"));
        }
    }
}
