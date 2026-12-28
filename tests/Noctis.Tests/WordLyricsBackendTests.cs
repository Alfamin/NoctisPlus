using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Noctis.Features.WordLyrics;
using Xunit;

namespace Noctis.Tests;

/// <summary>Real child-process/file/control protocol, fake Python model. No network, audio
/// mutation, models or installed WordLyrics files are used.</summary>
public class WordLyricsBackendTests
{
    private sealed class Rig : IDisposable
    {
        internal readonly TestPersistenceService Data = new();
        internal readonly string App, Music, Song, Work;
        private readonly string? _before = Environment.GetEnvironmentVariable("WORDLYRICS_PYTHON");
        internal Rig(bool hold = false, string outcome = "timed", bool stuck = false, double done = 1, bool earlyWords = false, string? crashOn = null, string reason = "")
        {
            var python = Environment.GetEnvironmentVariable("NOCTIS_TEST_PYTHON") ?? "python";
            try
            {
                using var probe = Process.Start(new ProcessStartInfo(python) { ArgumentList = { "--version" }, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
                if (probe is null || !probe.WaitForExit(5000) || probe.ExitCode != 0) Assert.Skip("Python is unavailable for the synthetic backend-process fixture.");
            }
            catch (System.ComponentModel.Win32Exception) { Assert.Skip("Python is unavailable for the synthetic backend-process fixture."); }
            Environment.SetEnvironmentVariable("WORDLYRICS_PYTHON", python);
            App = Path.Combine(Data.DataDirectory, "backend"); Music = Path.Combine(Data.DataDirectory, "فارسی %TEMP% & (music)"); Work = Path.Combine(Data.DataDirectory, "work");
            Directory.CreateDirectory(Music); Directory.CreateDirectory(Work);
            var module = Directory.CreateDirectory(Path.Combine(App, "wordlyrics")).FullName;
            File.WriteAllText(Path.Combine(module, "__init__.py"), "__version__ = \"1.6.4\"\n");
            File.WriteAllText(Path.Combine(App, "WordLyrics.bat"), "fixture only");
            File.WriteAllText(Path.Combine(module, "__main__.py"), "# --confirm-redo is supported by this synthetic backend\n");
            File.WriteAllText(Path.Combine(App, "fixture.json"), JsonSerializer.Serialize(new { hold, outcome, stuck, done, earlyWords, crashOn, reason }));
            File.WriteAllText(Path.Combine(module, "models.py"), "class ModelError(Exception):pass\ndef missing(folder):return []\ndef download(*a,**k):raise Exception('Original download must never run')\n");
            var run = """
                import json,sys,time,os
                from pathlib import Path
                from urllib.parse import urlsplit
                args=sys.argv[1:]
                def value(key):return args[args.index(key)+1]
                config=json.loads(Path('fixture.json').read_text())
                songs=Path(value('--songs-from')).read_text(encoding='utf-8').splitlines()
                def put(path,data):
                    target=Path(path);tmp=target.with_suffix('.tmp');tmp.write_text(json.dumps(data),encoding='utf-8')
                    # A Windows reader can briefly hold this file during its next progress poll.
                    # The fixture tests model preemption, not atomic-replace sharing violations.
                    for attempt in range(30):
                        try:os.replace(tmp,target);return
                        except PermissionError:
                            if attempt==29:raise
                            time.sleep(.01)
                control=Path(value('--control')) if '--control' in args else None
                if config.get('stuck'): time.sleep(60)  # owner #91: a model call that never returns: no progress, no CPU
                deadline=time.monotonic()+15
                while config['hold'] and time.monotonic()<deadline:
                    word=control.read_text() if control and control.exists() else 'run'
                    if config.get('earlyWords'): Path(songs[0]).with_suffix('.elrc').write_text('[00:01.00]<00:01.00>synthetic words',encoding='utf-8')
                    put(value('--progress'),{'completed':1 if config.get('earlyWords') else 0,'total':len(songs),'paused':word=='pause','stages':[{'name':'Align words','state':'running','done':config.get('done',1),'total':4,'current':'Synthetic song'}]})
                    if word=='stop':break
                    time.sleep(.05)
                # Owner #161: a song that brings the whole program down: no result file at all.
                if config.get('crashOn') and any(config['crashOn'] in Path(p).name for p in songs): os._exit(9)
                proxy=urlsplit(os.environ.get('https_proxy',''))
                put(value('--result'),{'run_folder':'','songs':[{'path':p,'title':Path(p).stem,'status':config['outcome'],'reason':config.get('reason','')} for p in songs],
                    'args':args,'authenticated_loopback_proxy':proxy.hostname=='127.0.0.1' and bool(proxy.password)})
                sys.exit(4 if config['outcome']=='network_error' else 0)
                """;
            File.WriteAllText(Path.Combine(module, "runner.py"), "def probe(python):return []\ndef main():\n" +
                "    if not ensure(__import__('os').getcwd()):return 70\n" + string.Join("\n", run.Split('\n').Select(line => "    " + line)) + "\n");
            Song = Path.Combine(Music, "آهنگ %NAME% & song.mp3"); File.WriteAllText(Song, "synthetic audio remains unchanged");
        }
        internal Worker Worker(Action<ProgressState> progress) => new(Work, () => [Music], new(true, "Light", false, App, ""), _ => { }, _ => { }, progress, readiness: _ => true);
        internal string Result => Path.Combine(Work, "result.json");
        public void Dispose() { Environment.SetEnvironmentVariable("WORDLYRICS_PYTHON", _before); Data.Dispose(); }
    }
    private static async Task Until(Func<bool> condition, Func<string>? diagnostic = null)
    {
        var timer = Stopwatch.StartNew();
        // A file the worker is still writing is not ready yet; it is not a failure.
        bool Ready() { try { return condition(); } catch (IOException) { return false; } }
        while (!Ready() && timer.Elapsed < TimeSpan.FromSeconds(8)) await Task.Delay(20);
        Assert.True(Ready(), "Synthetic backend did not reach the expected state. " + diagnostic?.Invoke());
    }
    [Fact]
    public void FinishedWordsSuppressStaleAutomaticQueuedPill_ButExplicitRepairRemainsVisible()
    {
        using var rig = new Rig();
        using var worker = new Worker(rig.Work, () => [rig.Music], new(false, "Light", false, rig.App, ""), _ => { }, _ => { }, _ => { }, startTimer: false, readiness: _ => false);
        worker.Ask(rig.Song);
        Assert.Equal(SongTimingStatus.Queued, worker.StatusFor(rig.Song));
        File.WriteAllText(Path.ChangeExtension(rig.Song, ".elrc"), "[00:01.00]<00:01.00>word");
        Assert.Equal(SongTimingStatus.None, worker.StatusFor(rig.Song));
        worker.Ask(rig.Song, TimingAction.Current);
        Assert.Equal(SongTimingStatus.Queued, worker.StatusFor(rig.Song));
    }

    [Fact]
    public void ASongTheOnlineSourcesComeFirstFor_SaysNothingUntilTheyHaveAnswered()
    {
        // Owner #215: "Lyrics queued" showed for a moment before every song's online look, then "Processing lyrics".
        using var rig = new Rig();
        using var worker = new Worker(rig.Work, () => [rig.Music], new(false, "Light", false, rig.App, ""), _ => { }, _ => { }, _ => { }, startTimer: false, readiness: _ => false)
        { WaitsForOnline = _ => true };
        worker.Ask(rig.Song);
        Assert.Equal(SongTimingStatus.None, worker.StatusFor(Path.GetFullPath(rig.Song)));
        worker.Ask(rig.Song, TimingAction.Current);   // a Retime press does not wait for them: it says so at once
        Assert.Equal(SongTimingStatus.Queued, worker.StatusFor(Path.GetFullPath(rig.Song)));
    }

    private sealed class ServiceHost(string data, string backend) : Noctis.Plugins.IPluginHost, Noctis.Plugins.IPluginSettings
    {
        internal bool TimePlayed = true;
        public Noctis.Plugins.IPluginSettings Settings => this;
        public string AppVersion => "1.7.4";
        public string DataDirectory => data;
        public Noctis.Plugins.INowPlaying NowPlaying => throw new NotSupportedException();
        public Noctis.Plugins.IBeatSource Beat => throw new NotSupportedException();
        public Noctis.Plugins.ISpectrumSource Spectrum => throw new NotSupportedException();
        public void Log(string message) { }
        public void RegisterVisualLayer(Noctis.Plugins.IVisualLayerProvider provider) { }
        public string? GetString(string key) => key == "folder" ? backend : null;
        public bool GetBool(string key, bool fallback = false) => key == "timePlayed" ? TimePlayed : fallback;
        public double GetNumber(string key, double fallback = 0) => fallback;
        public event EventHandler<string>? Changed { add { } remove { } }
    }

    [Fact]
    public void ASongNotAskedForYet_IsExpectedOnlyWhenPlayingItWillAskForIt()
    {
        // Owner #319: the page may not centre in the moment before WordLyrics is asked, and must centre when it never will be.
        using var rig = new Rig();
        var host = new ServiceHost(rig.Work, rig.App);
        var settings = new Noctis.Models.AppSettings();
        using var service = new WordLyricsService(new FakeLibraryService(), () => settings);
        var track = new Noctis.Models.Track { FilePath = rig.Song };
        Assert.False(service.MayStillTime(track));               // not running
        service.Start(host);
        service.BackendReadyForTests = false;                    // not set up: it cannot deliver
        Assert.False(service.MayStillTime(track));
        service.BackendReadyForTests = true;
        Assert.True(service.MayStillTime(track));
        Assert.False(service.MayStillTime(new Noctis.Models.Track { FilePath = rig.Song, NoLyrics = true }));
        Assert.False(service.MayStillTime(new Noctis.Models.Track { FilePath = Path.Combine(rig.Music, "gone.mp3") }));
        host.TimePlayed = false;
        Assert.False(service.MayStillTime(track));
        host.TimePlayed = true;
        service.SetIgnored(rig.Song, true);
        Assert.False(service.MayStillTime(track));
    }

    private const string OnlineTtml = "<tt xmlns=\"http://www.w3.org/ns/ttml\"><body><div><p begin=\"1.0\" end=\"2.0\"><span begin=\"1.0\" end=\"2.0\">word</span></p></div></body></tt>";

    [Fact]
    public void TheCreditNeverMovesAUsersOwnTtml_OrOneWithNothingToShowInstead()
    {
        using var rig = new Rig();
        using var worker = rig.Worker(_ => { });
        var ttml = Path.ChangeExtension(rig.Song, ".ttml");
        File.WriteAllText(ttml, Noctis.Services.Lyrics.OnlineTimingSidecar.Mark(OnlineTtml, Noctis.Services.Lyrics.WordTimingSource.LrcRed, 0)!);
        Assert.False(Noctis.Services.Lyrics.OnlineTimingAside.UseWordLyrics(rig.Song));   // no WordLyrics timing yet
        File.WriteAllText(Path.ChangeExtension(rig.Song, ".elrc"), "[00:01.00]<00:01.00>word<00:02.00>");
        File.WriteAllText(ttml, OnlineTtml);                                                // the user's own, unmarked
        Assert.False(Noctis.Services.Lyrics.OnlineTimingAside.UseWordLyrics(rig.Song));
        Assert.True(File.Exists(ttml));
    }

    [Fact]
    public void OnlyPlainLyrics_IsTheSongsUntimedTags_WithNoLyricsFileBeside()
    {
        using var rig = new Rig();
        Assert.True(Worker.OnlyPlainLyrics(rig.Song, _ => new Noctis.Services.EmbeddedLyricsText("Plain words\nMore words", "")));
        Assert.False(Worker.OnlyPlainLyrics(rig.Song, _ => new Noctis.Services.EmbeddedLyricsText("", "[00:01.00]Timed words")));
        Assert.False(Worker.OnlyPlainLyrics(rig.Song, _ => Noctis.Services.EmbeddedLyricsText.Empty));
        File.WriteAllText(Path.ChangeExtension(rig.Song, ".lrc"), "[00:01.00]Timed words\n");
        Assert.False(Worker.OnlyPlainLyrics(rig.Song, _ => new Noctis.Services.EmbeddedLyricsText("Plain words", "")));
    }

    [Fact]
    public void TheOnlineWordsGoToWordLyricsAsLineTimedLyrics()
    {
        var lines = Worker.LinesOf(OnlineTtml)!;
        Assert.Equal("[00:01.00]word\n", lines);
    }

    [Fact]
    public void OnlineDuetGuidesContainSungText_NotTheExportedSpeakerMarkers()
    {
        var ttml = "<tt xmlns=\"http://www.w3.org/ns/ttml\" xmlns:ttm=\"http://www.w3.org/ns/ttml#metadata\"><head><metadata>" +
            "<ttm:agent xml:id=\"a\" type=\"person\"/><ttm:agent xml:id=\"b\" type=\"person\"/></metadata></head><body><div>" +
            "<p begin=\"1.0\" end=\"2.0\" ttm:agent=\"a\"><span begin=\"1.0\" end=\"2.0\">first singer</span></p>" +
            "<p begin=\"3.0\" end=\"4.0\" ttm:agent=\"b\"><span begin=\"3.0\" end=\"4.0\">second singer</span></p></div></body></tt>";
        Assert.Contains("v2:", Noctis.Services.TtmlParser.ToLrc(ttml)); // prove the fixture reaches the duet case
        Assert.Equal("[00:01.00]first singer\n[00:03.00]second singer\n", Worker.LinesOf(ttml));
    }

    [Fact]
    public void AutomaticTiming_NeverStartsOrRemovesAnOnlineTiming()
    {
        using var rig = new Rig(); var states = new ConcurrentQueue<ProgressState>();
        var ttml = Path.ChangeExtension(rig.Song, ".ttml");
        File.WriteAllText(ttml, Noctis.Services.Lyrics.OnlineTimingSidecar.Mark(OnlineTtml, Noctis.Services.Lyrics.WordTimingSource.Unison, 0)!);
        using var worker = rig.Worker(states.Enqueue);
        worker.Ask(rig.Song, TimingAction.Fresh, null, out var accepted, automatic: true);
        Assert.False(accepted);
        Assert.Equal(0, worker.WaitingCount);
        Assert.False(File.Exists(rig.Result));
        Assert.True(File.Exists(ttml));
    }

    [Fact]
    public void IgnoringASongIsDurableReversible_AndPreservesLyricsAndOtherRecordings()
    {
        using var rig = new Rig();
        var copy = Path.Combine(Directory.CreateDirectory(Path.Combine(rig.Music, "cache")).FullName, Path.GetFileName(rig.Song));
        File.Copy(rig.Song, copy);
        var unrelated = Path.Combine(Directory.CreateDirectory(Path.Combine(rig.Music, "unrelated")).FullName, Path.GetFileName(rig.Song));
        File.WriteAllText(unrelated, "different recording");
        File.WriteAllText(Path.ChangeExtension(rig.Song, ".lrc"), "[00:01.00]Keep my lyrics");
        using (var worker = new Worker(rig.Work, () => [rig.Music], new(true, "Light", false, rig.App, ""), _ => { }, _ => { }, startTimer: false))
        {
            worker.Ask(rig.Song); worker.SetIgnored(rig.Song, true);
            Assert.Equal(0, worker.WaitingCount); Assert.True(worker.IsIgnored(copy)); Assert.False(worker.IsIgnored(unrelated));
            worker.AskPlayed(rig.Song, out var accepted); Assert.False(accepted);
            worker.SetAhead([copy], null); Assert.Equal(0, worker.WaitingCount);
            Assert.False(worker.EnqueueAutomatic(rig.Song, rig.Music)); Assert.Equal(0, worker.AskMany([rig.Song]));
            Assert.Contains("off", worker.Ask(rig.Song, TimingAction.Fresh));
        }
        using var restored = new Worker(rig.Work, () => [rig.Music], new(true, "Light", false, rig.App, ""), _ => { }, _ => { }, startTimer: false);
        Assert.True(restored.IsIgnored(copy)); restored.SetIgnored(copy, false);
        Assert.False(restored.IsIgnored(rig.Song)); Assert.True(restored.EnqueueAutomatic(rig.Song, rig.Music));
        Assert.Equal("[00:01.00]Keep my lyrics", File.ReadAllText(Path.ChangeExtension(rig.Song, ".lrc")));
    }

    [Fact]
    public void ASongWithOnlineTimingIsNotTimedAutomatically_ThisRunOnly_AndATimeWordsPressStays()
    {
        // #200 (owner 2026-10-29): "Processing lyrics" showed under lrc.red's word timing of a stream.
        using var rig = new Rig();
        using (var worker = new Worker(rig.Work, () => [rig.Music], new(true, "Light", false, rig.App, ""), _ => { }, _ => { }, startTimer: false))
        {
            worker.AskPlayed(rig.Song, out var accepted); Assert.True(accepted); Assert.Equal(1, worker.WaitingCount);
            worker.SetCoveredOnline(rig.Song, true);
            Assert.Equal(0, worker.WaitingCount);
            Assert.Equal(SongTimingStatus.None, worker.StatusFor(rig.Song));
            worker.AskPlayed(rig.Song, out accepted); Assert.False(accepted);
            Assert.False(worker.EnqueueAutomatic(rig.Song, rig.Music));
            Assert.False(worker.IsIgnored(rig.Song));               // not the user's Remove
            worker.SetCoveredOnline(rig.Song, false);               // did not fit the finished file
            Assert.True(worker.EnqueueAutomatic(rig.Song, rig.Music));
        }
        using var next = new Worker(rig.Work, () => [rig.Music], new(true, "Light", false, rig.App, ""), _ => { }, _ => { }, startTimer: false);
        next.SetCoveredOnline(rig.Song, true);
        next.Ask(rig.Song, TimingAction.Current);                    // explicit repair is the user's override
        Assert.Equal(1, next.WaitingCount);
    }

    [Fact]
    public async Task NativeRunnerPreservesPathsGuidesAndPreferredProxy_WithoutShellExpansion()
    {
        using var rig = new Rig(); var tool = new Tool(rig.App);
        var list = Path.Combine(rig.Work, "songs.txt"); File.WriteAllLines(list, [rig.Song]);
        var draft = LyricDrafts.Save(rig.Work, "[00:01.00]custom words\n\n");
        using var process = tool.StartQuietRun(rig.Music, list, rig.Result, Path.Combine(rig.Work, "run.log"), "light", "", true,
            Path.Combine(rig.Work, "progress.json"), Path.Combine(rig.Work, "control.txt"), TimingAction.Custom, draft);
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); Assert.Equal(0, process.ExitCode);
        using var result = JsonDocument.Parse(File.ReadAllText(rig.Result));
        var args = result.RootElement.GetProperty("args").EnumerateArray().Select(v => v.GetString()).ToArray();
        Assert.Equal(rig.Music, args[0]); Assert.Contains("--confirm-redo", args); Assert.Contains("--repair-lyrics", args);
        Assert.Equal(draft, args[Array.IndexOf(args, "--lyrics-file") + 1]);
        Assert.True(result.RootElement.GetProperty("authenticated_loopback_proxy").GetBoolean());
        Assert.Equal("synthetic audio remains unchanged", File.ReadAllText(rig.Song));
    }
    [Fact]
    public async Task CorruptModelRecoveryCannotDownloadWithoutSetupConsent()
    {
        using var rig = new Rig();
        File.WriteAllText(Path.Combine(rig.App, "wordlyrics", "runner.py"), "from . import models\ndef probe(python):return []\ndef main():\n    try:models.download('corrupt model')\n    except models.ModelError as e:print(str(e));return 70\n    raise Exception('Model download was allowed')\n");
        var list = Path.Combine(rig.Work, "songs.txt"); File.WriteAllLines(list, [rig.Song]);
        var log = Path.Combine(rig.Work, "run.log");
        using var child = new Tool(rig.App).StartQuietRun(rig.Music, list, rig.Result, log, "light", "", true);
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(70, child.ExitCode); Assert.Contains("SETUP_CONSENT_REQUIRED", File.ReadAllText(log));
    }

