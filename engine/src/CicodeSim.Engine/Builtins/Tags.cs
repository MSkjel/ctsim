using System;
using System.Collections.Generic;
using System.Globalization;
using CicodeSim.Project;
using CicodeSim.Values;
using CicodeSim.Vm;
using CicodeSim.World;
using CicodeSim.World.Display;
using WQuality = CicodeSim.World.Quality;

namespace CicodeSim.Builtins
{
    /// <summary>A tag subscription (TagSubscribe, TagGetValue's managed ones): the resolved tag,
    /// its scale mode and the public functions called with the handle when the value changes.</summary>
    internal sealed class Subscription
    {
        public Resolved Res = null!;
        public string Name = "";

        /// <summary>The element the name ends in ('Tag.Field'), as it is written there.</summary>
        public string Element = "";
        public string Cluster = "";

        /// <summary>When its first value arrives.</summary>
        public double From;

        /// <summary>The callbacks' calls for that first value, by their names.</summary>
        public readonly Dictionary<string, CicodeTask> First = new Dictionary<string, CicodeTask>(
            StringComparer.OrdinalIgnoreCase
        );

        /// <summary>0 Eng, 1 Raw, 2 Percent.</summary>
        public int Mode;
        public int PollMs = 250;
        public bool Lightweight;
        public readonly List<string> Callbacks = new List<string>();
        public CicodeVm? Vm;
    }

    /// <summary>Tag built-ins over the World's TagDb.</summary>
    public static class Tags
    {
        internal static TagDb? Db(SimHost h) => h.World?.Tags;

        internal static Value NoWorld(string name) => Value.NotSimulated(name, -1);

        internal static int Flags(CicodeTask t) =>
            (t.WriteLocal ? TaskFlags.WriteLocal : 0)
            | (t.ScaleCheck ? TaskFlags.ScaleCheck : 0)
            | TaskFlags.EchoError
            | TaskFlags.IgnoreCase;

        /// <summary>a name of 255+ characters raises 'Tag name exceed length limit'.</summary>
        internal static bool TooLong(CicodeTask t, string name)
        {
            if (name.Length > 254)
            {
                W.Raise(t, Codes.TagNameTooLong);
                return true;
            }
            return false;
        }

        internal static Resolved Resolve(TagDb db, string name, string cluster = "") =>
            db.Resolve(name, "", "", cluster);

        /// <summary>The hardware error a bad quality stands for (guess: tag not found 424, waiting 423, a DS error code when the quality has one, else
        /// 281 '#COM').</summary>
        internal static int QualityError(ulong q)
        {
            if (WQuality.IsGood(q))
                return 0;
            if (q == WQuality.QualityTagNotFound)
                return Codes.TagNotFound;
            if (q == WQuality.QualityWaiting)
                return 423;
            long e = WQuality.ErrorCode(q);
            if (e > 0 && e < 0x10000)
                return (int)e;
            return 281;
        }

        private static int? Index(Resolved r, long offset)
        {
            if (offset == 0)
                return r.Index;
            return (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, (r.Index ?? 0) + offset));
        }

        private static string Text(in Value v) => Conv.ToStr(v, NoErr.Instance).S ?? "";

        /// <summary>An index or offset on a tag that is not an array.</summary>
        private static bool PastEnd(Resolved r, long offset) =>
            r.Tag != null && !r.Tag.IsArray && (Index(r, offset) ?? 0) != 0;

        /// <summary>The read TagRead / TagReadEx complete with (at the task's next turn).</summary>
        private static Value ReadNow(
            TagDb db,
            CicodeTask t,
            string name,
            long offset,
            string cluster,
            bool ex
        )
        {
            Resolved r = Resolve(db, name, cluster);
            if (!r.Found)
            {
                W.Raise(t, UnknownCluster(db, cluster) ? Codes.ClusterNotFound : Codes.TagNotFound);
                return ex ? Value.Str("", WQuality.QualityNoTag) : W.Empty;
            }
            if (!ex && r.Item.Length > 0 && r.Item != "v")
            {
                W.Raise(t, Codes.TagNotFound);
                return W.Empty;
            }
            Value v = db.ReadResolved(r, Index(r, offset), false, "cicode", out int err);
            if (err == 0 && PastEnd(r, offset))
                err = Errors.Overrun;
            if (err != 0)
            {
                W.Raise(t, err);
                return ex ? v : W.Empty;
            }
            if (ex)
            {
                t.Error = 0;
                return v;
            }
            int qe = QualityError(v.Q);
            if (qe != 0 && r.Item != "v")
            {
                W.Raise(t, qe);
                return W.Empty;
            }
            t.Error = 0; // the server's answer sets the error: none here
            return W.S(v.T == Types.Real && r.Tag != null ? InFormat(v.D, r.Tag) : Text(v));
        }

