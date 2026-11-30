# Merge of upstream Noctis 1.7.4 into Noctis Plus (#315, 2026-12-01)

Branch `merge-174`, from `android-merge-beta5` (fa25afd5; contains Plus 2.8.0 `native` and all phone work).
One tree for PC and phone. Real merges (not cherry-picks), two steps: `v1.7.1` (069ab9ab + 5df6fa9a), then
`v1.7.4` (c1a578c5), then fixes (efb918ee and later). Includes desktop 1.7.0 to 1.7.4, phone beta 6 and later, and
the commits skipped on 11-22 (d5f8402c, 96c1793a, 49f66317: computer remote and count texts).

## Which version was kept where both do the same thing
| Area | Kept | Why |
|---|---|---|
| Lyrics page scrolling and follow | Plus (own code; upstream's move to a shared scroll engine left out on the page) | owner's "Sync now" behaviour and line ease |
| "Return to the current line automatically" (new) | Plus behaviour by default; off = only the Follow pill returns | setting would otherwise do nothing |
| Mini player | upstream's new layout, with Plus words, ring, seek-reach line, shuffle menu, line ease, word panel | upstream rebuilt it |
| Mini player lyrics scrolling | upstream's engine | not ported |
| Persian / right-to-left | combined: upstream row placement and font; Plus keeps English runs in order, Lyric Motion rules while on; upstream's per-word direction now also on Plus words | both fix different cases |
| Long Persian lyrics (>2000 words) | resting copy now also for pure right-to-left songs; mixed lines stay live (was: all right-to-left stayed live) | faster, same look |
| Phone sung-line growth | upstream's graphics-thread animation with the Plus ease and 650 ms | faster, same feel |
| Lyrics clock speed | Plus (guards bad values, resume catch-up) | same feature twice |
| Queue drag edge scroll (PC) | upstream (also drags selected blocks); Plus #151 code removed | better |
| Island width | Plus "always fits", now also covering Chapters, Stop, inline volume | owner #90 |
| Shuffle starts | Plus "start a song you have" plus upstream's "Playing from" | both |
| Album duration text | Plus ("40 sec", whole minutes) | Plus |
| What's New (PC) | Plus's; upstream's release-notes button and its Settings wiring removed (viewer classes stay, unused) | upstream's shows heartached's notes |
| What's New (phone) | upstream's text list in Settings (no pop-up). Owner dropped the beta 4 cards on 11-19: say if this list should go back too | |
| New-install defaults (49d0142a, owner undecided before) | upstream: dropped files are not imported, a play counts at half the song. Existing settings unchanged | taken under #315 delegation |
| Reset Everything (new) | leaves all Plus data files (Telegram sign-in, downloads, word timing, True Shuffle), as before | owner to decide |
| Album format, theme default Dark, frosted island, Follow pill, Home/Favorites/empty pages, update feed, identity | Plus | |
| Playlist covers (phone) | upstream's lookup (falls back when the file is gone) | fixes a Plus bug |

## Lost lines found and restored
- Dropped in earlier merges: `ApplyLineDirections` subscription (LyricsViewModel), mini player `OnLyricsSwapped`.
- Upstream removed icons Plus uses: `LyricsIcon`, `SaveDiskIcon` (restored).

## Rule 4 (every removed Plus line)
`artifacts/plus/removed-step1.txt`, `removed-step2.txt`, `removed-mini.txt`. All are renames, merged lines, the
queue-drag replacement, or the mini player rebuild; no feature removed (mini line alignment restored after review).

## Tests changed
Plus tests (behaviour changed by the merge):
- PluginBaseVersionTests: "later Noctis" 1.7.0 -> 1.8.0 (base is now 1.7.4).
- MobileSettingsTests: row-line count 25 -> 32 (upstream's new rows).
- WaveformSeekBarTests: card slider renamed; the seek-reach line is checked form by form (upstream binds only the shown form).
- SettingsViewModelPersistenceTests, ChangedDefaultsUpgradeTests: new-install defaults (49d0142a).

Upstream tests changed because Plus differs:
- Removed: WhatsNewDialogTests; the Settings part of WhatsNewViewModelTests; MiniPlayerLyricsFlowTests' "same engine"
  test; one release-link line in AnimatedArtworkCacheUsageTests.
- Rewritten: LyricsKeyboardScrollTests (Plus settle behaviour, calls SettleUserScroll); RetainedRowsTests (count `>=`).
- Plus controls instead of upstream's: PersianLyricsFontTests, PersianJoinerOrderTests, LyricRowEdgeTests,
  RtlLyricLayersTests (PlusWordCells helper); MiniPlayer{Design,Unified}ControlsTests (shuffle opens a menu).
- Plus values: AlbumDurationFormatTests, DiscogsGenres267Tests, EmptyGenrePageHintTests, BuiltInFeaturesTests,
  PillDialogGlass234Tests, ResetEverythingTests, SettingsResetTests, AlbumHoverZoomTests (search box above),
  SmallUiConsistency1116Tests (visible pills).

## #314 (phone: bot channels)
Cause: only the PC plugin listened for a bot's "join our channel first". New `PhoneBotJoin` listens on the phone
(once per bot per 10 minutes) and sign-in joins pending channels. Not yet seen working on a real phone.

## Environment-only test failures on the owner's PC
- SettingsResetTests: UDP/TCP port 5050 is in use (passes with another port).
- NoctisAccountServiceTests RemoteAsk: the system proxy answers 127.0.0.2 with 503 (passes with NO_PROXY).
