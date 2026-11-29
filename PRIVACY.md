# Privacy policy: Lyrics on Bar

_Last updated: 29 November 2026 (Spotify account added)_

Lyrics on Bar is a Windows app that shows synced lyrics for the song you are playing. It has no accounts, no ads, no analytics and no telemetry. The developer does not run any server and never receives any data from the app.

## What the app reads on your PC

- **What is playing**: the song title, artist, album, length, play position and cover image that your music app (for example Spotify) shares with Windows' media controls. The app uses it to find and time the lyrics.
- **Your settings and caches**, stored only on your PC:
  - Settings, lyric cache and sync adjustments: `%AppData%\LyricsOnBar`
  - Logs, kept for at most 7 days: `%LocalAppData%\LyricsOnBar\Logs`
  - Speech model, only if you download it: `%AppData%\LyricsOnBar\models`
  - Spotify sign-in, only if you connect your account: `%AppData%\LyricsOnBar\spotify.dat`, encrypted so only your Windows account can read it. **Disconnect** in Settings deletes it.

## What leaves your PC, and why

| Sent to | What is sent | When |
|---|---|---|
| Lyric services: LRCLIB (lrclib.net), QQ Music, NetEase Cloud Music, Kugou | The song's title, artist, album and length | When a song starts and its lyrics aren't cached yet |
| Apple iTunes Search (itunes.apple.com, mzstatic.com) | The song's title and artist, to find its album cover | Only when your music app gives Windows no cover picture for the song |
| Google Translate (translate.googleapis.com) | Lines of the lyrics, to write them in English letters | Only for Japanese kanji, Chinese and Urdu lyrics, and only while "English letters" is on |
| GitHub (api.github.com) | A request for the latest version number | At most once a day, only in the GitHub download (not the Microsoft Store version), and only while "Check for new versions" is on |
| Spotify (accounts.spotify.com, api.spotify.com) | Your Spotify sign-in, a request for the song Spotify is playing, and whether that song is in your Liked Songs; adding or removing it when you click the heart | Only if you connect your Spotify account in Settings (off by default), and only while the hover panel is open or when you click the heart |
| Hugging Face (huggingface.co) | A download request for the speech model | Only when you click "Download speech model" |

These services receive your IP address as part of any internet request, and their own privacy policies apply. The app sends nothing that identifies you: no name, email, account, device ID or listening history (apart from the Spotify requests above, which Spotify links to the account you signed in with).

## The wavy seek bar

While the player panel is open and music is playing, the app reads how loud each pitch range of your PC's sound output is, to make the wavy seek bar move with the music. It only measures loudness, a few dozen numbers at a time, in memory; no audio is recorded, saved or sent anywhere, and the microphone is not used. It stops as soon as the panel closes or the music pauses.

## The "listen to the song" option

This option is off by default. When you turn it on and a song has no lyrics anywhere, the app listens to your PC's sound output and turns the singing into text **on your PC**, with a speech model that runs locally. The audio is processed in memory a few seconds at a time and is never saved or sent anywhere. The app does not use your microphone.

## Children

The app does not knowingly collect any information from anyone, including children.

## Deleting your data

Uninstall the app, then delete the `%AppData%\LyricsOnBar` and `%LocalAppData%\LyricsOnBar` folders. Clicking **Clear lyric cache** in Settings removes cached lyrics.

## Changes and contact

Changes to this policy will be published in this file, with the date updated. For questions, open an issue at https://github.com/Ranjit-choudhary/lyrics-on-bar/issues.