    [Fact] // Owner #183: an installed 1.6.4 gets one voice-model piece per call (four held ~7 GB more on an 8 GB card).
    public async Task BackgroundRuns_GiveTheVoiceModelOnePiecePerCall()
    {
        using var rig = new Rig();
        var module = Path.Combine(rig.App, "wordlyrics");
        File.WriteAllText(Path.Combine(module, "separate.py"), "BATCH = 4\ndef count_batches(n, batch=BATCH):return batch\ndef spec_batches(mix, batch=BATCH):return batch\n");
        File.WriteAllText(Path.Combine(module, "runner.py"), "from . import separate as S\ndef probe(python):return []\ndef main():\n    print('pieces', S.BATCH, S.count_batches(0), S.spec_batches(0), flush=True);return 0\n");
        var list = Path.Combine(rig.Work, "songs.txt"); File.WriteAllLines(list, [rig.Song]);
        var log = Path.Combine(rig.Work, "run.log");
        using var child = new Tool(rig.App).StartQuietRun(rig.Music, list, rig.Result, log, "light", "", true);
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(0, child.ExitCode); Assert.Contains("pieces 1 1 1", File.ReadAllText(log));
    }
    [Fact] // Owner #187: processor runs skip the memory pool; a card that keeps crashing the start is left out.
    public async Task BackgroundRuns_KeepProcessorMemoryLow_AndLeaveOutACardThatCrashesTheStart()
    {
        using var rig = new Rig();
        var module = Path.Combine(rig.App, "wordlyrics");
        File.WriteAllText(Path.Combine(module, "engine.py"), string.Join('\n',
            "ALIGNER,SEPARATOR='a','s'",
            "class Opts:",
            "    enable_cpu_mem_arena=True",
            "class FakeOrt:",
            "    __version__='t'",
            "    SessionOptions=Opts",
            "    @staticmethod",
            "    def InferenceSession(path,sess_options=None,providers=None):return ('cpu',sess_options.enable_cpu_mem_arena)",
            "class Engine:",
            "    def __init__(self,settings):",
            "        self.ort,self.gpu,self.dir,self.sessions,self.note,self.say=FakeOrt,'card','m',{},'',lambda m:None",
            "        self._auto(settings)",
            "    def _session(self,model,where):return self.sessions.setdefault((model,where),('gpu',True))",
            "    def _auto(self,settings_path):self.where={ALIGNER:'gpu',SEPARATOR:'gpu'}",
            "    def _run(self,model,outs,feed):return 'ran'", ""));
        File.WriteAllText(Path.Combine(module, "runner.py"), string.Join('\n',
            "import os",
            "from . import engine as E",
            "def probe(python):return []",
            "def main():",
            "    s=os.path.join(os.environ['WORDLYRICS_HOME'],'speed test.json')",
            "    for i in range(3):E.Engine(s)",
            "    e=E.Engine(s);print('fourth',e.where[E.ALIGNER],e.note[:11],flush=True)",
            "    os.remove(s+'.unfinished')",
            "    e=E.Engine(s);e._run('a',None,None);print('proved',os.path.exists(s+'.unfinished'),flush=True)",
            "    print('pool',e._session('a','cpu')[1],flush=True)",
            "    return 0", ""));
        var list = Path.Combine(rig.Work, "songs.txt"); File.WriteAllLines(list, [rig.Song]);
        var log = Path.Combine(rig.Work, "run.log");
        using var child = new Tool(rig.App).StartQuietRun(rig.Music, list, rig.Result, log, "light", "", true);
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
        var text = File.ReadAllText(log);
        Assert.Equal(0, child.ExitCode);
        Assert.Contains("fourth cpu GPU_SKIPPED", text);
        Assert.Contains("proved False", text);
        Assert.Contains("pool False", text);
    }

