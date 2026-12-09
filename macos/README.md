# VoiceOver++ · macOS

版本 **2.2.0-macos.5**。原生 SwiftUI / AppKit 应用，面向 Apple Silicon，部署目标 macOS 14 及以上。本机开发和自动检查使用 macOS 15.6，发布包仅支持 Apple 芯片。

本版对齐 Windows v2.2.0 的截图框选、字幕、朗读与面板交互。OCR 支持随包 Tiny、Small 和 Apple Vision。原生系统声音在内存中合成和播放。开发包支持 ad-hoc 或 Apple Development 签名。测试命令见下方“自动验证”。

## 打开应用

构建产物位于 `macos/dist/<版本与构建标识>/VoiceOver++.app`。双击同目录的 `.dmg`，将窗口左侧的 VoiceOver++ 拖到右侧的“应用程序”文件夹。复制完成后推出磁盘映像，再从“应用程序”打开。终端用户不需要 Python、Conda、Homebrew 或开发工具。请将应用放在固定位置再授权，移动或重建开发签名应用后系统可能要求重新授权。

首次启动显示深色控制面板。可调整中英文声音和语速、复制组合及识别引擎，查看朗读进度与只读预览。“测试声音”使用 Windows 版相同的中英文例句。“按键帮助”用默认浏览器打开随包的静态网页，可离线查看。朗读剪贴板或选中文字可从“朗读”菜单操作。

`⌘W`、关闭按钮和最小化都会把应用收起到菜单栏，朗读继续。单击菜单栏图标打开面板，右击或 Control 点按可打开操作菜单，系统旁白也可使用图标的“打开朗读操作菜单”动作。面板收起时，Dock 与 `⌘Tab` 入口随之隐藏。主动打开面板会恢复两个入口。`⌘Q` 退出应用。升级沿用 `org.albusy.ContinuousReader` 与原设置目录。

面板下方分别显示辅助功能、输入监控和屏幕录制是否对当前应用生效。未授权时，点击该项的**申请权限**，只向 macOS 申请这一项；启动、切回应用和定时刷新都只检查状态，不弹申请。系统可能弹出确认提示，也可能需要你在“系统设置 → 隐私与安全性”里打开开关。若没有弹窗，或权限尚未生效，该项按钮会变为**打开设置**，再点击才跳转到对应页面。已授权的项目也可以打开设置管理，不会重复申请。

显示“已授权”以系统对当前进程的检查为准，不是点过按钮就算成功。切回应用会自动复查；如果系统提示需要重启，请按 `⌘Q` 完全退出后重新打开同一份 `.app`。密码或 Touch ID 只在 macOS 自己的界面里确认，应用不会索取。

- **辅助功能（无障碍）**：自动向其他应用发送 Command+C；CapsLock 组合键拦截也需要。
- **输入监控（输入监听）**：读取物理 CapsLock 按住/释放状态。
- **屏幕录制**：框选、全屏、固定区域及自动字幕识别。

三项权限全部生效后，CapsLock 监听默认自动开启，不需要点击或保存开关；旧版保存的关闭值也不阻止自动开启。监听实际启动后显示绿色“已开启”，缺任一权限则停止监听、显示红色“请先设置权限”。系统旁白使用 CapsLock 或系统拒绝注册时单独提示，不显示已开启；仍可从菜单操作。系统授权须用户本人完成。

## 操作

下表中组合键均为**按住物理 CapsLock**。主要朗读操作通过快捷键或菜单栏图标进行。单击 CapsLock 不切换大小写，快速双击切换的实现仍需原生/外接键盘实测。

