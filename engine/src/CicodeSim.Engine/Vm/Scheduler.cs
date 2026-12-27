using System;
using System.Collections.Generic;
using CicodeSim.Compiled;
using CicodeSim.Values;

namespace CicodeSim.Vm
{
    /// <summary>Round-robin over ready tasks.</summary>
    public sealed class Scheduler
    {
        public readonly CicodeVm Vm;

        /// <summary>The live tasks by handle, in the order they were added.</summary>
        public readonly Dictionary<int, CicodeTask> Tasks = new Dictionary<int, CicodeTask>();
        private readonly List<CicodeTask> _order = new List<CicodeTask>();
        private readonly LinkedList<CicodeTask> _queue = new LinkedList<CicodeTask>();
        private int _next = 1;

        public Scheduler(CicodeVm vm)
        {
            Vm = vm;
            vm.Scheduler = this;
        }

        // ------------------------------------------------------------------ tasks that never sleep
        /// <summary>A slice that used its whole allowance counts this much of Unslept, one that ended
        /// in a wait that is over at once (TagRead's turn, Sleep(0)) one.</summary>
        private const int FullSlice = 100;

        /// <summary>From here on a task is looked at for polling, and is a busy one.</summary>
        private const int ProbeFrom = 3;
        internal const int BusyFrom = 3 * FullSlice;

        private readonly List<CicodeTask> _parked = new List<CicodeTask>();
        private ulong _parkedAt;
        private long _parkedEffects;

        /// <summary>The loops that only poll (<see cref="LoopProbe"/>), waiting for simulated time to
        /// move or for something to change: to run them before that would do nothing.</summary>
        public int Parked => _parked.Count;

        /// <summary>A live task polls without sleeping, a busy one calculates.</summary>
        public (bool Polls, bool Busy) Sleepless()
        {
            bool polls = false,
                busy = false;
            foreach (var t in _order)
                if (!t.Done)
                {
                    polls |= t.Poller;
                    busy |= t.Busy;
                }
            return (polls, busy);
        }

        /// <summary>The host's word on a busy task's turn: the instructions of a short one,
        /// <see cref="WholeSlice"/>, or 0 = not now (simulated time is behind: the others first).</summary>
        public Func<CicodeTask, int>? BusyTurn;
        public const int WholeSlice = -1;

        /// <summary>The last Step held a busy task back.</summary>
        public bool HeldBusy { get; private set; }

        /// <summary>Real time the busy tasks ran (Stopwatch ticks).</summary>
        public long BusyTicks { get; private set; }

        private void Unpark()
        {
            if (_parked.Count == 0 || (Vm.Clock.NowFiletime() == _parkedAt && Vm.Effects == _parkedEffects))
                return;
            foreach (var t in _parked)
                _queue.AddLast(t);
            _parked.Clear();
        }

        /// <summary>After a slice of <paramref name="t"/>: true when it is parked.</summary>
        private bool AfterSlice(CicodeTask t)
        {
            if (t.Polls)
            {
                t.Polls = false;
                t.Poller = true;
                t.Probe?.AfterSlice(true);
                t.Unslept = ProbeFrom; // (polling is no calculation)
                Unpark(); // (what ran since the others were parked may concern them)
                _parked.Add(t);
                _parkedAt = Vm.Clock.NowFiletime();
                _parkedEffects = Vm.Effects;
                return true;
            }
            var w = t.Wait;
            if (t.State == TaskState.Ready)
            {
                t.Unslept = Math.Min(BusyFrom, t.Unslept + FullSlice);
                t.Probe?.AfterSlice(false);
            }
            else if (w != null && w.Poll == null && w.Ready(Vm.Clock))
                t.Unslept = Math.Min(BusyFrom, t.Unslept + 1);
            else
            {
                t.Unslept = 0;
                t.Probe = null;
                t.Poller = false;
            }
            if (Vm.Config.ParkPolls && t.Unslept >= ProbeFrom && t.Probe == null && !t.Foreground)
                t.Probe = new LoopProbe();
            return false;
        }

