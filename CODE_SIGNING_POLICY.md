# Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

_This applies once the project's signing application is approved. Until then, release files are unsigned._

## What gets signed

Only files built from this repository's source code by the [Build and release](.github/workflows/release.yml) workflow on
GitHub-hosted runners: `LyricsOnBar.exe` in `LyricsOnBar-win-x64.zip` and `LyricsOnBar-win-arm64.zip`. Nothing built on a personal
computer is signed, and third-party files are signed only as part of these release packages.

## Team

| Role | Members |
|---|---|
| Committers and reviewers | [Ranjit-choudhary](https://github.com/Ranjit-choudhary) |
| Approvers (approve each signing request) | [Ranjit-choudhary](https://github.com/Ranjit-choudhary) |

All members use multi-factor authentication for GitHub and SignPath.

## Privacy

This program will not transfer any information to other networked systems unless specifically requested by the user or the
person installing or operating it. What it does send, and when, is listed in the [privacy policy](PRIVACY.md): the playing song's
title, artist, album and length to lyric services, and optional features only after you turn them on.
