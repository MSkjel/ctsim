using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using CicodeSim.Compiler.Syntax;
using CicodeSim.Project;
using Index = CicodeSim.Compiler.Syntax.Index;
using Range = CicodeSim.Compiler.Syntax.Range;

namespace CicodeSim.Compiler.Semantics
{
    /// <summary>What a built-in looks a string argument up as.</summary>
    public enum NameRole
    {
        None,

        /// <summary>A graphics page (_PageDisplay, WinNewAt ...).</summary>
        Page,

        /// <summary>A variable tag (TagRead, Ass ...).</summary>
        Tag,
    }

    /// <summary>What becomes of a tag name the project lacks, the worst of its uses last.</summary>
    public enum NameCare
    {
        /// <summary>The code only asks whether there is such a tag.</summary>
        Tested,

        /// <summary>It is looked up with errors off (ErrSet(1), or TagInfo's own).</summary>
        Handled,

        /// <summary>The lookup raises its error.</summary>
        Fault,
    }

    /// <summary>A string literal of a field that reaches a looked-up argument: the built-in
    /// <see cref="Primitive"/> takes it as a <see cref="Role"/> name. <see cref="Handled"/>: with
    /// errors off, so a tag that is not there raises none.</summary>
    public readonly struct NameUse
    {
        public readonly Str Literal;
        public readonly NameRole Role;
        public readonly string Primitive;
        public readonly bool Handled;

        public NameUse(Str literal, NameRole role, string primitive, bool handled = false)
        {
            Literal = literal;
            Role = role;
            Primitive = primitive;
            Handled = handled;
        }
    }

    /// <summary>The names of a field, read with the tags the project lacks known
    /// (<see cref="NameArgs.Read"/>).</summary>
    public sealed class FieldNames
    {
        /// <summary>The literals reaching a page or tag argument, in source order. Left out: a tag
        /// that is only tested for, and code that does not run without the tag it tests.</summary>
        public readonly List<NameUse> Literals = new List<NameUse>();

        /// <summary>The tags named in code that does not run (as written, no case), and in none
        /// that does.</summary>
        public readonly HashSet<string> Guarded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The expression is TRUE whatever the project's tags hold.</summary>
        public bool AlwaysTrue;
    }

    /// <summary>Which arguments of a unit's functions reach a built-in's page or tag argument
    /// unchanged: a parameter passed on as itself to such an argument (of the built-in, or of a
    /// function whose parameter does) before the function assigns it (Include's PageDisplay passes
    /// sPageName to _PageDisplay, AssWin sPage to WinNewAt and sTag1..8 through AssVarTags to Ass).
    /// Compile time only: a value computed at runtime is not followed.</summary>
    public sealed class NameArgs
    {
        /// <summary>The role of a built-in's argument (by FUNC0 name and 0-based index).</summary>
        public delegate NameRole BuiltinRole(string builtin, int arg);

        private readonly Dictionary<FuncInfo, Dictionary<int, (NameRole Role, string Primitive)>> _params =
            new Dictionary<FuncInfo, Dictionary<int, (NameRole, string)>>();
        private readonly Dictionary<(FuncInfo, int), NameCare> _care =
            new Dictionary<(FuncInfo, int), NameCare>();

        /// <summary>The same for one set of fixed arguments (<see cref="CareIn"/>).</summary>
        private readonly Dictionary<(FuncInfo, int, string), NameCare> _careIn =
            new Dictionary<(FuncInfo, int, string), NameCare>();
        private readonly Dictionary<FuncInfo, HashSet<int>> _written =
            new Dictionary<FuncInfo, HashSet<int>>();
        private bool _solved;
        private readonly BuiltinRole _builtin;

        private static readonly ConditionalWeakTable<CompileUnit, NameArgs> Cache =
            new ConditionalWeakTable<CompileUnit, NameArgs>();
        private int _generation;

        private NameArgs(BuiltinRole builtin)
        {
            _builtin = builtin;
        }

