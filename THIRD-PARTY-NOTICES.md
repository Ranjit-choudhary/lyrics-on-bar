# Third-party notices

## TaskbarLyrics (MIT)

`src/TaskbarLyrics.Core` and `tests/TaskbarLyrics.Core.Tests` are adapted from
[ANYNC/TaskbarLyrics](https://github.com/ANYNC/TaskbarLyrics), used under the MIT licence
(see `THIRD-PARTY-LICENSE-TaskbarLyrics.txt`). Changes made for Lyrics on Bar include:

- LRCLIB-first provider order; time-synced lyrics always preferred over plain text
- `EnglishReadabilityEnricher`: romanization / optional English meaning for every line
- `LocalTransliterator`: offline romanization for Indic scripts, Hangul, Cyrillic and kana
- `BrowserTitleCleaner`: turns YouTube video titles into song title + artist

## NuGet packages

Lyricify.Lyrics.Helper, F23.StringSimilarity, OpenCC, Microsoft.EntityFrameworkCore.Sqlite — see each package for its licence.

## Services

Lyrics come from LRCLIB (community-run, free), QQ Music, NetEase Cloud Music and Kugou. Romanization for
dictionary-based scripts (Japanese kanji, Chinese, Urdu/Arabic) and optional English meanings use Google
Translate's public web endpoint. Lyrics remain the property of their respective rights holders.

## Optional listening fallback

Used only when the user turns on "listen to the song" in Settings.

- **Whisper.net** by Sandro Hanea: MIT licence. https://github.com/sandrohanea/whisper.net
- **whisper.cpp / ggml** by Georgi Gerganov and contributors: MIT licence. https://github.com/ggerganov/whisper.cpp
- **Whisper model weights** (base, downloaded on demand) by OpenAI: MIT licence. https://github.com/openai/whisper
- **NAudio** by Mark Heath and contributors: MIT licence. https://github.com/naudio/NAudio
