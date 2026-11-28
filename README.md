<p align="center">
  <img src="docs/icon.png" width="112" alt="Lyrics on Bar icon">
</p>

<h1 align="center">Lyrics on Bar</h1>

<p align="center">
  Synced lyrics for whatever you're playing, right on your Windows taskbar, written in letters you can read.
</p>

<p align="center">
  <img src="docs/taskbar-bar.png" alt="Lyrics on the taskbar">
</p>

## Why

Most taskbar lyric apps show lyrics only in their original script, often aren't synced, and give up when
one website doesn't have the song. Lyrics on Bar:

- **Syncs line by line** with Spotify (and YouTube or any other player in Chrome, Edge, Firefox or Brave)
- **Writes every line in English letters**: तुम ही हो → *tum hi ho*, 사랑해 → *saranghae*, 無敵の笑顔 → *muteki no egao*.
  This is transliteration, not translation, so you sing the real words.
- **Keeps the languages you can read** in their own script (for example, tick Hindi to keep Devanagari)
- **Falls back automatically** across free lyric sources: LRCLIB → QQ Music → NetEase → Kugou. A synced match always beats plain text.
- **Stays light**: native WPF, no embedded browser, about 0.1% CPU while playing

<p align="center">
  <img src="docs/hover-panel.png" width="380" alt="Hover panel">
</p>

## Features

| | |
|---|---|
| Taskbar bar | Album art, current line, next line or English meaning. Works with taskbars at the top or bottom. |
| Multiple displays | Every monitor is detected by name. Turn the bar on per display, each with its own side (left / center / right), fine-tune offset and width. |
| Hover panel | Cover, title, nearby lines (**click a line to jump there**), progress, play/pause/skip, per-song sync nudge, copy lyrics |
| Right-click | Quick menu: show on which display, position, second line, romanization, copy lyrics, search again |
| Offline romanization | Hindi, Marathi, Punjabi, Gujarati, Bengali, Tamil, Telugu, Kannada, Malayalam, Korean, Russian and Japanese kana work without internet |
| Hotkey | **Ctrl + Alt + L** hides or shows the lyrics |
| Polish | Dims when paused, hides over fullscreen games, follows light/dark mode and your font choice, starts with Windows, one instance only, update check |

<p align="center">
  <img src="docs/settings.png" width="520" alt="Settings">
</p>

## Install

1. Download `LyricsOnBar-win-x64.zip` from the [latest release](../../releases/latest).
2. Unzip anywhere (for example `C:\Apps\LyricsOnBar`) and run **LyricsOnBar.exe**. No installer, and no .NET needed.
3. A desktop shortcut is created on first run. Play a song in Spotify.

Windows SmartScreen may warn about an unsigned app; choose **More info → Run anyway**.

Requires Windows 10 (19041) or Windows 11, x64.

## Build from source

```powershell
git clone https://github.com/Ranjit-choudhary/lyrics-on-bar.git
cd lyrics-on-bar
dotnet test tests/TaskbarLyrics.Core.Tests
dotnet publish src/LyricsOnBar -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist
```

Needs the .NET 10 SDK.

## How it works

- **Now playing:** Windows' media session API (the same one the volume flyout uses). It's event-driven and the position is extrapolated between updates.
- **Lyrics:** a multi-source search and matching engine adapted from [TaskbarLyrics](https://github.com/ANYNC/TaskbarLyrics) (MIT), changed to try LRCLIB first and prefer synced lyrics.
- **Romanization:** rule-based for phonetic scripts. Japanese kanji, Chinese and Urdu go through Google Translate's free web endpoint with caching and back-off.

Settings live in `%AppData%\LyricsOnBar\settings.json`.

## Licence

MIT. See [LICENSE](LICENSE) and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Lyrics belong to their respective rights holders; this app only displays what public lyric services return.