        /// <summary>The live tasks in the order they were added.</summary>
        public IReadOnlyList<CicodeTask> All => _order;

        public int QueueLength => _queue.Count;

        /// <summary>The task Step is running (its slice, or its wake-up in Wake) or ran last; null
        /// before Step has reached one. A host that caught an exception out of Step halts this
        /// task (VM.Current is already restored then).</summary>
        public CicodeTask? LastStepped { get; private set; }

        /// <summary>A live task was added (raised inside Add, after the task is queued).</summary>
        public event Action<CicodeTask>? TaskAdded;

        /// <summary>A task that ended (stopped, halted, died) was dropped from the table: raised
        /// once per added task, at the scheduler's next look at it (the slice it ended in, a
        /// Wake, or the next Add).</summary>
        public event Action<CicodeTask>? TaskEnded;

        private void Drop(CicodeTask t)
        {
            if (Tasks.TryGetValue(t.Handle, out var x) && x == t)
            {
                Tasks.Remove(t.Handle);
                _order.Remove(t);
                TaskEnded?.Invoke(t);
            }
        }

        /// <summary>Drop the ended tasks now (a host that halted a waiting task, before it
        /// lists the tasks).</summary>
        public void DropEnded() => Prune();

        /// <summary>Drop the tasks that have ended (also ones a host halted while they waited).</summary>
        private void Prune()
        {
            List<CicodeTask>? done = null;
            foreach (var t in _order)
                if (t.Done)
                    (done ??= new List<CicodeTask>()).Add(t);
            if (done != null)
                foreach (var t in done)
                    Drop(t);
        }

        /// <summary>The highest task handle (16-bit). Handles wrap around past it.</summary>
        public const int MaxHandle = 0x7FFF;

        private int NextHandle()
        {
            for (int n = 0; n < MaxHandle; n++)
            {
                int h = _next;
                _next = _next >= MaxHandle ? 1 : _next + 1;
                if (!Tasks.ContainsKey(h))
                    return h;
            }
            throw new HardwareError(Errors.Threads, false, Value.Long(-1), "Out of Cicode threads");
        }

        public CicodeTask Add(CicodeTask task)
        {
            Prune();
            if (Tasks.Count >= Vm.Config.Threads)
                throw new HardwareError(Errors.Threads, false, Value.Long(-1), "Out of Cicode threads");
            task.Handle = NextHandle();
            if (!task.Done)
            {
                Tasks[task.Handle] = task;
                _order.Add(task);
                task.State = TaskState.Ready;
                _queue.AddLast(task);
                TaskAdded?.Invoke(task);
            }
            return task;
        }

        /// <summary>A task that starts once its wait is over.</summary>
        public void AddWaiting(CicodeTask t, Wait wait)
        {
            Add(t);
            if (!_queue.Remove(t))
                return;
            t.Wait = wait;
            t.State = wait.State;
        }

        /// <summary>The first turn of a task that was just added, now: inside the turn of the task that
        /// started it. What it throws halts it, not its starter.</summary>
        public void StartNow(CicodeTask t)
        {
            if (!_queue.Remove(t))
                return;
            var outer = LastStepped;
            LastStepped = t;
            try
            {
                Vm.RunSlice(t);
            }
            catch (Exception e)
            {
                t.State = TaskState.Halt;
                t.HaltReason = "VM error: " + e.GetType().Name + ": " + e.Message;
                t.Wait = null;
            }
            finally
            {
                LastStepped = outer;
            }
            if (AfterSlice(t))
                return;
            if (t.State == TaskState.Ready)
                _queue.AddLast(t);
            else if (t.Done)
                Drop(t);
        }

        public CicodeTask Spawn(
            Function fn,
            IReadOnlyList<Value>? args = null,
            bool foreground = false,
            string name = ""
        ) => Add(Vm.TaskForCall(fn, args ?? System.Array.Empty<Value>(), foreground, null, name));

