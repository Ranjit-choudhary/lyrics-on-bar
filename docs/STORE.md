# Publishing Lyrics on Bar to the Microsoft Store

What's already in place, what you still have to do yourself, and what to paste into Partner Center.

## Already done in the app

| Store requirement | How the app meets it |
|---|---|
| Package format | MSIX built by `packaging/build-msix.ps1` for x64 and arm64 (`-Arch arm64`): self-contained, `runFullTrust` desktop app, unsigned (the Store signs it) |
| Start with Windows | Store build uses a `windows.startupTask` (off by default, user turns it on in Settings), not the registry Run key |
| No self-updating | Store build skips the GitHub update check and hides the update buttons; updates come from the Store |
| No changes outside the app without consent | Store build creates no desktop shortcut; the Start-menu entry comes from the package |
| Writes only to per-user folders | Settings in `%AppData%\LyricsOnBar`, logs in `%LocalAppData%\LyricsOnBar\Logs`, never the install folder |
| Privacy policy (required because the app uses the internet) | [PRIVACY.md](../PRIVACY.md), also linked from Settings → About → Privacy |
| No code downloaded at run time | The optional speech model is data (weights), not code; the speech engine ships inside the package |
| Accessibility | Icon buttons have screen-reader names |
| Licences of included open-source code | [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md) and [THIRD-PARTY-LICENSE-TaskbarLyrics.txt](../THIRD-PARTY-LICENSE-TaskbarLyrics.txt) |

## What you need to do

1. **Create a Partner Center developer account** at https://partner.microsoft.com/dashboard/registration. Check the page for the current fee and terms. Identity verification can take a few days.
2. **Reserve the name** "Lyrics on Bar" (Apps and games → New product → MSIX or PWA app).
3. **Copy the product identity**: Product management → Product identity shows *Package/Identity/Name*, *Package/Identity/Publisher* and *Package/Properties/PublisherDisplayName*.
4. **Build the package** with those values:
   ```powershell
   .\packaging\build-msix.ps1 -IdentityName "<Name>" -Publisher "<CN=…>" -PublisherDisplayName "<Your name>"
   ```
   Run it once with `-Arch x64` and once with `-Arch arm64`. Each `.msix` lands in `packaging\out\<arch>\`.
5. **Optional, test it locally first**: turn on Developer Mode (Settings → System → For developers), then run
   `Add-AppxPackage -Register .\packaging\out\layout\AppxManifest.xml`. Remove it afterwards with
   `Get-AppxPackage *LyricsOnBar* | Remove-AppxPackage`. Close the zip version first; only one copy can run.
6. **Optional, run the Windows App Certification Kit** (installed with the Windows SDK) on the `.msix`; the Store runs the same checks.
7. **Create the submission**: upload the `.msix`, fill in the listing (below), complete the age-rating questionnaire, and submit. Review usually takes a few days.

## Listing text

**Short description**: Synced, readable lyrics for the song you're playing, right in your Windows taskbar.

**Description**:
> Lyrics on Bar puts the current line of the song you're playing in your taskbar, timed to the music.
> It works with Spotify and other music apps that use Windows' media controls, and optionally with YouTube and other browser music.
> • Synced lyrics, one line at a time, with the next line below
> • Lyrics in Hindi, Punjabi, Korean, Japanese, Russian and more can be shown in English letters
> • Hover for a mini player with a big album cover: play/pause, shuffle, repeat, skip, seek, and the lines around the current one
> • A wavy seek bar that moves with your music, in a colour you pick
> • Pin the player to keep it floating anywhere on screen
> • Light on your PC: no browser engine, near-zero CPU while playing
> Lyrics are looked up from public lyric services for the song you're playing; Lyrics on Bar doesn't host any lyrics.

**Category**: Music. **Privacy policy URL**: https://github.com/Ranjit-choudhary/lyrics-on-bar/blob/main/PRIVACY.md

**Screenshots**: four 1920×1080 PNGs made from the app's `--snapshot` pictures, each with a headline: player under the bar, player at the bottom, floating player, Settings. The Store needs at least one, 1366×768 or larger.

**Age rating (IARC questionnaire)**: no violence or sexual content, no user interaction, no sharing of location or personal data, no purchases. Lyrics can contain explicit words, so answer *yes* to "crude humour or language may appear", which usually gives a 12+/T rating.

## Risks to know before you submit

- **Lyric copyright.** Song lyrics are copyrighted, and the Store can reject or remove apps that show licensed content without a licence. Lyrics on Bar doesn't store or ship lyrics; it fetches them on the user's PC, like a web browser would. That's a reasonable position, but it isn't a licence, and this guide is not legal advice. If certification raises it, the usual fix is to keep only LRCLIB (a community database built for this) and drop the other sources.
- **Unofficial APIs.** QQ Music, NetEase and Kugou don't offer public APIs for this use; the app calls the same endpoints their own players use. Their terms may not allow it. Turning those sources off for the Store build lowers the risk.
- **Spotify name.** Writing "Spotify" in the app and listing as the music source is fine; don't use Spotify's logo or colours in Store screenshots or the icon.
- **Spotify Like button.** It uses each user's own Spotify developer Client ID (Spotify limits Development Mode apps to the owner plus 5 users and requires the owner to have Premium), so for Store users it is a power-user option, off until they set it up. The listing should not promise it.
