using CicodeSim.Builtins;
using CicodeSim.Tests.World;
using CicodeSim.World;
using Xunit;

namespace CicodeSim.Tests.Builtins
{
    /// <summary>What TrnGetTable makes of the trend's samples: condensed over a longer period,
    /// stretched over a shorter one, invalid in the future; a trend of an expression.</summary>
    [Collection("World")]
    public class TrendTableTests : DataTestBase
    {
        private void Tables() =>
            Dbf(
                System.IO.Path.Combine(MainDir, "trend.dbf"),
                new[] { "NAME", "EXPR", "SAMPLEPER" },
                new[] { new[] { "TrnTemp", "Tank1_Temp", "1" }, new[] { "TrnSum", "Tank1_Temp + 1", "1" } }
            );

        /// <summary>The one row at <paramref name="t"/> seconds of simulated time.</summary>
        private static double Row(Sim s, string trend, double t, double period, int mode)
        {
            long whole = (long)System.Math.Floor(t);
            var table = Ref(CicodeSim.Values.Value.Real(-1));
            var r = Call(
                s,
                "TrnGetTable",
                trend,
                (long)s.W.Clock.StartUnix + whole,
                period,
                1,
                table,
                mode,
                (long)System.Math.Round((t - whole) * 1000),
                ""
            );
            Assert.Equal((1L, 0), (r.I, r.Error));
            return Held(table).D;
        }

        /// <summary>The tag is 5 at 0 s, 10 at 1 s ... 60 at 11 s; now = 12 s.</summary>
        private Sim Steps()
        {
            var s = MakeData(Tables);
            for (int i = 1; i <= 12; i++)
            {
                s.W.Tags.Set("Tank1_Temp", 5.0 * i);
                s.W.RunFor(1);
            }
            return s;
        }

        [Fact]
        public void ALongerPeriodCondensesItsSamples()
        {
            var s = Steps();
            // the samples of 5 .. 9 s: 30, 35, 40, 45, 50
            Assert.Equal(40.0, Row(s, "TrnTemp", 9, 5, 0), 5);
            Assert.Equal(30.0, Row(s, "TrnTemp", 9, 5, 4), 5);
            Assert.Equal(50.0, Row(s, "TrnTemp", 9, 5, 8), 5);
            Assert.Equal(50.0, Row(s, "TrnTemp", 9, 5, 12), 5);
            // the samples there are of a period that began before the trend: 5, 10, 15
            Assert.Equal(10.0, Row(s, "TrnTemp", 2, 5, 0), 5);
            // a bad sample is left out: 10 and 11 s are 55 and 60, 12 s is bad
            s.W.Tags.SetQuality("Tank1_Temp", "bad");
            s.W.RunFor(0.5);
            Assert.Equal(57.5, Row(s, "TrnTemp", 12, 3, 0), 5);
            Assert.Equal(60.0, Row(s, "TrnTemp", 12, 3, 12), 5);
        }

        [Fact]
        public void AShorterPeriodStretchesTheSamples()
        {
            var s = Steps();
            Assert.Equal(25.0, Row(s, "TrnTemp", 4.5, 0.5, 0), 5); // step: the last sample
            Assert.Equal(27.5, Row(s, "TrnTemp", 4.5, 0.5, 128), 5); // ratio
            Assert.Equal(25.0, Row(s, "TrnTemp", 4.0, 0.5, 256), 5); // raw: the sample itself ...
            Assert.Equal(2, Trends.Validity(Row(s, "TrnTemp", 4.5, 0.5, 257))); // ... else none
            Assert.Equal(0.0, Row(s, "TrnTemp", 4.5, 0.5, 256));
        }

        [Fact]
        public void TheFutureHasNoSamples()
        {
            var s = Steps();
            Assert.Equal(2, Trends.Validity(Row(s, "TrnTemp", 3612, 1, 1)));
            Assert.Equal(0.0, Row(s, "TrnTemp", 3612, 1, 0));
            Assert.Equal(2, Trends.Validity(Row(s, "TrnTemp", 3612, 60, 1)));
            // a period that reaches into the future: the samples so far (10, 11, 12 s)
            Assert.Equal((55 + 60 + 60) / 3.0, Row(s, "TrnTemp", 14, 5, 0), 5);
        }

        [Fact]
        public void AnExpressionTrendGivesItsSamples()
        {
            var s = Steps();
            var tt = TrendTags.Of(s.W);
            for (int i = 0; i <= 12; i++)
                tt.RecordSample("TrnSum", i, 100 + i, Quality.QualityGood);
            Assert.Equal(107.0, Row(s, "TrnSum", 7.5, 1, 0));
            Assert.Equal(105.5, Row(s, "TrnSum", 7, 4, 0), 9); // 104 .. 107
            Assert.Equal(104.0, Row(s, "TrnSum", 7, 4, 4));
        }

        [Fact]
        public void TheFirstTableOfAnExpressionTrendStartsItsSampling()
        {
            var s = Steps();
            var tt = TrendTags.Of(s.W);
            // nothing can run the expression: invalid, and the log says why
            Assert.Equal(2, Trends.Validity(Row(s, "TrnSum", 12, 1, 1)));
            Assert.Contains(s.Log, x => x.Contains("TrnSum") && x.Contains("not compiled"));
            s.Log.Clear();
            int asked = 0;
            tt.WantSamples = trend =>
            {
                asked++;
                tt.RecordSample(trend, s.W.Clock.Now(), 61, Quality.QualityGood);
            };
            Assert.Equal(61.0, Row(s, "TrnSum", 12, 1, 1));
            Assert.Equal(2, Trends.Validity(Row(s, "TrnSum", 11, 1, 1)));
            Assert.Equal(1, asked);
            Assert.Single(s.Log.FindAll(x => x.Contains("sampled from now on")));
        }
    }
}
