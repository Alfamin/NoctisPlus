using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Noctis.Models;
using Noctis.Services;
using Noctis.ViewModels;
using Xunit;

namespace Noctis.Tests;

/// <summary>
/// Owner #294 (Noctis Plus, after the 1.6.9 merge): the centred no-lyrics page keeps saying what is happening under the
/// player (searching, WordLyrics' state, why there are none) instead of only in a tooltip; and the lyrics credit opens
/// the Search Lyrics window with its word timing choices above the sources.
/// </summary>
public class LyricsCreditWindowTests : IDisposable
{
    private sealed class StubLrcLib : ILrcLibService
    {
        public Func<Task<LrcLibResult?>> GetImpl = () => Task.FromResult<LrcLibResult?>(null);
        public Task<LrcLibResult?> GetLyricsAsync(string artist, string trackName, double durationSeconds, CancellationToken ct = default) => GetImpl();
        public Task<List<LrcLibResult>> SearchLyricsAsync(string artist, string trackName, CancellationToken ct = default) => Task.FromResult(new List<LrcLibResult>());
    }

    private sealed class StubNetEase : INetEaseService
    {
        public Task<LrcLibResult?> SearchLyricsAsync(string artist, string trackName, double durationSeconds, CancellationToken ct = default)
            => Task.FromResult<LrcLibResult?>(null);
    }

    private sealed class SettingsPersistence : TestPersistenceService
    {
        public AppSettings Settings { get; } = new() { NetEaseEnabled = false };
        public override Task<AppSettings> LoadSettingsAsync() => Task.FromResult(Settings);
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "NoctisTests", "creditwindow-" + Guid.NewGuid().ToString("N"));
    public LyricsCreditWindowTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private (LyricsViewModel Vm, PlayerViewModel Player, StubLrcLib LrcLib, List<LyricsSearchViewModel> Shown) Mount()
    {
        var lrcLib = new StubLrcLib();
        var player = new PlayerViewModel(new FakeAudioPlayer(), new FakeLibraryService(), new TestPersistenceService(), new FakeAnimatedCoverService())
        { LyricsAutoDownload = true, LyricsCenterWhenNoLyrics = true };
        var shown = new List<LyricsSearchViewModel>();
        var vm = new LyricsViewModel(player, lrcLib, new StubNetEase(), new MetadataService(), new SettingsPersistence(), new FakeLibraryService())
        {
            ShowLyricsSearchDialog = s => { shown.Add(s); s.StopSearch(); return Task.CompletedTask; },
            ExtraLyricsSources = Array.Empty<Services.Lyrics.OnlineLyricsSource>(),
        };
        vm.NoLyricsSettle = TimeSpan.Zero; // tests read the page at once
        vm.SetLyricsSurfaceVisible(true);
        return (vm, player, lrcLib, shown);
    }

    private Track NewTrack() => new()
    {
        Title = "Test Song", Artist = "Test Artist", Duration = TimeSpan.FromSeconds(200),
        FilePath = Path.Combine(_dir, $"nofile-{Guid.NewGuid():N}.mp3"), SourceType = SourceType.Local,
    };

