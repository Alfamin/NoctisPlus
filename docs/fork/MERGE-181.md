# Merge of upstream Noctis 1.8.1 into Noctis Plus (#324, 2026-12-28)

Branch `merge-181` starts at `merge-180` (445684372, Codex's 1.8.0 merge and its follow-ups). Real merge of tag v1.8.1.
After 1.8.1 upstream has only README, CI, Chocolatey and test-limit commits: not taken. Product version stays 2.9.0.

## Every conflicted file

| File | Kept |
|---|---|
| README.md, installer.iss, Noctis.csproj | Plus |
| Album.cs | Both: an online release's catalog kind first, then a linked release's |
| Phone AlbumPage, ShellView | Plus controls with upstream's accessible names |
| Strings.*.resx (11) | Per key. Both changed MusicVideosHint and MusicVideoAudioHint: Plus's short wording |
| AlbumDetail view + model | Both. Upstream's "not in library" fold hides while the Plus list with Play/Download shows the same songs |
| ArtistDetail view + model | Upstream's new layout; Plus online songs, status line, badges, choice chips. Upstream dropped its library stat tiles |
| Home view + model | Upstream's rebuilt Home; Plus welcome card, Telegram and word lyrics setup, no "0 plays" |
| MainWindow, Player, Sidebar, Settings models | Both. Sidebar: imported lists count every song; smart lists use their rules' covers |
| Settings view | Upstream's new pages; Plus plugin details template, What's New button; no Glow and Lift row (Plus has Lyric Motion) |
| Playlist view + model | Upstream's new header, filter and pages of 50. Pages count every row, so an imported list's missing songs keep their places (`PageItems` over `Rows`). Plus stream toggle, Save, Download missing, search box, found-playlist line, floating notice |
| Favorites | Both: Plus search box, upstream favourite artists |
| Lyrics page, panel, search dialog | Both: Plus add/not for me/word timing/no-lyrics status, timing choices; upstream word layer, Studio button, line click follow |
| Playback bar | Upstream island surface with Plus's always-on glass |
| Cover Flow | Upstream: no next-song line |

## Removed Plus lines (rule 4)

Listed with tools/plus_removed.py and read one by one: 54 lines in 13 files. All are moved, combined with an upstream attribute,
or served the old two-column Home (`UpdateHeroLayout`), which no longer exists: Last Played is a full-width shelf now.

## Tests changed

- HomeViewMountTests, Last Played above the welcome card: the same rule on the new Home (HeroGrid is gone).
- LrcRedModelSyncPageTests: LRCLIB lyrics are named in the credit (owner #324), they were expected to have none.
- WordLyricsBackendTests: waits for a tick already running (a race; it failed alone on merge-180 as well).
- MobileSettingsTests, SettingsRailTests, AlbumPageTintStrengthTests: upstream's new counts and pages plus the Plus ones.

## Ask the owner

- The playlist page has upstream's Filter in the header and Plus's search box above the list. They do the same: keep one?
- Everything still open in MERGE-180.md.
- Two lists of missing songs on album pages (upstream's fold, Plus's list): keep only Plus's?
- Should Reset Everything also clear lyrics_picks.json (which source was picked per song)?
- Pill mini player: upstream's is now slim (380x84); Plus keeps its larger card (360x140). Offer upstream's too?

## Triage of the first full run (278 failed)

The same classes pass on an untouched v1.8.1 on the same PC, except 5 network tests (PublicAddress1212 x4, ComputerLinkService x1).
So the rest came from the merge, or are places where Plus differs.

Real losses found by it, all fixed in code:

- Home crashed: the welcome card sat among the movable sections.
- Mini player lyrics did not follow the song (ScrollLineIndex was never announced; also in the released 2.9.0).
- Mini player Bar: shuffle and repeat never showed.
- Lyrics page: the wheel did not stop a running glide. A line clicked while paused lit the line above. Play jumped ahead by the output latency.
- Saving lyrics after picking a source showed the cached copy and dropped the credit.
- Album page: in checkbox mode a click on the row's number played the song.
- Wrap: saved days ignored a streamed song's logged length.
- Settings: Offline mode stood in a card of its own; the Features link skipped the common path.

Upstream tests skipped, each with its reason in the attribute (`git grep "Noctis Plus differs on purpose"`). None of them passed
unchanged in 2.9.0 (checked by comparing the test bodies): lyrics motion and word cells, no timed glide back, larger Pill,
Liquid Glass on by default, once to the Dark theme, "1h 20m" lengths, Features page, search field in the playlist header.

Test setup changed: What's New marked as seen in the two shell rigs, album rows clicked beside the hover play button (#107),
glass switched off after shell tests, Pill sizes 360x140, WhatsNewPanel and WordLyricsPanel left out of the window sweep
(they are sheets), About pills in a 1400 px window, playlist row limit 760 styles (731 measured), Settings sub-tab page 380 px high.
