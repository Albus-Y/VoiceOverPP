#!/usr/bin/env python3
"""生成独立 arm64 开发应用；不覆盖旧构建，不修改开发环境。"""
from pathlib import Path
import argparse
import platform
import plistlib
import shutil
import subprocess
import sys
import tempfile

from build_dmg import build_dmg

parser = argparse.ArgumentParser()
parser.add_argument("--ocr-root", type=Path)
parser.add_argument("--skip-dmg", "--skip-zip", action="store_true", help="仅生成应用，跳过磁盘映像")
parser.add_argument("--signing-identity", help="本次签名使用的证书名称或指纹")
args = parser.parse_args()
macos = Path(__file__).resolve().parents[1]
repository = macos.parent
if sys.platform != "darwin" or platform.machine() != "arm64":
    raise SystemExit("请在 Apple Silicon Mac 构建")
signing_identity = args.signing_identity
if signing_identity is None:
    identity_path = macos / ".build/signing-identity.txt"
    signing_identity = identity_path.read_text().strip() if identity_path.is_file() else "-"
if not signing_identity.strip():
    parser.error("签名身份不能为空")
root = args.ocr_root
if root is None:
    previous_root = macos / ".build/ocr-root.txt"
    previous_app = macos / ".build/app-path.txt"
    if previous_root.is_file():
        root = Path(previous_root.read_text().strip())
    if (root is None or not (root / "manifest.json").is_file()) and previous_app.is_file():
        root = Path(previous_app.read_text().strip()) / "Contents/Resources/ocr"
if root is None or not (root / "manifest.json").is_file():
    raise SystemExit("请先运行 build_ocr.py 生成完整离线运行库")
subprocess.run(["swift", "build", "--package-path", str(macos), "-c", "release", "--product", "ContinuousReader"], check=True)
bin_path = Path(subprocess.check_output(["swift", "build", "--package-path", str(macos), "-c", "release", "--show-bin-path"], text=True).strip())
dist = macos / "dist"
dist.mkdir(exist_ok=True)
version = (macos / "VERSION").read_text().strip()
work = Path(tempfile.mkdtemp(prefix=version + "-", dir=dist))
app = work / "VoiceOver++.app"
contents = app / "Contents"
executables = contents / "MacOS"
resources = contents / "Resources"
executables.mkdir(parents=True)
resources.mkdir()
shutil.copy2(bin_path / "ContinuousReader", executables / "ContinuousReader")
shutil.copytree(root, resources / "ocr", symlinks=True)
for name in ["LICENSE.txt", "THIRD_PARTY_NOTICES.md"]:
    if (repository / name).is_file():
        shutil.copy2(repository / name, resources / name)
shutil.copy2(macos / "README.md", resources / "Mac使用说明.md")
shutil.copytree(macos / "Sources/ReaderMac/help", resources / "help")
iconset = work / "Reader.iconset"
subprocess.run(["swift", str(macos / "scripts/make_icon.swift"), str(iconset)], check=True)
subprocess.run(["iconutil", "-c", "icns", str(iconset), "-o", str(resources / "Reader.icns")], check=True)
info = {
    "CFBundleIdentifier": "org.albusy.ContinuousReader", "CFBundleName": "VoiceOver++",
    "CFBundleDisplayName": "VoiceOver++", "CFBundleExecutable": "ContinuousReader", "CFBundlePackageType": "APPL",
    "CFBundleShortVersionString": version.split("-")[0], "CFBundleVersion": "22005",
    "CFBundleIconFile": "Reader", "CFBundleDevelopmentRegion": "zh_CN",
    "CFBundleLocalizations": ["zh_CN"], "LSMinimumSystemVersion": "14.0",
    "NSHighResolutionCapable": True, "NSPrincipalClass": "NSApplication",
    "NSHumanReadableCopyright": "VoiceOver++ · Mac 开发版 " + version,
}
with (contents / "Info.plist").open("wb") as stream:
    plistlib.dump(info, stream)
# 内层运行库已由 PyInstaller ad-hoc 签名；不使用 --deep 重签，避免破坏资源清单。
subprocess.run(["codesign", "--force", "--sign", signing_identity, str(app)], check=True)
subprocess.run([sys.executable, str(macos / "scripts/verify_package.py"), str(app)], check=True)
if not args.skip_dmg:
    image = work / ("VoiceOverPP-v" + info["CFBundleShortVersionString"] + "-macos-arm64.dmg")
    build_dmg(app, image, signing_identity)
    print(image)
(macos / ".build/app-path.txt").write_text(str(app) + "\n")
print(app)