    private static async Task PumpUntilAsync(Func<bool> done, int budgetMs = 5000)
    {
        var deadline = Environment.TickCount64 + budgetMs;
        while (Environment.TickCount64 < deadline && !done()) { Dispatcher.UIThread.RunJobs(); await Task.Delay(5); }
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task CentredWithNoLyrics_TheSearchShowsUnderThePlayer_ThenLyricsMoveThePageBack()
    {
        var rig = Mount();
        rig.Player.CurrentTrack = NewTrack();
        rig.Vm.EnsureLyricsForCurrentTrack();
        await PumpUntilAsync(() => rig.Vm.IsNoLyricsCentered && !rig.Vm.IsSearching);
        Assert.True(rig.Vm.IsNoLyricsCentered);
        Assert.Equal(rig.Vm.SearchFailedMessage, rig.Vm.NoLyricsStatus);   // why there are none, under the player

        // Owner #317: the next song starts split (cover on the left) while it searches.
        var answer = new TaskCompletionSource<LrcLibResult?>();
        rig.LrcLib.GetImpl = () => answer.Task;
        rig.Player.CurrentTrack = NewTrack();
        rig.Vm.EnsureLyricsForCurrentTrack();
        await PumpUntilAsync(() => rig.Vm.IsSearching);
        Assert.False(rig.Vm.IsNoLyricsCentered);
        Assert.Equal(Localization.Loc.T("Lyrics.SearchingLyrics"), rig.Vm.NoLyricsStatus);

        answer.SetResult(new LrcLibResult { TrackName = "Test Song", ArtistName = "Test Artist", Duration = 200, SyncedLyrics = "[00:01.00]found", PlainLyrics = "found" });
        await PumpUntilAsync(() => rig.Vm.LyricLines.Count > 0);
        Assert.False(rig.Vm.IsNoLyricsCentered);   // lines arrived: still split, no slide
    }

    [AvaloniaFact]
    public async Task TheCredit_OpensTheSearchLyricsWindow()
    {
        var rig = Mount();
        rig.Player.CurrentTrack = NewTrack();
        rig.Vm.EnsureLyricsForCurrentTrack();
        await PumpUntilAsync(() => !rig.Vm.IsSearching);
        await rig.Vm.OpenCreditChoicesCommand.ExecuteAsync(null);
        var window = Assert.Single(rig.Shown);
        Assert.Equal(rig.Vm.CreditChoices().Count(), window.TimingChoices.Count);
        Assert.Equal(window.TimingChoices.Count > 0, window.HasTimingChoices);
    }

    private const string Ttml = "<tt xmlns=\"http://www.w3.org/ns/ttml\"><body><div><p begin=\"1.0\" end=\"2.0\"><span begin=\"1.0\" end=\"1.5\">one</span> <span begin=\"1.5\" end=\"2.0\">two</span></p></div></body></tt>";

    private Track TimedTrack()
    {
        var track = NewTrack();
        File.WriteAllText(track.FilePath, "audio");
        File.WriteAllText(Path.ChangeExtension(track.FilePath, ".ttml"), Services.Lyrics.OnlineTimingSidecar.Mark(Ttml, Services.Lyrics.WordTimingSource.Kugou, 0)!);
        File.WriteAllText(Path.ChangeExtension(track.FilePath, ".elrc"), "[00:01.00]<00:01.00>one <00:01.50>two<00:02.00>");
        return track;
    }

    [AvaloniaFact]
    public async Task SwitchingTheTiming_NamesTheNewOne_AndGoesBackAndForth()
    {
        // Owner #324: the same words from both sources: the lines stay, and so did the old credit; every later pick was refused.
        var keep = Services.Lyrics.OnlineTimingAside.Folder;
        Services.Lyrics.OnlineTimingAside.Folder = Path.Combine(_dir, "kept");
        try
        {
            var rig = Mount();
            rig.Player.CurrentTrack = TimedTrack();
            rig.Vm.EnsureLyricsForCurrentTrack();
            await PumpUntilAsync(() => rig.Vm.CreditShowsOnline);
            Assert.Contains("Kugou", rig.Vm.LyricsCreditText);
            for (var turn = 0; turn < 3; turn++)
            {
                rig.Vm.UseWordLyricsTimingCommand.Execute(null);
                await PumpUntilAsync(() => rig.Vm.CreditShowsWordLyrics);
                Assert.Contains("WordLyrics", rig.Vm.LyricsCreditText);
                Assert.True(rig.Vm.HasCreditChoice);
                Assert.True(rig.Vm.HasCreditOnline);

                rig.Vm.UseOnlineTimingCommand.Execute(null);
                await PumpUntilAsync(() => rig.Vm.CreditShowsOnline);
                Assert.Contains("Kugou", rig.Vm.LyricsCreditText);
                Assert.True(rig.Vm.CreditHasWordLyrics);
            }
        }
        finally { Services.Lyrics.OnlineTimingAside.Folder = keep; }
    }

    [AvaloniaFact]
    public async Task ASourcePickedOverTheTiming_IsNamed_StaysOnTheNextPlay_AndSwitchesBack()
    {
        // Owner #324: LRCLIB picked for a song with word timing: the credit went away with the way back, and the next play undid it.
        var keep = Services.Lyrics.OnlineTimingAside.Folder;
        Services.Lyrics.OnlineTimingAside.Folder = Path.Combine(_dir, "kept");
        try
        {
            var rig = Mount();
            var track = TimedTrack();
            rig.Player.CurrentTrack = track;
            rig.Vm.EnsureLyricsForCurrentTrack();
            await PumpUntilAsync(() => rig.Vm.CreditShowsOnline);
            rig.Vm.ApplySearchedLyrics(track, new LrcLibResult { TrackName = "Test Song", ArtistName = "Test Artist", Duration = 200, SyncedLyrics = "[00:01.00]from lrclib", PlainLyrics = "from lrclib" }, "LRCLIB");
            Assert.Contains("LRCLIB", rig.Vm.LyricsCreditText);
            Assert.True(rig.Vm.HasCreditChoice);
            Assert.Equal(2, rig.Vm.CreditChoices().Count());
            Assert.DoesNotContain(rig.Vm.CreditChoices(), c => c.IsCurrent);
            // An automatic answer that comes in late does not take the pick away.
            rig.Vm.ShowOnlineTiming(track, Services.Lyrics.OnlineTimingSidecar.Mark(Ttml, Services.Lyrics.WordTimingSource.Unison, 0)!, "Unison");
            Assert.Contains("LRCLIB", rig.Vm.LyricsCreditText);

            // The next play (a new page): still the pick, still named.
            await PumpUntilAsync(() => File.Exists(Path.Combine(LyricsViewModel.LyricsCacheDir, track.Id + ".lrc")));
            var next = Mount();
            next.Player.CurrentTrack = track;
            next.Vm.EnsureLyricsForCurrentTrack();
            await PumpUntilAsync(() => next.Vm.LyricLines.Any(l => l.Text == "from lrclib"));
            Assert.Contains(next.Vm.LyricLines, l => l.Text == "from lrclib");
            Assert.Contains("LRCLIB", next.Vm.LyricsCreditText);

            next.Vm.UseOnlineTimingCommand.Execute(null);
            await PumpUntilAsync(() => next.Vm.CreditShowsOnline);
            Assert.Contains("Kugou", next.Vm.LyricsCreditText);
            Assert.DoesNotContain(next.Vm.LyricLines, l => l.Text == "from lrclib");
        }
        finally { Services.Lyrics.OnlineTimingAside.Folder = keep; }
    }

    [Fact]
    public void AnOnlineSongsButtons_StayAliveWhileAnotherSongIsStillBeingFetched()
    {
        // Owner #324: one song being fetched switched every other row's Play or Download off, with no sign of it.
        foreach (var (type, names) in new (Type, string[])[]
        {
            (typeof(ArtistDetailViewModel), ["PlayCatalogSong", "DownloadCatalogSongNow", "QueueCatalogDownload"]),
            (typeof(AlbumDetailViewModel), ["PlayCatalogSong", "DownloadCatalogSong", "QueueCatalogSong"]),
            (typeof(PlaylistViewModel), ["PlayCatalogSong", "DownloadCatalogSong", "QueueCatalogSong"]),
            (typeof(SearchViewModel), ["PlaySong", "DownloadSong", "QueueSongDownload"]),
            (typeof(ForYouShelfViewModel), ["Play", "Download", "QueueDownload"]),
        })
            foreach (var name in names)
            {
                var method = type.GetMethod(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!;
                var command = method.GetCustomAttributes(typeof(CommunityToolkit.Mvvm.Input.RelayCommandAttribute), false).Cast<CommunityToolkit.Mvvm.Input.RelayCommandAttribute>().Single();
                Assert.True(command.AllowConcurrentExecutions, $"{type.Name}.{name}");
            }
    }

    [Fact]
    public void AWordTimingRow_DoesItsChoice_AndClosesTheWindow_ADisabledOneDoesNothing()
    {
        var track = new Track { Title = "Song", Artist = "Artist" };
        var window = new LyricsSearchViewModel(track, ["LRCLIB"], () => Task.FromResult<IReadOnlyList<string>>(["LRCLIB"]),
            (_, _, _, _) => Task.FromResult<IReadOnlyList<Services.Lyrics.LyricsSourceHit>>([]), (_, _) => { });
        var picked = new List<string>();
        var closed = 0;
        window.Closed += (_, _) => closed++;
        Assert.False(window.HasTimingChoices);
        window.TimingChoices.Add(new("Word timing from Kugou", IsCurrent: true, IsEnabled: true, () => picked.Add("Kugou")));
        window.TimingChoices.Add(new("Time with WordLyrics", IsCurrent: false, IsEnabled: false, () => picked.Add("WordLyrics")));
        Assert.True(window.HasTimingChoices);

        window.PickTimingChoiceCommand.Execute(window.TimingChoices[1]);
        Assert.Empty(picked); Assert.Equal(0, closed);
        window.PickTimingChoiceCommand.Execute(window.TimingChoices[0]);
        Assert.Equal(["Kugou"], picked); Assert.Equal(1, closed);
    }
}
