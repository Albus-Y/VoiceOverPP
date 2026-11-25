"""检查暂存区的发行资源，避免忽略规则或换行转换破坏克隆后的便携包。"""
import hashlib
import io
import json
from pathlib import Path
import subprocess

root = Path(__file__).resolve().parent.parent
entries = []
for name in ("resources/manifest.json", "ocr/manifest.json"):
    entries.extend(json.loads((root / name).read_text(encoding="utf-8-sig"))["files"])
result = subprocess.run(["git", "cat-file", "--batch"], cwd=root,
                        input="".join(":" + entry["path"] + "\n" for entry in entries).encode("utf-8"),
                        stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=True)
stream = io.BytesIO(result.stdout)
for entry in entries:
    header = stream.readline().decode("utf-8").split()
    if len(header) != 3 or header[1] != "blob":
        raise RuntimeError("暂存区缺少资源：" + entry["path"])
    content = stream.read(int(header[2]))
    assert stream.read(1) == b"\n"
    if len(content) != entry["bytes"] or hashlib.sha256(content).hexdigest().lower() != entry["sha256"].lower():
        raise RuntimeError("Git 换行转换或缺文件导致资源损坏：" + entry["path"])
print(f"暂存区 {len(entries)} 个发行资源的原始字节与 SHA-256 全部通过。")
