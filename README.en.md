# VoiceOver++

[简体中文](README.md) | **English**

VoiceOver++ is an offline text-to-speech tool for Windows and macOS. Read selected text aloud, select a screen region to recognize text that cannot be selected directly, or recognize and read text in a fixed region or video subtitles.

Current version: **2.2.0**.

## Features

- Automatically switch between Chinese and English voices, with separate speech rates and controls to pause, resume, stop, and skip sentences.
- Use your mouse and keyboard normally while text is being read aloud, without interrupting speech.
- Select text on the screen and have it recognized and read aloud when you release the mouse button.
- Save a fixed recognition region and use a shortcut to recognize its current contents whenever needed.
- Continuously recognize subtitles and read new text in order. Recognition and queuing continue while speech is paused.
- Choose from Windows OCR, Tiny, and Small. The models and runtime components for Tiny and Small are included.
- Support for multiple monitors, high DPI, and screen-region selection with Windows Magnifier in full-screen mode.

## Requirements

### Windows

- 64-bit Windows 10 or 11 with .NET Framework 4.8. Full-desktop capture requires Windows 10 version 1903 or later.
- The main application is x86, and the portable OCR component is x64. Use the included executables directly.
- No installation of Python, CUDA, or NVDA is required. Speech synthesis and Tiny / Small OCR run locally.
- Windows OCR uses recognition languages installed on the system. If a required language is missing, select Tiny or Small.

### macOS

- A Mac with Apple silicon running macOS 14 or later.

## Getting started

### Windows

1. Download `VoiceOverPP-v2.2.0-windows-x64.zip` from the [v2.2.0 release page](https://github.com/Albus-Y/VoiceOverPP/releases/tag/v2.2.0) and extract the entire archive. Open the extracted folder, double-click `VoiceOver++.exe`, and approve the Windows administrator prompt.
2. Adjust the voices, speech rates, volume, and OCR engine in the control panel, then click **Save settings (保存设置)**.
3. Click **Keyboard help (按键帮助)** in the upper-right corner of the panel for the full guide.

### macOS

1. Download `VoiceOverPP-v2.2.0-macos-arm64.dmg` from the [v2.2.0 release page](https://github.com/Albus-Y/VoiceOverPP/releases/tag/v2.2.0). Double-click the disk image, then drag `VoiceOver++` on the left to the Applications folder on the right.
2. Once the copy finishes, eject the disk image and open VoiceOver++ from Applications. This build is signed with a development certificate and has not been notarized by Apple. If macOS says it cannot verify the developer, first confirm that you downloaded the app from the release page above. Then go to **System Settings → Privacy & Security** and click **Open Anyway**. See [Apple’s instructions](https://support.apple.com/en-us/102445).
3. In the VoiceOver++ control panel, request each of the three permissions: **Accessibility**, **Input Monitoring**, and **Screen Recording**. If macOS asks you to restart the app, press `⌘Q` to quit, then reopen it. Once the panel shows that all three permissions are granted, you can start using VoiceOver++.

## Keyboard shortcuts

| Action | Shortcut |
| --- | --- |
| Copy and read aloud | CapsLock+C |
| Select a screen region for one-time OCR | CapsLock+S |
| Set a fixed recognition region | CapsLock+Shift+A |
| Recognize text in the fixed region | CapsLock+A |
| Set the subtitle region | CapsLock+Shift+Q |
| Start / exit subtitle recognition | CapsLock+Q |
| Pause / resume speech | CapsLock+Space |
| Stop both speech and subtitle recognition completely | CapsLock+X |
| Go to the previous / next sentence during manual reading | CapsLock+← / → |
| Toggle Caps Lock | Quickly double-tap CapsLock |

For details, click **Keyboard help (按键帮助)** in the control panel or open the [offline keyboard guide](help/shortcuts.html) (in Chinese).

## Data and limitations

Screenshots, recognized text, and the reading queue are processed in memory. They are not uploaded or saved as screenshots or text-content logs. Voices and Tiny / Small models do not require online downloads.

Saving settings creates `settings.json` in the application directory. The runtime log, `reader.log`, records status, errors, and input diagnostics. Review its contents before sharing it.

OCR accuracy depends on fonts, backgrounds, and changes on the screen. Fixed regions work best for text that stays in a consistent position. Very brief, scrolling, or inconsistently recognized subtitles may be missed or read incorrectly. You may need to select the region again after changing your monitor layout. Compatibility with full-screen Magnifier, games, and HDR depends on the system and application.

Avoid running the application alongside other software that uses the same CapsLock shortcuts.

## Directory structure

```text
VoiceOver++.exe          Main application
VoiceOver++.exe.config   .NET and high-DPI configuration
help/                   Offline keyboard guide
resources/              Speech engine, voices, and speed-processing library
ocr/                    Portable OCR components, models, and checksum manifest
src/                    C# source code
ocr-worker/             OCR component source code and build scripts
tests/                  Regression tests and test utility source code
docs/                   Development documentation
licenses/               Third-party licenses
```

## Development

Build with the .NET Framework C# compiler included with Windows:

```powershell
.\build.ps1
.\verify-package.ps1
```

See the [development guide](docs/development.md) (in Chinese) for build, test, and OCR packaging instructions. Test text and images are generated at runtime; no screenshots or external sample datasets are included.

## License and acknowledgments

The project source code is licensed under [GPL v2](LICENSE.txt). Third-party speech components, models, and runtime libraries are subject to their respective licenses. See the [third-party notices](THIRD_PARTY_NOTICES.md) (in Chinese).

Thanks to the authors and contributors of WorldVoice, NVDA, Sonic, RapidOCR, PaddleOCR, and their dependencies.