        /// <summary>The analysis of <paramref name="unit"/> (kept until the unit's next edit).</summary>
        public static NameArgs For(CompileUnit unit, BuiltinRole builtin)
        {
            lock (Cache)
            {
                if (
                    Cache.TryGetValue(unit, out NameArgs? had)
                    && had._generation == unit.Generation
                    && had._builtin == builtin
                )
                    return had;
                var r = new NameArgs(builtin) { _generation = unit.Generation };
                r.Solve(unit);
                Cache.Remove(unit);
                Cache.Add(unit, r);
                return r;
            }
        }

        /// <summary>The role parameter <paramref name="index"/> of <paramref name="f"/> passes its
        /// value on to, None when none.</summary>
        public (NameRole Role, string Primitive) Param(FuncInfo f, int index) =>
            _params.TryGetValue(f, out var m) && m.TryGetValue(index, out var r) ? r : (NameRole.None, "");

        /// <summary>The role argument <paramref name="index"/> of a resolved call has.</summary>
        public (NameRole Role, string Primitive) Arg(FuncRef? r, int index)
        {
            if (r == null)
                return (NameRole.None, "");
            if (r.Builtin != null)
            {
                var role = _builtin(r.Builtin.Name, index);
                return (role, role == NameRole.None ? "" : r.Builtin.Name);
            }
            return r.Func != null ? Param(r.Func, index) : (NameRole.None, "");
        }

        /// <summary>What a tag or page the project lacks comes to in parameter <paramref name="index"/>
        /// of <paramref name="f"/>, called with the values <paramref name="fixedArgs"/> (by
        /// parameter) for others: the code they rule out does not run.</summary>
        private NameCare CareIn(FuncInfo f, int index, SortedDictionary<int, object> fixedArgs)
        {
            var most = _care.TryGetValue((f, index), out var c) ? c : NameCare.Fault;
            if (!_solved || most == NameCare.Tested || fixedArgs.Count == 0)
                return most;
            var key = (f, index, string.Join("\0", fixedArgs));
            if (_careIn.TryGetValue(key, out c))
                return c;
            _careIn[key] = most; // (a function that calls itself)
            var worst = NameCare.Tested;
            var w = new Walker(this, f)
            {
                Fixed = fixedArgs,
                Param = (slot, _, _, care) =>
                {
                    if (slot == index && care > worst)
                        worst = care;
                },
            };
            if (Param(f, index).Role == NameRole.Tag)
                w.Missing = (arg, _) => w.ParamSlot(arg) == index;
            w.Stmts(f.Node.Body);
            return _careIn[key] = worst < most ? worst : most;
        }

        /// <summary>The parameters <paramref name="f"/> gives another value somewhere.</summary>
        private HashSet<int> Written(FuncInfo f)
        {
            if (!_written.TryGetValue(f, out var o))
            {
                var w = new Walker(null, f) { All = true };
                w.Stmts(f.Node.Body);
                _written[f] = o = w.Written;
            }
            return o;
        }

        /// <summary>The non-blank string literals of a field (an Expr or a statement list) that
        /// reach a page or tag argument, in source order, and what the field makes of the tags that
        /// <paramref name="missing"/> (built-in, name) says the project lacks.</summary>
        public FieldNames Read(object? field, Func<string, string, bool>? missing = null)
        {
            var o = new FieldNames();
            var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var w = new Walker(this)
            {
                Literal = o.Literals.Add,
                Missing = (arg, prim) =>
                    missing != null
                    && arg is Str lit
                    && CitectText.Trim(lit.Value) is { Length: > 0 } name
                    && missing(prim, name),
                Tag = (name, runs) => (runs ? named : o.Guarded).Add(name),
            };
            Walk(w, field);
            o.Guarded.ExceptWith(named);
            o.AlwaysTrue = field is Expr e && w.Truth(e) == true;
            return o;
        }

        /// <summary>Every expression of a field (an Expr or a statement list), assignment targets
        /// included, in source order.</summary>
        public static void Visit(object? field, Action<Expr> visit) =>
            Walk(new Walker(null) { Seen = visit, All = true }, field);

