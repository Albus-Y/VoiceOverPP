"""从构建环境收集实际发行组件的上游许可证和版本。"""
import importlib.metadata as metadata
import json
from pathlib import Path
import shutil
import sys

root = Path(__file__).resolve().parent.parent
destination = root / "licenses" / "ocr"
packages = ("rapidocr", "onnxruntime", "opencv-python-headless", "numpy", "pillow",
            "omegaconf", "pyyaml", "pyclipper", "shapely", "requests", "certifi",
            "charset-normalizer", "idna", "urllib3", "colorama", "colorlog",
            "packaging", "protobuf", "flatbuffers", "six", "tqdm", "pyinstaller")
versions = {"python": sys.version.split()[0]}
for name in packages:
    distribution = metadata.distribution(name)
    versions[name] = distribution.version
    for entry in distribution.files or ():
        if any(word in str(entry).lower() for word in ("license", "notice", "copying", "copyright")):
            source = Path(distribution.locate_file(entry))
            if not source.is_file():
                continue
            target = destination / name / str(entry).replace("../", "")
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(source, target)
destination.mkdir(parents=True, exist_ok=True)
shutil.copyfile(Path(sys.base_prefix) / "LICENSE.txt", destination / "Python-LICENSE.txt")
(root / "ocr" / "versions.json").write_text(json.dumps(versions, indent=2) + "\n", encoding="utf-8")
print("已收集实际组件许可证和版本；PyInstaller 附带许可例外原文。")
