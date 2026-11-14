using Atria.Core.Contracts.Presentation;
using Atria.Core.Contracts.Window;
using Atria.Core.Presentation.UI;
using Atria.Core.Runtime.Timing;

namespace Atria.Core.Runtime;

/// <summary>Platform resources supplied by Windows-only integration probes.</summary>
internal sealed class GameSessionProbeHost(GameSession session, IGameWindow window, ITextRasterizer rasterizer, IDisposable lifetime,
    Action<int, byte[]> seedSave) : IDisposable
{
    public GameSession Session { get; } = session;
    public IGameWindow Window { get; } = window;
    /// <summary>Seeds exact fixture bytes from the test host, without exposing store paths to Core.</summary>
    public void SeedSave(int slot, byte[] bytes) => seedSave(slot, bytes);
    /// <summary>Releases the text backend and all native resources owned by the probe.</summary>
    public void Dispose()
    {
        try { UnicodeText.ReleaseRasterizer(rasterizer); }
        finally { lifetime.Dispose(); }
    }
}

/// <summary>Creates one native host for an existing session integration scenario.</summary>
internal delegate GameSessionProbeHost GameSessionProbeHostFactory(string root, string musicRoot, string output, double maximumSeconds, bool muted);
