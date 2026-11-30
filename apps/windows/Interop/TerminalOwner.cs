using System;
using System.Threading;

namespace Bastion.Shell.Interop;

/// <summary>
/// The lifetime of one native terminal (ER-C01). The UI thread reads <see cref="Handle"/> for its short calls; a worker
/// that uses the terminal off the UI thread (SFTP open, an Ansible control-host run) holds a <see cref="NativeLifetime.Lease"/>
/// for its whole native call. <see cref="Close"/> (tab or window close) never waits for a worker: it ends the program
/// first, so an idle wake wait and a blocking open return promptly, then marks the owner released. The native free runs
/// exactly once, on whichever thread ends the last use. No lease starts after <see cref="Close"/>.
/// </summary>
internal sealed class TerminalOwner
{
    private readonly NativeLifetime _life;
    private readonly Action<IntPtr> _close;
    /// <summary>Held by a wake wait in flight; <see cref="Close"/> takes it too, so the handle never vanishes under a wait.</summary>
    private readonly object _waitGate = new();
    private IntPtr _handle;

    public TerminalOwner(IntPtr handle, Action<IntPtr> close, Action<IntPtr> free)
    {
        if (handle == IntPtr.Zero) throw new ArgumentException("no terminal handle", nameof(handle));
        _handle = handle;
        _close = close;
        _life = new NativeLifetime(handle, free, "TerminalSession");
    }

    /// <summary>The handle for a UI-thread call; zero once closed.</summary>
    public IntPtr Handle => Volatile.Read(ref _handle);

    /// <summary>Keep the native terminal alive until the lease is disposed. Throws <see cref="ObjectDisposedException"/> after close.</summary>
    public NativeLifetime.Lease Acquire() => _life.Acquire();

    /// <summary>Wait on the terminal; returns <paramref name="after"/> once closed.</summary>
    public ulong Wait(ulong after, Func<IntPtr, ulong> wait)
    {
        lock (_waitGate)
        {
            var h = _handle;
            return h == IntPtr.Zero ? after : wait(h);
        }
    }

    /// <summary>End the terminal and release the owner. False when it was already closed. Call from the owning thread.</summary>
    public bool Close()
    {
        var h = Volatile.Read(ref _handle);
        if (h == IntPtr.Zero) return false;
        // Closing first wakes a wake wait at once (the core bumps the generation on close) and ends a pending open.
        _close(h);
        lock (_waitGate)
        {
            if (_handle == IntPtr.Zero) return false;
            Volatile.Write(ref _handle, IntPtr.Zero);
        }
        _life.Release(); // frees now when idle, else when the last worker's lease ends
        return true;
    }
}