| 按键 | 行为 |
| --- | --- |
| C | 按所选复制组合复制并朗读，默认 Command+C。成功复制相同文本也有效；只有确认没有选区且没有新文本时，重读本次运行上次成功开始播放的手动全文。复制失败或切窗不会朗读任意旧剪贴板。 |
| S | 框选 OCR；跟读字幕时临时插读，保留 A 的固定区域。 |
| A | 朗读手动固定区域，未设定时读全屏。字幕运行中使用是临时插读：读完自动回到原字幕区，不用再按 Q。 |
| Shift+A | 只设置手动固定区域。松开鼠标确认后不弹控制面板，A 可立即使用；要留到下次启动再点击“保存设置”。 |
| Q | 开始或退出字幕识别。退出清空待播字幕，保留本次运行的字幕区。下次开始从当前画面识别。 |
| Shift+Q | 只设置字幕区域，不立即启动；取消重选保留原状态和播放进度。区域不保存到磁盘。 |
| Space | 暂停或从原位置继续语音。字幕模式继续识别、按出现顺序排队。插读中只暂停或恢复这次插读。 |
| X | 停止声音及自动模式，取消复制、框选和在途识别；本次运行仍可按 Q 重启。 |
| ← / → | 手动（含插读）正在播放时跳到上一句/下一句。字幕播放中 ← 回听上一条，等待新字幕时 ← 重听最近一条；→ 跳过正在听的整条及其后续补字。有下一条就接着播，没有就等待，连按不会预先跳掉未来字幕。 |

按 A 直接读取固定区或全屏。S、Shift+A 和 Shift+Q 显示冻结桌面。从框选开始到退出都使用系统十字指针。靠近卡片时，提示沿当前屏幕左侧滑到另一端。固定区框选内按 `⌘A` 或 `Ctrl+A` 清除旧区域并退出，下次 A 读取当时的全屏。应用菜单也保留“改为全屏”。

左键松开或回车确认，Esc、右键松开或切换应用取消。方向键移动选区，Shift 加方向键调整大小，最小为 8 × 8 逻辑点。取消重选保留原区域和语音状态。框选窗口退出后再进行识别。框选或识别期间按 CapsLock+C 会撤销这次截图，等新文本复制成功后开始朗读。面板若挡住目标，可先按 `⌘W` 收起。

自动字幕按约 200 毫秒的间隔单路采样。推理超过 3 秒时重新取帧，像素一致才接纳结果。沿用稳定前缀、400 毫秒补尾、600 毫秒空白重置和 OCR 抖动处理。待播文本上限为 50 万字，回听保留最近至多 64 条、合计至多 64,000 字。空格暂停语音期间仍接收字幕，恢复后续完原句，再依序播放排队内容。

字幕中的 C 在成功复制或确认可重读历史后插读，S 在确认选区后插读，A 直接插读。结束后回到原字幕区，根据当前画面继续识别，保留插读前的语音暂停状态。Q、X、锁屏、显示器或识别引擎变化会取消待处理的结果。锁屏或设备故障挂起字幕后，按 Q 退出，再按 Q 从当前画面开始。

固定区域使用 Quartz 全局逻辑坐标及显示器布局签名。显示器布局改变后需要重选。不同像素密度的显示器按比例拼接，冻结图最多 1600 万像素。

**复制组合：** 面板可选 Command+C（默认）、Ctrl+Insert 或 Ctrl+C，立即对下一次复制生效；点击保存后持久化。后两者仅用于明确支持它们的目标应用，例如远程桌面，不保证应用会响应。不要在终端里把 Ctrl+C 当作通用复制键。macOS 无需管理员/root 启动，系统隐私授权仍由用户完成。

## 声音、模型与隐私

新设置默认使用**婷婷（zh-CN）**和**Samantha（en-US）**；两者均为 macOS 原生声音。可以从本机可用声音中更换，指定声音未安装时按对应语言回退。中英自动切换可关闭。语速显示系统实际参数 0.10–1.00，**不是 Windows 倍速**；高速听感需用户确认。试听分别使用已选中英文声音，仅成功开始播放的手动任务可更新重读历史。拉丁重音和组合字符跟随原词选声。遇到真正无音频的文字片段时，用已安装的同语种备用声音再试一次，然后继续后文。手动完成时报告漏读数量和首处所在句，字幕等待时显示累计数量。

连续使用 S、A 框选或读取固定区时，离线 OCR 会复用上次成功识别的模型。系统内存正常时，模型可跨任意空闲间隔复用。macOS 报告内存压力时释放空闲模型，正在进行的识别完成后再释放。压力持续期间仍可识字，恢复正常后重新保留模型。按 X、退出字幕、锁屏、切换引擎或退出应用也会释放模型。Tiny 和 Small 的检测与识别线程池都在等待任务时休眠，降低持续跟读字幕时的 CPU 占用。

