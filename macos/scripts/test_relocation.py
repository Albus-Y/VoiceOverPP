#!/usr/bin/env python3
"""复制完整应用到含中文/空格的新路径，以系统 PATH 运行静音组件自测。"""
from pathlib import Path
import os
import shutil
import subprocess
import sys
import tempfile

macos = Path(__file__).resolve().parents[1]
source = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else Path((macos / ".build/app-path.txt").read_text().strip())
assert source.suffix == ".app" and source.is_dir(), "需要完整应用路径"
work = Path(tempfile.mkdtemp(prefix="迁移 测试-", dir=macos / ".build"))
target = work / source.name
shutil.copytree(source, target, symlinks=True)
env = {key: value for key, value in os.environ.items() if not key.startswith(("PYTHON", "CONDA", "DYLD"))}
env["PATH"] = "/usr/bin:/bin:/usr/sbin:/sbin"
print("迁移目录：", work, flush=True)
subprocess.run([str(target / "Contents/MacOS/ContinuousReader"), "--self-test"], cwd=work, env=env, check=True, timeout=180)
subprocess.run([sys.executable, str(macos / "scripts/verify_package.py"), str(target)], check=True)
print("PASS: 中文空格路径与隔离运行环境；未改全局 PATH，测试副本保留在 .build")
