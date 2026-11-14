using System.Runtime.InteropServices;

namespace Atria.Platforms.Xbox;

/// <summary>Small UWP-compatible XAudio2.9 ABI surface used by the Xbox PCM audio owner.</summary>
internal static unsafe class XboxXAudio2
{
    private const uint FlagsNone = 0;
    private const uint ProcessorAny = uint.MaxValue;
    private const uint ChannelsDefault = 0;
    private const uint SampleRateDefault = 0;
    private const uint CommitNow = 0;
    private const uint BufferEndOfStream = 0x0040;
    private const ushort WaveFormatPcm = 1;
    private const float MaximumFrequencyRatio = 2;
    private const int GameMediaCategory = 7;
    private const int RpcChangedMode = unchecked((int)0x80010106);

    private static class EngineSlot
    {
        public const int CreateSourceVoice = 5;
        public const int CreateMasteringVoice = 7;
        public const int Start = 8;
        public const int Stop = 9;
    }

    private static class VoiceSlot
    {
        public const int SetVolume = 12;
        public const int Destroy = 18;
        public const int Start = 19;
        public const int Stop = 20;
        public const int SubmitBuffer = 21;
        public const int Flush = 22;
        public const int GetState = 25;
    }

    private static class UnknownSlot
    {
        public const int Release = 2;
    }

    public static bool InitializeCom()
    {
        int result = CoInitializeEx(0, 0);
        if (result == RpcChangedMode)
            return false;
        Check(result, nameof(CoInitializeEx));
        return true;
    }

    public static void UninitializeCom() => CoUninitialize();

    public static nint CreateEngine()
    {
        nint engine = 0;
        Check(XAudio2Create(&engine, FlagsNone, ProcessorAny), nameof(XAudio2Create));
        return engine;
    }

    public static nint CreateMasteringVoice(nint engine)
    {
        nint voice = 0;
        nint defaultOutputDevice = 0;
        nint noEffectChain = 0;
        var create = (delegate* unmanaged[Stdcall]<nint, nint*, uint, uint, uint, nint, nint, int, int>)Method(engine, EngineSlot.CreateMasteringVoice);
        Check(create(engine, &voice, ChannelsDefault, SampleRateDefault, FlagsNone,
            defaultOutputDevice, noEffectChain, GameMediaCategory), nameof(CreateMasteringVoice));
        return voice;
    }

    public static nint CreateSourceVoice(nint engine, ushort channels, uint sampleRate, ushort bitsPerSample)
    {
        ushort blockAlign = checked((ushort)(channels * bitsPerSample / 8));
        var format = new WaveFormat
        {
            Tag = WaveFormatPcm,
            Channels = channels,
            SampleRate = sampleRate,
            ByteRate = checked(sampleRate * blockAlign),
            BlockAlign = blockAlign,
            BitsPerSample = bitsPerSample
        };
        nint voice = 0;
        nint noCallback = 0;
        nint defaultOutput = 0;
        nint noEffectChain = 0;
        var create = (delegate* unmanaged[Stdcall]<nint, nint*, WaveFormat*, uint, float, nint, nint, nint, int>)Method(engine, EngineSlot.CreateSourceVoice);
        Check(create(engine, &voice, &format, FlagsNone, MaximumFrequencyRatio,
            noCallback, defaultOutput, noEffectChain), nameof(CreateSourceVoice));
        return voice;
    }

    public static void SetVolume(nint voice, float amplitude)
    {
        var set = (delegate* unmanaged[Stdcall]<nint, float, uint, int>)Method(voice, VoiceSlot.SetVolume);
        Check(set(voice, amplitude, CommitNow), nameof(SetVolume));
    }

    public static uint GetQueuedBuffers(nint voice)
    {
        VoiceState state = default;
        var get = (delegate* unmanaged[Stdcall]<nint, VoiceState*, uint, void>)Method(voice, VoiceSlot.GetState);
        get(voice, &state, FlagsNone);
        return state.Queued;
    }

    public static void SubmitBuffer(nint voice, nint samples, uint byteCount, bool endOfStream)
    {
        var buffer = new AudioBuffer
        {
            Flags = endOfStream ? BufferEndOfStream : FlagsNone,
            ByteCount = byteCount,
            Data = samples
        };
        nint noWmaPacketData = 0;
        var submit = (delegate* unmanaged[Stdcall]<nint, AudioBuffer*, nint, int>)Method(voice, VoiceSlot.SubmitBuffer);
        Check(submit(voice, &buffer, noWmaPacketData), nameof(SubmitBuffer));
    }

    public static void Start(nint voice)
    {
        var start = (delegate* unmanaged[Stdcall]<nint, uint, uint, int>)Method(voice, VoiceSlot.Start);
        Check(start(voice, FlagsNone, CommitNow), nameof(Start));
    }

    public static void Stop(nint voice)
    {
        var stop = (delegate* unmanaged[Stdcall]<nint, uint, uint, int>)Method(voice, VoiceSlot.Stop);
        Check(stop(voice, FlagsNone, CommitNow), nameof(Stop));
    }

    public static void Flush(nint voice)
    {
        var flush = (delegate* unmanaged[Stdcall]<nint, int>)Method(voice, VoiceSlot.Flush);
        Check(flush(voice), nameof(Flush));
    }

    public static void DestroyVoice(ref nint voice)
    {
        if (voice == 0)
            return;
        var destroy = (delegate* unmanaged[Stdcall]<nint, void>)Method(voice, VoiceSlot.Destroy);
        destroy(voice);
        voice = 0;
    }

    public static void StartEngine(nint engine)
    {
        var start = (delegate* unmanaged[Stdcall]<nint, int>)Method(engine, EngineSlot.Start);
        Check(start(engine), nameof(StartEngine));
    }

    public static void StopEngine(nint engine)
    {
        var stop = (delegate* unmanaged[Stdcall]<nint, void>)Method(engine, EngineSlot.Stop);
        stop(engine);
    }

    public static void Release(ref nint instance)
    {
        if (instance == 0)
            return;
        var release = (delegate* unmanaged[Stdcall]<nint, uint>)Method(instance, UnknownSlot.Release);
        release(instance);
        instance = 0;
    }

    private static nint Method(nint instance, int slot) => (*(nint**)instance)[slot];

    public static void Check(int result, string operation)
    {
        if (result < 0)
            throw new ExternalException($"{operation} failed (0x{result:X8}).", result);
    }

    [DllImport("xaudio2_9.dll", ExactSpelling = true)]
    private static extern int XAudio2Create(nint* engine, uint flags, uint processor);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(nint reserved, uint mode);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort Tag, Channels;
        public uint SampleRate, ByteRate;
        public ushort BlockAlign, BitsPerSample, ExtraBytes;
    }

    // xaudio2.h packs pointer-bearing x64 records one byte at a time.
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct AudioBuffer
    {
        public uint Flags, ByteCount;
        public nint Data;
        public uint PlayBegin, PlayLength, LoopBegin, LoopLength, LoopCount;
        public nint Context;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct VoiceState
    {
        public nint CurrentContext;
        public uint Queued;
        public ulong SamplesPlayed;
    }
}