    [Theory] // Owner #187: "Ease off when the PC is busy" rests more while calls run slow, and only when it is on.
    [InlineData(true, "paces 1.0 1.0 0.7 0.49 0.54 0.59")]
    [InlineData(false, "paces 1.0 1.0 1.0 1.0 1.0 1.0")]
    public async Task EaseOff_RestsMoreWhileModelCallsRunSlow(bool adapt, string expected)
    {
        using var rig = new Rig();
        var module = Path.Combine(rig.App, "wordlyrics");
        File.WriteAllText(Path.Combine(module, "engine.py"), string.Join('\n',
            "ALIGNER,SEPARATOR='a','s'",
            "class Engine:",
            "    stop=None",
            "    def __init__(self):self.pace,self.paces,self.say,self.current_model=1.0,[],lambda m:None,'a'",
            "    def _session(self,model,where):return None",
            "    def _auto(self,settings_path):pass",
            "    def _run(self,model,outs,feed):return 'ran'",
            "    def _rest(self,worked):self.paces.append(round(self.pace,2))", ""));
        File.WriteAllText(Path.Combine(module, "runner.py"), string.Join('\n',
            "from . import engine as E",
            "def probe(python):return []",
            "def main():",
            "    e=E.Engine()",
            "    for worked in (1.0,1.0,2.0,2.0,1.0,1.0):e._rest(worked)",
            "    print('paces',' '.join(str(p) for p in e.paces),flush=True)",
            "    return 0", ""));
        var list = Path.Combine(rig.Work, "songs.txt"); File.WriteAllLines(list, [rig.Song]);
        var log = Path.Combine(rig.Work, "run.log");
        using var child = new Tool(rig.App).StartQuietRun(rig.Music, list, rig.Result, log, "full", "", true, adapt: adapt);
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(0, child.ExitCode);
        Assert.Contains(expected, File.ReadAllText(log));
    }