        private static void Walk(Walker w, object? field)
        {
            if (field is List<Stmt> body)
                w.Stmts(body);
            else if (field is Expr e)
                w.Expr(e);
        }

        // ------------------------------------------------------------------ the fixed point
        private void Solve(CompileUnit unit)
        {
            var fns = new List<FuncInfo>(unit.Functions);
            var seen = new HashSet<FuncInfo>(fns);
            foreach (var f in unit.Private.Values)
                if (seen.Add(f))
                    fns.Add(f);
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (var f in fns)
                {
                    var w = new Walker(this, f)
                    {
                        Param = (slot, role, prim, _) =>
                        {
                            if (!_params.TryGetValue(f, out var m))
                                _params[f] = m = new Dictionary<int, (NameRole, string)>();
                            if (m.ContainsKey(slot))
                                return;
                            m[slot] = (role, prim);
                            changed = true;
                        },
                    };
                    w.Stmts(f.Node.Body);
                }
            }
            // what each does about a tag that is not there, from the best up: a function passing its
            // parameter on does what the function it calls does
            foreach (var kv in _params)
            foreach (var p in kv.Value)
                if (p.Value.Role == NameRole.Tag)
                    _care[(kv.Key, p.Key)] = NameCare.Tested;
            var slots = new List<(FuncInfo Fn, int Slot)>(_care.Keys);
            changed = true;
            while (changed)
            {
                changed = false;
                foreach (var at in slots)
                {
                    if (_care[at] == NameCare.Fault)
                        continue;
                    var worst = NameCare.Tested;
                    var w = new Walker(this, at.Fn)
                    {
                        Param = (slot, role, _, care) =>
                        {
                            if (slot == at.Slot && role == NameRole.Tag && care > worst)
                                worst = care;
                        },
                    };
                    w.Missing = (arg, _) => w.ParamSlot(arg) == at.Slot;
                    w.Stmts(at.Fn.Node.Body);
                    if (worst <= _care[at])
                        continue;
                    _care[at] = worst;
                    changed = true;
                }
            }
            _solved = true;
        }

        /// <summary>One pass over code in source order: a parameter assigned (or passed by
        /// reference) stops counting from there on, code that does not run is left out.</summary>
        private sealed class Walker
        {
            private readonly NameArgs? _a;
            private readonly FuncInfo? _fn;
            public readonly HashSet<int> Written = new HashSet<int>();

            /// <summary>The lookups whose answer is only tested for being empty.</summary>
            private readonly HashSet<Call> _tested = new HashSet<Call>();

            /// <summary>Errors are off (ErrSet(1)).</summary>
            private bool _quiet;

            public Action<NameUse>? Literal;
            public Action<int, NameRole, string, NameCare>? Param;
            public Action<Expr>? Seen;

            /// <summary>Tag names written as code: (name, it runs).</summary>
            public Action<string, bool>? Tag;

            /// <summary>Code that does not run too.</summary>
            public bool All;

            /// <summary>What the function's parameters hold in the call looked at.</summary>
            public SortedDictionary<int, object>? Fixed;

            /// <summary>The argument (of a built-in) names a tag that is not there.</summary>
            public Func<Expr, string, bool> Missing = (_, _) => false;

            public Walker(NameArgs? a, FuncInfo? fn = null)
            {
                _a = a;
                _fn = fn;
            }

            /// <summary>The parameter <paramref name="e"/> is, as it was passed; -1 none.</summary>
            public int ParamSlot(Expr e) =>
                _fn != null
                && e is Name n
                && n.Ref is VarRef v
                && v.Kind == "param"
                && v.Slot >= 0
                && v.Slot < _fn.Node.Params.Count
                && !Written.Contains(v.Slot)
                    ? v.Slot
                    : -1;

            private void Assigned(Expr target)
            {
                int s = ParamSlot(target);
                if (s >= 0)
                    Written.Add(s);
            }

