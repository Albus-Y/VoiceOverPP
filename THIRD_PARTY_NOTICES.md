# 第三方组件说明

项目源码与第三方组件分别适用各自的许可条件。

| 部分 | 来源 | 许可与说明 |
| --- | --- | --- |
| 项目源码与测试 | VoiceOver++ | GPL v2，见 `LICENSE.txt`；源码内保留适用的来源说明 |
| Vocalizer 接口适配 | [WorldVoice v5.2.1](https://github.com/tsengwoody/WorldVoice/tree/v5.2.1)，Tseng Woody 及贡献者 | 参考其类型定义、参数与调用顺序，保留来源注释 |
| 快捷键及剪贴板实现参考 | [NVDA](https://github.com/nvaccess/nvda) | 未打包 NVDA 主程序或其 Python 环境 |
| `resources/vocalizer` | WorldVoice 配套的 Vocalizer 引擎与语音资源 | 按其原有许可随包提供；不属于本项目源码的 GPL 声明，原有权利与许可条件独立适用 |
| `resources/vocalizer/libs/msvcr110.dll` | Microsoft Visual C++ Runtime | 保留原有权利，不属于本项目源码许可证 |
| Windows OCR | Windows `Windows.Media.Ocr` 及系统已安装的识别语言 | 调用系统组件，不重新打包 Windows 引擎、语言数据或 SDK |
| Tiny / Small OCR | [RapidOCR v3.10.0](https://github.com/RapidAI/RapidOCR/tree/v3.10.0) 与 [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) PP-OCRv6 模型 | Apache-2.0；模型来源与哈希见 `ocr/models/sources.json`，许可见 `licenses/ocr/rapidocr` |
| OCR 运行组件 | Python、ONNX Runtime、OpenCV、NumPy、Pillow 等 | 实际版本见 `ocr/versions.json`，各组件许可证及第三方声明见 `licenses/ocr` |
| OCR 打包工具 | PyInstaller | GPL 及发行例外原文见 `licenses/ocr/pyinstaller`；运行软件无需安装打包工具 |
| `resources/sonic/sonic.dll` | NVDA 配套 Sonic 变速库；上游 [waywardgeek/sonic](https://github.com/waywardgeek/sonic) | Apache-2.0，见 `licenses/Sonic-LICENSE.txt` |
| macOS 原生功能 | Apple Vision、ScreenCaptureKit、系统语音合成 | 调用 macOS 系统框架和本机声音。 |
| macOS 便携 OCR | Python 3.12、RapidOCR、ONNX Runtime、OpenCV、NumPy、Pillow 及其依赖 | 版本、文件校验值及许可证随应用保存在 `Contents/Resources/ocr/` 下的 `versions.json`、`manifest.json` 和 `licenses/`。 |

Sonic 许可证取自 NVDA 参考源码固定的上游提交 `8694c596378c24e340c09ff2cd47c065494233f1`；此 DLL 没有可用版本元数据，不据此认定二进制对应某一具体提交。

语音资源清单及 SHA-256 位于 `resources/manifest.json`，OCR 组件清单位于 `ocr/manifest.json`。分发时保留相关许可证、版权及来源说明。
