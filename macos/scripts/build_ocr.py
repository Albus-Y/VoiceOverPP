#!/usr/bin/env python3
"""在已授权的 Mac Conda 环境运行；每次生成新目录，不清理已有构建。"""
from pathlib import Path
import hashlib
import importlib.metadata
import json
import platform
import shutil
import subprocess
import sys
import tempfile

macos = Path(__file__).resolve().parents[1]
repository = macos.parent
if sys.platform != "darwin" or platform.machine() != "arm64":
    raise SystemExit("当前构建目标仅为 Apple Silicon macOS")
build = macos / ".build"
build.mkdir(exist_ok=True)
work = Path(tempfile.mkdtemp(prefix="ocr-package-", dir=build))
subprocess.run([sys.executable, "-m", "PyInstaller", "--log-level", "WARN",
                "--distpath", str(work / "dist"), "--workpath", str(work / "work"),
                str(macos / "ocr-worker/ReaderOcr.spec")], check=True)
root = work / "ocr"
root.mkdir()
shutil.copytree(work / "dist/ReaderOcr", root / "runtime", symlinks=True)
shutil.copytree(repository / "ocr/models", root / "models", symlinks=True)
shutil.copytree(repository / "licenses/ocr", root / "licenses/upstream", symlinks=True)
for distribution in importlib.metadata.distributions():
    name = distribution.metadata["Name"]
    for file in distribution.files or ():
        if any(part.lower().startswith(("license", "copying", "notice")) for part in file.parts):
            source = Path(distribution.locate_file(file))
            if source.is_file():
                destination = root / "licenses/macos" / name / str(file).replace("../", "")
                destination.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(source, destination)
versions = {d.metadata["Name"]: d.version for d in importlib.metadata.distributions()}
(root / "versions.json").write_text(json.dumps(versions, indent=2, ensure_ascii=False) + "\n")
manifest = {}
for file in sorted(root.rglob("*")):
    if file.is_file():
        if not file.resolve().is_relative_to(root.resolve()):
            raise SystemExit("运行库包含越界软链接")
        with file.open("rb") as stream:
            manifest[str(file.relative_to(root))] = hashlib.file_digest(stream, "sha256").hexdigest()
(root / "manifest.json").write_text(json.dumps(manifest, indent=2, ensure_ascii=False) + "\n")
(build / "ocr-root.txt").write_text(str(root) + "\n")
print(root, flush=True)
