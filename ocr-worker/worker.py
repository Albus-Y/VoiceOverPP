"""本地 CPU OCR；stdin/stdout 为有界二进制帧，绝不写入截图或正文文件。"""
from __future__ import annotations

import argparse
import ctypes
import hashlib
import os
from pathlib import Path
import socket
import struct
import sys
import threading


HASHES = {
    "PP-OCRv6_det_tiny.onnx": "f42c0fbd294d95eac1a550e131b277dac97462c8025fa4b6c3cec1b7894bd3d5",
    "PP-OCRv6_rec_tiny.onnx": "e16e242de5937ad92609223f19bc2aff3727ee40b095f996907c24749bad251b",
    "PP-OCRv6_det_small.onnx": "090f04abcd9d9a7498bc4ebf677e4cb9bdce1fe4197ddb7e529f1ef44e1ff94f",
    "PP-OCRv6_rec_small.onnx": "6f327246b50388f3c176ae304bd95767ea6dc0c9ae92153ef8cbe210b3c14884",
}


def watch_parent(pid: int) -> None:
    """即使主程序崩溃或被强制结束，也不残留等待管道的模型进程。"""
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.OpenProcess.argtypes = (ctypes.c_ulong, ctypes.c_int, ctypes.c_ulong)
    kernel.OpenProcess.restype = ctypes.c_void_p
    kernel.WaitForSingleObject.argtypes = (ctypes.c_void_p, ctypes.c_ulong)
    kernel.CloseHandle.argtypes = (ctypes.c_void_p,)
    handle = kernel.OpenProcess(0x100000, False, pid)  # SYNCHRONIZE, same user/privilege
    if not handle:
        os._exit(0)
    try:
        kernel.WaitForSingleObject(handle, 0xFFFFFFFF)
    finally:
        kernel.CloseHandle(handle)
        os._exit(0)


def deny_network(*args, **kwargs):
    raise RuntimeError("离线 OCR 不允许网络连接")


def read_exact(stream, size: int) -> bytes:
    result = bytearray()
    while len(result) < size:
        part = stream.read(size - len(result))
        if not part:
            raise EOFError
        result.extend(part)
    return bytes(result)


def build_engine(size: str, model_root: Path):
    from rapidocr import EngineType, ModelType, OCRVersion, RapidOCR
    paths = {}
    for stage in ("det", "rec"):
        name = f"PP-OCRv6_{stage}_{size}.onnx"
        path = model_root / name
        if not path.is_file():
            raise ValueError("缺少模型，请恢复完整的 ocr/models 文件夹，或改选 Windows OCR。")
        if hashlib.sha256(path.read_bytes()).hexdigest() != HASHES[name]:
            raise ValueError("模型校验失败，请重新复制完整的 ocr 文件夹。")
        paths[stage] = str(path)
    return RapidOCR(params={
        "Global.use_cls": False,
        "Global.log_level": "warning",
        "Det.engine_type": EngineType.ONNXRUNTIME,
        "Rec.engine_type": EngineType.ONNXRUNTIME,
        "Det.ocr_version": OCRVersion.PPOCRV6,
        "Rec.ocr_version": OCRVersion.PPOCRV6,
        "Det.model_type": ModelType[size.upper()],
        "Rec.model_type": ModelType[size.upper()],
        "Det.model_path": paths["det"],
        "Rec.model_path": paths["rec"],
        "EngineConfig.onnxruntime.intra_op_num_threads": min(4, os.cpu_count() or 1),
        "EngineConfig.onnxruntime.inter_op_num_threads": 1,
        "EngineConfig.onnxruntime.use_cuda": False,
        "EngineConfig.onnxruntime.use_dml": False,
        "Det.limit_type": "max",
        "Det.limit_side_len": 960,
    })


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--parent", type=int, required=True)
    args = parser.parse_args()
    threading.Thread(target=watch_parent, args=(args.parent,), daemon=True).start()
    incoming, outgoing = sys.stdin.buffer, sys.stdout.buffer
    # Third-party diagnostic output cannot corrupt our binary protocol.
    sys.stdout = sys.stderr
    socket.socket.connect = deny_network
    socket.socket.connect_ex = deny_network
    socket.create_connection = deny_network
    for name in ("OMP_NUM_THREADS", "MKL_NUM_THREADS", "OPENBLAS_NUM_THREADS"):
        os.environ[name] = "4"
    import cv2
    import numpy as np
    import onnxruntime as ort
    cv2.setNumThreads(1)
    ort.disable_telemetry_events()
    frozen = getattr(sys, "frozen", False)
    model_root = (Path(sys.executable).parent.parent / "models" if frozen else
                  Path(__file__).resolve().parent.parent / "ocr" / "models")
    engines = {}  # At most two cached CPU sessions; loaded only when requested.
    while True:
        try:
            engine_id, length = struct.unpack("<ii", read_exact(incoming, 8))
            if engine_id not in (1, 2) or not 0 < length <= 64 * 1024 * 1024:
                return 2
            payload = read_exact(incoming, length)
        except EOFError:
            return 0
        try:
            image = cv2.imdecode(np.frombuffer(payload, dtype=np.uint8), cv2.IMREAD_COLOR)
            if image is None or image.shape[0] * image.shape[1] > 16_000_000:
                raise ValueError("图像无效或过大，请缩小框选区域。")
            size = "tiny" if engine_id == 1 else "small"
            if size not in engines:
                engines[size] = build_engine(size, model_root)
            result = engines[size](image)
            text = "\n".join(str(line) for line in (result.txts or ()))
            status = 0
        except ValueError as error:
            text, status = str(error), 1
        except Exception:
            # Inference errors can contain input values; keep them out of logs/UI.
            text, status = "本地 OCR 引擎未能识别该图像，请重新框选或切换引擎。", 1
            engines.clear()
        encoded = text.encode("utf-8")
        if len(encoded) > 2 * 1024 * 1024:
            encoded, status = "识别结果过长，请分块框选。".encode("utf-8"), 1
        outgoing.write(struct.pack("<ii", status, len(encoded)) + encoded)
        outgoing.flush()


if __name__ == "__main__":
    raise SystemExit(main())
