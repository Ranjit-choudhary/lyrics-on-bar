<p align="center">
  <img src="docs/icon.png" width="112" alt="Lyrics on Bar icon">
</p>

<h1 align="center">Lyrics on Bar</h1>

<p align="center">
  Synced lyrics for whatever you're playing, right on your Windows taskbar, written in letters you can read.
</p>

<p align="center">
  <img src="docs/taskbar-bar.png" alt="Lyrics on Bar sitting in the taskbar">
</p>

## In use

Hover the bar and a mini music player opens next to the taskbar: a big album cover with the song's name on it, a seek bar, and the lyrics around the current line. Point at the cover and the controls fade in over it: shuffle, previous, a big play/pause, next and repeat.
Click any line to jump the song there.

<p align="center">
  <img src="docs/in-use.png" alt="Hover panel open under a top taskbar">
</p>

Taskbar at the bottom? Put the player at the bottom so the controls are nearest the bar. Settings shows a live preview of each:

| Player on top (pointer on the cover) | Player at the bottom (pointer elsewhere) |
|:---:|:---:|
| <img src="docs/hover-panel.png" width="330" alt="Controls on top"> | <img src="docs/hover-panel-bottom.png" width="330" alt="Controls at the bottom"> |

### Floating player

Click the **pin** in the panel and it stays open as a floating mini player. Drag it anywhere; it remembers the spot,
comes back when music plays, and hides over fullscreen games. Click the pin again to close it.

<p align="center">
  <img src="docs/floating.png" width="360" alt="Floating player">
</p>

Right-click the bar for a short menu. It opens under the bar, so it never covers the lyric:

<p align="center">
  <img src="docs/menu.png" width="230" alt="Right-click menu">
</p>

## Why

Most taskbar lyric apps show lyrics only in their original script, often aren't synced, and give up when
one website doesn't have the song. Lyrics on Bar:

- **Syncs line by line** with Spotify (and YouTube or any other player in Chrome, Edge, Firefox or Brave)
- **Writes every line in English letters**: तुम ही हो → *tum hi ho*, 사랑해 → *saranghae*, 無敵の笑顔 → *muteki no egao*.
  This is transliteration, not translation, so you sing the real words.
- **Keeps the languages you can read** in their own script (for example, tick Hindi to keep Devanagari)
- **Doesn't give up**: LRCLIB → QQ Music → NetEase → Kugou, then a title-only match that finds covers and re-uploads,
  then (opt-in) listening to the song on your PC. A slow source is skipped instead of making you wait.
- **Stays light**: native WPF, no embedded browser, about 0.05% CPU and ~165 MB RAM while playing

## Features