        /// <summary>A REAL in the tag's format, its blanks and end zeros left out: '12.35', '0.1'.</summary>
        private static string InFormat(double x, TagDef d)
        {
            long word = TagTypes.FormatWord(d.DisplayFormat) & ~0x40000L;
            if (word == 0)
                return Conv.RealToStr(x);
            string s = Conv.FormatValue(Value.RealOf(Types.Real, x), word, "", NoErr.Instance).S ?? "";
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double shown)
                ? Conv.RealToStr(shown)
                : s;
        }

        [Builtin(
            "TagRead",
            TagArg = 0,
            Doc = "1192745",
            Blocking = true,
            Errors = "557 name of 255+ characters; 282 in foreground code; 424 tag not found, or an item other than .v; 259 past the tag's array; the quality's error when not Good (all raised, '' returned)",
            Notes = "Clears the task's error. Completes at the task's next turn with the World's value as a string (INT decimal, REAL in the tag's format without its blanks and end zeros: '12.35', '0.1'); 'Tag.v' reads a bad-quality value too; nOffset adds to an index."
        )]
        private static Value TagRead(SimHost h, CicodeTask t, ArgList a)
        {
            var db = Db(h);
            if (db == null)
                return NoWorld("TagRead");
            string name = A.S(a.Get(0));
            if (TooLong(t, name))
                return W.Empty;
            if (t.Foreground)
            {
                W.Raise(t, Codes.FgBlock);
                return W.Empty;
            }
            long off = A.I(a.Get(1));
            string cl = A.S(a.Get(2));
            return W.BlockOneTurn(t, "TagRead(" + name + ")", () => ReadNow(db, t, name, off, cl, false));
        }

        [Builtin(
            "TagReadEx",
            TagArg = 0,
            Doc = "1192746",
            Blocking = true,
            Errors = "557 name of 255+ characters; 282 in foreground code; 424 tag not found, 403 cluster not found (raised, '' returned); 259 past the tag's array (raised)",
            Notes = "As TagRead, the value with its own type, quality and timestamps (a VARIANT)."
        )]
        private static Value TagReadEx(SimHost h, CicodeTask t, ArgList a)
        {
            var db = Db(h);
            if (db == null)
                return NoWorld("TagReadEx");
            string name = A.S(a.Get(0));
            if (TooLong(t, name))
                return W.Empty;
            if (t.Foreground)
            {
                W.Raise(t, Codes.FgBlock);
                return W.Empty;
            }
            long off = A.I(a.Get(1));
            string cl = A.S(a.Get(2));
            return W.BlockOneTurn(t, "TagReadEx(" + name + ")", () => ReadNow(db, t, name, off, cl, true));
        }

        internal static bool UnknownCluster(TagDb db, string cluster)
        {
            if (cluster.Trim().Length == 0)
                return false;
            foreach (string c in db.Clusters())
                if (C.IEq(c, cluster.Trim()))
                    return false;
            return true;
        }

        /// <summary>The write TagWrite makes: the item checks, then the World's. Waiting for the
        /// write gives its own result (<paramref name="failed"/> = the server's, which is returned and
        /// not raised); else a write its server refuses is a later hardware alarm,
        /// as an assignment's.</summary>
        internal static int WriteName(
            TagDb db,
            CicodeTask t,
            string name,
            Value v,
            long offset,
            string cluster,
            bool wait,
            out bool failed
        )
        {
            failed = false;
            Resolved r = Resolve(db, name, cluster);
            if (!r.Found)
                return Codes.TagNotFound;
            if (r.Item.Length > 0 && r.Item != "v")
                return Codes.InvalidArg;
            var w = TagDb.WVal.Of(v);
            return wait
                ? db.WriteWait(r, w, Flags(t), Index(r, offset), t, out failed)
                : db.WriteAsync(r, w, Flags(t), Index(r, offset), t);
        }

        [Builtin(
            "TagWrite",
            TagArg = 0,
            Doc = "1192756",
            Blocking = true,
            Effects = "writes the tag (asynchronous unless bSynch)",
            Errors = "557 name of 255+ characters; 8201 an item other than .v; 403 unknown cluster; 259 past the tag's array; 282 bSynch in foreground code (raised and returned); 424 tag not found, with bSynch only (returned, not raised; 0 without)",
            Notes = "sValue is converted to the tag's type. Without bSynch a write the tag refuses (257 outside its range with ScaleCheck, 434 not a number, 9 read only) returns 0 and raises a hardware alarm when the write comes back, as an assignment does (the help says no hardware alarm: the code raises it). bSynch 1 blocks until the write is done (one turn) and returns that error, neither raised nor an alarm. A tag that no running task's code, open page or subscription reads is not checked before the write: a refused value answers 0 with no alarm, or with bSynch 257, or 274 for a value of the wrong type."
        )]
        private static Value TagWrite(SimHost h, CicodeTask t, ArgList a)
        {
            var db = Db(h);
            if (db == null)
                return NoWorld("TagWrite");
            string name = A.S(a.Get(0));
            if (TooLong(t, name))
                return W.I(Codes.TagNameTooLong);
            string value = A.S(a.Get(1));
            long off = A.I(a.Get(2));
            bool synch = A.I(a.Get(3)) != 0;
            string cl = A.S(a.Get(4));
            if (synch && t.Foreground)
            {
                W.Raise(t, Codes.FgBlock);
                return W.I(Codes.FgBlock);
            }
            Resolved r = Resolve(db, name);
            int bad =
                r.Item.Length > 0 && r.Item != "v" ? Codes.TagReadOnly
                : UnknownCluster(db, cl) ? Codes.ClusterNotFound
                : PastEnd(r, off) ? Errors.Overrun
                : 0;
            if (bad != 0)
            {
                W.Raise(t, bad);
                return W.I(bad);
            }
            if (value.Length == 0 && r.Tag != null && r.Tag.Type != Types.String)
            {
                if (r.Tag.Type == Types.Real || r.Tag.Type == Types.Digital)
                    return W.I(0); // nothing is written
                if (!Known(h, t, r.Tag))
                    return Late(t, name, synch, Codes.InvalidConversion);
                W.Raise(t, Codes.InvalidConversion);
                return W.I(Codes.InvalidConversion);
            }
            if (r.Tag != null && r.Tag.Type != Types.String)
                value = value.Replace(",", ""); // '1,234' = 1234
            if (r.Tag != null && !Known(h, t, r.Tag))
            {
                Resolved to = Resolve(db, name, cl);
                if (to.Found)
                    return Late(
                        t,
                        name,
                        synch,
                        db.WriteWait(to, TagDb.WVal.Of(Value.Str(value)), Flags(t), Index(to, off), t, out _)
                    );
            }
            int code = WriteName(db, t, name, Value.Str(value), off, cl, synch, out bool failed);
            if (code == Codes.TagNotFound && !failed)
            {
                // the name is looked up after the call: only a call that waits learns of it
                return W.I(synch ? code : 0);
            }
            if (code != 0 && !failed)
            {
                W.Raise(t, code);
                return W.I(code);
            }
            if (synch)
                return W.BlockOneTurn(t, "TagWrite(" + name + ")", () => W.I(code));
            return W.I(0);
        }

        /// <summary>The answer of a write to a tag the client meets first in this call: only a call that
        /// waits learns that the server refused it, and a value of the wrong type is its 274.</summary>
        private static Value Late(CicodeTask t, string name, bool synch, int code) =>
            synch
                ? W.BlockOneTurn(t, "TagWrite(" + name + ")", () =>
                    W.I(code == Codes.InvalidConversion ? Codes.InvalidArg : code)
                )
                : W.I(0);

        /// <summary>The client reads the tag now: a running task's code (or code it calls) or an open page
        /// reads it by name, or a subscription holds it. It checks a value itself then, before the write.</summary>
        private static bool Known(SimHost h, CicodeTask t, TagDef d)
        {
            if (d.Kind == TagDef.Local)
                return true;
            foreach (var (_, s) in h.Subscriptions.Live())
                if (s.Res.Tag == d)
                    return true;
            var db = Db(h)!;
            string? Name(Compiled.TagRef r) => db.ResolveRef(r).Tag?.Name;
            foreach (var task in t.Vm.Scheduler?.Live() ?? new List<CicodeTask> { t })
            {
                if (task.Func != null && t.Vm.TagsRead(task.Func, Name).Contains(d.Name))
                    return true;
                foreach (var f in task.Frames)
                    if (f.Func != null && t.Vm.TagsRead(f.Func, Name).Contains(d.Name))
                        return true;
            }
            foreach (var w in h.World!.Display.Windows)
                if (w.Open && w.Page?.Runtime is Page.PageRun run && run.Reads(d))
                    return true;
            return false;
        }

        [Builtin(
            "TagWriteIntArray",
            TagArg = 0,
            Doc = "1192757",
            Blocking = true,
            Effects = "writes nLength elements of the tag from the array",
            Errors = "424 tag not found; 259 past the tag's array (raised and returned)",
            Notes = "Writes nValueArray elements one by one from nOffset; a refused element is a later hardware alarm, or with bSynch 1 the returned error, as TagWrite's (verify: the array argument is the first element passed by reference)."
        )]
        private static Value TagWriteIntArray(SimHost h, CicodeTask t, ArgList a) =>
            WriteArray(h, t, a, "TagWriteIntArray");

        [Builtin(
            "TagWriteRealArray",
            TagArg = 0,
            Doc = "1192758",
            Blocking = true,
            Effects = "writes nLength elements of the tag from the array",
            Errors = "424 tag not found; 259 past the tag's array (raised and returned)",
            Notes = "As TagWriteIntArray (verify)."
        )]
        private static Value TagWriteRealArray(SimHost h, CicodeTask t, ArgList a) =>
            WriteArray(h, t, a, "TagWriteRealArray");

        private static Value WriteArray(SimHost h, CicodeTask t, ArgList a, string fn)
        {
            var db = Db(h);
            if (db == null)
                return NoWorld(fn);
            string name = A.S(a.Get(0));
            if (TooLong(t, name))
                return W.I(Codes.TagNameTooLong);
            long n = A.I(a.Get(1));
            Value arr = a.Get(2);
            long off = A.I(a.Get(3));
            bool synch = A.I(a.Get(4)) != 0;
            string cl = A.S(a.Get(5));
            if (synch && t.Foreground)
            {
                W.Raise(t, Codes.FgBlock);
                return W.I(Codes.FgBlock);
            }
            int code = 0;
            bool failed = false;
            for (long i = 0; i < n && code == 0; i++)
            {
                Value v;
                if (arr.O is CodeVarRef cr)
                {
                    v = cr.Slot.Get(cr.Element + i, out int e);
                    if (e != 0)
                        break;
                }
                else if (i == 0)
                    v = arr.T == Types.Variant ? Value.Deref(arr) : arr;
                else
                    break;
                code = WriteName(db, t, name, v, off + i, cl, synch, out failed);
            }
            if (code != 0 && !failed)
            {
                W.Raise(t, code);
                return W.I(code);
            }
            return synch ? W.BlockOneTurn(t, fn + "(" + name + ")", () => W.I(code)) : W.I(0);
        }

        // ------------------------------------------------------------------ properties
        /// <summary>[Client]TagReadCachedMode (default 3) for a CachedMode of -1.</summary>
        private static long CachedMode(SimHost h, long mode)
        {
            if (mode != -1)
                return mode;
            string? s = h.World?.Param("Client", "TagReadCachedMode");
            if (string.IsNullOrEmpty(s))
                return 3;
            return Conv.StrToInt(s, out _);
        }

        /// <summary>A tag property a built-in asks for.</summary>
        internal sealed class Asked
        {
            /// <summary>Its value (from the server's answer or the local configuration's), null when
            /// there is none.</summary>
            public Func<TagDef, bool, string?> Get = null!;

            /// <summary>Its names in the client's cache; none: the client knows it without one.</summary>
            public string[] Names = Array.Empty<string>();

            /// <summary>The client's cache does not know the name.</summary>
            public bool NotCached;
        }

        private static readonly string[] Ranges = { "EngUnitsLow", "EngUnitsHigh", "Format", "Units" };

        /// <summary>A property by its TagGetProperty name.</summary>
        internal static Asked ByName(SimHost h, string prop) =>
            new Asked
            {
                Get = (d, server) =>
                    C.IEq(prop, "NetworkNumber") ? TagUnits.Info(h, d, 21)
                    : C.IEq(prop, "UnitType") ? (server ? null : TagUnits.Info(h, d, 12))
                    : C.IEq(prop, "UnitAddress") ? (server ? null : TagUnits.Info(h, d, 13))
                    : C.IEq(prop, "LogicalUnit") ? (server ? null : TagUnits.Info(h, d, 9))
                    : C.IEq(prop, "RecordNumber") ? (server ? null : TagUnits.Info(h, d, 15) ?? d.Info(15))
                    : d.Property(prop, server),
                Names =
                    C.IEq(prop, "TagName") || C.IEq(prop, "FullName") || C.IEq(prop, "ClusterName")
                        ? Array.Empty<string>()
                        : new[] { prop },
                NotCached = !TagDef.IsPropertyName(prop),
            };

        /// <summary>A property by its TagInfo number.</summary>
        internal static Asked ByNumber(SimHost h, int k) =>
            new Asked
            {
                Get = (d, server) =>
                    k == 9 || k == 12 || k == 13 ? (server ? null : TagUnits.Info(h, d, k))
                    : k == 21 ? TagUnits.Info(h, d, k)
                    : k == 15 && !server ? TagUnits.Info(h, d, k) ?? d.Info(k)
                    : d.Info(k, server),
                Names = k == 0 || k == 17 || k == 18 ? Array.Empty<string>() : new[] { InfoName(k) },
            };

        /// <summary>TagInfo's number as the property's name in the client's cache.</summary>
        private static string InfoName(int k) => AssRules.PropertyOf(C.Inv(k), out _) ?? "#" + C.Inv(k);

        private static Value PropertyNow(
            SimHost h,
            TagDb db,
            CicodeTask t,
            string name,
            long mode,
            string cluster,
            Asked asked
        )
        {
            Resolved r = Resolve(db, name, cluster);
            if (!r.Found || r.Tag == null)
            {
                W.Raise(t, UnknownCluster(db, cluster) ? Codes.ClusterNotFound : Codes.TagNotFound);
                return W.Empty;
            }
            TagDef d = r.Tag;
            string? v;
            if (d.Kind == TagDef.Local || mode == 2)
                v = asked.Get(d, false);
            else
            {
                var cache = ProcessData.Of(h).Properties;
                double now = t.Vm.Clock.MonotonicMs();
                v = asked.NotCached && mode == 1 ? null : asked.Get(d, true);
                if (mode == 0)
                    foreach (string n in asked.Names)
                        cache.Keep(d, n, now);
                else if (mode == 1 && v != null)
                {
                    bool here = true;
                    foreach (string n in asked.Names)
                        here &= cache.Ask(d, n, now);
                    if (!here)
                    {
                        W.Raise(t, Codes.PropertyNotReady);
                        return W.Empty;
                    }
                }
                else if (
                    mode == 3
                    && (
                        v == null
                        || asked.NotCached
                        || !Array.TrueForAll(asked.Names, n => cache.Has(d, n, now))
                    )
                )
                    v = asked.Get(d, false); // what the cache does not have comes from the configuration
            }
            if (v == null)
            {
                W.Raise(t, Codes.PropertyNotFound);
                return W.Empty;
            }
            if (mode == 0 && asked.Names.Length > 0)
                t.Error = 0;
            return W.S(A.Cap(v));
        }

        /// <summary><paramref name="f"/> with the task's ErrSet level raised by one: its errors are
        /// raised suppressed (TagInfo / TagInfoEx), never halting or reported.</summary>
        internal static Value Suppressed(CicodeTask t, Func<Value> f)
        {
            t.ErrSetLevel++;
            try
            {
                return f();
            }
            finally
            {
                if (t.ErrSetLevel > 0)
                    t.ErrSetLevel--;
            }
        }

        internal static Value PropertyCall(
            SimHost h,
            CicodeTask t,
            string name,
            long mode,
            string cluster,
            Asked asked,
            string fn,
            bool suppressed = false
        )
        {
            Value Run(Func<Value> f) => suppressed ? Suppressed(t, f) : f();
            return Run(() =>
            {
                var db = Db(h)!;
                mode = CachedMode(h, mode);
                if (mode < 0 || mode > 3)
                {
                    W.Raise(t, Codes.InvalidArg);
                    return W.Empty;
                }
                if (UnknownCluster(db, cluster))
                {
                    W.Raise(t, Codes.ClusterNotFound);
                    return W.Empty;
                }
                if (name.Length == 0)
                {
                    bool scale = fn == "TagGetScale" || fn == "TagScaleStr";
                    W.Raise(t, scale ? Codes.TagNotFound : Codes.InvalidArg);
                    return W.Empty;
                }
                if (mode != 0)
                    return PropertyNow(h, db, t, name, mode, cluster, asked);
                if (t.Foreground)
                {
                    W.Raise(t, Codes.FgBlock);
                    return W.Empty;
                }
                // the answer comes at the task's next turn: TagInfo's suppression covers it too
                return W.BlockOneTurn(t, fn + "(" + name + ")", () =>
                    Run(() => PropertyNow(h, db, t, name, 0, cluster, asked))
                );
            });
        }

        [Builtin(
            "TagGetProperty",
            TagArg = 0,
            Doc = "1192738",
            Errors = "557 name of 255+ characters; 274 empty name or bad mode; 424 tag not found; 348 unknown property; 432 mode 1 before the property has been loaded; 282 mode 0 in foreground code (raised, '' returned)",
            Notes = "Properties of the tag definition (variable.dbf / locvar.dbf, TagDef.Property) and of its I/O device (TagUnits). CachedMode 0 asks the server, blocks one turn and clears the task's error; 1 the client's cache (World.PropertyCache; names with case); 2 the local configuration; 3 the cache, else the configuration; -1 = [Client]TagReadCachedMode (default 3). The server answers -1 for a STRING's DataBitWidth and '0' / '1' for Historian, and has no UnitType, UnitAddress, LogicalUnit or RecordNumber; only it has Deadband."
        )]
        private static Value TagGetProperty(SimHost h, CicodeTask t, ArgList a)
        {
            if (Db(h) == null)
                return NoWorld("TagGetProperty");
            string name = A.S(a.Get(0));
            if (TooLong(t, name))
                return W.Empty;
            string prop = A.S(a.Get(1));
            long mode = a.Count > 2 ? A.I(a.Get(2)) : -1;
            var asked = ByName(h, prop);
            if (C.IEq(prop, "FullName"))
                asked.Get = (d, _) => AsAsked(name, d);
            return PropertyCall(h, t, name, mode, A.S(a.Get(3)), asked, "TagGetProperty");
        }

        /// <summary>The full name: the tag's cluster and its name, spelled (and indexed) as it was asked
        /// for.</summary>
        private static string AsAsked(string name, TagDef d)
        {
            string p = d.Cluster.Length > 0 ? d.Cluster + "." : "";
            string n = name.StartsWith(p, StringComparison.OrdinalIgnoreCase)
                ? name.Substring(p.Length)
                : name;
            int end = d.Name.Length;
            if (!n.StartsWith(d.Name, StringComparison.OrdinalIgnoreCase))
                return p + d.Name; // an equipment reference
            if (end < n.Length && n[end] == '[')
                end = n.IndexOf(']', end) + 1;
            return p + n.Substring(0, end > 0 ? end : n.Length);
        }

        /// <summary>The last TagInfo type (Custom8).</summary>
        private const int LastInfo = 33;

        [Builtin(
            "TagInfo",
            TagArg = 0,
            Doc = "1192741",
            Errors = "348 unknown type; 274 an empty name; 424 tag not found; 432 mode 1 before the property has been loaded (raised suppressed: never halts)",
            Notes = "sType is the type number as text (0 name .. 33 Custom8; 9 the device's place in units.dbf, 12 and 13 the type and address the compiler gave the tag: from the local configuration only; 19 unknown; 21 the device's number) or a property name; CachedMode as TagGetProperty's; errors are raised as under ErrSet(1)."
        )]
        private static Value TagInfo(SimHost h, CicodeTask t, ArgList a)
        {
            if (Db(h) == null)
                return NoWorld("TagInfo");
            string name = A.S(a.Get(0));
            if (TooLong(t, name))
                return W.Empty;
            string type = A.S(a.Get(1)).Trim();
            Asked asked;
            if (type.Length > 0 && (char.IsDigit(type[0]) || type[0] == '-'))
            {
                long k = Conv.StrToInt(type, out _);
                if (name.Length > 0 && (k < 0 || k > LastInfo || k == 19))
                    return UnknownInfo(t);
                asked = ByNumber(h, (int)k);
            }
            else
                asked = ByName(h, type);
            long mode = a.Count > 3 ? A.I(a.Get(3)) : -1;
            return PropertyCall(h, t, name, mode, A.S(a.Get(2)), asked, "TagInfo", suppressed: true);
        }

        private static Value UnknownInfo(CicodeTask t) => Suppressed(t, () =>
            {
                W.Raise(t, Codes.PropertyNotFound);
                return W.Empty;
            });

        [Builtin(
            "TagInfoEx",
            TagArg = 0,
            Doc = "1192742",
            Errors = "348 unknown type; 274 an empty name; 424 tag not found; 432 mode 1 before the property has been loaded (raised suppressed)",
            Notes = "As TagInfo with the type as a number (0..33 without 9, 19 and 23); 10 is the general type (TagInfo's 23)."
        )]
        private static Value TagInfoEx(SimHost h, CicodeTask t, ArgList a)
        {
            if (Db(h) == null)
                return NoWorld("TagInfoEx");
            string name = A.S(a.Get(0));
            if (TooLong(t, name))
                return W.Empty;
            int k = (int)A.Short(A.I(a.Get(1)));
            if (name.Length > 0 && (k < 0 || k > LastInfo || k == 9 || k == 19 || k == 23))
                return UnknownInfo(t);
            long mode = a.Count > 3 ? A.I(a.Get(3)) : -1;
            var asked = ByNumber(h, k == 10 ? 23 : k);
            return PropertyCall(h, t, name, mode, A.S(a.Get(2)), asked, "TagInfoEx", suppressed: true);
        }

        /// <summary>The tag's value at a percentage of its engineering range, in its own format
        /// (and units).</summary>
        internal static string ScaleText(TagDef d, double pct, bool eu)
        {
            var (ez, ef) = d.EngRange();
            double v = d.IsString ? 0 : ez + (ef - ez) * pct / 100.0;
            var (width, dec, flags) = TagTypes.FormatInfo(d.DisplayFormat);
            string pad = (flags & 0x10000) != 0 ? "0" : "";
            string s = Crt.Sprintf("%" + pad + width + "." + dec + "f", PrintfArg.Float(v));
            return eu && d.EngUnits.Length > 0 ? s + " " + d.EngUnits : s;
        }

        [Builtin(
            "TagGetScale",
            TagArg = 0,
            Doc = "1192739",
            Errors = "557 name of 255+ characters; 424 tag not found; 274 bad mode; 282 mode 0 in foreground code (raised, '' returned)",
            Notes = "EngZero + (EngFull - EngZero) * Percent / 100 printed with the tag's format (and ' ' + units with EngUnits 1)."
        )]
        private static Value TagGetScale(SimHost h, CicodeTask t, ArgList a)
        {
            if (Db(h) == null)
                return NoWorld("TagGetScale");
            string name = A.S(a.Get(0));
            if (TooLong(t, name))
                return W.Empty;
            double pct = A.I(a.Get(1));
            bool eu = A.I(a.Get(2)) != 0;
            long mode = a.Count > 3 ? A.I(a.Get(3)) : -1;
            var asked = new Asked { Get = (d, _) => ScaleText(d, pct, eu), Names = Ranges };
            return PropertyCall(h, t, name, mode, A.S(a.Get(4)), asked, "TagGetScale");
        }

        [Builtin(
            "TagScaleStr",
            TagArg = 0,
            Doc = "1192754",
            Errors = "as TagGetScale",
            Notes = "TagGetScale with the arguments (sTag, Percent, EngUnits, ClusterName, CachedMode)."
        )]
        private static Value TagScaleStr(SimHost h, CicodeTask t, ArgList a)
        {
            if (Db(h) == null)
                return NoWorld("TagScaleStr");
            string name = A.S(a.Get(0));
            if (TooLong(t, name))
                return W.Empty;
            double pct = A.I(a.Get(1));
            bool eu = A.I(a.Get(2)) != 0;
            long mode = a.Count > 4 ? A.I(a.Get(4)) : -1;
            var asked = new Asked { Get = (d, _) => ScaleText(d, pct, eu), Names = Ranges };
            return PropertyCall(h, t, name, mode, A.S(a.Get(3)), asked, "TagScaleStr");
        }

        [Builtin(
            "TagRDBReload",
            Status = BuiltinStatus.Stub,
            Returns = "1",
            Doc = "1192744",
            Notes = "The simulator's tag database is the project's tables; nothing to reload: returns 1."
        )]
        private static Value TagRDBReload(SimHost h, CicodeTask t, ArgList a) => W.I(1);

        [Builtin(
            "ReRead",
            Status = BuiltinStatus.Stub,
            Doc = "1193657",
            Notes = "Deprecated; does nothing in the runtime either."
        )]
        private static Value ReRead(SimHost h, CicodeTask t, ArgList a) => Value.Nothing;

        [Builtin(
            "TagResolve",
            TagArg = 0,
            Doc = "1192747",
            Errors = "557 name of 255+ characters (returns -1)",
            Notes = "A handle, of an unknown tag too (the World resolves every tag at once; the handle only counts)."
        )]
        private static Value TagResolve(SimHost h, CicodeTask t, ArgList a)
        {
            var db = Db(h);
            if (db == null)
                return NoWorld("TagResolve");
            string name = A.S(a.Get(0));
            if (TooLong(t, name))
                return W.I(-1);
            var r = Resolve(db, name);
            return W.I(h.Resolves.Add(r.Found ? r.Name : name));
        }

        [Builtin("TagUnresolve", Doc = "1192755", Errors = "274 bad handle (returned)")]
        private static Value TagUnresolve(SimHost h, CicodeTask t, ArgList a)
        {
            long hd = A.I(a.Get(0));
            if (h.Resolves.Get(hd) == null)
                return W.I(Codes.InvalidArg);
            h.Resolves.Free(hd);
            return W.I(0);
        }

        [Builtin(
            "VariableQuality",
            Doc = "1189274",
            Notes = "The argument's quality (a NULL argument: uncertain 0x40)."
        )]
        private static Value VariableQuality(SimHost h, CicodeTask t, ArgList a)
        {
            if (a.Count == 0 || a.Get(0).IsNothing)
                return Value.Int(Types.Quality, 0x40);
            Value v = a.Get(0);
            Value d = v.T == Types.Variant && v.O is Ref ? Value.Deref(v) : v;
            return Value.Int(Types.Quality, unchecked((long)d.Q));
        }

        [Builtin(
            "VariableTimestamp",
            Doc = "1193775",
            Notes = "Type 1 the element's quality timestamp, 2 its value timestamp, any other its timestamp (a constant / local: 0)."
        )]
        private static Value VariableTimestamp(SimHost h, CicodeTask t, ArgList a)
        {
            if (a.Count == 0 || a.Get(0).IsNothing)
                return Value.Int(Types.Timestamp, 0);
            Value v = a.Get(0);
            Value d = v.T == Types.Variant && v.O is Ref ? Value.Deref(v) : v;
            long type = A.I(a.Get(1));
            ulong ts =
                type == 1 ? d.Qts
                : type == 2 ? d.Vts
                : d.Ts;
            return Value.Int(Types.Timestamp, unchecked((long)ts));
        }

        // ------------------------------------------------------------------ subscriptions
        private static void Hook(SimHost h)
        {
            if (h.SubscriptionHook != null || h.World == null)
                return;
            h.SubscriptionHook = h.World.Tags.Subscribe(ch => OnChange(h, ch));
        }

        /// <summary>A value change of a subscribed tag: each callback runs as a new task with the
        /// subscription handle (the runtime builds the call text '%d' and queues it).</summary>
        private static void OnChange(SimHost h, TagChange ch)
        {
            if (ch.Element != "field" && ch.Element != "override" && ch.Element.Length > 0)
                return;
            foreach (var (hd, s) in h.Subscriptions.Live())
            {
                if (s.Callbacks.Count == 0 || s.Vm?.Scheduler == null)
                    continue;
                if (!string.Equals(s.Res.Name, ch.Name, StringComparison.OrdinalIgnoreCase))
                    continue;
                foreach (string cb in s.Callbacks.ToArray())
                    if (Call(s, hd, cb) is CicodeTask task)
                        try
                        {
                            s.Vm.Scheduler.Add(task);
                        }
                        catch (HardwareError) { }
            }
        }

        private static CicodeTask? Call(Subscription s, int hd, string cb)
        {
            var fn = s.Vm!.Library.Function(cb);
            if (fn == null)
                return null;
            try
            {
                return s.Vm.TaskForCall(
                    fn,
                    fn.Args.Length == 0 ? Array.Empty<Value>() : new[] { Value.Long(hd) },
                    false,
                    null,
                    fn.Name
                );
            }
            catch (HardwareError)
            {
                return null;
            }
        }

        /// <summary>A callback is there before the subscription's first value: that calls it too.</summary>
        private static void CallFirst(Subscription s, int hd, string cb)
        {
            var vm = s.Vm!;
            if (vm.Scheduler == null || Arrived(s) || Call(s, hd, cb) is not CicodeTask task)
                return;
            try
            {
                vm.Scheduler.AddWaiting(
                    task,
                    new Wait(TaskState.Wait, "TagSubscribe(" + s.Name + ")") { UntilMs = s.From }
                );
                s.First[cb] = task;
            }
            catch (HardwareError) { }
        }

        private static void Forget(Subscription s, string cb)
        {
            if (!s.First.TryGetValue(cb, out var task))
                return;
            s.First.Remove(cb);
            if (Arrived(s) || task.Done)
                return;
            task.Wait = null;
            task.State = TaskState.Dead;
            task.HaltReason = "TagUnsubscribe";
        }

        private static bool Arrived(Subscription s) => s.Vm!.Clock.MonotonicMs() >= s.From;

        /// <summary>How long a subscription's first value takes.</summary>
        private const double ArriveMs = 10;

        /// <summary>The error of reading a subscription there is not.</summary>
        private const int BadSubscription = 256;

        private static bool EndsIn(string name, string[] parts)
        {
            int dot = name.LastIndexOf('.');
            return dot >= 0 && Array.IndexOf(parts, CitectText.Lower(name.Substring(dot + 1))) >= 0;
        }

        /// <summary>The subscription of a name: the whole tag's (an index is left to the calls that read
        /// it, an item is left out), found or not.</summary>
        private static Subscription Subscribe(SimHost h, CicodeTask t, TagDb db, string name)
        {
            string whole = name.Trim(),
                element = "";
            string Last() => whole.Substring(whole.LastIndexOf('.') + 1);
            void Cut() => whole = whole.Substring(0, whole.LastIndexOf('.'));
            if (EndsIn(whole, TagDb.Items))
                Cut();
            if (EndsIn(whole, TagDb.Elements))
            {
                element = Last();
                Cut();
            }
            Resolved r = Resolve(db, name);
            string cluster = r.Tag?.Cluster ?? "";
            if (cluster.Length == 0)
                foreach (string c in db.Unit.Clusters())
                {
                    cluster = c;
                    break;
                }
            return new Subscription
            {
                Res = new Resolved
                {
                    Kind = r.Kind,
                    Tag = r.Tag,
                    Alarm = r.Alarm,
                    Element = r.Element,
                    Prop = r.Prop,
                    Via = r.Via,
                    Name = r.Found ? r.Name : whole,
                },
                Name = name,
                Element = element,
                Cluster = cluster,
                From = t.Vm.Clock.MonotonicMs() + ArriveMs,
                Vm = t.Vm,
            };
        }

        private static int ScaleMode(string s)
        {
            if (string.Equals(s, "Eng", StringComparison.OrdinalIgnoreCase))
                return 0;
            if (string.Equals(s, "Raw", StringComparison.OrdinalIgnoreCase))
                return 1;
            if (string.Equals(s, "Percent", StringComparison.OrdinalIgnoreCase))
                return 2;
            return -1;
        }

        [Builtin(
            "TagSubscribe",
            TagArg = 0,
            Doc = "1192753",
            Effects = "subscribes the tag; callbacks run as new tasks on each change",
            Errors = "557 name of 255+ characters; 274 bad scale mode or poll time (raised, -1), 274 bad callback (raised; it subscribes)",
            Notes = "An unknown tag is subscribed too: its reads fail with 424. A callback is a public function name, called with the handle for the first value (or the failure to get one) and on every write of the tag. An index in the name is left out: the calls that read a value take one."
        )]
        private static Value TagSubscribe(SimHost h, CicodeTask t, ArgList a)
        {
            var db = Db(h);
            if (db == null)
                return NoWorld("TagSubscribe");
            string name = A.S(a.Get(0));
            if (TooLong(t, name))
                return W.I(-1);
            long poll = a.Count > 1 ? A.I(a.Get(1)) : 250;
            int mode = ScaleMode(a.Count > 2 ? A.S(a.Get(2)) : "Eng");
            string cb = A.S(a.Get(4));
            if (mode < 0 || poll < 1)
            {
                W.Raise(t, Codes.InvalidArg);
                return W.I(-1);
            }
            var s = Subscribe(h, t, db, name);
            s.Mode = mode;
            s.PollMs = (int)poll;
            s.Lightweight = a.Count <= 5 || A.I(a.Get(5)) != 0;
            int hd = h.Subscriptions.Add(s);
            if (cb.Length > 0)
            {
                var fn = t.Vm.Library.Function(cb);
                if (fn == null || fn.Private)
                {
                    W.Raise(t, Codes.InvalidArg);
                    return W.I(hd);
                }
                s.Callbacks.Add(cb);
                Hook(h);
                CallFirst(s, hd, cb);
            }
            return W.I(hd);
        }

        [Builtin("TagUnsubscribe", Doc = "1192755", Errors = "274 bad handle (returned)")]
        private static Value TagUnsubscribe(SimHost h, CicodeTask t, ArgList a)
        {
            long hd = A.I(a.Get(0));
            var s = h.Subscriptions.Get(hd);
            if (s == null)
                return W.I(Codes.InvalidArg);
            foreach (string cb in s.Callbacks)
                Forget(s, cb);
            h.Subscriptions.Free(hd);
            return W.I(0);
        }

        [Builtin(
            "SubscriptionAddCallback",
            Doc = "1192719",
            Errors = "274 bad handle, not a public function, or one the subscription calls already (returned)"
        )]
        private static Value SubscriptionAddCallback(SimHost h, CicodeTask t, ArgList a)
        {
            long hd = A.I(a.Get(0));
            var s = h.Subscriptions.Get(hd);
            string cb = A.S(a.Get(1));
            var fn = cb.Length > 0 ? t.Vm.Library.Function(cb) : null;
            if (s == null || fn == null || fn.Private || Calls(s, cb) >= 0)
                return W.I(Codes.InvalidArg);
            s.Callbacks.Add(cb);
            s.Vm = t.Vm;
            CallFirst(s, (int)hd, cb);
            Hook(h);
            return W.I(0);
        }

        [Builtin(
            "SubscriptionRemoveCallback",
            Doc = "1192726",
            Errors = "274 bad handle or callback (returned)"
        )]
        private static Value SubscriptionRemoveCallback(SimHost h, CicodeTask t, ArgList a)
        {
            var s = h.Subscriptions.Get(A.I(a.Get(0)));
            string cb = A.S(a.Get(1));
            if (s == null || cb.Length == 0)
                return W.I(Codes.InvalidArg);
            int k = Calls(s, cb);
            if (k < 0)
                return W.I(Codes.InvalidArg);
            Forget(s, cb);
            s.Callbacks.RemoveAt(k);
            return W.I(0);
        }

        private static int Calls(Subscription s, string cb) =>
            s.Callbacks.FindIndex(x => string.Equals(x, cb, StringComparison.OrdinalIgnoreCase));

        /// <summary>The subscribed value in the subscription's scale mode: '' with an error until it has
        /// arrived, or when there is none.</summary>
        private static Value SubValue(SimHost h, Subscription s, long offset, out int err)
        {
            err =
                !Arrived(s) ? Codes.NoValueYet
                : !s.Res.Found ? Codes.TagNotFound
                : 0;
            if (err != 0)
                return Value.Str("", Arrived(s) ? WQuality.QualityNoTag : WQuality.QualitySubscribing);
            Value v = Db(h)!
                .ReadResolved(s.Res, offset != 0 ? (int?)offset : null, s.Lightweight, "cicode", out err);
            if (err != 0)
                return Value.Str("", v.Q);
            if (s.Mode == 0 || s.Res.Tag == null || v.T == Types.String || s.Res.Tag.Type == Types.Digital)
                return v;
            TagDef d = s.Res.Tag;
            double x = Types.IsRealType(v.T) ? v.D : v.I;
            if (s.Mode == 1)
                return Value.Real(d.Scaled ? d.ToRaw(x) : x, v.Q, v.Ts, v.Vts, v.Qts);
            var (ez, ef) = d.PercentRange();
            double p = ef != ez ? (x - ez) * 100.0 / (ef - ez) : 0.0;
            return Value.Real(p, v.Q, v.Ts, v.Vts, v.Qts);
        }

        private static Subscription? Sub(SimHost h, CicodeTask t, in Value hv, int bad = Codes.InvalidArg)
        {
            var s = h.Subscriptions.Get(A.I(hv));
            if (s == null)
                W.Raise(t, bad);
            return s;
        }

        [Builtin(
            "SubscriptionGetValue",
            Doc = "1192725",
            Errors = "256 bad handle; 453 no value yet; the tag read's error (raised, '' returned)",
            Notes = "The current value in the subscription's scale mode, quality good and no timestamps (the runtime resets them)."
        )]
        private static Value SubscriptionGetValue(SimHost h, CicodeTask t, ArgList a)
        {
            if (Db(h) == null)
                return NoWorld("SubscriptionGetValue");
            var s = Sub(h, t, a.Get(0), BadSubscription);
            if (s == null)
                return W.Empty;
            Value v = SubValue(h, s, A.I(a.Get(1)), out int err);
            if (err != 0)
            {
                W.Raise(t, err);
                return W.Empty;
            }
            return v.WithQ(Value.QualityGood, 0, 0, 0);
        }

        [Builtin(
            "SubscriptionGetTag",
            Doc = "1192723",
            Errors = "256 bad handle; 453 no value yet; the tag read's error (raised)",
            Notes = "The value with its quality and timestamps."
        )]
        private static Value SubscriptionGetTag(SimHost h, CicodeTask t, ArgList a)
        {
            if (Db(h) == null)
                return NoWorld("SubscriptionGetTag");
            var s = Sub(h, t, a.Get(0), BadSubscription);
            if (s == null)
                return W.Empty;
            Value v = SubValue(h, s, A.I(a.Get(1)), out int err);
            if (err != 0)
                W.Raise(t, err);
            return v;
        }

        [Builtin("SubscriptionGetQuality", Doc = "1192722", Errors = "274 bad handle (raised, returns 0)")]
        private static Value SubscriptionGetQuality(SimHost h, CicodeTask t, ArgList a)
        {
            if (Db(h) == null)
                return NoWorld("SubscriptionGetQuality");
            var s = Sub(h, t, a.Get(0));
            if (s == null)
                return Value.Int(Types.Quality, 0);
            Value v = SubValue(h, s, 0, out _);
            return Value.Int(Types.Quality, unchecked((long)v.Q));
        }

        [Builtin(
            "SubscriptionGetTimestamp",
            Doc = "1192724",
            Errors = "274 bad handle or unknown attribute (raised, returns 0)",
            Notes = "'Timestamp', 'QualityTimestamp' or 'ValueTimestamp' (case-insensitive)."
        )]
        private static Value SubscriptionGetTimestamp(SimHost h, CicodeTask t, ArgList a)
        {
            if (Db(h) == null)
                return NoWorld("SubscriptionGetTimestamp");
            string at = a.Count > 1 ? A.S(a.Get(1)) : "Timestamp";
            var s = Sub(h, t, a.Get(0));
            if (s == null)
                return Value.Int(Types.Timestamp, 0);
            Value v = SubValue(h, s, 0, out _);
            if (string.Equals(at, "Timestamp", StringComparison.OrdinalIgnoreCase))
                return Value.Int(Types.Timestamp, unchecked((long)v.Ts));
            if (string.Equals(at, "QualityTimestamp", StringComparison.OrdinalIgnoreCase))
                return Value.Int(Types.Timestamp, unchecked((long)v.Qts));
            if (string.Equals(at, "ValueTimestamp", StringComparison.OrdinalIgnoreCase))
                return Value.Int(Types.Timestamp, unchecked((long)v.Vts));
            W.Raise(t, Codes.InvalidArg);
            return Value.Int(Types.Timestamp, 0);
        }

        private static string FullName(Subscription s) =>
            (s.Cluster.Length > 0 ? s.Cluster + "." : "")
            + s.Res.Name
            + (s.Element.Length > 0 ? "." + s.Element : "");

        [Builtin(
            "SubscriptionGetInfo",
            Doc = "1192721",
            Errors = "274 bad handle or unknown attribute (raised, '' returned)",
            Notes = "TagName, ClusterName, FullName or ElementName."
        )]
        private static Value SubscriptionGetInfo(SimHost h, CicodeTask t, ArgList a)
        {
            var s = Sub(h, t, a.Get(0));
            if (s == null)
                return W.Empty;
            string at = A.S(a.Get(1));
            if (string.Equals(at, "TagName", StringComparison.OrdinalIgnoreCase))
                return W.S(s.Res.Name);
            if (string.Equals(at, "ClusterName", StringComparison.OrdinalIgnoreCase))
                return W.S(s.Cluster);
            if (string.Equals(at, "FullName", StringComparison.OrdinalIgnoreCase))
                return W.S(FullName(s));
            if (string.Equals(at, "ElementName", StringComparison.OrdinalIgnoreCase))
                return W.S(s.Element);
            W.Raise(t, Codes.InvalidArg);
            return W.Empty;
        }

        [Builtin(
            "SubscriptionGetAttribute",
            Doc = "1192720",
            Errors = "274 bad handle or unknown attribute (raised, '' returned)",
            Notes = "TagName, ClusterName, FullName, Value (as text), ValueQuality (the quality number), ValueTimestamp (seconds since 1970), ValueTimestampMS (its milliseconds)."
        )]
        private static Value SubscriptionGetAttribute(SimHost h, CicodeTask t, ArgList a)
        {
            if (Db(h) == null)
                return NoWorld("SubscriptionGetAttribute");
            var s = Sub(h, t, a.Get(0));
            if (s == null)
                return W.Empty;
            string at = A.S(a.Get(1));
            if (string.Equals(at, "TagName", StringComparison.OrdinalIgnoreCase))
                return W.S(s.Res.Name);
            if (string.Equals(at, "ClusterName", StringComparison.OrdinalIgnoreCase))
                return W.S(s.Cluster);
            if (string.Equals(at, "FullName", StringComparison.OrdinalIgnoreCase))
                return W.S(FullName(s));
            Value v = SubValue(h, s, A.I(a.Get(2)), out int err);
            if (string.Equals(at, "Value", StringComparison.OrdinalIgnoreCase))
            {
                if (err != 0)
                {
                    W.Raise(t, err);
                    return W.Empty;
                }
                return W.S(Text(v));
            }
            if (string.Equals(at, "ValueQuality", StringComparison.OrdinalIgnoreCase))
                return W.S(unchecked((long)v.Q).ToString(CultureInfo.InvariantCulture));
            if (
                string.Equals(at, "ValueTimestamp", StringComparison.OrdinalIgnoreCase)
                || string.Equals(at, "ValueTimestampMS", StringComparison.OrdinalIgnoreCase)
            )
            {
                long ft = unchecked((long)v.Ts);
                long ms = (ft - 116444736000000000L) / 10000;
                if (string.Equals(at, "ValueTimestamp", StringComparison.OrdinalIgnoreCase))
                    return W.S((ft == 0 ? 0 : ms / 1000).ToString(CultureInfo.InvariantCulture));
                return W.S(
                    (ft == 0 ? 0 : ((ms % 1000) + 1000) % 1000).ToString(CultureInfo.InvariantCulture)
                );
            }
            W.Raise(t, Codes.InvalidArg);
            return W.Empty;
        }

        [Builtin(
            "TagGetValue",
            TagArg = 0,
            Doc = "1192740",
            Errors = "557 name of 255+ characters; 274 brackets or an item in the name, bad scale mode, poll time or item; 453 no value yet, 424 tag not found, 259 past the array (raised, '' or 0 returned)",
            Notes = "Non-blocking: the first call for a name, scale mode and poll time subscribes and has no value yet (453). Item 0 the value with its quality and timestamps, 1 the value (quality good, no timestamps), 2 value timestamp, 3 quality, 4 quality timestamp, 5 timestamp."
        )]
        private static Value TagGetValue(SimHost h, CicodeTask t, ArgList a)
        {
            var db = Db(h);
            if (db == null)
                return NoWorld("TagGetValue");
            string name = A.S(a.Get(0));
            long item = A.I(a.Get(1));
            // (a failed call returns the item's type: a QUALITY argument of QualityIsGood converts)
            Value Fail() =>
                item == 3 ? Value.Int(Types.Quality, 0)
                : item == 2 || item == 4 || item == 5 ? Value.Int(Types.Timestamp, 0)
                : W.Empty;
            if (TooLong(t, name))
                return Fail();
            long index = A.I(a.Get(2));
            long poll = a.Count > 3 ? A.I(a.Get(3)) : 250;
            long mode = A.I(a.Get(4));
            if (
                name.IndexOfAny(new[] { '[', ']' }) >= 0
                || EndsIn(name, TagDb.Items)
                || (mode & 0xFFFF) >= 3
                || poll < 1
                || item < 0
                || item > 5
            )
            {
                W.Raise(t, Codes.InvalidArg);
                return Fail();
            }
            var managed = ProcessData.Of(h).Managed;
            string key = mode + " " + poll + " " + name;
            if (!managed.TryGetValue(key, out var s))
            {
                managed[key] = s = Subscribe(h, t, db, name);
                s.Mode = (int)mode;
                if (name.Length == 0)
                    s.From = double.PositiveInfinity;
            }
            Value v = SubValue(h, s, index, out int err);
            if (err != 0)
            {
                if (item == 3)
                    return Value.Int(Types.Quality, unchecked((long)v.Q));
                if (item < 2)
                    W.Raise(t, err);
                return Fail();
            }
            switch (item)
            {
                case 0:
                    return v;
                case 1:
                    return v.WithQ(Value.QualityGood, 0, 0, 0);
                case 2:
                    return Value.Int(Types.Timestamp, unchecked((long)v.Vts));
                case 3:
                    return Value.Int(Types.Quality, unchecked((long)v.Q));
                case 4:
                    return Value.Int(Types.Timestamp, unchecked((long)v.Qts));
                default:
                    return Value.Int(Types.Timestamp, unchecked((long)v.Ts));
            }
        }
    }
}
