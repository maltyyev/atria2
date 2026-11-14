using System.Runtime.InteropServices;
using Atria.Core.Contracts.Audio;
using Atria.Core.Game.Progression;
using Atria.Core.Resources;
using Atria.Core.Resources.Audio;
using Atria.Core.Runtime.Audio;

namespace Atria.Platforms.Xbox;

/// <summary>Owns one XAudio2 engine for shared game effects and PCM music on the game thread.</summary>
public sealed class XboxAudioDevice : IGameAudio, IDisposable
{
    private readonly int ownerThread = Environment.CurrentManagedThreadId;
    private readonly bool initializedCom;
    private readonly List<XboxSoundEffect> effects = [];
    private nint masterVoice;
    private bool disposed;
    private int suspended;

    internal nint Engine { get; private set; }

    public XboxAudioDevice()
    {
        initializedCom = XboxXAudio2.InitializeCom();

        try
        {
            Engine = XboxXAudio2.CreateEngine();
            masterVoice = XboxXAudio2.CreateMasteringVoice(Engine);
        }
        catch
        {
            XboxXAudio2.DestroyVoice(ref masterVoice);
            nint engine = Engine;
            XboxXAudio2.Release(ref engine);
            Engine = engine;
            if (initializedCom)
                XboxXAudio2.UninitializeCom();
            throw;
        }
    }

    public IBufferedSoundEffect LoadEffect(ReadOnlyMemory<byte> wave)
    {
        CheckOwner();
        effects.RemoveAll(static effect => effect.IsDisposed);
        var pcm = PcmWave.Parse(wave);
        if (pcm.Samples.Length == 0)
            throw new InvalidDataException("An effect requires sample frames.");

        var effect = new XboxSoundEffect(Engine, pcm.Info, pcm.Samples);
        effects.Add(effect);
        return effect;
    }

    public void Suspend()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (Interlocked.Exchange(ref suspended, 1) == 0)
            XboxXAudio2.StopEngine(Engine);
    }

    public void Resume()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (Interlocked.Exchange(ref suspended, 0) != 0)
            XboxXAudio2.StartEngine(Engine);
    }

    internal XboxMusicStream PlayFile(string path, float volume)
    {
        CheckOwner();
        return new XboxMusicStream(Engine, path, volume);
    }

    public void Dispose()
    {
        if (disposed)
            return;
        CheckOwner();
        disposed = true;
        foreach (var effect in effects)
            effect.Dispose();
        effects.Clear();
            XboxXAudio2.DestroyVoice(ref masterVoice);
        nint engine = Engine;
        XboxXAudio2.Release(ref engine);
        Engine = engine;
        if (initializedCom)
            XboxXAudio2.UninitializeCom();
    }

    private void CheckOwner()
    {
        if (Environment.CurrentManagedThreadId != ownerThread)
            throw new InvalidOperationException("Create and dispose Xbox audio resources on the game thread.");
        ObjectDisposedException.ThrowIf(disposed || Engine == 0, this);
    }

}

/// <summary>Retains one PCM sample and eight XAudio2 voices for the shared sound rotation.</summary>
internal sealed unsafe class XboxSoundEffect : IBufferedSoundEffect
{
    private readonly int ownerThread = Environment.CurrentManagedThreadId;
    private readonly nint samples;
    private readonly uint sampleBytes;
    private readonly nint[] voices = new nint[SoundEffectRotation.VoiceCount];
    private readonly SoundEffectRotation rotation;
    private bool disposed;
    public bool IsDisposed => disposed;

    public XboxSoundEffect(nint engine, PcmWaveInfo format, ReadOnlyMemory<byte> pcm)
    {
        sampleBytes = checked((uint)pcm.Length);
        samples = (nint)NativeMemory.Alloc(sampleBytes);
        if (samples == 0)
            throw new OutOfMemoryException();
        pcm.Span.CopyTo(new Span<byte>((void*)samples, pcm.Length));

        var adapters = new ISoundEffectVoice[voices.Length];
        try
        {
            for (int i = 0; i < voices.Length; i++)
            {
                voices[i] = XboxXAudio2.CreateSourceVoice(engine, format.Channels, format.SampleRate, format.BitsPerSample);
                adapters[i] = new XboxEffectVoice(voices[i], samples, sampleBytes);
            }
            rotation = new SoundEffectRotation(adapters);
        }
        catch
        {
            for (int i = voices.Length - 1; i >= 0; i--)
                XboxXAudio2.DestroyVoice(ref voices[i]);
            NativeMemory.Free((void*)samples);
            throw;
        }
    }

    public void SetCurrentVolume(int hundredthsDb)
    {
        CheckOwner();
        rotation.SetCurrentVolume(hundredthsDb);
    }

    public void Play()
    {
        CheckOwner();
        rotation.Play();
    }

    public void StopAll()
    {
        CheckOwner();
        rotation.StopAll();
    }

    public void Dispose()
    {
        if (disposed)
            return;
        CheckOwner();
        disposed = true;
        rotation.Dispose();
        for (int i = voices.Length - 1; i >= 0; i--)
            XboxXAudio2.DestroyVoice(ref voices[i]);
        NativeMemory.Free((void*)samples);
    }

    private void CheckOwner()
    {
        if (Environment.CurrentManagedThreadId != ownerThread)
            throw new InvalidOperationException("Use and dispose Xbox sound effects on the game thread.");
        ObjectDisposedException.ThrowIf(disposed, this);
    }

    private sealed class XboxEffectVoice(nint voice, nint samples, uint length) : ISoundEffectVoice
    {
        public void PlayIfIdle()
        {
            if (XboxXAudio2.GetQueuedBuffers(voice) != 0)
                return;
            XboxXAudio2.SubmitBuffer(voice, samples, length, endOfStream: true);
            XboxXAudio2.Start(voice);
        }