            /// <summary>The statements in order; true when they always return.</summary>
            public bool Stmts(List<Stmt>? body)
            {
                bool ended = false;
                foreach (var s in body ?? new List<Stmt>())
                    if (ended && !All)
                        Skip(s);
                    else
                        ended = Stmt(s);
                return ended;
            }

            /// <summary>Code that does not run.</summary>
            private void Skip(object? code)
            {
                if (Tag == null)
                    return;
                if (code is Stmt s)
                    code = new List<Stmt> { s };
                Visit(code, e =>
                {
                    if (e is Name n && n.Ref is TagRefName t)
                        Tag(t.Name, false);
                });
            }

            private bool If(If i)
            {
                Expr(i.Cond);
                bool? when = Truth(i.Cond);
                bool before = _quiet;
                bool then = false,
                    other = false;
                if (when == false)
                    Skip(i.Then);
                else
                    then = Stmts(i.Then);
                bool quiet = _quiet;
                _quiet = before;
                if (when == true)
                    Skip(i.Else);
                else
                    other = Stmts(i.Else);
                if (when == true)
                    _quiet = quiet;
                else if (when == null)
                    _quiet &= quiet;
                return when == true ? then
                    : when == false ? other
                    : then && other;
            }

            /// <summary>One statement; true when it always returns.</summary>
            private bool Stmt(Stmt s)
            {
                switch (s)
                {
                    case LocalDecl d:
                        Expr(d.Init);
                        break;
                    case Assign a:
                        Expr(a.Target);
                        Expr(a.Value);
                        Assigned(a.Target);
                        break;
                    case ExprStmt x:
                        Expr(x.Expr);
                        break;
                    case If i:
                        return If(i);
                    case While w:
                        Expr(w.Cond);
                        if (Truth(w.Cond) == false)
                            Skip(w.Body);
                        else
                            Stmts(w.Body);
                        break;
                    case For f:
                        Expr(f.Var);
                        Expr(f.Start);
                        Expr(f.Stop);
                        Assigned(f.Var);
                        Stmts(f.Body);
                        break;
                    case Select sel:
                        Expr(sel.Selector);
                        Stmts(sel.Pre);
                        bool taken = false;
                        foreach (var c in sel.Cases)
                        {
                            bool may = false;
                            foreach (var it in c.Items)
                            {
                                Expr(it.Lo);
                                Expr(it.Hi);
                                bool? same =
                                    All || it.Kind != "value"
                                        ? null
                                        : Number(Known("=", Value(sel.Selector), Value(it.Lo)));
                                may |= !taken && same != false;
                                taken |= same == true;
                            }
                            if (may)
                                Stmts(c.Body);
                            else
                                Skip(c.Body);
                        }
                        if (taken)
                            Skip(sel.Else);
                        else
                            Stmts(sel.Else);
                        break;
                    case Return r:
                        Expr(r.Value);
                        return true;
                }
                return false;
            }

            /// <summary>An expression in source order. A chain that leans to the left (a + b + c
            /// ...) is walked in a loop: its length has no limit, the stack has one.</summary>
            public void Expr(Expr? e)
            {
                if (e == null)
                    return;
                List<Expr>? spine = null;
                for (Expr? left = Left(e); left != null; left = Left(e))
                {
                    See(e);
                    (spine ??= new List<Expr>()).Add(e);
                    e = left;
                }
                See(e);
                if (e is Call c)
                    Call(c);
                else if (e is Unary u)
                    Expr(u.Operand);
                else if (e is Intrinsic label && IsMissing(label))
                {
                    Skip(label.Value);
                    Skip(label.Body);
                }
                if (spine == null)
                    return;
                for (int k = spine.Count - 1; k >= 0; k--)
                    if (spine[k] is Binary b)
                        Expr(b.Right);
                    else if (spine[k] is Index ix)
                        foreach (var i in ix.Indices)
                            Expr(i);
            }

