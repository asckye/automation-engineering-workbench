using System;
using System.Threading;

namespace TiaOpenness.Gui;

internal sealed class WorkbenchInstance : IDisposable
{
    private readonly EventWaitHandle signal;
    private readonly ManualResetEvent stop = new(false);
    private readonly Thread? listener;
    private int disposed;
    internal bool IsFirst { get; }

    internal WorkbenchInstance(string scope, Action activate)
    {
        var name = @"Local\" + scope + "." + TiaMcp.Shared.ApprovalPipe.CurrentSid + ".Activate";
        signal = new EventWaitHandle(false, EventResetMode.AutoReset, name, out var first);
        IsFirst = first;
        if (first)
        {
            // A dedicated listener instead of ThreadPool.RegisterWaitForSingleObject: Unregister
            // returns (even with a wait handle) before the pool releases its reference to the
            // named event, so a restart right after Dispose could still open the dying event and
            // report IsFirst == false. Joining this thread guarantees the event is closed.
            listener = new Thread(() =>
            {
                var handles = new WaitHandle[] { signal, stop };
                while (WaitHandle.WaitAny(handles) == 0 && !stop.WaitOne(0)) activate();
                signal.Dispose();
                stop.Dispose();
            }) { IsBackground = true, Name = "WorkbenchInstance.Activate" };
            listener.Start();
        }
        else signal.Set();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        if (listener == null) { signal.Dispose(); stop.Dispose(); return; }
        stop.Set();
        // The listener closes both handles when its loop ends. Called from inside activate (on the
        // listener thread) we only signal it; otherwise join so the named event is closed on return.
        if (listener != Thread.CurrentThread) listener.Join();
    }
}
