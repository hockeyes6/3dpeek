using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Peek3D
{
    /// <summary>
    /// Windows ends prevhost.exe as soon as a preview closes, so every file would pay ~120 ms of
    /// process, .NET and Direct3D start-up. Holding one external lock keeps it running between files.
    /// It is released after three minutes without a preview, which ends the process and frees all its memory.
    /// Does nothing if some other program loads the handler into its own process.
    /// </summary>
    static class KeepWarm
    {
        const int IdleLimit = 3 * 60 * 1000;

        [ComVisible(true)]
        sealed class Anchor { }

        static readonly object Sync = new object();
        static readonly Anchor Lock = new Anchor();
        static readonly bool InPrevhost;
        static readonly uint MainThread;
        static readonly Timer Idle;
        static int open;
        static bool held;

        static KeepWarm()
        {
            using (Process p = Process.GetCurrentProcess())
            {
                InPrevhost = string.Equals(p.ProcessName, "prevhost", StringComparison.OrdinalIgnoreCase);
                DateTime oldest = DateTime.MaxValue;
                if (InPrevhost)
                    foreach (ProcessThread t in p.Threads)
                    {
                        try { if (t.StartTime < oldest) { oldest = t.StartTime; MainThread = (uint)t.Id; } }
                        catch (InvalidOperationException) { }
                        catch (System.ComponentModel.Win32Exception) { }
                    }
            }
            Idle = new Timer(OnIdle);
        }

        /// <summary>Returns the thread prevhost made for this handler, or 0 if there is none to clean up.</summary>
        public static uint Opened()
        {
            if (!InPrevhost) return 0;
            lock (Sync)
            {
                open++;
                Idle.Change(Timeout.Infinite, Timeout.Infinite);
                if (!held) { held = true; SetLock(true); }
            }
            uint thread = GetCurrentThreadId();
            return thread == MainThread ? 0 : thread;
        }

        public static void Closed()
        {
            if (!InPrevhost) return;
            lock (Sync)
            {
                if (--open > 0) return;
                Idle.Change(IdleLimit, Timeout.Infinite);
            }
        }

        /// <summary>
        /// prevhost starts one thread per handler and leaves it waiting until the process ends.
        /// Call it only when every outside connection to the handler has been released.
        /// </summary>
        public static void EndThread(uint thread)
        {
            const uint WM_QUIT = 0x12;
            if (thread == 0) return;
            // Not right away: COM is still unwinding the final release on that thread and would swallow the message.
            Timer once = null;
            once = new Timer(delegate
            {
                PostThreadMessage(thread, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
                once.Dispose();
            }, null, Timeout.Infinite, Timeout.Infinite);
            once.Change(500, Timeout.Infinite);
        }

        static void OnIdle(object state)
        {
            lock (Sync)
            {
                if (open > 0 || !held) return;
                held = false;
                SetLock(false);
            }
        }

        /// <summary>
        /// Done on a pool thread because the lock belongs to the calling thread's COM apartment:
        /// taken on a handler's own thread it would disappear with that handler.
        /// </summary>
        static void SetLock(bool on)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                IntPtr unknown = Marshal.GetIUnknownForObject(Lock);
                try { CoLockObjectExternal(unknown, on, true); }
                finally { Marshal.Release(unknown); }
            });
        }

        [DllImport("ole32.dll")] static extern int CoLockObjectExternal(IntPtr unknown, bool on, bool releaseLast);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint message, IntPtr w, IntPtr l);
    }
}