            private void See(Expr e)
            {
                Seen?.Invoke(e);
                if (e is Name n && n.Ref is TagRefName t)
                    Tag?.Invoke(t.Name, true);
                else if (e is Binary b && (b.Op == "=" || b.Op == "<>"))
                {
                    if (b.Right is Str { Value: "" })
                        TestOf(b.Left);
                    if (b.Left is Str { Value: "" })
                        TestOf(b.Right);
                }
                else if (e is Call c && IsBuiltin(c, "StrLength") && c.Args.Count > 0)
                    TestOf(c.Args[0]);
            }

            /// <summary>The answer of lookup <paramref name="e"/> is only tested for being empty.</summary>
            private void TestOf(Expr e)
            {
                if (e is Call c && (IsBuiltin(c, "TagGetProperty") || LooksQuietly(c)))
                    _tested.Add(c);
            }

            private static bool IsBuiltin(Call c, string name) =>
                c.Ref?.Builtin is Func0Row b
                && string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase);

            /// <summary>Built-ins that look a tag up with errors off themselves.</summary>
            private static bool LooksQuietly(Call c) => IsBuiltin(c, "TagInfo") || IsBuiltin(c, "TagInfoEx");

            /// <summary>The IFDEF of a tag that is not there.</summary>
            private bool IsMissing(Intrinsic label) =>
                CompileUnit.IfdefCodes.Contains(label.Code)
                && label.Args.Count > 0
                && Missing(new Str(CitectText.Trim(label.Args[0]).Trim('"'), label.Pos, label.Line), "");

            // ---------------------------------------------------------------- what is known
            /// <summary>What a condition always comes to with the missing tags missing, null when
            /// that depends on anything else.</summary>
            public bool? Truth(Expr? e) => All ? null : Number(Value(e));

            private static bool? Number(object? v) => v is double d ? d != 0 : (bool?)null;

            /// <summary>The value of an expression (double or string), null when not known.</summary>
            private object? Value(Expr? e)
            {
                switch (e)
                {
                    case Num n:
                        return n.IsInt ? n.IValue : n.RValue;
                    case Str s:
                        return s.Value;
                    case Name n when Fixed != null && Fixed.TryGetValue(ParamSlot(n), out var given):
                        return given;
                    case Unary u:
                        return !(Value(u.Operand) is double v) ? null
                            : u.Op == "NOT" ? (v == 0 ? 1.0 : 0.0)
                            : -v;
                    case Binary b:
                        // (a sum of thousands of terms is as deep on its left)
                        var chain = new Stack<Binary>();
                        for (; b.Left is Binary left; b = left)
                            chain.Push(b);
                        object? known = Known(b.Op, Value(b.Left), Value(b.Right));
                        while (chain.Count > 0)
                            known = Known((b = chain.Pop()).Op, known, Value(b.Right));
                        return known;
                    case Intrinsic label:
                        if (!IsMissing(label))
                            return Value(label.Value);
                        string no = label.Args.Count > 2 ? CitectText.Trim(label.Args[2]) : "";
                        return double.TryParse(
                                no,
                                System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture,
                                out double x
                            )
                                ? x
                            : string.Equals(no, "TRUE", StringComparison.OrdinalIgnoreCase) ? 1.0
                            : string.Equals(no, "FALSE", StringComparison.OrdinalIgnoreCase) ? 0.0
                            : (object?)null;
                    case Call c when c.Ref?.Builtin is Func0Row f && c.Args.Count > 0:
                        if (IsBuiltin(c, "StrLength"))
                            return Value(c.Args[0]) is string text ? (double)text.Length : (object?)null;
                        // a lookup that finds no tag gives an empty string
                        return
                            f.Result == CicodeSim.Values.Types.String
                            && _a != null
                            && _a._builtin(f.Name, 0) == NameRole.Tag
                            && Missing(c.Args[0], f.Name)
                            ? ""
                            : null;
                }
                return null;
            }

