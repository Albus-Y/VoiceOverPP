"""对真实进程测试协议边界；仅生成空白图片，不读取个人数据。"""
import argparse
import importlib.util
import os
from pathlib import Path
import runpy
import struct
import subprocess
import sys
import tempfile
import unittest
import zlib

parser = argparse.ArgumentParser()
parser.add_argument("--ocr-root", type=Path)
args, remaining = parser.parse_known_args()
sys.argv = [sys.argv[0], *remaining]
repository = Path(__file__).resolve().parents[2]


def blank_png():
    def chunk(kind, value):
        return struct.pack(">I", len(value)) + kind + value + struct.pack(">I", zlib.crc32(kind + value))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 200, 100, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress((b"\0" + b"\xff" * 600) * 100)) + chunk(b"IEND", b""))


class WorkerTests(unittest.TestCase):
    @unittest.skipUnless(all(importlib.util.find_spec(name) for name in ("PIL", "rapidocr", "onnxruntime", "omegaconf")),
                         "源码会话配置检查使用项目的 OCR 构建环境")
    def test_detection_and_recognition_sessions_sleep_when_idle(self):
        from PIL import Image, ImageDraw

        models = (args.ocr_root or repository / "ocr") / "models"
        build_engine = runpy.run_path(str(repository / "macos/ocr-worker/worker.py"))["build_engine"]
        image = Image.new("RGB", (400, 100), "white")
        ImageDraw.Draw(image).text((20, 20), "Test 123", fill="black", font_size=40)
        for size in ("tiny", "small"):
            with self.subTest(size=size):
                engine = build_engine(size, models)
                self.assertIn("123", " ".join(engine(image).txts))
                for stage in (engine.text_det, engine.text_rec):
                    session = stage.session.session
                    self.assertEqual(session.get_providers(), ["CPUExecutionProvider"])
                    options = session.get_session_options()
                    self.assertEqual(options.intra_op_num_threads, min(4, os.cpu_count() or 1))
                    for pool in ("intra_op", "inter_op"):
                        self.assertEqual(options.get_session_config_entry(f"session.{pool}.allow_spinning"), "0")

    def run_worker(self, data, models=None, parent=None):
        command = ([str(args.ocr_root / "runtime/ReaderOcr")] if args.ocr_root else
                   [sys.executable, str(repository / "macos/ocr-worker/worker.py")])
        command += ["--parent", str(os.getpid() if parent is None else parent)]
        if models is not None:
            command += ["--models", str(models)]
        env = {key: value for key, value in os.environ.items() if not key.startswith(("PYTHON", "CONDA", "DYLD"))}
        env["PATH"] = "/usr/bin:/bin:/usr/sbin:/sbin"
        process = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, env=env)
        try:
            output, _ = process.communicate(data, timeout=45)
            return process.returncode, output
        finally:
            if process.poll() is None:
                process.kill()
                process.wait(timeout=5)

    def frame(self, payload, engine=1):
        return struct.pack("<ii", engine, len(payload)) + payload

    def test_invalid_headers(self):
        for engine, length in [(0, 1), (3, 1), (1, -1), (1, 0), (1, 64 * 1024 * 1024 + 1)]:
            with self.subTest(engine=engine, length=length):
                code, output = self.run_worker(struct.pack("<ii", engine, length))
                self.assertEqual(code, 2)
                self.assertEqual(output, b"")

    def test_truncated_input_and_eof(self):
        for payload in [b"", b"\x01", struct.pack("<ii", 1, 10) + b"abc"]:
            code, output = self.run_worker(payload)
            self.assertEqual((code, output), (0, b""))

    def test_bad_image_is_bounded_error(self):
        code, output = self.run_worker(self.frame(b"not an image"))
        self.assertEqual(code, 0)
        status, length = struct.unpack("<ii", output[:8])
        self.assertEqual(status, 1)
        self.assertEqual(length, len(output) - 8)
        self.assertLess(length, 1024)

    def test_missing_and_corrupt_models(self):
        with tempfile.TemporaryDirectory(prefix="reader-model-test-") as temp:
            root = Path(temp)
            for corrupt in [False, True]:
                if corrupt:
                    (root / "PP-OCRv6_det_tiny.onnx").write_bytes(b"invalid model")
                code, output = self.run_worker(self.frame(blank_png()), models=root)
                self.assertEqual(code, 0)
                self.assertEqual(struct.unpack("<ii", output[:8])[0], 1)

    def test_blank_both_models_and_framing(self):
        code, output = self.run_worker(self.frame(blank_png(), 1) + self.frame(blank_png(), 2))
        self.assertEqual(code, 0)
        self.assertEqual(output, struct.pack("<iiii", 0, 0, 0, 0))

    def test_parent_mismatch_exits(self):
        code, output = self.run_worker(b"", parent=-1)
        self.assertEqual((code, output), (0, b""))


if __name__ == "__main__":
    unittest.main(verbosity=2)
