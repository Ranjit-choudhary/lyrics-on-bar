<p align="center">
  <img src="docs/icon.png" width="112" alt="Lyrics on Bar icon">
</p>

<h1 align="center">Lyrics on Bar</h1>

<p align="center">
  <b>See the lyrics of the song you're playing, right on your Windows taskbar.</b><br>
  Timed to the music, one line at a time, in letters you can read.
</p>

<p align="center">
  <a href="../../releases/latest"><b>⬇ Download for Windows</b></a> &nbsp;·&nbsp; Free &nbsp;·&nbsp; No account &nbsp;·&nbsp; No ads
</p>

<p align="center">
  <img src="docs/taskbar-bar.png" alt="Lyrics on Bar showing a lyric line in the Windows taskbar">
</p>

## What it does

Play a song in Spotify, YouTube or any music app. The current line of the lyrics shows up in your taskbar and
moves along with the song, so you can sing along while you work.

### 🎤 Lyrics you can actually read
Songs in Hindi, Punjabi, Korean, Japanese, Russian and more are written in **English letters**, so you can sing the
real words even if you can't read the script.

| Original | What you see |
|---|---|
| तुम ही हो | *tum hi ho* |
| 사랑해 | *saranghae* |
| 無敵の笑顔 | *muteki no egao* |

Can read the original script? Tell the app, and it keeps those languages as they are. You can also show the
**English meaning** of each line underneath.

### 🎵 A mini music player, one hover away
Rest your pointer on the lyrics and a player opens: the album cover, play / pause, next, previous, shuffle, repeat,
a seek bar, and the lines around the one being sung. **Click any line to jump the song there.**

<p align="center">
  <img src="docs/in-use.png" alt="The mini player open under the taskbar">
</p>

Prefer the player below the lyrics? Pick that in Settings.

| Player on top | Player at the bottom |
|:---:|:---:|
| <img src="docs/hover-panel.png" width="300" alt="Player above the lyrics"> | <img src="docs/hover-panel-bottom.png" width="300" alt="Player below the lyrics"> |

### 📌 Keep it floating
Click the **pin** and the player stays on screen. Drag it anywhere you like. It remembers the spot and hides
itself when you play a game in fullscreen.

<p align="center">
  <img src="docs/floating.png" width="340" alt="Floating player">
</p>

### 🖱️ Quick controls
Right-click the lyrics for a short menu: music controls, lyric timing, what the second line shows, and more.

<p align="center">
  <img src="docs/menu.png" width="230" alt="Right-click menu">
</p>

## Everything it can do

- **Works with almost any player**: Spotify, YouTube and other music in Chrome, Edge, Firefox or Brave, and any app that shows up in Windows' volume controls. Browser videos only appear when they're songs with lyrics, so random videos stay off your taskbar.
- **Finds lyrics for nearly every song**: it searches several lyric services one after another, finds covers and re-uploads, and checks JioSaavn for Indian songs the others don't have.
- **Last resort for rare songs** (optional): it can listen to the song and write down the words, all on your PC.
- **Fix the timing yourself**: lyrics a little early or late? Nudge them in a quarter-second step; it's remembered for that song.
- **Six colours**: violet, rose, amber, emerald, sky, or one taken from each song's cover.
- **Fits your setup**: taskbar at the top or bottom, several monitors, light or dark mode, touch screens.
- **Handy shortcuts**: scroll over the lyrics to skip lines, middle-click to play / pause, **Ctrl + Alt + L** to hide. Want **previous / next song buttons** on the bar? Turn either one on in Settings → Appearance.
- **Spotify Like button** (optional): add the song to your Liked Songs from the player.
- **Light on your PC**: opens in under a second and uses almost no CPU.
- **Private**: no account, no ads, no tracking. Only the song's name and artist are used to look up lyrics.

## Simple settings

Five short pages: **General**, **Appearance**, **Lyrics**, **Advanced** and **About**. Most people never need
to open them.

<p align="center">
  <img src="docs/settings.png" width="620" alt="Settings window, Appearance page">
</p>

## Get started

1. **Download** from the [latest release](../../releases/latest):
   - `LyricsOnBar-win-x64.zip` for most PCs.
   - `LyricsOnBar-win-arm64.zip` for Snapdragon / Copilot+ PCs. Not sure which one you have? Check Settings → System → About → *System type*.
2. **Unzip** it anywhere and open **LyricsOnBar.exe**. Nothing to install.
3. **Play a song.** That's it.

Works on Windows 10 (version 2004 or later) and Windows 11.

## Questions

<details>
<summary><b>Windows says "Windows protected your PC". Is it safe?</b></summary>

Yes. Windows shows this for new apps that aren't signed yet. Click **More info → Run anyway**.
Every download is built automatically from the code in this repository, and signing is being set up
(see the [code signing policy](CODE_SIGNING_POLICY.md)).
</details>

<details>
<summary><b>No lyrics are showing for my song.</b></summary>

Some songs (especially new or rare ones) have no synced lyrics anywhere yet. Right-click the lyrics and choose
**Search lyrics again**, or turn on *listen to the song* under Settings → Lyrics.
</details>

<details>
<summary><b>Does it send my data anywhere?</b></summary>

Only the song's title, artist, album and length go to lyric services, to find the lyrics. There's no account,
analytics or tracking. Details in [PRIVACY.md](PRIVACY.md).
</details>

<details>
<summary><b>How do I stop the player from popping up when I hover?</b></summary>

Settings → Appearance → untick *Open the player when I hover over the bar*. Then just click the lyrics when you
want the player.
</details>

<details>
<summary><b>How do I remove it?</b></summary>

Right-click the lyrics → **Exit**, then delete the folder. Your settings are in `%AppData%\LyricsOnBar` if you
want to remove those too.
</details>

## For developers

<details>
<summary>Build from source, and how it works</summary>

```powershell
git clone https://github.com/Ranjit-choudhary/lyrics-on-bar.git
cd lyrics-on-bar
dotnet test tests/TaskbarLyrics.Core.Tests
dotnet publish src/LyricsOnBar -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o dist
```

Needs the .NET 10 SDK. `LyricsOnBar.exe --snapshot <folder>` renders the panel, bar, menu and settings to PNGs
without showing any window.

- **Now playing:** Windows' media session API (the one the volume flyout uses).
- **Lyrics:** a multi-source search and matching engine adapted from [TaskbarLyrics](https://github.com/ANYNC/TaskbarLyrics) (MIT): LRCLIB first, then QQ Music, NetEase and Kugou, preferring synced lyrics.
- **English letters:** rule-based for phonetic scripts; Japanese kanji, Chinese and Urdu use Google Translate's free web endpoint, cached.
- **Listening fallback:** WASAPI loopback audio transcribed on the device by [whisper.cpp](https://github.com/ggerganov/whisper.cpp) via [Whisper.net](https://github.com/sandrohanea/whisper.net).
- **Releases:** pushing a `v*` tag builds x64 and ARM64 with GitHub Actions. `packaging/build-msix.ps1` builds the Microsoft Store package ([docs/STORE.md](docs/STORE.md)).

Settings: `%AppData%\LyricsOnBar\settings.json`. Logs: `%LocalAppData%\LyricsOnBar\Logs`.
</details>

## Licence

MIT. See [LICENSE](LICENSE) and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Lyrics belong to their
rights holders; the app only shows what public lyric services return.

<p align="center">
  Made by <a href="https://ranjit.cc">Ranjit Choudhary</a> · If you like it, give it a ⭐
</p>
