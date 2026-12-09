from pathlib import Path
from PyInstaller.utils.hooks import collect_data_files, collect_dynamic_libs, collect_submodules, copy_metadata

# Ship the four explicitly versioned model files in ../models only. In particular,
# never collect the build environment's downloaded models or optional GPU backends.
hidden = collect_submodules("rapidocr", filter=lambda name: not name.startswith((
    "rapidocr.inference_engine.pytorch", "rapidocr.inference_engine.tensorrt",
    "rapidocr.inference_engine.openvino", "rapidocr.inference_engine.paddle")))
analysis = Analysis([str(Path(SPECPATH) / "worker.py")],
    pathex=[], binaries=collect_dynamic_libs("onnxruntime"),
    datas=collect_data_files("rapidocr", includes=["*.yaml"]) + copy_metadata("rapidocr"),
    hiddenimports=hidden, hookspath=[], hooksconfig={}, runtime_hooks=[],
    excludes=["tkinter", "matplotlib", "torch", "paddle", "tensorrt", "openvino"],
    noarchive=False)
archive = PYZ(analysis.pure)
executable = EXE(archive, analysis.scripts, [], exclude_binaries=True, name="ReaderOcr",
    debug=False, bootloader_ignore_signals=False, strip=False, upx=False,
    console=True, disable_windowed_traceback=False, target_arch="arm64")
collection = COLLECT(executable, analysis.binaries, analysis.datas, strip=False, upx=False, name="ReaderOcr")
