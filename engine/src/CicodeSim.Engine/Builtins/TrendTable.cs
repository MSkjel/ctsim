using System;
using System.Collections.Generic;
using CicodeSim.World;

namespace CicodeSim.Builtins
{
    /// <summary>The value of one row of a trend table (TrnGetTable): the trend's samples, one each
    /// sample period, condensed when the table's period is longer and stretched when it is
    /// shorter (doc: 1193855, 1217141).</summary>
    internal sealed class TrendTable
    {
        private const long CondenseMask = 12,
            CondenseMin = 4,
            CondenseMax = 8,
            CondenseNewest = 12,
            StretchRatio = 128,
            StretchRaw = 256;

        /// <summary>The value at a time (the last known one at or before it), null when it is
        /// unknown or bad.</summary>
        private readonly Func<double, double?> _at;

        /// <summary>The next time after a time the value may differ, null when none.</summary>
        private readonly Func<double, double?> _next;
        private readonly Func<double, double, List<double>> _written;
        private readonly double _sample,
            _period,
            _now;
        private readonly long _mode;

        /// <param name="written">The samples Cicode wrote (TrnSetTable) after a time, up to and
        /// with another: they stand for the trend's own.</param>
        public TrendTable(
            Func<double, double?> at,
            Func<double, double?> next,
            Func<double, double, List<double>> written,
            double sample,
            double period,
            double now,
            long mode
        )
        {
            _at = at;
            _next = next;
            _written = written;
            _sample = sample;
            _period = period;
            _now = now;
            _mode = mode;
        }

        /// <summary>The row at <paramref name="t"/>, null = an invalid sample.</summary>
        public double? Value(double t)
        {
            if (_period > _sample * (1 + 1e-9))
                return Condense(t - _period, t);
            // a table finer than the trend: the sample written nearest to the row
            var w = _written(t - _period / 2, t + _period / 2);
            if (w.Count > 0)
                return w[0];
            if (t > _now + 1e-9)
                return null;
            double k = Math.Floor(t / _sample + 1e-9);
            double before = k * _sample;
            double? v = _at(before);
            if ((_mode & StretchRaw) != 0)
                return before > t - _period + 1e-9 ? v : null; // no sample fell in this row
            double after = before + _sample;
            if ((_mode & StretchRatio) != 0 && v != null && after <= _now + 1e-9)
            {
                double? n = _at(after);
                if (n != null)
                    return v + (n - v) * Math.Max(0, t - before) / _sample;
            }
            return v;
        }

        /// <summary>The samples after <paramref name="from"/> up to <paramref name="to"/> as one
        /// value: their mean, lowest, highest or newest; bad ones are left out.</summary>
        private double? Condense(double from, double to)
        {
            long method = _mode & CondenseMask;
            double sum = 0,
                count = 0,
                best = 0;
            void Take(double v, double n)
            {
                best =
                    count == 0 || method == CondenseNewest ? v
                    : method == CondenseMin ? Math.Min(best, v)
                    : method == CondenseMax ? Math.Max(best, v)
                    : v;
                sum += v * n;
                count += n;
            }
            var w = _written(from, to);
            if (w.Count > 0)
                foreach (double v in w)
                    Take(v, 1);
            else
            {
                // from one change to the next: a long period may hold millions of samples
                double last = Math.Floor(Math.Min(to, _now) / _sample + 1e-9);
                double k = Math.Max(0, Math.Floor(from / _sample + 1e-9) + 1);
                while (k <= last)
                {
                    double? next = _next(k * _sample);
                    double end = next == null ? last + 1 : Math.Ceiling(next.Value / _sample - 1e-9);
                    end = Math.Min(last + 1, Math.Max(k + 1, end));
                    double? v = _at(k * _sample);
                    if (v != null)
                        Take(v.Value, end - k);
                    k = end;
                }
            }
            if (count == 0)
                return null;
            return method == 0 ? sum / count : best;
        }
    }
}
