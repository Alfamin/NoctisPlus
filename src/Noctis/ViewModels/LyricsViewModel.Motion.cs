using System.Diagnostics;
using Noctis.Features.LyricMotion;

namespace Noctis.ViewModels;

public partial class LyricsViewModel
{
    internal event Action<TimeSpan>? NativeLyricFrame;
    internal event Action? NativeMotionReset;
    internal event Action? NativeMotionFreeze;
    private double _nativeMotionHandoverUntil;
    private static double MotionNowMs => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
    private bool HasNativeMotionHandover => NativeLyricFrame is not null && MotionNowMs < _nativeMotionHandoverUntil;

    private void BeginNativeMotionHandover()
    {
        if (NativeLyricFrame is not null && LyricMotionFeature.IsEnabled && LyricMotionFeature.Current.Motion)
            _nativeMotionHandoverUntil = MotionNowMs + WordMotion.HandoverMs + 20;
    }

    private void ResetNativeMotion()
    {
        _clock.Reset();
        _nativeMotionHandoverUntil = 0;
        NativeMotionReset?.Invoke();
    }

    private void OnPlayerSeekedForLyrics(object? sender, TimeSpan position)
    {
        IsAutoFollowPaused = false;
        _windowHeldUntil = 0;
        if (position.TotalMilliseconds != _dragTargetMs) ResetNativeMotion();
        _dragTargetMs = double.NaN;
        _seekFloor.Set(position.TotalMilliseconds);
        // Paused: no tick follows, so the line sought to lights now.
        if (_player.State == Models.PlaybackState.Paused && _hasSyncedLyrics && IsSyncTabSelected)
            UpdateActiveLine(GetPlaybackPosition());
    }
}
