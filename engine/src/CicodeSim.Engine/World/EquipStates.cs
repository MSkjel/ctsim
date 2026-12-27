using System;
using System.Collections.Generic;
using System.Globalization;
using CicodeSim.Builtins;
using CicodeSim.Project;
using CicodeSim.Values;

namespace CicodeSim.World
{
    /// <summary>The scheduled equipment as the report server runs it: each one's MODE, STATE and
    /// DRMODE, and the entry and repeat actions of its state (eqstate.dbf).</summary>
    public sealed class EquipStates
    {
        /// <summary>One row of eqstate.dbf.</summary>
        private sealed class StateRow
        {
            public string Name = "",
                Entry = "",
                Repeat = "";
            public int DrMode;
            public double Delay,
                Period;
        }

        private sealed class Node
        {
            public EquipDef Def = null!;
            public Node? Parent;
            public readonly List<StateRow> Rows = new List<StateRow>();

            /// <summary>MODE 2: the state is the one set, not the schedule's.</summary>
            public bool Manual;

            /// <summary>The STATE set in MODE 2: the equipment below follows it.</summary>
            public string? Set;

            /// <summary>The state held without MODE 2: the one it had when MODE became 2, or the
            /// one the simulator was told.</summary>
            public string? Held;
            public int DrMode;

            // what the server runs
            public string? State;
            public StateRow? Row;
            public bool Entered;
            public double EntryAt,
                Since;

            public bool Has(string state) =>
                Rows.Exists(r => string.Equals(r.Name, state, StringComparison.OrdinalIgnoreCase));
        }

        private readonly EquipDb _db;
        private List<Node>? _nodes;
        private readonly Dictionary<EquipDef, Node> _of = new Dictionary<EquipDef, Node>();

        internal EquipStates(EquipDb db)
        {
            _db = db;
        }

        /// <summary>The state an equipment's schedule gives it now, null = none.</summary>
        internal Func<string, string?>? Schedule;

        /// <summary>Runs an action (equipment, the action's Cicode); null = no report server.</summary>
        internal Action<EquipDef, string>? Run;

        /// <summary>The project has scheduled equipment.</summary>
        public bool Any => Nodes().Count > 0;

        private List<Node> Nodes()
        {
            if (_nodes != null)
                return _nodes;
            var o = new List<Node>();
            var byName = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in _db.InOrder())
                if (EquipDb.Scheduled(e))
                {
                    var n = new Node { Def = e };
                    o.Add(n);
                    byName[e.Name] = n;
                    _of[e] = n;
                }
            foreach (var n in o)
                for (string p = n.Def.Parent; p.Length > 0; )
                {
                    if (byName.TryGetValue(p, out n.Parent))
                        break;
                    int dot = p.LastIndexOf('.');
                    p = dot > 0 ? p.Substring(0, dot) : "";
                }
            if (o.Count > 0)
                foreach (var (_, r) in _db.Unit.Rows("eqstate.dbf"))
                {
                    if (!byName.TryGetValue(CitectText.Trim(r.Get("EQUIPMENT")), out var n))
                        continue;
                    int.TryParse(
                        CitectText.Trim(r.Get("DRMODE")),
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out int dr
                    );
                    n.Rows.Add(
                        new StateRow
                        {
                            Name = CitectText.Trim(r.Get("NAME")),
                            Entry = CitectText.Trim(r.Get("ENTRY")),
                            Repeat = CitectText.Trim(r.Get("REPEAT")),
                            Delay = Math.Max(0, Reports.Hms(CitectText.Trim(r.Get("DELAY")))),
                            Period = Math.Max(0, Reports.Hms(CitectText.Trim(r.Get("PERIOD")))),
                            DrMode = dr,
                        }
                    );
                }
            return _nodes = o;
        }

        private Node? Of(EquipDef e)
        {
            Nodes();
            return _of.TryGetValue(e, out var n) ? n : null;
        }

        /// <summary>The nearest equipment above that is in MODE 2.</summary>
        private static Node? Above(Node n)
        {
            for (var p = n.Parent; p != null; p = p.Parent)
                if (p.Manual)
                    return p;
            return null;
        }

        private string StateOf(Node n)
        {
            if (n.Manual)
                return n.Set ?? n.Held ?? "";
            string? above = Above(n)?.Set;
            if (above != null && n.Has(above))
                return above;
            return n.Held ?? Schedule?.Invoke(n.Def.Name) ?? n.Def.Get("DEFSTATE");
        }