            private static object? Known(string op, object? l, object? r)
            {
                double? x = l as double?,
                    y = r as double?;
                static object Bool(bool v) => v ? 1.0 : 0.0;
                switch (op)
                {
                    case "AND":
                        return x == 0 || y == 0 ? 0.0
                            : x != null && y != null ? 1.0
                            : (object?)null;
                    case "OR":
                        return (x ?? 0) != 0 || (y ?? 0) != 0 ? 1.0
                            : x != null && y != null ? 0.0
                            : (object?)null;
                }
                if (l is string s && r is string t && (op == "=" || op == "<>"))
                {
                    bool same = string.Equals(s, t, StringComparison.Ordinal);
                    // (texts that differ in case only: not taken as known)
                    if (!same && string.Equals(s, t, StringComparison.OrdinalIgnoreCase))
                        return null;
                    return Bool(same == (op == "="));
                }
                if (x == null || y == null)
                    return null;
                return op switch
                {
                    "=" => Bool(x == y),
                    "<>" => Bool(x != y),
                    "<" => Bool(x < y),
                    ">" => Bool(x > y),
                    "<=" => Bool(x <= y),
                    ">=" => Bool(x >= y),
                    _ => null,
                };
            }

            /// <summary>The part of an expression written before the rest of it, null when it has none.</summary>
            private static Expr? Left(Expr e) =>
                e switch
                {
                    Binary b => b.Left,
                    Index ix => ix.Base,
                    Format f => f.Operand,
                    Range r => r.Operand,
                    _ => null,
                };

            /// <summary>What a call gives the parameters of <paramref name="f"/> that keep it, but
            /// for the names of tags and pages.</summary>
            private SortedDictionary<int, object> FixedOf(FuncInfo f, Call c)
            {
                var o = new SortedDictionary<int, object>();
                for (int k = 0; k < f.Node.Params.Count; k++)
                {
                    var p = f.Node.Params[k];
                    if (_a!.Param(f, k).Role != NameRole.None || _a.Written(f).Contains(k))
                        continue;
                    object? v = Value(k < c.Args.Count ? c.Args[k] : p.Default);
                    bool text = string.Equals(p.Type, "STRING", StringComparison.OrdinalIgnoreCase);
                    if (!text && v is string s)
                        v = long.TryParse(
                            s,
                            System.Globalization.NumberStyles.Integer,
                            System.Globalization.CultureInfo.InvariantCulture,
                            out long whole
                        )
                            ? (double)whole
                            : (object?)null;
                    if (v is string == text && v != null)
                        o[k] = v;
                }
                return o;
            }

            private void Call(Call c)
            {
                SortedDictionary<int, object>? fixedArgs = null;
                for (int i = 0; i < c.Args.Count; i++)
                {
                    var arg = c.Args[i];
                    Expr(arg);
                    var (role, prim) = _a != null ? _a.Arg(c.Ref, i) : (NameRole.None, "");
                    if (role != NameRole.None)
                    {
                        var care =
                            _tested.Contains(c) ? NameCare.Tested
                            : c.Ref!.Func is FuncInfo f ? _a!.CareIn(f, i, fixedArgs ??= FixedOf(f, c))
                            : NameCare.Fault;
                        if (care == NameCare.Fault && role == NameRole.Tag && (_quiet || LooksQuietly(c)))
                            care = NameCare.Handled;
                        if (
                            care != NameCare.Tested
                            && arg is Str lit
                            && CitectText.Trim(lit.Value).Length > 0
                        )
                            Literal?.Invoke(new NameUse(lit, role, prim, care == NameCare.Handled));
                        int slot = ParamSlot(arg);
                        if (slot >= 0)
                            Param?.Invoke(slot, role, prim, care);
                    }
                    // a built-in's reference argument writes it
                    if (c.Ref?.Builtin is Func0Row b && i < b.Args.Count && b.Args[i].byRef)
                        Assigned(arg);
                }
                if (IsBuiltin(c, "ErrSet") && c.Args.Count > 0)
                    _quiet = Truth(c.Args[0]) == true;
            }
        }
    }
}
