using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Atria.Core.Contracts.Video;
using Atria.Core.Game.Progression;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.System;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml;

namespace Atria.Platforms.Xbox;

/// <summary>Plays the package's converted original startup movies through a XAML video surface.</summary>
public sealed class XboxMoviePlayer(
    DispatcherQueue dispatcher,
    MediaPlayerElement element,
    XboxGameWindow window,
    string moviesRoot,
    Action<string> log)
{
    public MoviePlaybackResult Play(string originalPath, Func<bool> skipRequested, float volume, double maximumSeconds)
    {
        ArgumentNullException.ThrowIfNull(skipRequested);
        string convertedPath = Path.Combine(moviesRoot, Path.GetFileNameWithoutExtension(originalPath).ToLowerInvariant() + ".mp4");
        if (!File.Exists(convertedPath))
            throw new FileNotFoundException("Converted Xbox movie is missing.", convertedPath);

        var file = StorageFile.GetFileFromPathAsync(convertedPath).AsTask().GetAwaiter().GetResult();
        var player = new MediaPlayer
        {
            Source = MediaSource.CreateFromStorageFile(file),
            AudioCategory = MediaPlayerAudioCategory.Movie,
            Volume = Math.Clamp(volume, 0, 1),
            IsLoopingEnabled = false
        };
        var playbackEnded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var surfaceStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Windows.Foundation.TypedEventHandler<MediaPlayer, object> endedHandler = (_, _) => playbackEnded.TrySetResult(true);
        Windows.Foundation.TypedEventHandler<MediaPlayer, MediaPlayerFailedEventArgs> failedHandler = (_, args) =>
            playbackEnded.TrySetException(new IOException($"Xbox movie playback failed: {args.ErrorMessage}"));
        player.MediaEnded += endedHandler;
        player.MediaFailed += failedHandler;

        try
        {
            if (!dispatcher.TryEnqueue(() =>
            {
                try
                {
                    element.SetMediaPlayer(player);
                    element.Visibility = Visibility.Visible;
                    player.Play();
                    surfaceStarted.TrySetResult(true);
                }
                catch (Exception error)
                {
                    surfaceStarted.TrySetException(error);
                }
            }))
                throw new InvalidOperationException("Could not queue the movie surface because the dispatcher is shutting down.");
            surfaceStarted.Task.GetAwaiter().GetResult();

            bool skipped = false, timedOut = false;
            var timer = Stopwatch.StartNew();
            bool wasFocused = window.Focused;
            if (!wasFocused)
                player.Pause();
            while (!playbackEnded.Task.IsCompleted)
            {
                if (window.Closed)
                    throw new OperationCanceledException("The Xbox game session closed during a movie.");

                bool focused = window.Focused;
                if (focused != wasFocused)
                {
                    if (focused) player.Play(); else player.Pause();
                    wasFocused = focused;
                }
                if (focused && skipRequested())
                {
                    skipped = true;
                    break;
                }
                if (maximumSeconds >= 0 && timer.Elapsed.TotalSeconds >= maximumSeconds)
                {
                    timedOut = true;
                    break;
                }
                Thread.Sleep(10);
            }

            if (playbackEnded.Task.IsFaulted)
                playbackEnded.Task.GetAwaiter().GetResult();
            log($"Movie {Path.GetFileName(originalPath)} completed; skipped={skipped}; timedOut={timedOut}; natural={player.PlaybackSession.NaturalVideoWidth}x{player.PlaybackSession.NaturalVideoHeight}.");
            return new(0, 0, 0, skipped, timedOut);
        }
        finally
        {
            player.MediaEnded -= endedHandler;
            player.MediaFailed -= failedHandler;
            player.Pause();
            var detached = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (dispatcher.TryEnqueue(() =>
            {
                try
                {
                    element.SetMediaPlayer(null);
                    element.Visibility = Visibility.Collapsed;
                    player.Dispose();
                    detached.TrySetResult(true);
                }
                catch (Exception error)
                {
                    detached.TrySetException(error);
                }
            }))
            {
                try { detached.Task.GetAwaiter().GetResult(); }
                catch (Exception error) { log($"Movie surface cleanup failed: {error}"); }
            }
            else
            {
                player.Dispose();
                log("Could not detach movie surface because the dispatcher is shutting down.");
            }
        }
    }
}