| | |
|---|---|
| Taskbar bar | Album art, current line, next line or English meaning, and a thin strip that fills as the line is sung. Only as wide as the lyric needs. Works with taskbars at the top or bottom, and on Windows 10 with a taskbar on the left or right (the bar then sits beside it, near the clock). |
| Multiple displays | Every monitor is detected by name. Turn the bar on per display, each with its own side (left / center / right), fine-tune offset and maximum width. |
| Hover panel | A mini player with a **big cover**; title on a gradient, controls appear when you point at it (on a touch screen, tap the cover). Over a blurred copy of the cover: a **wavy seek bar** like a phones music player: the played part flows and swells with the music and flattens when you pause (click or drag to seek), a big play/pause with **shuffle**, previous, next and **repeat**, optional sync buttons (off by default, under Advanced), and nearby lines (**click a line to jump there**). Player above or below the lyrics. **Pin it** to keep it open as a floating player. Don't want it popping up? Turn off *Open the player when I hover over the bar* in Settings → Appearance, and just click the bar instead. |
| Bar gestures | **Scroll** over the bar to jump to the previous / next line, **middle-click** to play / pause |
| Right-click | **Shuffle, previous, play/pause, next, repeat**, then open, sync nudge, second line, English letters on/off, search again, hide, exit |
| Additional features | Off until you turn them on in Settings. **Like button for Spotify**: a heart in the panel that saves the song to your Liked Songs (one-time sign-in with your own Spotify developer app). |
| Lyric fallbacks | Title-only match for covers; **optional on-device recognition** (Whisper, 57 MB model downloaded only if you turn it on) for songs no service has |
| Offline romanization | Hindi, Marathi, Punjabi, Gujarati, Bengali, Tamil, Telugu, Kannada, Malayalam, Korean, Russian and Japanese kana work without internet |
| Hotkey | **Ctrl + Alt + L** hides or shows the lyrics |
| Polish | **Six colours** to pick from (violet, rose, amber, emerald, sky, or taken from each song's cover), dims when paused, hides over fullscreen games, follows light/dark mode and your font choice, compact single-line mode, starts with Windows, one instance only, update check, appears in under a second |

Settings has five short pages: **General**, **Appearance**, **Lyrics**, **Advanced** (sync buttons, the Spotify Like button, the lyric cache) and **About**.

<p align="center">
  <img src="docs/settings.png" width="640" alt="Settings, Appearance page">
</p>

## Install

1. Download from the [latest release](../../releases/latest):
   - `LyricsOnBar-win-x64.zip` for most PCs (Intel or AMD)
   - `LyricsOnBar-win-arm64.zip` for ARM PCs (Snapdragon / Copilot+ PCs). Not sure? Settings → System → About → *System type*.
2. Unzip anywhere (for example `C:\Apps\LyricsOnBar`) and run **LyricsOnBar.exe**. No installer, and no .NET needed.
3. A desktop shortcut is created on first run. Play a song in Spotify.

Windows SmartScreen may warn about an unsigned app; choose **More info → Run anyway**. Releases are built from this repository by GitHub Actions; signing is being set up ([code signing policy](CODE_SIGNING_POLICY.md)).

Requires Windows 10 (version 2004 or later) or Windows 11, on x64 or ARM64. Works with mouse, touch and pen.

## Build from source

```powershell
git clone https://github.com/Ranjit-choudhary/lyrics-on-bar.git
cd lyrics-on-bar
dotnet test tests/TaskbarLyrics.Core.Tests
dotnet publish src/LyricsOnBar -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o dist
```

Needs the .NET 10 SDK. `LyricsOnBar.exe --snapshot <folder>` renders the panel, bar, menu and settings to PNGs
without showing any window, which is handy for checking UI changes.

## How it works

- **Now playing:** Windows' media session API (the same one the volume flyout uses). It's event-driven and the position is extrapolated between updates.
- **Lyrics:** a multi-source search and matching engine adapted from [TaskbarLyrics](https://github.com/ANYNC/TaskbarLyrics) (MIT), changed to try LRCLIB first, prefer synced lyrics and skip sources that keep timing out.
- **Romanization:** rule-based for phonetic scripts. Japanese kanji, Chinese and Urdu go through Google Translate's free web endpoint with caching and back-off.
- **Listening fallback (opt-in):** system audio is captured with WASAPI loopback and transcribed on the device by [whisper.cpp](https://github.com/ggerganov/whisper.cpp) through [Whisper.net](https://github.com/sandrohanea/whisper.net). It only runs while a song has no lyrics anywhere; audio never leaves the PC. Words appear a few seconds after they're sung.

Settings live in `%AppData%\LyricsOnBar\settings.json`; logs in `%LocalAppData%\LyricsOnBar\Logs`.

## Privacy

No accounts, ads, analytics or telemetry. Only the song's title, artist, album and length go to the lyric services. See [PRIVACY.md](PRIVACY.md).

## Microsoft Store

`packaging/build-msix.ps1` builds the Store package (MSIX). [docs/STORE.md](docs/STORE.md) lists what the Store requires, what's done, and the submission steps.

## Licence

MIT. See [LICENSE](LICENSE) and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Lyrics belong to their respective rights holders; this app only displays what public lyric services return.