        public void StopAndReset()
        {
            XboxXAudio2.Stop(voice);
            XboxXAudio2.Flush(voice);
        }

        public void SetVolume(float amplitude) => XboxXAudio2.SetVolume(voice, amplitude);
        public void Dispose() { }
    }
}

/// <summary>Maps logical music IDs to supplied WAV files and streams one track at a time.</summary>
public sealed class XboxFileMusicTransport(XboxAudioDevice device, string directory, float volume = 1) : IFileMusicTransport, IDisposable
{
    private readonly MusicCatalog catalog = new(directory);
    private XboxMusicStream? stream;
    private float currentVolume = volume;
    private int currentTrack;
    private bool disposed;

    public MusicPlaybackState State
    {
        get
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (stream?.Failure is Exception failure)
                throw new IOException("Xbox music playback failed.", failure);
            return stream is null || stream.Finished ? MusicPlaybackState.Stopped : MusicPlaybackState.Playing;
        }
    }

    public int CapturePlayingTrack() => State == MusicPlaybackState.Playing ? currentTrack : 0;

    public void ValidateTrack(int logicalTrack)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        using var file = new FileStream(catalog.GetPath(logicalTrack), FileMode.Open, FileAccess.Read, FileShare.Read);
        _ = PcmWaveInfo.Read(file);
    }

    public void SetVolume(float value)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!float.IsFinite(value) || value < 0 || value > 1)
            throw new ArgumentOutOfRangeException(nameof(value));
        stream?.SetVolume(value);
        currentVolume = value;
    }

    public void Play(int logicalTrack)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        string path = catalog.GetPath(logicalTrack);
        Stop();
        stream = device.PlayFile(path, currentVolume);
        currentTrack = logicalTrack;
    }

    public void Stop()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        stream?.Dispose();
        stream = null;
        currentTrack = 0;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        Stop();
        disposed = true;
    }
}

/// <summary>Feeds bounded buffers to XAudio2 without loading a complete music track into memory.</summary>
internal sealed class XboxMusicStream : IDisposable
{
    private const int BufferCount = 3;
    private const int BufferBytes = 64 * 1024;
    private readonly FileStream source;
    private readonly XboxPcmBuffer?[] buffers = new XboxPcmBuffer?[BufferCount];
    private readonly Thread worker;
    private nint voice;
    private volatile bool stopping, finished;
    private Exception? failure;
    private bool disposed;

    public PcmWaveInfo Format { get; }
    public bool Finished => finished;
    public Exception? Failure => Volatile.Read(ref failure);

    public XboxMusicStream(nint engine, string path, float volume)
    {
        if (!float.IsFinite(volume) || volume < 0 || volume > 1)
            throw new ArgumentOutOfRangeException(nameof(volume));
        source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferBytes, FileOptions.SequentialScan);
        worker = new Thread(Feed) { IsBackground = true, Name = "Atria Xbox PCM music" };
        try
        {
            Format = PcmWaveInfo.Read(source);
            source.Position = Format.DataOffset;
            voice = XboxXAudio2.CreateSourceVoice(engine, Format.Channels, Format.SampleRate, Format.BitsPerSample);
            XboxXAudio2.SetVolume(voice, volume);
            for (int i = 0; i < BufferCount; i++)
                buffers[i] = new XboxPcmBuffer(BufferBytes);
            worker.Start();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void SetVolume(float volume)
    {
        if (!float.IsFinite(volume) || volume < 0 || volume > 1)
            throw new ArgumentOutOfRangeException(nameof(volume));
        ObjectDisposedException.ThrowIf(voice == 0, this);
        XboxXAudio2.SetVolume(voice, volume);
    }

    private void Feed()
    {
        try
        {
            long remaining = Format.DataLength;
            int next = 0;
            bool started = false;
            while (!stopping)
            {
                uint queued = XboxXAudio2.GetQueuedBuffers(voice);
                if (remaining == 0 && queued == 0)
                {
                    finished = true;
                    return;
                }
                if (remaining > 0 && queued < BufferCount)
                {
                    int length = (int)Math.Min(remaining, BufferBytes / Format.BlockAlign * Format.BlockAlign);
                    var buffer = buffers[next]!;
                    source.ReadExactly(buffer.Bytes[..length]);
                    remaining -= length;
                    XboxXAudio2.SubmitBuffer(voice, buffer.Pointer, (uint)length, endOfStream: remaining == 0);
                    next = (next + 1) % BufferCount;
                    if (!started && (remaining == 0 || queued + 1 >= BufferCount))
                    {
                        XboxXAudio2.Start(voice);
                        started = true;
                    }
                }
                else
                {
                    Thread.Sleep(4);
                }
            }
        }
        catch (Exception error)
        {
            Volatile.Write(ref failure, error);
            finished = true;
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        stopping = true;
        if (worker.IsAlive)
            worker.Join();
        XboxXAudio2.DestroyVoice(ref voice);
        foreach (var buffer in buffers)
            buffer?.Dispose();
        source.Dispose();
    }
}

internal sealed unsafe class XboxPcmBuffer : IDisposable
{
    private readonly int length;
    private nint memory;
    public XboxPcmBuffer(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        this.length = length;
        memory = (nint)NativeMemory.Alloc((nuint)length);
        if (memory == 0)
            throw new OutOfMemoryException();
    }
    public nint Pointer => memory != 0 ? memory : throw new ObjectDisposedException(nameof(XboxPcmBuffer));
    public Span<byte> Bytes => new((void*)Pointer, length);
    public void Dispose()
    {
        NativeMemory.Free((void*)memory);
        memory = 0;
    }
}