        /// <summary>MODE, STATE or DRMODE of an equipment now; null when it is not scheduled.</summary>
        public string? Get(EquipDef e, string field)
        {
            var n = Of(e);
            if (n == null)
                return null;
            switch (field)
            {
                case "MODE":
                    return n.Manual ? "2"
                        : Above(n) != null ? "1"
                        : "0";
                case "DRMODE":
                    return n.DrMode.ToString(CultureInfo.InvariantCulture);
                default:
                    return StateOf(n);
            }
        }

        /// <summary>EquipSetProperty: 0; 289 it is not scheduled or has no such state; 274 a value
        /// the field does not take, or STATE without MODE 2.</summary>
        public int Set(EquipDef e, string field, string value)
        {
            var n = Of(e);
            if (n == null)
                return Codes.NameNotFound;
            if (field == "STATE")
            {
                if (!n.Manual)
                    return Codes.InvalidArg;
                if (!n.Has(value))
                    return Codes.NameNotFound;
                n.Set = value;
                return 0;
            }
            if (
                !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)
                || v < 0
                || (field == "MODE" && v != 0 && v != 2)
            )
                return Codes.InvalidArg;
            if (field == "DRMODE")
                SetDrMode(n, v);
            else
                SetManual(n, v == 2);
            return 0;
        }

        private void SetManual(Node n, bool on)
        {
            if (on && !n.Manual)
                n.Held = StateOf(n);
            else if (!on)
                n.Held = null;
            if (on != n.Manual)
                n.Set = null;
            n.Manual = on;
        }

        /// <summary>The demand level goes to the equipment below too.</summary>
        private void SetDrMode(Node n, int v)
        {
            foreach (var x in Nodes())
                for (Node? p = x; p != null; p = p.Parent)
                    if (p == n)
                    {
                        x.DrMode = v;
                        break;
                    }
        }

        /// <summary>The simulator's own set: any state, in any mode. False when the equipment is not
        /// scheduled; 274 through <paramref name="error"/> for a MODE or DRMODE that is no number.</summary>
        internal bool Force(EquipDef e, string field, string value, out int error)
        {
            error = 0;
            var n = Of(e);
            if (n == null)
                return false;
            if (field == "STATE")
            {
                if (n.Manual)
                    n.Set = value;
                else
                    n.Held = value;
                return true;
            }
            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) || v < 0)
            {
                error = Codes.InvalidArg;
                return true;
            }
            if (field == "DRMODE")
                SetDrMode(n, v);
            else
                SetManual(n, v == 2);
            return true;
        }

        /// <summary>The state's row for the demand level: the nearest one at or below it.</summary>
        private static StateRow? RowOf(Node n, string state)
        {
            StateRow? best = null;
            foreach (var r in n.Rows)
                if (
                    r.DrMode <= n.DrMode
                    && (best == null || r.DrMode > best.DrMode)
                    && string.Equals(r.Name, state, StringComparison.OrdinalIgnoreCase)
                )
                    best = r;
            return best;
        }

        /// <summary>One look of the report server at every scheduled equipment (each second, and when
        /// EquipSetProperty changes one): a state just entered runs its entry action after its delay,
        /// then its repeat action each period. The periods count from the state's start; another
        /// demand level enters its own row and leaves them.</summary>
        public void Pass(double now)
        {
            if (Run == null)
                return;
            foreach (var n in Nodes())
            {
                string state = StateOf(n);
                bool changed = !string.Equals(state, n.State, StringComparison.OrdinalIgnoreCase);
                var row = RowOf(n, state);
                if (changed || row != n.Row)
                {
                    n.State = state;
                    n.Row = row;
                    n.Entered = false;
                    n.EntryAt = now + (row?.Delay ?? 0);
                    if (changed)
                        n.Since = now;
                }
                if (row == null)
                    continue;
                if (!n.Entered)
                {
                    if (now < n.EntryAt)
                        continue;
                    n.Entered = true;
                    if (row.Entry.Length > 0)
                        Run(n.Def, row.Entry);
                }
                else if (row.Repeat.Length > 0 && now >= n.Since + row.Period)
                {
                    n.Since = now;
                    Run(n.Def, row.Repeat);
                }
            }
        }
    }
}
