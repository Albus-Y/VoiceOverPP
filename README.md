# VoiceOver++

**简体中文** | [English](README.en.md)

VoiceOver++ 是一款适用于 Windows 的离线文字朗读工具。选中文字即可朗读；无法选中的文字可以框选识别，也可以对固定区域或视频字幕进行识别和朗读。

当前版本：**2.2.0**。

macOS 版本正在开发，敬请期待。

## 功能

- 中英文自动切换声音，分别调整语速，支持暂停、继续、停止和跳句。
- 朗读期间可正常使用鼠标键盘，不会打断正在朗读的语音。
- 框选屏幕文字，松开鼠标后自动识别并朗读。
- 记住固定识别区域，需要时按快捷键识别当前内容。
- 连续识别字幕，按顺序朗读新增文字；暂停语音时继续识别并排队。
- Windows OCR、Tiny、Small 三种识别方式；Tiny 和 Small 的模型及运行组件随包提供。
- 支持多显示器、高 DPI 和 Windows 全屏放大镜下的桌面框选。

## 运行要求

- 64 位 Windows 10 / 11，安装 .NET Framework 4.8。完整桌面捕获需要 Windows 10 1903 或更新版本。
- 主程序为 x86，便携 OCR 组件为 x64；直接使用随包程序即可。
- 无需安装 Python、CUDA 或 NVDA。语音及 Tiny / Small OCR 均在本地运行。
- Windows OCR 使用系统已安装的识别语言；缺少语言时可选择 Tiny 或 Small。

## 开始使用

1. 保持文件夹结构完整，双击 `VoiceOver++.exe`，确认 Windows 管理员权限提示。
2. 在其他应用中选中文字，按 **CapsLock+C** 复制并朗读。默认复制按键为 Ctrl+Insert，可在面板改为 Ctrl+C。
3. 选不中的文字按 **CapsLock+S** 框选，松开鼠标后识别并朗读。
4. 在面板调整声音、语速、音量和 OCR 引擎，点击“保存设置”保存。

默认中文声音 Ting-Ting、2.0 倍速，英文声音 Samantha、1.0 倍速，音量 70，OCR 引擎为 Tiny。已有设置保持不变。

关闭窗口会收起到托盘；左键单击托盘图标打开面板。完全退出时使用面板或托盘菜单的“退出”。更新程序前须完全退出。

## 快捷键

| 操作 | 快捷键 |
| --- | --- |
| 复制并朗读 | CapsLock+C |
| 临时框选识字 | CapsLock+S |
| 设置固定识别区域 | CapsLock+Shift+A |
| 识别固定区域 | CapsLock+A |
| 设置字幕区域 | CapsLock+Shift+Q |
| 开始 / 退出字幕识别 | CapsLock+Q |
| 暂停 / 继续语音 | CapsLock+空格 |
| 彻底停止朗读和字幕识别 | CapsLock+X |
| 手动朗读跳到上一句 / 下一句 | CapsLock+← / → |
| 字幕模式跳到下一条已识别字幕 | CapsLock+→ |
| 切换大小写 | 快速双击 CapsLock |


详细说明见控制面板中的“按键帮助”，或直接打开 [离线按键帮助](help/shortcuts.html)。

## 数据与限制

截图、识别正文和朗读队列在内存中处理，不上传，也不保存为截图或正文日志。声音和 Tiny / Small 模型无需联网下载。

保存设置会在程序目录生成 `settings.json`。运行日志 `reader.log` 记录状态、错误及输入诊断。分享日志前请检查内容。

OCR 准确率受字体、背景和画面变化影响。固定区域适合位置稳定的文字；极短暂、滚动或识别不稳定的字幕可能漏读或误读。显示器布局变化后可能需要重新选择区域。全屏放大镜、游戏及 HDR 的具体兼容性取决于系统与应用。

请避免与其他使用同组 CapsLock 快捷键的软件同时运行。

## 目录结构

```text
VoiceOver++.exe          主程序
VoiceOver++.exe.config   .NET 与高 DPI 配置
help/                   离线按键帮助
resources/              语音引擎、声音和变速库
ocr/                    便携 OCR 组件、模型及校验清单
src/                    C# 源码
ocr-worker/             OCR 组件源码与构建脚本
tests/                  回归测试及测试工具源码
docs/                   开发说明
licenses/               第三方许可证
```


## 开发

使用 Windows 自带的 .NET Framework C# 编译器构建：

```powershell
.\build.ps1
.\verify-package.ps1
```

更多构建、测试及 OCR 打包说明见 [开发指南](docs/development.md)。测试所需图文在运行时生成，不附带截图或外部样本数据。

## 许可证与致谢

项目源码采用 [GPL v2](LICENSE.txt)。第三方语音组件、模型和运行库适用各自许可证，详见 [第三方组件说明](THIRD_PARTY_NOTICES.md)。

感谢 WorldVoice、NVDA、Sonic、RapidOCR、PaddleOCR 及相关依赖的作者与贡献者。
