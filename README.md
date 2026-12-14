<p align="center">
  <img src="Assets/icon_256.png" width="112" alt="AEDictation icon">
</p>

# AEDictation

Version 2.2.3 - a lightweight Windows tray dictation app. Press a hotkey, speak, then press again or stop talking. The app transcribes the captured audio through a cloud speech API and pastes the result into the focused application.

## Speech providers

Choose one provider in Settings:

- **Google Gemini** — default model **`gemini-transcribe-1`**. Measured on 2026-12-14, same 7s Egyptian-Arabic clip and same network, two runs each:

  | Model | Time |
  | --- | --- |
  | `gemini-transcribe-1` | **0.63 s** |
  | `gemini-3.5-transcribe` | 0.77–1.56 s |
  | `gemini-3.5-flash-lite` | 0.94–1.09 s |
  | `gemini-3.1-flash-lite` | 2.34 s |
  | `gemini-flash-lite-latest` | 3.75 s |
  | `gemini-3.5-flash` | 503 after 104 s |

  `gemini-transcribe-1` is the default and `gemini-3.5-transcribe` is the safety net: if a model is retired (404) the app switches and saves, and if one is busy (503/429) that recording is retried on the fallback. Thinking is disabled on the chat models (`thinkingBudget: 0` on 2.5, `thinkingLevel: MINIMAL` on 3.x); the dedicated transcribe models reject any thinking config, so they are called without it.
- **Groq — Whisper Large v3 Turbo**: the fastest provider measured (0.37–0.40 s on the same Arabic clip), through the OpenAI-compatible speech-to-text endpoint. No `prompt` field is sent: in testing it made `whisper-large-v3` translate Arabic to English instead of transcribing it.
- **Deepgram — Nova-3**: supports Egyptian Arabic (ar-EG), English, and multilingual mode for mixed Arabic/English speech.

Each provider uses its own API key and keeps it when you switch providers. Keys are encrypted with the Windows Data Protection API (DPAPI) for the current Windows account and stored in %APPDATA%\AEDictation\settings.json; copying that file to another PC or user account does not expose them. The app does not bundle a key or proxy requests through a third-party server.

## Language modes

- **Arabic only**: asks the provider to transcribe Arabic. Deepgram uses the Egyptian Arabic locale (ar-EG).
- **English only**: transcribes English.
- **Arabic + English**: preserves both languages as spoken without translating. Groq uses multilingual detection; Deepgram uses Nova-3 multilingual mode.

## Features

- Global hotkey to start and stop dictation
- Configurable auto-stop after 0.8 / 1.2 / 1.8 / 2.5 seconds of silence, or off
- Leading and trailing silence trimming before upload
- Small floating indicator with live waveform, timer, and processing state
- Microphone selection (system default or any recording device)
- The clipboard is fully restored after pasting, including images and files
- Transcribed text is not written to the log unless you enable it in About
- Custom hotkeys for dictation, Calculator, opening a file/app/URL, and media controls
- Dark settings window with provider-specific API key links
- No local speech model downloads or background inference
- Automatic retry (twice) on rate limits, 5xx and dropped connections for Groq and Deepgram
- Settings written atomically with a timestamp-free backup, so a crash cannot corrupt them

## Download

Every build produces three files (GitHub Actions artifacts, and the release page for tags):

| File | What it is |
| --- | --- |
| `AEDictation-Setup-2.2.3.exe` | Installer. Adds Start menu and desktop shortcuts, optional autostart, and a normal uninstaller. |
| `AEDictation-portable-win-x64.zip` | Portable build. Extract anywhere and run `AEDictation.exe`; nothing is written outside `%APPDATA%\AEDictation`. |
| `AEDictation-source.zip` | Full source code of that exact build (no `.git` history). |

The portable and installed builds are framework-dependent: they need the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (about 55 MB, already present on most Windows 10/11 PCs). Keeping them framework-dependent is what keeps the download around 130 KB.

## Install from the release page

Open [Releases](https://github.com/Elmoshy/AEDictation/releases) and pick one file:

- `AEDictation-Setup-2.2.3.exe` - installer (recommended).
- `AEDictation-portable-win-x64.zip` - portable, extract and run.
- `AEDictation-source.zip` - source code of that exact build.

### Windows SmartScreen

The builds are **not code-signed**, because a code-signing certificate costs money. Windows therefore shows one of these the first time:

- "Windows protected your PC" (SmartScreen) - click **More info**, then **Run anyway**.
- "Unknown publisher" (UAC) - click **Yes**.

To remove the prompt before running a file you trust, right-click it, choose **Properties**, tick **Unblock**, and press OK. In PowerShell the same thing is `Unblock-File .\AEDictation-Setup-2.2.3.exe`.

Code signing is the only real fix. See the [code signing policy](CODE_SIGNING.md) for how this project is built and what would be signed. Certum sells a reduced-price "Open Source" certificate (from about €25; the cloud version costs $58) that requires ID verification and a utility bill. SignPath Foundation signs open-source projects for free.

## Code signing policy

Builds published so far are unsigned. The full policy that applies once signing is in place (what gets signed, who approves it, and the privacy statement) is in [CODE_SIGNING.md](CODE_SIGNING.md).

## Build

Target: Windows x64, .NET 8 WPF.

Requires the .NET 8 SDK. You do not need to build locally.

Pushing to `main` starts GitHub Actions, which publishes the three artifacts above. The installer is compiled with Inno Setup. You can also run the workflow manually from the Actions tab.

## Setup

1. Run the installer, or extract the portable zip and run `AEDictation.exe`.
2. Open the tray menu and select Settings.
3. Choose Google Gemini, Groq, or Deepgram.
4. Use Get API key to create a key with the selected provider, then paste it into the API key field.
5. Choose Arabic, English, or mixed Arabic + English.
6. Save settings and use the configured dictation hotkey.

Provider documentation:
- Groq speech-to-text: https://console.groq.com/docs/speech-to-text
- Deepgram Nova-3 languages: https://developers.deepgram.com/docs/models-languages-overview

Settings and logs are stored in `%APPDATA%\AEDictation\`.

## Privacy and API keys

The repository contains **no API keys**. Keys are typed by the user in Settings and stored only on that PC, in `%APPDATA%\AEDictation\settings.json`. No key is compiled into the app and no request is proxied through a third-party server.
