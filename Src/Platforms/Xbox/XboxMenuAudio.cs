using Atria.Core.Contracts.Audio;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace Atria.Platforms.Xbox;

/// <summary>Plays the menu track and its original button effects from packaged WAV files.</summary>
public interface IXboxMenuAudio : IFileMusicTransport, IDisposable
{
    bool HasFailures { get; }
    void PlayEffect(int effectId);
    void Suspend();
    void Resume();
}

public sealed class XboxMenuAudio : IXboxMenuAudio
{
    private static readonly (int Id, string Name)[] menuEffects =
    [
        (0, "MAINMENU"),
        (1, "POPMENU"),
        (2, "CHIPINS"),
        (3, "SELECT"),
        (4, "CANCEL")
    ];

    private readonly Action<string> log;
    private readonly Action<string>? mediaFailure;
    private readonly Dictionary<int, MediaPlayer> effects = [];
    private MediaPlayer? music;
    private bool disposed;
    private bool resumeMusic;
    private bool hasFailures;
    private bool suspended;

    private XboxMenuAudio(Action<string> log, Action<string>? mediaFailure)
    {
        this.log = log;
        this.mediaFailure = mediaFailure;
    }

    public static async Task<XboxMenuAudio> LoadAsync(string assetsRoot, Action<string> log, Action<string>? mediaFailure = null)
    {
        var result = new XboxMenuAudio(log, mediaFailure);
        string musicPath = Path.Combine(assetsRoot, "Music", "Track02.wav");
        result.music = await result.CreatePlayerAsync(musicPath);
        if (result.music is not null)
            result.music.IsLoopingEnabled = true;

        foreach (var effect in menuEffects)
        {
            var player = await result.CreatePlayerAsync(Path.Combine(assetsRoot, "Effects", effect.Name + ".wav"));
            if (player is not null)
                result.effects.Add(effect.Id, player);
        }

        return result;
    }

    public MusicPlaybackState State => music is null
        ? MusicPlaybackState.Unavailable
        : music.PlaybackSession.PlaybackState == MediaPlaybackState.Playing ? MusicPlaybackState.Playing : MusicPlaybackState.Stopped;
    public bool HasFailures => hasFailures;

    public int CapturePlayingTrack() => State == MusicPlaybackState.Playing ? 1 : 0;

    public void ValidateTrack(int logicalTrack)
    {
        if (logicalTrack != 1)
            throw new ArgumentOutOfRangeException(nameof(logicalTrack), "This menu host has only the opening track.");
    }

    public void SetVolume(float value)
    {
        if (music is not null)
            music.Volume = Math.Clamp(value, 0, 1);
    }

    public void Play(int logicalTrack)
    {
        ThrowIfDisposed();
        ValidateTrack(logicalTrack);
        if (music is null)
            return;
        music.PlaybackSession.Position = TimeSpan.Zero;
        music.Play();
    }

    public void Stop()
    {
        if (music is null)
            return;
        music.Pause();
        music.PlaybackSession.Position = TimeSpan.Zero;
    }

    public void Suspend()
    {
        if (suspended)
            return;
        suspended = true;
        resumeMusic = music?.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
        music?.Pause();
        foreach (var effect in effects)
        {
            bool playing = effect.Value.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
            if (playing) effect.Value.Pause();
        }
    }

    public void Resume()
    {
        if (!suspended)
            return;
        if (resumeMusic) music?.Play();
        resumeMusic = false;
        suspended = false;
    }

    public void PlayEffect(int effectId)
    {
        ThrowIfDisposed();
        if (!effects.TryGetValue(effectId, out MediaPlayer? player))
        {
            log($"Menu effect {effectId} is unavailable.");
            return;
        }

        player.PlaybackSession.Position = TimeSpan.Zero;
        player.Play();
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        music?.Dispose();
        foreach (var player in effects.Values)
            player.Dispose();
        effects.Clear();
    }

    private async Task<MediaPlayer?> CreatePlayerAsync(string path)
    {
        try
        {
            StorageFile file = await StorageFile.GetFileFromPathAsync(path);
            var player = new MediaPlayer { Source = MediaSource.CreateFromStorageFile(file) };
            player.MediaFailed += (_, args) => ReportFailure($"Media playback failed for {Path.GetFileName(path)}: {args.ErrorMessage}");
            return player;
        }
        catch (Exception error)
        {
            ReportFailure($"Menu media load failed for {Path.GetFileName(path)}: {error}");
            return null;
        }
    }

    private void ReportFailure(string message)
    {
        hasFailures = true;
        log(message);
        mediaFailure?.Invoke(message);
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);
}
