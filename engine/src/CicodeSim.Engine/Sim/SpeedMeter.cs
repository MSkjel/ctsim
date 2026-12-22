using System;
using System.Collections.Generic;

namespace CicodeSim.Sim
{
    /// <summary>The speed run mode reaches: simulated over real time in the last seconds. A
    /// simulation with more to do than the computer can lags the speed it was asked for.</summary>
    internal sealed class SpeedMeter
    {
        private const double Every = 0.25,
            Over = 3.0,
            Least = 1.0;

        private readonly Queue<(double Real, long Ms)> _seen = new Queue<(double, long)>();
        private (double Real, long Ms) _last;
        private double _asked;

        /// <summary>Real seconds and simulated ms now; <paramref name="asked"/> the speed the clock
        /// follows (0 = it does not run). Another speed starts the measure again.</summary>
        public void Note(double real, long ms, double asked)
        {
            if (asked != _asked)
            {
                _asked = asked;
                _seen.Clear();
            }
            if (asked == 0 || (_seen.Count > 0 && real - _last.Real < Every))
                return;
            _last = (real, ms);
            _seen.Enqueue(_last);
            while (real - _seen.Peek().Real > Over)
                _seen.Dequeue();
        }

        public void Restart() => _seen.Clear();

        /// <summary>Null in the first second.</summary>
        public double? Reached
        {
            get
            {
                if (_seen.Count == 0)
                    return null;
                var from = _seen.Peek();
                double real = _last.Real - from.Real;
                return real >= Least ? Math.Round((_last.Ms - from.Ms) / 1000.0 / real, 2) : (double?)null;
            }
        }
    }
}
