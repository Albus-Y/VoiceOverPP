"""用系统工具生成带访达拖拽引导的只读磁盘映像。"""
from pathlib import Path
import os
import shutil
import subprocess
import tempfile


def build_dmg(app: Path, output: Path, signing_identity: str) -> None:
    assets = Path(__file__).resolve().parents[1] / "packaging"
    # FinderLayout 保存窗口大小、两个图标的位置以及卷内 .install.png 的引用。
    volume = "VoiceOver++"
    with tempfile.TemporaryDirectory(dir=output.parent) as directory:
        work = Path(directory)
        stage = work / "contents"
        stage.mkdir()
        subprocess.run(["ditto", str(app), str(stage / "VoiceOver++.app")], check=True)
        (stage / "Applications").symlink_to("/Applications")
        shutil.copyfile(assets / "FinderLayout.dsstore", stage / ".DS_Store")
        shutil.copyfile(assets / "install.png", stage / ".install.png")
        image = work / "layout.dmg"
        subprocess.run(["hdiutil", "create", "-fs", "HFS+", "-volname", volume, "-format", "UDRW",
                        "-srcfolder", str(stage), str(image)], check=True)
        opener = work / "open-folder"
        subprocess.run(["xcrun", "clang", str(Path(__file__).with_name("dmg_open_folder.c")),
                        "-o", str(opener)], check=True)
        mount = work / "mounted"
        mount.mkdir()
        subprocess.run(["hdiutil", "attach", "-nobrowse", "-noautoopen", "-mountpoint", str(mount), str(image)], check=True)
        try:
            subprocess.run([str(opener), str(mount)], check=True)
            subprocess.run(["codesign", "--verify", "--deep", "--strict", str(mount / app.name)], check=True)
        finally:
            subprocess.run(["hdiutil", "detach", str(mount)], check=True)
        compressed = work / "release.dmg"
        subprocess.run(["hdiutil", "convert", str(image), "-format", "UDZO", "-o", str(compressed)], check=True)
        subprocess.run(["codesign", "--sign", signing_identity, "--identifier",
                        "org.albusy.ContinuousReader.diskimage", str(compressed)], check=True)
        subprocess.run(["codesign", "--verify", "--strict", str(compressed)], check=True)
        subprocess.run(["hdiutil", "verify", str(compressed)], check=True)
        os.replace(compressed, output)
