VoiceOver++ @VERSION@

中文

运行要求：64 位 Windows 10 / 11、.NET Framework 4.8。
完整桌面捕获需要 Windows 10 1903 或更新版本。

1. 完整解压到可写目录，保持文件夹结构，双击 VoiceOver++.exe，并确认管理员权限提示。
2. 选中文字后按 CapsLock+C 复制并朗读；选不中时按 CapsLock+S 框选识别。
3. 在控制面板点击“按键帮助”，或直接打开 help/shortcuts.html 查看完整教程。
4. 关闭面板会收起到托盘。左键单击托盘图标打开面板，选择“退出”才会彻底退出。

默认中文 Ting-Ting / 2.0 倍速，英文 Samantha / 1.0 倍速，音量 70，OCR 为 Tiny。
无需安装 NVDA、Python 或 CUDA；语音及 Tiny / Small OCR 在本地运行。
Windows OCR 使用系统已安装的识别语言。识别准确率受字体、背景和画面变化影响。

更新：先完全退出旧版，将新版解压到新目录；如需保留配置，只把旧目录的 settings.json 复制到新目录。
显示器布局变化后，请重新设置固定区域及字幕区域。不要同时运行多个版本。

本版本适用于 Windows；macOS 版本正在开发。
源码及版本说明：https://github.com/Albus-Y/VoiceOverPP/releases/tag/v@VERSION@
对应源码：https://github.com/Albus-Y/VoiceOverPP/tree/v@VERSION@
源码采用 GPL v2；第三方资源适用各自许可证，请参阅 LICENSE.txt、THIRD_PARTY_NOTICES.md 和 licenses/。

English

Requirements: 64-bit Windows 10 / 11 and .NET Framework 4.8.
Full desktop capture requires Windows 10 version 1903 or later.

1. Extract the entire archive to a writable folder. Keep its structure intact, run VoiceOver++.exe, and confirm the administrator prompt.
2. Select text and press CapsLock+C to copy and read it aloud. Use CapsLock+S to recognize text in a screen region.
3. Open the keyboard help from the control panel, or open help/shortcuts.html directly. The interface and detailed help are currently in Chinese.
4. Closing the panel minimizes it to the tray. Single-click the tray icon to reopen it; choose Exit to quit completely.

Defaults: Ting-Ting at 2.0x for Chinese, Samantha at 1.0x for English, volume 70, Tiny OCR.
NVDA, Python, and CUDA are not required. Speech and Tiny / Small OCR run locally.
Windows OCR uses recognition languages installed in Windows. Accuracy depends on fonts, backgrounds, and changing content.

Updating: fully exit the previous version and extract the new version to a new folder. To keep your preferences, copy only settings.json from the old folder.
Reselect fixed and subtitle regions after changing your monitor layout. Do not run multiple versions at once.

This release is for Windows. A macOS version is in development.
Release: https://github.com/Albus-Y/VoiceOverPP/releases/tag/v@VERSION@
Corresponding source: https://github.com/Albus-Y/VoiceOverPP/tree/v@VERSION@
Project source is licensed under GPL v2. Third-party resources have separate licenses; see LICENSE.txt, THIRD_PARTY_NOTICES.md, and licenses/.
