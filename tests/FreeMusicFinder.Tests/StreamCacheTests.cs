using System.Text;
using FreeMusicFinder;
using Noctis.Services.Search;

namespace FreeMusicFinder.Tests;

/// <summary>Owner #87: playing a song streams it into a cache, never into the library; "Add to songs" puts it there.</summary>
internal static class StreamCacheTests
{
    private static BotTrack Track(string title, Func<CancellationToken, Task>? before = null) =>
        new(title, "Artist", null, "Artist - " + title, async (output, _, ct) =>
        {
            if (before is not null) await before(ct);
            await output.WriteAsync(Encoding.ASCII.GetBytes("fLaC stream data"), ct); return "flac";
        }) { Request = new(title, "Artist") };

    public static async Task RunAsync()
    {
        Choices(); Folders(); Purging(); Copying(); PhoneRoomAndPaths(); ParallelFileChecks();
        await PhonePlayNeverSaves();
        await PlayedSongsStayOutOfTheLibrary();
        await DownloadAfterAFailure();
        await AddWhileStillDownloading();
        await KeepSurvivesRestart();
        Exclusions();
    }

    private static void Choices()
    {
        Check.Section("Keep played songs: 7 / 30 / 90 days or forever");
        Check.Equal(7, StreamCache.Days("7 days") ?? 0, "7 days");
        Check.Equal(30, StreamCache.Days("30 days") ?? 0, "30 days");
        Check.Equal(30, StreamCache.Days(null) ?? 0, "no choice yet: 30 days");
        Check.Equal(30, StreamCache.Days("something odd") ?? 0, "an unknown value falls back to 30 days");
        Check.True(StreamCache.Days("Forever") is null, "Forever keeps them");
        Check.True(StreamCache.Choices.Contains(StreamCache.DefaultChoice), "the default is one of the choices");
        Check.Equal(StreamCache.LowDiskCap, StreamCache.Cap(null, 1024L * 1024 * 1024) ?? 0, "even Forever shrinks to 1 GB when the drive is almost full");
        Check.True(StreamCache.Cap(null, long.MaxValue) is null, "Forever has no size limit while there is room");
        Check.Equal(StreamCache.NormalCap, StreamCache.Cap(30, long.MaxValue) ?? 0, "a day limit also caps the cache at 20 GB");
    }

    private static void Folders()
    {
        Check.Section("the stream cache lives outside the roaming profile and outside library folders");
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var data = Path.Combine(roaming, "Noctis Plus", "plugin-data", "dev.moshi.freemusicfinder");
        Check.Equal(Path.Combine(local, "Noctis Plus", "stream-cache"), StreamCache.Folder(data),
            "a roaming profile keeps its gigabytes of audio in the local AppData folder");
        var test = @"C:\Some\Profile\plugin-data\dev.moshi.freemusicfinder";
        Check.Equal(Path.Combine(test, "stream-cache"), StreamCache.Folder(test), "any other profile keeps it beside its data");
        Check.True(StreamCache.Contains(@"C:\Cache", @"C:\Cache\Artist - Song.flac") && !StreamCache.Contains(@"C:\Cache", @"C:\Cache2\x.flac")
            && !StreamCache.Contains(@"C:\Cache", null), "only files inside the cache count as streamed");

        // Fallbacks: Play must always work, so a cache that cannot be used saves into the library as before.
        var usable = Path.Combine(Check.NewFolder("stream-usable"), "stream-cache");
        Check.True(StreamCache.Usable(usable) && Directory.Exists(usable) && !Directory.EnumerateFileSystemEntries(usable).Any(),
            "a writable cache is used, is made when missing, and its write check leaves nothing behind");
        var blocked = Path.Combine(Check.NewFolder("stream-blocked"), "a-file");
        File.WriteAllText(blocked, "a file where the cache folder should be");
        Check.True(!StreamCache.Usable(blocked), "a cache that cannot be made or written is not used");
        Check.True(StreamCache.Fits(@"C:\Users\Someone\AppData\Local\Noctis Plus\stream-cache", "Artist - Song [1234abcd]"), "a normal name fits");
        Check.True(!StreamCache.Fits(@"C:\Users\Someone\AppData\Local\Noctis Plus\stream-cache", new string('x', 200)), "a name past the player's path limit does not");
    }