新设置默认使用离线 **Tiny**；也可选择 Small 或 Apple Vision。升级保留已保存的引擎和声音（包括明确选择的“系统默认”），未保存的字段采用新默认。Vision 使用系统 accurate 模式和实际支持的中文、英文语言。Tiny/Small 使用随包的 PP-OCRv6 ONNX 模型、RapidOCR 和 CPU 推理运行库，校验 SHA-256 后启动；无自动下载，禁用 Python 网络连接和 ONNX 遥测。Vision 请求限 20 秒；离线推理限 45 秒，崩溃或取消后下次启动新进程，父进程结束不残留模型进程。

截图、识别正文和手动历史只在内存，不写文件或日志、不上传。配置文件位于 `~/Library/Application Support/ContinuousReader/settings.json`，只保存声音、语速、音量、OCR、复制组合和手动固定区域；不修改已签名应用。配置损坏时明确提示重新选择区域，避免误读全屏。

应用不携带 Windows 语音 DLL。源代码许可证见根目录 `LICENSE.txt`；模型、推理库和 Python 等依赖遵循各自许可证，位于应用 `Contents/Resources/ocr/licenses/`，详见 [第三方说明](../THIRD_PARTY_NOTICES.md)。开发依赖与实际版本分别记录于锁定文件、运行库 `versions.json`。

## 从源码构建

需要 Apple Silicon Mac、支持 macOS 14 SDK 的 Xcode Command Line Tools，以及独立 Python 3.12 构建环境。本机验证工具链为 CLT 16.4 / Swift 6.1.2。构建依赖使用独立环境。

从仓库根目录执行：

```bash
conda env create -f macos/environment.yml
conda run -n voice-over-macos python -m pip install -r macos/ocr-worker/requirements-build.txt
conda run -n voice-over-macos python macos/scripts/build_ocr.py
conda run -n voice-over-macos python macos/scripts/build_app.py
```

`build_ocr.py` 使用本仓库四个模型，在唯一的新目录打包原生 arm64 运行库、许可证和完整清单。`build_app.py` 编译 release 可执行文件、生成原生图标、装入运行库、进行开发签名和资源/架构/依赖检查，输出新 `.app` 和带拖拽引导的只读 DMG；不删除或覆盖旧构建。`.build/ocr-root.txt` 和 `.build/app-path.txt` 分别记录最新产物路径，不提交 Git。

只修改 Swift 时直接重跑 `build_app.py`。它优先复用已有 OCR 产物，也可从上一次完整应用中复用清单和模型。没有离线运行库的 `swift run --package-path macos ContinuousReader` 可用于 Vision 和界面开发，但不能作为完整发行包。

个人开发版可将钥匙串里 Apple Development 证书的 40 位指纹保存到 `macos/.build/signing-identity.txt`。以后直接构建即可沿用该证书，在固定位置替换应用后确认三项权限是否保留。`--signing-identity` 可覆盖本次构建的签名身份。未指定身份且本机没有该文件时使用 ad-hoc 签名。

## 自动验证

```bash
swift run --package-path macos ReaderCoreTests
swift build --package-path macos
reader_app="$(cat macos/.build/app-path.txt)"
reader_ocr="$reader_app/Contents/Resources/ocr"
conda run -n voice-over-macos python macos/Tests/worker_tests.py --ocr-root "$reader_ocr"
macos/.build/debug/ContinuousReader --self-test --ocr-root "$reader_ocr"
conda run -n voice-over-macos python macos/scripts/verify_package.py "$(cat macos/.build/app-path.txt)"
conda run -n voice-over-macos python macos/scripts/test_relocation.py
```

核心测试采用与 Windows 类似的直接断言，不要求完整 Xcode/XCTest。`--self-test` 在内存生成公开中英文测试图片，运行三引擎、取消/恢复及静音语音回调测试，不截取桌面、不读取剪贴板、不主动申请权限。必须把最终 `.app` 复制到含中文和空格的新路径，在清除 Conda/Python 环境变量后运行同样自测，检查可迁移性。

部署目标与资源检查不代替其他系统版本或干净账号实测。此版本使用 Apple Development 证书签名，未经 Apple 公证。