    // ── Owner #91: Restart, a stuck-run watchdog, a fixed setup and "time all songs without word timing" ──

    [Fact]
    public async Task ManualPlayingRequest_PromotesAnExistingJobAheadOfOlderRequests_WithoutReplacingItsDraft()
    {
        using var rig = new Rig(hold: true);
        var states = new ConcurrentQueue<ProgressState>();
        var logs = new ConcurrentQueue<string>();
        using var worker = new Worker(rig.Work, () => [rig.Music], new(true, "Light", false, rig.App, ""),
            logs.Enqueue, _ => { }, states.Enqueue, readiness: _ => true, startTimer: false);
        worker.SetPaused(true);
        worker.Ask(rig.Song);
        var current = Path.Combine(rig.Music, "playing.mp3"); File.WriteAllText(current, "synthetic");
        var draft = Path.Combine(rig.Work, "custom.txt"); File.WriteAllText(draft, "custom words");
        worker.Ask(current, TimingAction.Custom, draft);
        worker.Prioritize(current);
        worker.SetPaused(false);
        await Until(() => worker.StatusFor(current) == SongTimingStatus.Processing,
            () => $"Status={worker.StatusFor(current)}; logs={string.Join(" | ", logs)}; states={string.Join(" | ", states)}");
        Assert.Equal([current], File.ReadAllLines(Path.Combine(rig.Work, "songs.txt")));
        Assert.True(worker.IsWaiting(rig.Song));
        worker.Cancel();
        await Until(() => File.Exists(rig.Result));
        using var result = JsonDocument.Parse(File.ReadAllText(rig.Result));
        var args = result.RootElement.GetProperty("args").EnumerateArray().Select(v => v.GetString()).ToArray();
        Assert.Equal(draft, args[Array.IndexOf(args, "--lyrics-file") + 1]);
    }