    private static void ParallelFileChecks()
    {
        Check.Section("#307 the phone's matcher asks the files eight at a time and finds exactly what the one-by-one matcher finds");
        var songs = Enumerable.Range(0, 200).Select(i => new LocalSong(Guid.NewGuid(), "Artist " + i % 7, "Song " + i, "content://docs/tree/x/song" + i + ".mp3", TimeSpan.FromSeconds(180))).ToArray();
        var gone = new HashSet<string>(songs.Where((_, i) => i % 5 == 0).Select(s => s.Path));
        var asked = 0;
        bool Exists(string path) { Interlocked.Increment(ref asked); return !gone.Contains(path); }
        var sequential = new PlaylistMatcher(songs, Exists);
        var each = asked; asked = 0;
        var parallel = new PlaylistMatcher(songs, Exists, parallel: true);
        Check.Equal(each, asked, "every song is asked once either way");
        foreach (var i in new[] { 0, 1, 5, 6, 99, 100, 199 })
        {
            var request = new MusicRequest("Song " + i, "Artist " + i % 7, 180);
            Check.Equal(sequential.Find(request)?.Id ?? Guid.Empty, parallel.Find(request)?.Id ?? Guid.Empty, $"song {i}: the same answer, a missing file is not found");
        }
        Check.True(parallel.Find(new MusicRequest("Song 5", "Artist 5", 180)) is null && parallel.Find(new MusicRequest("Song 6", "Artist 6", 180)) is not null, "a song whose file is gone is not owned, the others are");
    }

