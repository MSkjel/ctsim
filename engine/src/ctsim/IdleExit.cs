using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace CicodeSim.Host
{
    /// <summary>serve --exit-when-idle and --private: ends a server nobody uses. It is idle while no
    /// client is connected (also before the first one), and ends after the given time of that
    /// (null: never), or at once when the process that started it is gone too: nobody is left who
    /// would connect.</summary>
    internal sealed class IdleExit : IDisposable
    {
        private const int LookMs = 250;

        private readonly SimServer _server;
        private readonly TimeSpan? _after;
        private readonly Action<string> _end;
        private readonly ParentProcess? _parent;
        private readonly Stopwatch _idle = Stopwatch.StartNew();
        private readonly Timer _timer;

        public IdleExit(SimServer server, ParentProcess? parent, TimeSpan? after, Action<string> end)
        {
            _server = server;
            _after = after;
            _end = end;
            _parent = parent;
            _timer = new Timer(_ => Look(), null, LookMs, LookMs);
        }

        private void Look()
        {
            if (_server.ClientCount > 0)
                _idle.Restart();
            else if (_parent != null && _parent.Ended)
                _end("the program that started it has ended");
            else if (_after != null && _idle.Elapsed >= _after)
                _end("nobody was connected for " + _after.Value.TotalSeconds + " s");
        }

        public void Dispose()
        {
            using (var stopped = new ManualResetEvent(false))
                if (_timer.Dispose(stopped))
                    stopped.WaitOne();
        }
    }

    /// <summary>The process that started this one, held open: its id stays its own.</summary>
    internal sealed class ParentProcess : IDisposable
    {
        public readonly int Id;
        private readonly WaitHandle _ended;

        private ParentProcess(int id, SafeWaitHandle handle)
        {
            Id = id;
            _ended = new ManualResetEvent(false) { SafeWaitHandle = handle };
        }

        public bool Ended => _ended.WaitOne(0);

        public void Dispose() => _ended.Dispose();

        /// <summary>Null when it has ended already (its id may be another process's by now), and
        /// off Windows.</summary>
        public static ParentProcess? Find()
        {
            if (!Listener.IsWindows)
                return null;
            using (var me = Process.GetCurrentProcess())
            {
                var info = new ProcessBasicInformation();
                if (NtQueryInformationProcess(me.Handle, 0, ref info, Marshal.SizeOf(info), out _) != 0)
                    return null;
                int id = (int)info.ParentId;
                var h = OpenProcess(Synchronize | QueryLimitedInformation, false, id);
                if (
                    h.IsInvalid
                    || !GetProcessTimes(h, out long started, out _, out _, out _)
                    || started > me.StartTime.ToFileTimeUtc()
                )
                {
                    h.Dispose();
                    return null;
                }
                var p = new ParentProcess(id, h);
                if (!p.Ended)
                    return p;
                p.Dispose();
                return null;
            }
        }

        private const int Synchronize = 0x100000,
            QueryLimitedInformation = 0x1000;

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessBasicInformation
        {
            public IntPtr ExitStatus,
                Peb,
                AffinityMask,
                BasePriority,
                Id,
                ParentId;
        }

        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationProcess(
            IntPtr process,
            int infoClass,
            ref ProcessBasicInformation info,
            int size,
            out int needed
        );

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeWaitHandle OpenProcess(int access, bool inherit, int id);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessTimes(
            SafeWaitHandle process,
            out long created,
            out long exited,
            out long kernel,
            out long user
        );
    }
}
