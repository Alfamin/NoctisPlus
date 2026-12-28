using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noctis.Features.TrueShuffle;
using Noctis.Models;

namespace Noctis.ViewModels;

public enum PlayerShuffleMode { Off, Noctis, EqualChance, NoRepeats, Discovery, NeverPlayed, ForYou }

public partial class PlayerViewModel
{
    internal TrueShuffleService? NativeShuffle { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsShuffleLit)), NotifyPropertyChangedFor(nameof(IsForYouShuffle)), NotifyPropertyChangedFor(nameof(ShowReshuffle))]
    private PlayerShuffleMode _shuffleMode;
    [ObservableProperty] private bool _isShuffleBusy;
    [ObservableProperty] private string _shuffleStatus = "";
    [ObservableProperty] private bool _trueShuffleAvailable;

    public bool IsShuffleLit => ShuffleMode != PlayerShuffleMode.Off || IsShuffleEnabled;
    public bool IsForYouShuffle => ShuffleMode == PlayerShuffleMode.ForYou;
    // Owner #305: the True Shuffle mode and its songs survive a restart. The queue is restored before or after the feature starts.
    private (SavedShuffle Saved, Func<Guid, Track?> Resolve, Guid? Current)? _shuffleToRestore;

    private SavedShuffle? ShuffleToSave() => NativeShuffle?.Session() ?? (_shuffleToRestore is { } waiting && waiting.Current == CurrentTrack?.Id ? waiting.Saved : null);

    private void RestoreShuffle(SavedShuffle? saved, Func<Guid, Track?> resolve)
    {
        _shuffleToRestore = saved is null ? null : (saved, resolve, CurrentTrack?.Id);
        ResumeShuffle();
    }

    /// <summary>Carries the saved session on, once: the restored queue stays as it is. Nothing when something else plays by now.</summary>
    internal void ResumeShuffle()
    {
        if (NativeShuffle is not { } shuffle || _shuffleToRestore is not { } waiting) return;
        _shuffleToRestore = null;
        if (waiting.Current == CurrentTrack?.Id) shuffle.Resume(waiting.Saved, waiting.Resolve);
    }

    internal event Func<bool>? ShuffleMenuRequested;
    internal bool RequestShuffleModes()
    {
        if (ShuffleMenuRequested is not { } handlers) return false;
        foreach (Func<bool> show in handlers.GetInvocationList()) if (show()) return true;
        return false;
    }

    partial void OnIsShuffleEnabledChanged(bool value)
    {
        if (ShuffleMode is PlayerShuffleMode.Off or PlayerShuffleMode.Noctis)
            ShuffleMode = value ? PlayerShuffleMode.Noctis : PlayerShuffleMode.Off;
        OnPropertyChanged(nameof(IsShuffleLit));
        OnPropertyChanged(nameof(ShowReshuffle));
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectShuffleMode(PlayerShuffleMode mode)
    {
        if (NativeShuffle is { } shuffle) return shuffle.SelectAsync(mode);
        if (mode is PlayerShuffleMode.Off or PlayerShuffleMode.Noctis && IsShuffleEnabled != (mode == PlayerShuffleMode.Noctis))
            ToggleShuffle();
        return Task.CompletedTask;
    }

    // Explicit queue intent, not a collection watcher. The service can retain the user's own
    // requests or switch to the list they just played without guessing from collection resets.
    internal event Action<IReadOnlyList<Track>>? ShuffleListStarting;
    internal event Action<IReadOnlyList<Track>>? ShuffleListStarted;
    internal event Action? ShuffleQueueCleared;

    internal void ClearShuffleUpcoming() { QueueReplaced(); ClearQueueCore(notifyShuffle: false); } // owner #111: a mode switch
    internal void PlayShuffleOrder(IList<Track> tracks) => ReplaceQueueAndPlay(tracks, 0, null, notifyShuffle: false);
}
