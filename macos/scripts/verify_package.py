#!/usr/bin/env python3
"""检查可迁移运行库、模型、架构、部署下限与开发签名。"""
from pathlib import Path
import hashlib
import json
import plistlib
import re
import subprocess
import sys

app = Path(sys.argv[1]).resolve()
with (app / "Contents/Info.plist").open("rb") as stream:
    info = plistlib.load(stream)
assert info["CFBundleIdentifier"] == "org.albusy.ContinuousReader", "升级必须保留应用标识"
assert info["CFBundleDisplayName"] == "VoiceOver++", "应用显示名称不匹配"
assert (app / "Contents/MacOS" / info["CFBundleExecutable"]).is_file(), "缺少应用入口"
minimum = tuple(map(int, info["LSMinimumSystemVersion"].split(".")))
root = app / "Contents/Resources/ocr"
assert (app / "Contents/Resources/LICENSE.txt").is_file(), "缺少源码许可证"
assert (app / "Contents/Resources/help/shortcuts.html").is_file(), "缺少离线按键帮助网页"
manifest = json.loads((root / "manifest.json").read_text())
required = {"runtime/ReaderOcr", *(f"models/PP-OCRv6_{stage}_{size}.onnx" for stage in ["det", "rec"] for size in ["tiny", "small"])}
assert required <= manifest.keys(), "缺少运行库或模型"
for name, expected in manifest.items():
    file = root / name
    assert not Path(name).is_absolute() and ".." not in Path(name).parts and file.resolve().is_relative_to(root), "资源路径越界"
    with file.open("rb") as stream:
        assert hashlib.file_digest(stream, "sha256").hexdigest() == expected, f"资源校验失败: {name}"
assert list((root / "licenses").rglob("*")), "缺少许可证"
magics = {b"\xcf\xfa\xed\xfe", b"\xfe\xed\xfa\xcf", b"\xca\xfe\xba\xbe", b"\xbe\xba\xfe\xca"}
checked = set()
for file in app.rglob("*"):
    if not file.is_file() or file.resolve() in checked:
        continue
    checked.add(file.resolve())
    with file.open("rb") as stream:
        if stream.read(4) not in magics:
            continue
    subprocess.run(["lipo", str(file), "-verify_arch", "arm64"], check=True, capture_output=True)
    commands = subprocess.check_output(["otool", "-arch", "arm64", "-l", str(file)], text=True)
    versions = re.findall(r"\bminos (\d+(?:\.\d+)+)", commands)
    versions += re.findall(r"cmd LC_VERSION_MIN_MACOSX\s+cmdsize \d+\s+version (\d+(?:\.\d+)+)", commands)
    for version in versions:
        assert tuple(map(int, version.split(".")[:2])) <= minimum, f"{file.name} 需要 macOS {version}"
    libraries = subprocess.check_output(["otool", "-arch", "arm64", "-L", str(file)], text=True)
    for line in libraries.splitlines()[1:]:
        dependency = line.strip().split(" (", 1)[0]
        if not dependency or dependency.endswith(":"):
            continue
        assert not dependency.startswith("/") or dependency.startswith(("/System/Library/", "/usr/lib/")), f"外部运行库依赖: {dependency}"
subprocess.run(["codesign", "--verify", "--deep", "--strict", str(app)], check=True)
print(f"PASS: {len(manifest)} 项资源 SHA-256；arm64；最低 macOS {info['LSMinimumSystemVersion']}；运行库无构建环境绝对依赖；代码签名校验通过")
