using System;

namespace BetterDeaths;

// A finalized address is not a new HUD until the game reports setup (addresses can be reused).
internal sealed class GcdHudSession<T>(Func<nint, bool, T> create) : IDisposable where T : class, IDisposable
{
    internal T? Timeline { get; private set; }
    internal T? History { get; private set; }
    private nint owner, retiring;
    private bool disposed;

    internal void Setup(nint address)
    {
        if (retiring == address) retiring = 0;
    }

    internal bool Owns(nint address) => address != 0 && owner == address;

    internal bool Sync(nint address, bool timeline, bool history)
    {
        // If the replacement becomes discoverable early, wait for the old host's teardown.
        if (disposed || address == 0 || address == retiring || (owner != 0 && owner != address)) return false;
        owner = address;
        if (timeline) Timeline ??= create(address, false);
        else { Timeline?.Dispose(); Timeline = null; }
        if (history) History ??= create(address, true);
        else { History?.Dispose(); History = null; }
        if (Timeline == null && History == null) owner = 0;
        return true;
    }

    internal void FinalizeHost(nint address)
    {
        retiring = address;
        if (owner == address) Release();
    }

    private void Release()
    {
        var timeline = Timeline;
        var history = History;
        Timeline = History = null;
        owner = 0;
        try { history?.Dispose(); }
        finally { timeline?.Dispose(); }
    }

    internal void Suspend()
    {
        Release();
        retiring = 0; // Setup may occur while the lifecycle listeners are unregistered.
    }

    public void Dispose() { disposed = true; Release(); }
}