        public CicodeTask Spawn(
            string fnName,
            IReadOnlyList<Value>? args = null,
            bool foreground = false,
            string name = ""
        ) => Add(Vm.TaskForCall(fnName, args ?? System.Array.Empty<Value>(), foreground, null, name));

        private List<CicodeTask>? _wakeList;

        /// <summary>Wake the tasks whose wait is over. Returns how many woke.</summary>
        public int Wake()
        {
            var list = _wakeList ?? new List<CicodeTask>();
            _wakeList = null; // a nested wake gets its own copy
            list.AddRange(_order);
            try
            {
                return WakeFrom(list);
            }
            finally
            {
                list.Clear();
                _wakeList = list;
            }
        }

        private int WakeFrom(List<CicodeTask> tasks)
        {
            int n = 0;
            var clock = Vm.Clock;
            List<CicodeTask>? ended = null;
            foreach (var t in tasks)
            {
                if (t.Done)
                    (ended ??= new List<CicodeTask>()).Add(t);
                else if (t.State == TaskState.Wait || t.State == TaskState.Sleep)
                {
                    var w = t.Wait;
                    if (w == null || w.Ready(clock))
                    {
                        t.Data.Remove("resume");
                        LastStepped = t; // a blocked built-in's result runs here
                        Vm.Resume(t);
                        _queue.AddLast(t);
                        n++;
                    }
                }
            }
            if (ended != null)
                foreach (var t in ended)
                    Drop(t);
            return n;
        }

        /// <summary>The profiler's hook (ctsim/profile): each slice's task and its Stopwatch
        /// ticks; null = not timed.</summary>
        public Action<CicodeTask, long>? SliceTimed;

        /// <summary>Run one slice of the next ready task; false when nothing is ready.</summary>
        public bool Step()
        {
            LastStepped = null;
            HeldBusy = false;
            Wake();
            LastStepped = null;
            Unpark();
            for (var node = _queue.First; node != null; )
            {
                var t = node.Value;
                var next = node.Next;
                int turn =
                    t.State == TaskState.Ready && t.Busy && BusyTurn != null ? BusyTurn(t) : WholeSlice;
                if (turn == 0)
                {
                    HeldBusy = true;
                    node = next;
                    continue;
                }
                _queue.Remove(node);
                node = next;
                if (t.State != TaskState.Ready)
                    continue;
                LastStepped = t;
                bool busy = t.Busy;
                long t1 = busy ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                var timed = SliceTimed;
                var cfg = Vm.Config;
                int ops = cfg.MaxSliceOps;
                if (turn > 0)
                    cfg.MaxSliceOps = turn;
                long t0 = timed != null ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                try
                {
                    Vm.RunSlice(t);
                }
                finally
                {
                    cfg.MaxSliceOps = ops;
                    timed?.Invoke(t, System.Diagnostics.Stopwatch.GetTimestamp() - t0);
                }
                if (busy)
                    BusyTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t1;
                if (AfterSlice(t))
                    return true;
                if (t.State == TaskState.Ready)
                    _queue.AddLast(t);
                else if (t.Done)
                    Drop(t);
                return true;
            }
            return false;
        }

        /// <summary>Run until no task is ready (waiting tasks stay). Returns the slices run.</summary>
        public long Run(long maxSteps = 10000000)
        {
            long n = 0;
            while (n < maxSteps && Step())
                n++;
            return n;
        }

        public List<CicodeTask> Waiting()
        {
            var r = new List<CicodeTask>();
            foreach (var t in _order)
                if (t.State == TaskState.Wait || t.State == TaskState.Sleep)
                    r.Add(t);
            return r;
        }

        public List<CicodeTask> Live()
        {
            var r = new List<CicodeTask>();
            foreach (var t in _order)
                if (!t.Done)
                    r.Add(t);
            return r;
        }
    }
}
