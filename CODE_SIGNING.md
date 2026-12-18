# Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

This policy exists so that AEDictation can be signed through the SignPath Foundation programme for open source projects. **Builds published before that approval are unsigned**; Windows shows the usual "unknown publisher" prompt for them.

## Team roles

AEDictation is maintained by a single developer, so all roles are held by the same person:

- Authors / committers: [Elmoshy](https://github.com/Elmoshy)
- Reviewers: [Elmoshy](https://github.com/Elmoshy)
- Approvers: [Elmoshy](https://github.com/Elmoshy)

Every release is approved manually before it is signed.

## What gets signed

- Only binaries built by GitHub Actions from this repository are signed.
- `AEDictation.exe` is built by `dotnet publish` in `.github/workflows/build.yml`.
- `AEDictation-Setup-*.exe` is built by Inno Setup from `installer/aedictation.iss` in the same workflow.
- The exact source of every build is attached to its GitHub release as `AEDictation-source.zip`.
- No third-party or closed-source components are included.

## Privacy

AEDictation records audio only after the user starts dictation (hotkey). That recording is sent over HTTPS to exactly the one speech provider selected in Settings (Google Gemini, Groq, or Deepgram) with the user's own API key, and to no other service.

- No telemetry, analytics, advertising, or background uploads.
- No auto-update mechanism and no remote configuration.
- Settings and logs stay on the user's PC in `%APPDATA%\AEDictation`.
- API keys are encrypted with the Windows Data Protection API (DPAPI) for the current Windows account.
- Transcribed text is not written to the log unless the user turns that option on.

## Installing and uninstalling

- The installer registers a standard uninstaller, available from Windows Settings > Apps.
- The portable build writes nothing outside `%APPDATA%\AEDictation` and is removed by deleting its folder.
- No system files or other applications are modified; the only optional system change is the "start with Windows" entry, which the user can disable in the app or the installer.
