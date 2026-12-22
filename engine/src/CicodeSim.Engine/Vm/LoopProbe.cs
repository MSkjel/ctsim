using System;
using CicodeSim.Compiled;
using CicodeSim.Values;

namespace CicodeSim.Vm
{
    /// <summary>Finds out that a loop only polls: that a task which never sleeps came back to where
    /// it was with nothing changed, in itself or outside, at the same simulated time. Its code is
    /// deterministic, so it goes round the same way until time moves or something else changes; the
    /// scheduler parks it until then (<see cref="Scheduler.Parked"/>). Looked at on backward jumps,
    /// with the state of one earlier jump kept (at the jumps 1, 2, 4, 8 ...: a loop of any length is
    /// found within a few rounds, and a long calculation is copied a few times only).</summary>
    internal sealed class LoopProbe
    {
        private const int FirstLimit = 8;

        private bool _kept;
        private CodeBlock? _code;
        private int _ip,
            _base,
            _sp,
            _frames;
        private Value[] _stack = Array.Empty<Value>();
        private Frame[] _calls = Array.Empty<Frame>();
        private int _error,
            _exprError,
            _tagError,
            _errSetLevel;
        private bool _writeLocal,
            _scaleCheck,
            _echoError,
            _ignoreCase;
        private TagRef? _tagRef;
        private long _effects;
        private ulong _now;
        private long _steps,
            _limit = FirstLimit,
            _round;

        private const int LongestRest = 16;
        private int _rest = 1,
            _left;

        /// <summary>This slice runs without a look at its jumps: a calculation that found nothing in
        /// the slices before is looked at in every second, fourth ... sixteenth slice only.</summary>
        public bool Resting => _left > 0;

        /// <summary>The task used up a slice (<paramref name="polls"/>: or was found to poll).</summary>
        public void AfterSlice(bool polls)
        {
            if (polls)
                (_rest, _left) = (1, 0);
            else if (_left > 0)
                _left--;
            else
            {
                _rest = Math.Min(LongestRest, _rest * 2);
                _left = _rest - 1;
            }
        }

        /// <summary>The task jumps back to <paramref name="ip"/>: true when it only polls.</summary>
        public bool Jump(CicodeVm vm, CicodeTask t, CodeBlock code, int ip, int bas, int sp)
        {
            if (_kept && _now != t.NowFt)
            {
                // time moved: as many jumps as the last round had, so the next is found after two
                _kept = false;
                _limit = Math.Max(FirstLimit, _round);
            }
            if (!_kept)
            {
                Keep(vm, t, code, ip, bas, sp);
                return false;
            }
            _steps++;
            if (ip == _ip && code == _code && _effects == vm.Effects && Same(t, bas, sp))
            {
                _round = _steps;
                _kept = false;
                return true;
            }
            if (_steps >= _limit)
            {
                Keep(vm, t, code, ip, bas, sp);
                _limit *= 2;
            }
            return false;
        }

        private void Keep(CicodeVm vm, CicodeTask t, CodeBlock code, int ip, int bas, int sp)
        {
            _kept = true;
            _steps = 0;
            _code = code;
            _ip = ip;
            _base = bas;
            _sp = sp;
            _frames = t.Frames.Count;
            if (_stack.Length < sp)
                _stack = new Value[sp * 2];
            Array.Copy(t.Stack, _stack, sp);
            if (_calls.Length < _frames)
                _calls = new Frame[_frames * 2];
            t.Frames.CopyTo(_calls);
            _error = t.Error;
            _exprError = t.ExprError;
            _tagError = t.TagError;
            _errSetLevel = t.ErrSetLevel;
            _writeLocal = t.WriteLocal;
            _scaleCheck = t.ScaleCheck;
            _echoError = t.EchoError;
            _ignoreCase = t.IgnoreCaseFlag;
            _tagRef = t.LastTagRef;
            _effects = vm.Effects;
            _now = t.NowFt;
        }

        private bool Same(CicodeTask t, int bas, int sp)
        {
            if (
                sp != _sp
                || bas != _base
                || t.Frames.Count != _frames
                || t.Error != _error
                || t.ExprError != _exprError
                || t.TagError != _tagError
                || t.ErrSetLevel != _errSetLevel
                || t.WriteLocal != _writeLocal
                || t.ScaleCheck != _scaleCheck
                || t.EchoError != _echoError
                || t.IgnoreCaseFlag != _ignoreCase
                || !ReferenceEquals(t.LastTagRef, _tagRef)
            )
                return false;
            // the newest first: a loop's own counter is mostly near the top
            for (int k = sp - 1; k >= 0; k--)
                if (!Same(t.Stack[k], _stack[k]))
                    return false;
            for (int k = 0; k < _frames; k++)
            {
                Frame a = t.Frames[k],
                    b = _calls[k];
                if (a.Code != b.Code || a.Ip != b.Ip || a.Base != b.Base || a.Line != b.Line)
                    return false;
            }
            return true;
        }

        /// <summary>The same value, quality and timestamps.</summary>
        internal static bool Same(in Value a, in Value b) =>
            a.T == b.T
            && a.I == b.I
            && BitConverter.DoubleToInt64Bits(a.D) == BitConverter.DoubleToInt64Bits(b.D)
            && a.Q == b.Q
            && a.Ts == b.Ts
            && a.Vts == b.Vts
            && a.Qts == b.Qts
            && (
                ReferenceEquals(a.O, b.O)
                || (a.O is string x && b.O is string y && x == y)
                || (a.O is StackRef p && b.O is StackRef r && p.Task == r.Task && p.Index == r.Index)
            );

        /// <summary>The built-ins a polling loop may call: they read, or change only what
        /// <see cref="Same(CicodeTask, int, int)"/> compares, and give the same at the same simulated
        /// time while nothing else changes.</summary>
        internal static readonly string[] Reads =
        {
            "Abs",
            "CharToStr",
            "DateAdd",
            "DateSub",
            "EquipGetProperty",
            "ErrMsg",
            "ErrSet",
            "ErrSetLevel",
            "GetArea",
            "HexToStr",
            "IODeviceInfo",
            "IntToReal",
            "IntToStr",
            "IsError",
            "Max",
            "Min",
            "PageGetInt",
            "PageGetStr",
            "PageInfo",
            "ParameterGet",
            "QualityGetPart",
            "QualityIsBad",
            "QualityIsGood",
            "QualityIsOverride",
            "QualityIsUncertain",
            "RealToStr",
            "Round",
            "ServerInfo",
            "Sign",
            "Sleep",
            "SleepMS",
            "StrClean",
            "StrFill",
            "StrFormat",
            "StrLeft",
            "StrLength",
            "StrLower",
            "StrMid",
            "StrPad",
            "StrRight",
            "StrSearch",
            "StrToChar",
            "StrToDate",
            "StrToHex",
            "StrToInt",
            "StrToReal",
            "StrToTime",
            "StrTrim",
            "StrUpper",
            "StrWord",
            "SysTime",
            "SysTimeDelta",
            "TagGetProperty",
            "TagGetValue",
            "TagInfo",
            "TagRead",
            "TagReadEx",
            "TaskHnd",
            "TimeCurrent",
            "TimeToStr",
            "TimestampAdd",
            "TimestampCurrent",
            "TimestampDifference",
            "TimestampFormat",
            "TimestampSub",
            "TimestampToStr",
            "TimestampToTimeInt",
            "UserInfo",
            "WinNumber",
            "_TimeSub",
        };
    }
}
