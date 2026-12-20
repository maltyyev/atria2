using Atria.Core.Contracts.Input;
using Atria.Core.Contracts.Window;

namespace Atria.Infrastructure.Input;

/// <summary>Capture changes from snapshot-only devices independently of rendering and combat speed.</summary>
public sealed class SampledGamepads : IGamepadChanges, IDisposable
{
    private readonly IGamepadDevice device;
    private readonly IGameWindow window;
    private readonly PadChangeBuffer[] slots = [new(), new(), new(), new()];
    private readonly AutoResetEvent stop = new(false);
    private readonly Thread worker;
    private Exception? failure;

    public SampledGamepads(IGamepadDevice device, IGameWindow window)
    {
        this.device = device;
        this.window = window;
        worker = new Thread(Capture) { Name = "Atria controller input", IsBackground = true };
        worker.Start();
    }

    /// <summary>Only connected slots need fast reads. The worker never calls scene or gameplay code.</summary>
    private void Capture()
    {
        Span<long> probe = stackalloc long[4];
        probe.Clear();
        try
        {
            do
            {
                if (!window.Focused)
                {
                    probe.Clear();
                    if (stop.WaitOne(25)) break;
                    continue;
                }
                bool connected = false;
                long now = Environment.TickCount64;
                for (int i = 0; i < slots.Length; i++)
                {
                    if (now < probe[i]) continue;
                    var sample = device.Read(i);
                    connected |= sample.Connected;
                    if (!sample.Connected) probe[i] = now + 1500;
                    lock (slots)
                        if (window.Focused) slots[i].Submit(sample, Environment.TickCount64);
                }
                if (stop.WaitOne(connected ? 8 : 250)) break;
            } while (!window.Closed);
        }
        catch (Exception error)
        {
            lock (slots) failure = error;
        }
    }

    /// <summary>Propagate platform failures through the session's normal error handler.</summary>
    public PadChange ReadChange(int slot, out bool more)
    {
        lock (slots)
        {
            if (failure is not null) throw new InvalidOperationException("Controller sampling failed.", failure);
            return slots[slot].Read(out more);
        }
    }

    public PadSample Read(int slot) => ReadChange(slot, out _).Sample;
    public void Vibrate(int slot, ushort left, ushort right) => device.Vibrate(slot, left, right);

    public void DiscardChanges()
    {
        lock (slots)
            foreach (var slot in slots) slot.Reset();
    }

    public void Dispose()
    {
        stop.Set();
        worker.Join();
        stop.Dispose();
    }
}