    private static void PhoneRoomAndPaths()
    {
        Check.Section("#309 the room is asked where the cache is, not at the drive root (Android: / has 49 MB, /data 7 GB)");
        var app = Path.Combine(Path.GetTempPath(), "data", "no_backup", "finder", "stream-cache");
        Check.Equal(Path.GetFullPath(app), StreamCache.VolumeFor(app, false), "off Windows the folder itself is asked");
        Check.Equal(@"C:\", StreamCache.VolumeFor(@"C:\Users\Someone\cache", true), "Windows still asks the drive");
        var folder = Check.NewFolder("stream-room");
        Check.True(StreamCache.FreeSpace(folder) is > 0 and < long.MaxValue, "a real folder reports real room");
        var longApp = "/data/user/0/com.alfamin.noctisplus/no_backup/finder/stream-cache";
        var name = "Some Artist, Another Artist - A fairly long song title (Deluxe Edition Remastered) [1234abcd]";
        Check.True(StreamCache.Fits(longApp, name, false), "a long app folder and a long name still fit on the phone (only the name has a limit)");
        Check.True(!StreamCache.Fits(longApp, new string('x', 250), false), "a name past 255 bytes does not");
        Check.True(!StreamCache.Fits(@"C:\Users\Someone\AppData\Local\Noctis Plus\stream-cache", new string('x', 200), true), "Windows keeps the whole-path limit");
    }

    private static async Task PhonePlayNeverSaves()
    {
        Check.Section("#309 the phone never saves a played song into the library, even when its cache cannot be used");
        var root = Check.NewFolder("stream-phone");
        var library = new SpotifyPlaylistTests.Library();
        var blocked = Path.Combine(root, "not-a-folder"); File.WriteAllText(blocked, "a file where the cache folder should be");
        var songs = Path.Combine(root, "songs");
        using var downloads = new Downloads(_ => { }) { CacheFolder = blocked }; downloads.SetPaused(true);
        BotTrack Make(MusicRequest r) => Track(r.Title);
        var phone = new DiscoveryActions(library, downloads, Make, () => songs, () => true) { PlayFallsBackToLibrary = false };
        await Check.ThrowsAsync<IOException>(() => phone.QueueAsync([DiscoveryTests.Song("deezer:9", "Played")], true, default, stream: true),
            "a cache that cannot be used says so instead of saving into the library");
        Check.Equal(0, downloads.History.Count, "and nothing was queued for the library");
        Check.True(!Directory.Exists(songs) || !Directory.EnumerateFiles(songs).Any(), "no file went into the song folder");

        var computer = new DiscoveryActions(library, downloads, Make, () => songs, () => true);
        var queued = await computer.QueueAsync([DiscoveryTests.Song("deezer:9", "Played")], true, default, stream: true);
        Check.Equal(1, queued.Added, "the computer keeps its old fallback: Play saves into the library when the cache cannot be used");
        Check.True(downloads.History.Count == 1 && !downloads.IsCached(downloads.History[0]), "into the library folder");
    }

    private static void Purging()
    {
        Check.Section("played songs are deleted after the chosen days, oldest first past the size limit, never while in use");
        var cache = Check.NewFolder("stream-purge");
        string Song(string name, int daysAgo, int bytes = 10)
        {
            var path = Path.Combine(cache, name);
            File.WriteAllBytes(path, new byte[bytes]);
            var at = DateTime.UtcNow.AddDays(-daysAgo);
            File.SetLastWriteTimeUtc(path, at); File.SetLastAccessTimeUtc(path, at);
            return path;
        }
        var old = Song("old.flac", 40); var recent = Song("recent.flac", 3); var replayed = Song("replayed.flac", 40);
        StreamCache.Touch(replayed);
        var busy = Song("busy.flac", 40); var held = Song("held.flac", 40);
        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var removed = StreamCache.Purge(cache, 30, DateTime.UtcNow, keep: f => f == busy);
            Check.Equal(1, removed, "only the one song not played for 30 days goes");
        }
        Check.True(!File.Exists(old) && File.Exists(recent), "an old song is deleted, a recent one kept");
        Check.True(File.Exists(replayed), "playing a song again starts its days over");
        Check.True(File.Exists(busy), "a song still downloading is kept");
        Check.True(File.Exists(held), "a song open in the player is kept (it is deleted next time)");
        Check.Equal(0, StreamCache.Purge(cache, null, DateTime.UtcNow), "Forever deletes nothing while there is room");
        Check.Equal(0, StreamCache.Purge(Path.Combine(cache, "missing"), 30, DateTime.UtcNow), "a cache that was never made is fine");

        var full = Check.NewFolder("stream-cap");
        var oldest = Path.Combine(full, "a.flac"); var middle = Path.Combine(full, "b.flac"); var newest = Path.Combine(full, "c.flac");
        foreach (var (path, ago) in new[] { (oldest, 3), (middle, 2), (newest, 1) })
        {
            File.WriteAllBytes(path, new byte[100]);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-ago)); File.SetLastAccessTimeUtc(path, DateTime.UtcNow.AddDays(-ago));
        }
        Check.Equal(2, StreamCache.Purge(full, null, DateTime.UtcNow, maxBytes: 150), "over the size limit the least recently played go first");
        Check.True(!File.Exists(oldest) && !File.Exists(middle) && File.Exists(newest), "the most recently played song stays");
    }

    private static void Copying()
    {
        Check.Section("Add to songs copies the song and its lyrics, never over an existing file");
        var cache = Check.NewFolder("stream-copy-cache"); var library = Path.Combine(Check.NewFolder("stream-copy-library"), "Noctis Free Music");
        var song = Path.Combine(cache, "Artist - Song.flac");
        File.WriteAllText(song, "fLaC song"); File.WriteAllText(Path.Combine(cache, "Artist - Song.lrc"), "[00:01.00]line");
        File.WriteAllText(Path.Combine(cache, "Artist - Song 2.flac"), "another song");
        var copy = StreamCache.CopyToLibrary(song, library);
        Check.True(File.ReadAllText(copy) == "fLaC song" && File.Exists(Path.Combine(library, "Artist - Song.lrc")), "song and lyrics are copied, the folder is made");
        Check.True(!File.Exists(Path.Combine(library, "Artist - Song 2.flac")), "a song with a longer name is not taken along");
        Check.True(File.Exists(song), "the cached copy stays (it may be playing)");
        Check.True(!Directory.EnumerateFiles(library, "*.adding").Any(), "no half-copied file is left behind");
        File.WriteAllText(copy, "the user's own file");
        StreamCache.CopyToLibrary(song, library);
        Check.Equal("the user's own file", File.ReadAllText(copy), "an existing file of the same name is never overwritten");
    }

    private static async Task PlayedSongsStayOutOfTheLibrary()
    {
        Check.Section("a played song is saved in the stream cache and never announced to the library; Add copies it");
        var root = Check.NewFolder("stream-play"); var cache = Path.Combine(root, "cache"); var library = Path.Combine(root, "library");
        var announced = new List<string>();
        void Saved(object? _, string path) { lock (announced) announced.Add(path); }
        OnlineMusicSearch.FileSaved += Saved;
        try
        {
            using var queue = new Downloads(_ => { }) { CacheFolder = cache };
            var notices = new List<string>();
            queue.Finished += text => { lock (notices) notices.Add(text); };
            var played = queue.Start(Track("Played"), cache, priority: true);
            await Check.UntilAsync(() => played.State == DownloadState.Saved, "the played song is saved");
            Check.True(played.SavedPath is { } p && p.StartsWith(cache, StringComparison.OrdinalIgnoreCase), "into the stream cache");
            Check.True(queue.IsCached(played) && played.KeepIn is null, "as played only");
            lock (announced) Check.Equal(0, announced.Count, "the library is not told about it");
            await Task.Delay(50);
            lock (notices) Check.Equal(0, notices.Count, "stream-only completion never says it was saved to the library");
            var (path, pending) = queue.Keep(played, library);
            Check.True(!pending && path is not null && File.Exists(path) && path.StartsWith(library, StringComparison.OrdinalIgnoreCase), "Add copies it into the library folder");
            lock (announced) Check.True(announced.Count == 1 && announced[0] == path, "and announces exactly that copy to the library");
            Check.Equal(Path.GetFullPath(library), played.KeepIn ?? "", "the song remembers it was added");

            var downloaded = queue.Start(Track("Downloaded"), library, priority: true);
            await Check.UntilAsync(() => downloaded.State == DownloadState.Saved, "an explicit download is saved");
            Check.True(!queue.IsCached(downloaded), "into the library, as before");
            lock (announced) Check.True(announced.Contains(downloaded.SavedPath!), "and announced to the library as before");

            var readOnly = Path.Combine(root, "not-a-folder.txt"); File.WriteAllText(readOnly, "a file where a folder should be");
            var again = queue.Start(Track("Again"), cache, priority: true);
            await Check.UntilAsync(() => again.State == DownloadState.Saved, "another played song");
            await Check.ThrowsAsync<IOException>(() => Task.Run(() => queue.Keep(again, Path.Combine(readOnly, "sub"))), "a copy that cannot be made says so");
            Check.True(again.KeepIn is null, "and the song stays played-only, so Add can be pressed again");
        }
        finally { OnlineMusicSearch.FileSaved -= Saved; }
    }

    private static async Task DownloadAfterAFailure()
    {
        Check.Section("#324 Download on a song that failed before starts it again, also after a restart");
        var root = Check.NewFolder("stream-failed"); var cache = Path.Combine(root, "cache"); var library = Path.Combine(root, "library");
        var store = Path.Combine(root, "queue.json"); var fail = true;
        BotTrack Make(MusicRequest r) => new(r.Title, r.Artist, null, r.Artist + " - " + r.Title, async (output, _, ct) =>
        {
            if (fail) throw new InvalidOperationException("no luck");
            await output.WriteAsync("fLaC test data"u8.ToArray(), ct); return "flac";
        }) { Request = r };
        DiscoveryActions Actions(Downloads d) => new(new SpotifyPlaylistTests.Library(), d, Make, () => library, () => true);
        CatalogSong played = DiscoveryTests.Song("deezer:1", "Played"), listed = DiscoveryTests.Song("deezer:2", "Listed");
        using (var queue = new Downloads(_ => { }, store, Make) { CacheFolder = cache })
        {
            await Actions(queue).QueueAsync([played], true, default, stream: true);
            await Actions(queue).QueueAsync([listed], false, default);
            await Check.UntilAsync(() => queue.History.Count == 2 && queue.History.All(d => d.State == DownloadState.Failed), "a played song and a listed one both fail");
        }
        fail = false;
        using (var queue = new Downloads(_ => { }, store, Make) { CacheFolder = cache })
        {
            await Actions(queue).QueueAsync([played], true, default);
            await Check.UntilAsync(() => Directory.Exists(library) && Directory.EnumerateFiles(library, "*Played*.flac").Any(), "Download fetches the played song that failed, into the library");
            await Actions(queue).QueueAsync([listed], false, default);
            await Check.UntilAsync(() => Directory.EnumerateFiles(library, "*Listed*.flac").Any(), "Add to downloads starts the listed song that failed");
        }
    }

    private static async Task AddWhileStillDownloading()
    {
        Check.Section("Add while the song is still arriving: it joins the library as soon as it is saved");
        var root = Check.NewFolder("stream-pending"); var cache = Path.Combine(root, "cache"); var library = Path.Combine(root, "library");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var announced = new List<string>();
        void Saved(object? _, string path) { lock (announced) announced.Add(path); }
        OnlineMusicSearch.FileSaved += Saved;
        try
        {
            using var queue = new Downloads(_ => { }) { CacheFolder = cache };
            var song = queue.Start(Track("Arriving", ct => release.Task.WaitAsync(ct)), cache, priority: true);
            await Check.UntilAsync(() => song.State == DownloadState.Running, "the song is downloading");
            var (path, pending) = queue.Keep(song, library);
            Check.True(pending && path is null, "Add is accepted while it downloads");
            lock (announced) Check.Equal(0, announced.Count, "no saved-file/WordLyrics event before the transfer is complete");
            Check.False(Directory.Exists(library), "Add intent does not create a partial library copy");
            release.SetResult();
            await Check.UntilAsync(() => File.Exists(Path.Combine(library, song.Track.FileName + ".flac")), "the finished song is copied into the library");
            lock (announced) Check.Equal(1, announced.Count, "and announced once");
        }
        finally { OnlineMusicSearch.FileSaved -= Saved; }
    }

    private static async Task KeepSurvivesRestart()
    {
        Check.Section("an Add that waits for its download survives a restart");
        var root = Check.NewFolder("stream-restart"); var cache = Path.Combine(root, "cache"); var library = Path.Combine(root, "library");
        var store = Path.Combine(root, "queue.json"); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var queue = new Downloads(_ => { }, store, r => Track(r.Title)) { CacheFolder = cache })
        {
            var song = queue.Start(Track("Restarted", async ct => { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); }), cache, priority: true);
            await entered.Task;
            queue.Keep(song, library);
        }
        using (var restored = new Downloads(_ => { }, store, r => Track(r.Title)) { CacheFolder = cache })
        {
            var song = restored.History.Single();
            Check.Equal(Path.GetFullPath(library), song.KeepIn ?? "", "the library folder is remembered");
            await Check.UntilAsync(() => File.Exists(Path.Combine(library, song.Track.FileName + ".flac")), "after the restart the song finishes and is copied");
        }
    }

    private static void Exclusions()
    {
        Check.Section("the library never takes songs from the stream cache, even inside a library folder");
        var cache = Path.Combine(Check.NewFolder("stream-excluded"), "stream-cache");
        Noctis.Services.LibraryExclusions.Register(cache);
        try
        {
            Check.True(Noctis.Services.LibraryExclusions.IsExcluded(Path.Combine(cache, "a.flac")), "a cached song is excluded");
            Check.True(!Noctis.Services.LibraryExclusions.IsExcluded(cache + "-other\\a.flac"), "a neighbouring folder is not");
            Check.True(!Noctis.Services.LibraryExclusions.IsExcluded(null), "nothing is not");
        }
        finally { Noctis.Services.LibraryExclusions.Unregister(cache); }
        Check.True(!Noctis.Services.LibraryExclusions.IsExcluded(Path.Combine(cache, "a.flac")), "and it is lifted when the feature stops");
    }
}
