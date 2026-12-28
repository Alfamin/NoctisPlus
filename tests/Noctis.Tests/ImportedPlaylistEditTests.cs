using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Noctis.Mobile.ViewModels;
using Noctis.Models;
using Noctis.Services.Search;
using Noctis.ViewModels;
using Xunit;

namespace Noctis.Tests;

/// <summary>Owner #325: songs, also ones not in the library, are added to and removed from an imported playlist, on the computer and the phone.</summary>
public class ImportedPlaylistEditTests
{
    private sealed class Imports : IOnlinePlaylistImports
    {
        public Guid Id;
        public List<OnlinePlaylistEntry> Entries = [];
        public readonly List<OnlineSong> Added = [];
        public readonly List<int> Removed = [];
        public int Edits;
        public event Action? Changed;
        public OnlineImportedPlaylist? Read(Guid id) => id == Id ? new(new(Id, "Imported", "https://www.deezer.com/playlist/1", 1, Entries.Count, "", true, false), Entries.Where(e => !Removed.Contains(e.Position)).ToArray()) : null;
        public IReadOnlyList<OnlineImportJob> Snapshot() => Read(Id) is { } p ? [p.Import] : [];
        public Task ImportAsync(string links, CancellationToken ct) => Task.CompletedTask;
        public Task CheckLibraryAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<int> DownloadMissingAsync(Guid id, CancellationToken ct) => Task.FromResult(0);
        public Task RemoveAsync(Guid id, CancellationToken ct) => Task.CompletedTask;
        public bool CanEdit(Guid id) => id == Id;
        public Task EditedAsync(Guid id) { Edits++; Changed?.Invoke(); return Task.CompletedTask; }
        public void SetRemoved(Guid id, IEnumerable<int> positions, bool removed) { if (removed) Removed.AddRange(positions); else Removed.RemoveAll(positions.Contains); Changed?.Invoke(); }
        public Task<int> AddSongsAsync(Guid id, IReadOnlyList<OnlineSong> songs) { Added.AddRange(songs); return Task.FromResult(songs.Count); }
    }

    private static Track Song(string title) => new() { Id = Guid.NewGuid(), Title = title, Artist = "Synthetic", FilePath = TestPaths.Primary("import-edit", title + ".flac"), Duration = TimeSpan.FromMinutes(3) };

    [AvaloniaFact]
    public async Task Phone_ListsSongsAddedByHand_AndRemovesBothKinds()
    {
        var own = Song("Own"); var mine = Song("Mine"); var imports = new Imports();
        var source = new MobileCatalogAlbumTests.Source { PlaylistImports = imports };
        using var rig = MobileFixtures.MakeRig([own, mine], onlineSearch: source);
        var playlist = await rig.Shell.Library.CreatePlaylistAsync("Imported");
        imports.Id = playlist.Id;
        var missing = new OnlineSong("deezer:5", "Not here", "Guest");
        imports.Entries = [new(1, missing, ""), new(2, new("deezer:6", "Own", "Synthetic") { LocalTrackId = own.Id }, "")];
        await rig.Shell.Library.AddToPlaylistAsync(playlist, [own, mine]);
        var current = rig.Shell.CurrentPlaylist(playlist);

        Assert.Equal(["Not here", "Own", "Mine"], rig.Shell.PlaylistPlaybackTracks(current).Select(t => t.Title));

        await rig.Shell.RemoveFromPlaylistAsync(current, [rig.Shell.PlaylistPlaybackTracks(current)[0], own]);
        Assert.Equal([1], imports.Removed);
        Assert.Equal([mine.Id], rig.Shell.CurrentPlaylist(playlist).TrackIds);
        Assert.Equal(1, imports.Edits);

        await rig.Shell.Library.AddToPlaylistAsync(current, [OnlineStandIn.Create(source, missing, false)]);
        Assert.Equal("deezer:5", Assert.Single(imports.Added).Id);
        Assert.Equal([mine.Id], rig.Shell.CurrentPlaylist(playlist).TrackIds); // the import lists it; no id without a file is saved
    }

    [AvaloniaFact]
    public async Task Computer_AddSongs_OffersOnlineSongsAfterTheLibrarys_ForAnImport()
    {
        var own = Song("Night one"); var source = new MobileCatalogAlbumTests.Source();
        var vm = new AddSongsDialogViewModel([own], [], "Imported");
        var online = OnlineStandIn.Create(source, new("deezer:9", "Night two", "Guest"), false);
        IReadOnlyList<Track>? chosen = null; vm.SongsChosen += (_, songs) => chosen = songs;
        vm.ShowOnline([online], new HashSet<string>());
        Assert.True(vm.Results.Last().IsOnline);
        vm.ToggleSelectCommand.Execute(vm.Results.Last());
        vm.AddCommand.Execute(null);
        Assert.Equal("Night two", Assert.Single(chosen!).Title);

        var listed = new AddSongsDialogViewModel([own], [], "Imported");
        listed.ShowOnline([online], new HashSet<string> { "deezer:9" });
        Assert.True(listed.Results.Last().IsInPlaylist); // already there: shown, not tickable
        await Task.CompletedTask;
    }
}
