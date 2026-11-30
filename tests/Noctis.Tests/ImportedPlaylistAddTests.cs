using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using FreeMusicFinder;
using Noctis.Models;
using Noctis.Services;
using Noctis.ViewModels;
using Xunit;

namespace Noctis.Tests;

/// <summary>Owner #297: songs added to an imported Spotify playlist show on its page and survive the next import check.</summary>
public sealed class ImportedPlaylistAddTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "NoctisTests", "import-add-" + Guid.NewGuid().ToString("N"));

    public ImportedPlaylistAddTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private Track Song(string title)
    {
        var path = Path.Combine(_dir, title + ".flac");
        File.WriteAllText(path, "synthetic");
        return new Track { Id = Guid.NewGuid(), Title = title, Artist = "Synthetic", FilePath = path, Duration = TimeSpan.FromSeconds(60) };
    }

    private (SidebarViewModel Sidebar, FakeLibraryService Library, PersistenceService Persistence) Rig(params Track[] songs)
    {
        var persistence = new PersistenceService(_dir);
        var library = new FakeLibraryService();
        library.TrackList.AddRange(songs);
        return (new SidebarViewModel(persistence, library), library, persistence);
    }

    [AvaloniaFact]
    public async Task ASongAddedToAnImportedPlaylist_ShowsOnItsPage()
    {
        var matched = Song("Matched");
        var added = Song("Added by hand");
        var (sidebar, library, persistence) = Rig(matched, added);
        var playlist = new Playlist { Name = "Imported", TrackIds = [matched.Id, added.Id] };
        sidebar.Playlists.Add(playlist);
        var player = new PlayerViewModel(new FakeAudioPlayer(), library, persistence, new FakeAnimatedCoverService());
        var vm = new PlaylistViewModel(playlist, player, library, persistence, sidebar);
        var until = Environment.TickCount64 + 5000;
        while (vm.Tracks.Count < 2 && Environment.TickCount64 < until) { Dispatcher.UIThread.RunJobs(); await Task.Delay(5); }

        CatalogSong missing = new("spotify:a", "Missing", [new("", "Singer")], 180, null);
        vm.ShowImportedEntries([new(1, missing, null, ""), new(2, null, matched.Id, "")]);

        Assert.Equal(3, vm.Rows.Count);
        Assert.Same(added, vm.Rows[2]);
    }

    [AvaloniaFact]
    public async Task TheNextImportCheck_KeepsSongsAddedAtTheEnd_AndGoesOnFilling()
    {
        var matched = Song("Matched");
        var added = Song("Added by hand");
        var landed = Song("Downloaded later");
        var (sidebar, _, _) = Rig(matched, added, landed);
        var id = Guid.NewGuid();
        await sidebar.ApplyImportedPlaylistAsync(id, "Imported", "Imported from Spotify", [matched.Id], create: true, expected: []);
        await sidebar.AddTracksToPlaylistsAsync([id], [added]);

        await sidebar.ApplyImportedPlaylistAsync(id, "Imported", "Imported from Spotify", [landed.Id, matched.Id], create: false, expected: [matched.Id]);

        Assert.Equal([landed.Id, matched.Id, added.Id], sidebar.Playlists.Single(p => p.Id == id).TrackIds);

        // A song taken out or moved is still an edit the import must not overwrite.
        sidebar.Playlists.Single(p => p.Id == id).TrackIds.Remove(landed.Id);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sidebar.ApplyImportedPlaylistAsync(id, "Imported", "Imported from Spotify", [landed.Id, matched.Id], create: false, expected: [landed.Id, matched.Id]));
        Assert.StartsWith("PLAYLIST_EDITED:", refused.Message);
    }
}
