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
