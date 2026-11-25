# 开发指南

## 架构

主程序使用 C# 5 与 .NET Framework 4.8 WinForms，构建目标为 **x86**，以兼容语音引擎 DLL。便携 OCR 使用独立 **x64** 进程，通过匿名管道传递图像和识别结果。

| 目录 / 文件 | 用途 |
| --- | --- |
| `src/MainForm*.cs` | 控制面板、托盘和交互 |
| `src/Native.cs` | 键盘钩子、后台输入和系统接口 |
| `src/Speech.cs`、`src/Audio.cs`、`src/Vocalizer.cs` | 文本分段、语音合成和音频播放 |
| `src/DesktopCapture.cs`、`src/RegionCaptureForm.cs` | 屏幕捕获和区域选择 |
| `src/SubtitleTracker.cs`、`src/AutoOcrWorkflow.cs` | 字幕增量识别及状态管理 |
| `ocr-worker/` | 本地 OCR 进程、依赖锁定和打包脚本 |
| `tests/` | 回归测试、故障模拟和桌面测试工具 |

## 构建主程序

在 Windows PowerShell 或 PowerShell 中，从仓库根目录执行：

```powershell
.\build.ps1
.\verify-package.ps1
```

构建使用系统自带的 `csc.exe`，无需安装 Python 或额外 SDK。构建前完全退出同一目录的程序及 OCR 子进程；关闭面板仅会收起到托盘。

`ocr-references.ps1` 查找系统 Windows Runtime 元数据；`verify-package.ps1` 检查程序配置、资源目录和 SHA-256。

## 测试

测试使用独立 C# 可执行程序，无需 xUnit 等测试框架。以下脚本从仓库根目录运行：

| 脚本 | 范围 |
| --- | --- |
| `tests/run.ps1` | 真实语音引擎、播放、暂停、跳句与设备恢复；会播放测试音频 |
| `tests/input.ps1` | 快捷键与输入状态机 |
| `tests/portable-ocr.ps1` | Tiny / Small 真实识别、取消、超时和进程故障 |
| `tests/ocr.ps1` | Windows OCR 与框选绘制 |
| `tests/ocr-region.ps1` | 固定区域与识别工作流 |
| `tests/stream-speech.ps1` | 增量语音队列 |
| `tests/subtitle-tracker.ps1`、`tests/subtitle-retreat.ps1`、`tests/subtitle-words.ps1` | 字幕稳定性、去重与词边界 |
| `tests/auto-ocr.ps1`、`tests/auto-mode.ps1` | 自动识别、暂停和插读恢复 |
| `tests/startup.ps1`、`tests/ui-layout.ps1` | 启动清单和界面布局 |
| `tests/relocation.ps1 -SkipDesktopCapture` | 目录迁移后的资源、OCR、界面与启动验证 |

OCR 测试在内存中绘制简单文字和图形，无需截图、外部样本或网络。测试程序和日志属于本地生成物，不纳入版本管理。

`tests/magnifier-state.ps1` 为只读放大镜状态工具。`tests/subtitle-demo.ps1` 构建字幕演示窗口；`tests/continuous-capture.ps1` 可对指定屏幕区域进行持续捕获测试。桌面测试会读取屏幕，应在专用测试窗口上执行。

迁移及故障测试在系统临时目录保留独立测试副本，便于检查结果。`tests/check-package-index.py` 可用 Python 检查 Git 暂存区中的发行资源字节是否与清单一致。

## 重新打包 OCR

普通构建直接使用仓库内的 OCR 运行组件。重新打包时需要独立的 **Python 3.12 x64** 环境，依赖版本位于 `ocr-worker/requirements-build.txt` 和 `ocr-worker/requirements-runtime.txt`。

模型来源与 SHA-256 位于 `ocr/models/sources.json`。只打包 Tiny / Small 的检测、识别四个模型，不收集构建环境中的其他模型或 GPU 后端。

打包脚本要求构建输出目录尚不存在，且目标 `ocr/runtime` 尚不存在。先将已有运行库另行备份，再执行：

```powershell
.\ocr-worker\build.ps1 -Python '独立环境\Scripts\python.exe' -WorkDirectory '新的构建输出目录'
& '独立环境\Scripts\python.exe' .\ocr-worker\collect-licenses.py
.\ocr-worker\write-manifest.ps1
.\verify-package.ps1
```

Python 和打包工具仅用于开发，最终用户运行随包 EXE 即可。第三方组件升级时同步更新版本、来源、许可证与文件清单。

## 制作发行包

先同步 `src/Program.cs` 和中英文 README 的版本号，并在 `docs/releases/v版本号.md` 中准备发行说明，然后执行：

```powershell
.\release.ps1
.\tests\relocation.ps1 -SkipDesktopCapture -PackageArchive 'dist\本次输出目录\VoiceOverPP-v2.2.0-windows-x64.zip'
```

`release.ps1` 会重新编译主程序，按 Git 跟踪的运行文件白名单打包，逐项验证资源及 ZIP 内的 SHA-256。新修改的运行文件需先加入 Git；个人设置、日志、源码和测试数据不进入便携包。脚本只在本地工作，不提交代码或访问 GitHub。

每次生成新的 `dist/` 子目录，保留便携 ZIP、`SHA256SUMS.txt`、中英文 `release-notes.md` 和 `package/VoiceOverPP/` 解压结构供试用，不覆盖或删除旧输出。目录已被 Git 忽略。包内的使用说明来自 `docs/portable-readme.txt`。

带 `-PackageArchive` 的迁移测试会从实际 ZIP 解压，先校验资源，再验证十种声音、Tiny / Small OCR、Windows OCR、界面布局及启动清单；测试副本留在系统临时目录。发布前还需实际试用便携包的快捷键、框选和字幕功能。

验收后提交本次源码与生成的主程序，将 `v版本号` 标签指向同一提交，推送分支及标签。建立 GitHub Release 草稿，填入发行说明，只上传 ZIP 和 `SHA256SUMS.txt` 两个附件，复核后发布。GitHub 会自动提供对应标签的源码下载。

## 代码与资源

C# 源码保持 C# 5 语法。按 `.gitattributes` 保留行尾：C# 和 PowerShell 为 CRLF，Markdown 和普通 JSON 为 LF。OCR 运行资源按原始字节保留，避免换行转换破坏哈希。

新测试使用通用或程序生成的输入。语音及 OCR 的结果应区分空内容、取消和真正失败；检查重复触发、迟到结果、恢复与显示坐标变化。

程序版本号在 `src/Program.cs` 的 `AssemblyVersion` 属性中定义。版本调整时同步更新中英文 README，重新构建主程序，并执行资源校验及相关回归测试。
