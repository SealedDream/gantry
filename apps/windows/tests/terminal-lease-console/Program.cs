// ER-C01 checks for TerminalOwner (the native terminal's lifetime): a Files open on a worker holds a lease; a tab or
// window close never waits for it, never frees under it, frees exactly once, and admits no lease after close.
using Bastion.Shell.Interop;

var failures = 0;
void Check(bool ok, string name) { Console.WriteLine((ok ? "PASS " : "FAIL ") + name); if (!ok) failures++; }
var T = TimeSpan.FromSeconds(10);

TerminalOwner Make(IntPtr h, Action<IntPtr>? close, Action<IntPtr> free) => new(h, close ?? (_ => { }), free);

// 1. Close before the worker starts: the open is refused, the terminal freed once at close.
{
    var freed = 0;
    var o = Make(new IntPtr(11), null, _ => freed++);
    Check(o.Close(), "close before start closes");
    Check(freed == 1, "close before start frees at once");
    var refused = false;
    try { o.Acquire().Dispose(); } catch (ObjectDisposedException) { refused = true; }
    Check(refused, "open after close is refused");
    Check(o.Handle == IntPtr.Zero, "UI handle is gone after close");
}

// 2. Close while a Files open is borrowing: close returns at once, free waits for the open.
{
    var freed = 0; var closed = 0;
    var h = new IntPtr(0x2222);
    var o = Make(h, _ => Interlocked.Increment(ref closed), x => { if (x == h) Interlocked.Increment(ref freed); });
    using var inOpen = new ManualResetEventSlim(); using var finish = new ManualResetEventSlim();
    var used = IntPtr.Zero; var freedDuring = -1;
    var worker = Task.Run(() =>
    {
        using var lease = o.Acquire();
        inOpen.Set();
        finish.Wait(T);
        used = lease.Handle;
        freedDuring = Volatile.Read(ref freed);
    });
    Check(inOpen.Wait(T), "open started");
    var sw = System.Diagnostics.Stopwatch.StartNew();
    Check(o.Close(), "tab close during the open");
    Check(sw.ElapsedMilliseconds < 1000, $"tab close does not wait for the open ({sw.ElapsedMilliseconds} ms)");
    Check(Volatile.Read(ref closed) == 1, "close wakes the native terminal at once");
    Check(Volatile.Read(ref freed) == 0, "terminal not freed under the open");
    var refused = false;
    try { o.Acquire().Dispose(); } catch (ObjectDisposedException) { refused = true; }
    Check(refused, "no new lease after close");
    finish.Set();
    Check(worker.Wait(T), "open finished");
    Check(used == h && freedDuring == 0, "the open used the live handle until it ended");
    Check(Volatile.Read(ref freed) == 1, "terminal freed once, when the open ended");
}

// 3. Late result: the open succeeds after the tab closed; the child is disposed, the parent freed once after it.
{
    var freed = 0; var childDisposed = 0; var order = new List<string>();
    var o = Make(new IntPtr(33), null, _ => { lock (order) order.Add("parent"); freed++; });
    using var go = new ManualResetEventSlim();
    var open = Task.Run(() =>
    {
        using (o.Acquire()) { go.Wait(T); lock (order) order.Add("child made"); }
        return "child";
    });
    Thread.Sleep(50);
    o.Close();
    go.Set();
    var child = open.Result;
    if (o.Handle == IntPtr.Zero) { childDisposed++; lock (order) order.Add("child disposed"); } // the UI's late-result check
    Check(childDisposed == 1, "late child is disposed");
    Check(freed == 1, "parent freed exactly once after a late result");
    Check(order[0] == "child made" && order.Contains("parent"), "parent freed only after the open's last native use");
}

// 4. Double close (tab close then window close): one close call to native, one free.
{
    var freed = 0; var closed = 0;
    var o = Make(new IntPtr(44), _ => closed++, _ => freed++);
    Check(o.Close(), "first close");
    Check(!o.Close(), "second close is a no-op");
    Check(closed == 1 && freed == 1, "closed and freed once");
}

// 5. Outstanding wake wait: close wakes it, then frees; the wait never sees a freed handle.
{
    var freed = 0;
    using var woke = new ManualResetEventSlim(); using var inWait = new ManualResetEventSlim();
    var o = Make(new IntPtr(55), _ => woke.Set(), _ => Interlocked.Increment(ref freed));
    var freedInWait = -1;
    var waiter = Task.Run(() => o.Wait(7, _ => { inWait.Set(); woke.Wait(T); freedInWait = Volatile.Read(ref freed); return 8UL; }));
    Check(inWait.Wait(T), "wake wait started");
    var sw = System.Diagnostics.Stopwatch.StartNew();
    o.Close();
    Check(sw.ElapsedMilliseconds < 1000, $"close ends the wake wait promptly ({sw.ElapsedMilliseconds} ms)");
    Check(waiter.Wait(T) && waiter.Result == 8 && freedInWait == 0, "wait returned before the free");
    Check(o.Wait(9, _ => 99UL) == 9, "wait after close returns at once");
    Check(freed == 1, "freed once after the wait");
}

// 6. Failed open: the lease ends on the exception path and the free still happens once.
{
    var freed = 0;
    var o = Make(new IntPtr(66), null, _ => freed++);
    var t = Task.Run(() => { using var l = o.Acquire(); Thread.Sleep(30); throw new InvalidOperationException("no sftp"); });
    o.Close();
    try { t.Wait(T); } catch (AggregateException) { }
    Check(freed == 1, "failed open still frees the terminal once");
}

// 7. Whole-window close: many tabs, each with opens racing their close; exactly one free each, never under a lease.
{
    var owners = Enumerable.Range(1, 16).Select(i =>
    {
        var s = new int[3]; // freed, active, early
        var o = Make(new IntPtr(100 + i), null, _ => { if (Volatile.Read(ref s[1]) != 0) s[2] = 1; Interlocked.Increment(ref s[0]); });
        return (o, s);
    }).ToList();
    var work = owners.SelectMany(x => Enumerable.Range(0, 8).Select(k => Task.Run(() =>
    {
        try { using var l = x.o.Acquire(); Interlocked.Increment(ref x.s[1]); Thread.Sleep(k % 4); Interlocked.Decrement(ref x.s[1]); }
        catch (ObjectDisposedException) { }
    }))).ToArray();
    foreach (var x in owners) x.o.Close();
    Task.WaitAll(work, T);
    Check(owners.All(x => x.s[0] == 1), "window close: every terminal freed exactly once");
    Check(owners.All(x => x.s[2] == 0), "window close: no terminal freed under a lease");
}

Console.WriteLine(failures == 0 ? "OK all terminal lease checks" : $"FAIL {failures} check(s)");
return failures == 0 ? 0 : 1;
