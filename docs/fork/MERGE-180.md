# Merge of upstream Noctis 1.8.0 into Noctis Plus (#323, 2026-12-21)

Branch `merge-180` starts at `origin/main` (6ff4e1495, Plus 2.9.0, desktop and Android).
Real merges of v1.8.0 (e26bb295e) in 41197bfe2 and upstream/main (d2a5581dd) in a7039faf1.
The second brings guest artist picture matching, album artist fallback for LRCLIB and test retries.
Excluded the post-tag stock README edits, screenshots, website release refresh, Chocolatey edits
and winget sync. The fork retains its own publishing process. No release or product version bump.

## Which version was kept where both do the same thing

| Area | Kept | Why |
|---|---|---|
| Lyrics page | Plus split, no-lyrics settle, Sync now, active-line following and easing | Wait for online and word timing. Preserve retry, download and manual search behaviour. |
| Lyrics panel | Plus motion and follow with new panel options | Retain Plus words and independent panel controls. |
| Persian and Arabic | Plus motion and word direction with upstream font, joining and row direction | Mixed-script runs and right-to-left rows need separate handling. |
| Mini player | Plus mode menus, ring, reach lines, word panel and five controls where space permits | Upstream moved toggles to a menu and changed the Pill to a single row. Keep Plus access and seeking. |
| Artist and album | Plus playable catalogue and missing-song controls. Separate upstream discovery, Wishlist and library Add Songs | Discovery tiles save names. Finder can play and download missing recordings. |
| Playback | Combined | Guard growing inputs, stream-ahead, buffering, seek reach and Skip Silence while taking seek, end-event and allocation fixes. |
| Scrobbling | Combined | Upstream thresholds and outstanding listens coexist with Plus play duration and phone For You. |
| Phone | Combined | Keep Finder, offline catalogue, Remove from Phone, shuffle, online timing, manual confirmation and channel prompt handling. Add phone-only filtering, single-song lookup and upstream playback and sync controls. |
| Sidebar | Combined | Retain Plus destinations and imported playlist updates with upstream layout. |
| Shuffle and theme | Built-in True Shuffle and Dark by default | Keep fork choices. System follows the OS only when selected. |
| What's New | Plus desktop. Existing upstream phone list | Keep the prior decision pending review. |
| Reset | Existing Plus exclusions | Reset scope needs owner approval. |

## Lost lines found and restored

Restored the album queue chip visibility guard, the Pill seek slider registration and adaptive
shuffle/repeat controls. Checked both ApplyLineDirections subscriptions, mini OnLyricsSwapped,
LyricsIcon and SaveDiskIcon. VLC subscriptions now capture each player at registration.
Wheel handling runs through the page and mini offset handlers.

## Rule 4 (every removed Plus line)

The local blueprint #323 records file decisions and pre-merge line numbers. Initial tag and
main comparisons are in `artifacts/plus/{tag,main}-{changed,lost,hooks}.txt`. The two trees
had the same 134 changed nonblank Plus lines, including moved lines. The audit maps
ArtistInfoService, ListeningStatsCalculator and WrapStatsBuilder to their shared locations.

## Tests changed

- PluginBaseVersionTests checks 1.9.0 as a future base now that 1.8.0 is supported.
- LyricsMotionTests uses the stock room-based spring API for the mini player. Plus ease checks remain.
- MiniPlayerDesignTogglesTests keeps direct mode and width checks alongside menu coverage.
- MiniPlayerUnifiedControlsTests retains the direct shuffle flyout. SmallUiConsistency1116Tests
  follows the two visible pills and separate queue chip in a wrapping header.
- SettingsResetTests and ResetEverythingTests combine new settings and file coverage with Plus safeguards.
- CtrlSelectionScopeTests and TrackListSelection1205Tests call the renamed occurrence list.
- Kept the prior exclusions for stock WhatsNewDialogTests, stock Settings dot tests in
  WhatsNewViewModelTests and the identical-scroll requirement in MiniPlayerLyricsFlowTests.

## Ask the owner

- Keep the playable Plus catalogue. Should the separate Not in Library and Wishlist tiles
  link into Finder, or stay a list of releases to look for?
- Keep Plus active-line follow and motion. Should upstream's early scroll and word effect
  replace either on the page? The mini player still uses upstream scrolling.
- Keep visible shuffle and stream seeking. Should the compact Pill ever trade those for
  upstream's single row and menu controls?
- Preserve the existing Reset exclusions, phone What's New list, new-install import and
  half-song play defaults, and mini scroll until reviewed. Genius refusals still count as
  provider errors. Swipe lock and phone Reels remain on hold.

## Verification

Baseline Noctis.Tests build succeeded with 1,654 warnings and no errors. Combined gates and
owner live checks pending.

