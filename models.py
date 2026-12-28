"""Download only the pinned public model files needed by the Windows app."""

import hashlib
import http.client
import time
import urllib.error
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent
ZIPFORMER = (
    "csukuangfj/sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20"
    "/resolve/98590b7ed6443e77b714204da2757d75e1a642f4"
)
ENGLISH = (
    "csukuangfj/sherpa-onnx-streaming-zipformer-en-2023-06-26"
    "/resolve/672fbf1b30579d6585301139bb363f42a0ad4a24"
)
ENGLISH_FILES = {
    "tokens.txt": "49e3c2646595fd907228b3c6787069658f67b17377c60aeb8619c4551b2316fb",
    "encoder-epoch-99-avg-1-chunk-16-left-128.int8.onnx": "563fde436d16cf7607cf408cd6b30909819d03162652ef389c2450ced3f45ac1",
    "decoder-epoch-99-avg-1-chunk-16-left-128.onnx": "7bf787f90b194b307e5a4ad6a34fadb4e748304c35f78a8d66358a05b13ee6ef",
    "joiner-epoch-99-avg-1-chunk-16-left-128.int8.onnx": "d944208d660d67c8d72cd2acaeac971fa5ceb8c80e76c1968148846fedd6e297",
}
WHISPER = (
    "mobiuslabsgmbh/faster-whisper-large-v3-turbo"
    "/resolve/0a363e9161cbc7ed1431c9597a8ceaf0c4f78fcf"
)
CPU_FILES = {
    "tokens.txt": "a8e0e4ec53810e433789b54a5c0134a7eaa2ffca595a6334d54c00da858841d3",
    "bpe.vocab": "d0b642f3a2eacd5fadefdeff9e0e1358cab729647cbb7fe58cf738e1f7407029",
    "decoder-epoch-99-avg-1.onnx": "2e3b5ec371f8899ee6acd829fd753ba45772df57a91bdf37cde3136354e7db7d",
    "joiner-epoch-99-avg-1.int8.onnx": "1ed689c5ed19dbaa725d9d191bb4822b5f4855a39e1ffd28cbc1f340d25b2ee0",
    "encoder-epoch-99-avg-1.int8.onnx": "8fa764187a261844f859d7143ebaa563af5d10adfece4c18a8f414c88cba2a9b",
}
GPU_FILES = {
    "config.json": "b0253ea6c0d3bea6b1e19e91a02acfd3b53f4467362efcb5a3e6b16c9b3a9b7e",
    "preprocessor_config.json": "7ccc62c6f2765af1f3b46c00c9b5894426835a05021c8b9c01eecb6dfb542711",
    "tokenizer.json": "297b13372ac43916285644fb9687add3cc62ee2a1adb60da3dc25cc94c1871fd",
    "vocabulary.json": "c69260f2ab26d659b7c398f9a2b2b48ed0df16c3b47d7326782fd9cba71690c1",
    "model.bin": "e76620f83d5f5b69efd3d87e3dc180c1bd21df9fbebacfd4335e5e1efcc018da",
}
SAMPLES = {
    "0.wav": "7d93384ca14702cc584a7a33fe2fed92e89e708549161cb12ea38c916882103b",
    "1.wav": "8bfb42c963e623ebab31b81ff4404867d07d3102507c87ac14577c4c61663b8c",
}


def digest(path):
    with path.open("rb") as file:
        return hashlib.file_digest(file, "sha256").hexdigest()


def download(url, part):
    """Resume partial transfers when supported, otherwise replace from byte zero."""
    offset = part.stat().st_size if part.exists() else 0
    request = urllib.request.Request(url)
    if offset:
        request.add_header("Range", f"bytes={offset}-")
    try:
        response = urllib.request.urlopen(request, timeout=90)
    except urllib.error.HTTPError as error:
        if error.code == 416 and offset:
            part.unlink(missing_ok=True)
        raise
    with response:
        if response.status == 206:
            if not response.headers.get("Content-Range", "").startswith(
                f"bytes {offset}-"
            ):
                raise OSError("Unexpected range in model download")
        elif response.status == 200:
            offset = 0
        else:
            raise OSError(f"Unexpected download status {response.status}")
        length = response.headers.get("Content-Length")
        total = offset
        step = 16 * 1024 * 1024
        with part.open("ab" if offset else "wb") as out:
            while chunk := response.read(1024 * 1024):
                out.write(chunk)
                total += len(chunk)
                if total // step > (total - len(chunk)) // step:
                    print(f"  {total // (1024 * 1024)} MiB", flush=True)
        if length is not None and total - offset != int(length):
            raise OSError("Incomplete model download")


def fetch(folder, repo, files):
    folder.mkdir(parents=True, exist_ok=True)
    for name, expected in files.items():
        target = folder / name
        if target.is_file() and digest(target) == expected:
            print(f"Verified {name}", flush=True)
            continue
        url = f"https://huggingface.co/{repo}/{name}"
        part = folder / f"{name}.{expected[:12]}.part"
        print(f"Downloading {name} ...", flush=True)
        for attempt in range(3):
            try:
                if not part.is_file() or digest(part) != expected:
                    download(url, part)
                if digest(part) != expected:
                    part.unlink(missing_ok=True)
                    raise OSError(f"SHA-256 mismatch for {name}")
                part.replace(target)
                print(f"Verified {name}", flush=True)
                break
            except (OSError, http.client.HTTPException) as exc:
                if attempt == 2:
                    raise RuntimeError(
                        f"Could not install {url} in {folder}. {exc}"
                    ) from exc
                print(f"Retrying {name} ({exc}) ...", flush=True)
                time.sleep(2**attempt)
