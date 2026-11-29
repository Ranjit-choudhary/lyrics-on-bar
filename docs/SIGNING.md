# Signing the GitHub download (no more SmartScreen warning)

Releases are built by GitHub Actions ([release.yml](../.github/workflows/release.yml)): push a tag such as `v1.8.0` and GitHub
builds both zips, runs the tests and attaches them to the release. Signing switches on by itself once the four values below
are set. This guide is the one-time setup.

## 1. Before applying

- Turn on two-factor sign-in for your GitHub account (Settings → Password and authentication).
- Make one release with the workflow (push a tag) so SignPath can see the automated build.

## 2. Apply to SignPath Foundation (free for open source)

Apply at [signpath.org](https://signpath.org/) (Apply). Useful answers:

- **Repository**: https://github.com/Ranjit-choudhary/lyrics-on-bar, MIT licence, no closed-source parts.
- **Build**: GitHub Actions on GitHub-hosted runners, `.github/workflows/release.yml`.
- **Code signing policy**: https://github.com/Ranjit-choudhary/lyrics-on-bar/blob/main/CODE_SIGNING_POLICY.md
- **What is signed**: `LyricsOnBar.exe` inside the x64 and ARM64 zips.

Approval is manual and can take a while.

## 3. After approval, in SignPath

1. Create the project, for example with the slug `lyrics-on-bar`.
2. Artifact configuration (default): the uploaded artifact is a zip whose root holds `LyricsOnBar.exe`; mark that file for
   Authenticode signing. Both the x64 and ARM64 builds use the same layout.
3. Signing policy, for example `release-signing`, with yourself as approver.
4. Create an API token for a CI user that may submit to that policy.

## 4. In GitHub (Settings → Secrets and variables → Actions)

| Kind | Name | Value |
|---|---|---|
| Secret | `SIGNPATH_API_TOKEN` | the API token |
| Variable | `SIGNPATH_ORGANIZATION_ID` | your SignPath organization ID |
| Variable | `SIGNPATH_PROJECT_SLUG` | `lyrics-on-bar` |
| Variable | `SIGNPATH_SIGNING_POLICY_SLUG` | `release-signing` |

The next tag you push is signed. Approve the request in SignPath when it appears (the workflow waits up to an hour).

## What to expect

A newly signed app can still show SmartScreen for a few weeks while Microsoft builds up download history for it. The
warning then stops for everyone. Installs from the Microsoft Store never show it (see [STORE.md](STORE.md)).