    [Fact]
    public void AheadOnlyJobsAreTransient_AndChangingTheWindowKeepsExplicitRequests()
    {
        using var rig = new Rig();
        using var worker = new Worker(rig.Work, () => [rig.Music], new(true, "Full", false, rig.App, ""),
            _ => { }, _ => { }, readiness: _ => false, startTimer: false);
        worker.SetPaused(true);
        worker.Ask(rig.Song);
        var next = Path.Combine(rig.Music, "ahead.mp3"); File.WriteAllText(next, "synthetic");
        worker.SetAhead([rig.Song, next], rig.Song);
        Assert.Equal(2, worker.WaitingCount);
        using (var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(rig.Work, "state.json"))))
            Assert.Single(json.RootElement.GetProperty("waiting").EnumerateArray());
        worker.SetAhead([], rig.Song);
        Assert.Equal(1, worker.WaitingCount);
        Assert.True(worker.IsWaiting(rig.Song));
        Assert.False(worker.IsWaiting(next));
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(5, false)]
    [InlineData(6, false)]
    public void FullscreenBudgetUsesLight_ThenRestoresTheChosenSpeed(int state, bool protect)
    {
        Assert.Equal(protect, GamingBudget.ProtectsFullscreen(state));
        Assert.Equal(protect ? "Light" : "Half", GamingBudget.Speed("Half", GamingBudget.ProtectsFullscreen(state)));
        Assert.Equal("Full", GamingBudget.Speed("Full", false));
    }

    [Fact]
    public void TimeAllWithoutWordTiming_QueuesOnlySongsThatHaveNone_InOneSave()
    {
        using var rig = new Rig(); var timed = Path.Combine(rig.Music, "already timed.mp3");
        File.WriteAllText(timed, "synthetic"); File.WriteAllText(Path.ChangeExtension(timed, ".elrc"), "[00:01.00]<00:01.00>word");
        using var worker = new Worker(rig.Work, () => [rig.Music], new(false, "Light", false, rig.App, ""), _ => { }, _ => { }, _ => { }, startTimer: false, readiness: _ => false);
        Assert.Equal(1, worker.AskMany([rig.Song, timed, Path.Combine(rig.Music, "gone.mp3"), rig.Song]));
        Assert.Equal(1, worker.WaitingCount);
        Assert.Equal(0, worker.AskMany([rig.Song])); // already waiting
        using var checkpoint = JsonDocument.Parse(File.ReadAllText(Path.Combine(rig.Work, "state.json")));
        Assert.Single(checkpoint.RootElement.GetProperty("waiting").EnumerateArray()); // saved, so it survives until setup
    }
}
