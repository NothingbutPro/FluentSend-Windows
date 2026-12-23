"""Run a CPU-only whisper.cpp CLI batch comparison on a validated local WAV manifest."""

from __future__ import annotations

import argparse
import json
import re
import subprocess
import tempfile
import time
from pathlib import Path

from benchmarks.manifest import load_manifest, validate_wav

_CATEGORY_TO_LANG = {
    "English": "en",
    "Hindi": "hi",
    "Hinglish": "auto",
}


def parse_whisper_timing_ms(stderr: str, label: str) -> float:
    match = re.search(rf"\b{re.escape(label)} time\s*=\s*([\d.]+)\s*ms", stderr)
    if not match:
        raise ValueError(f"whisper-cli did not report '{label}' timing.")
    return float(match.group(1))


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("cli", type=Path, help="Path to whisper-cli executable.")
    parser.add_argument("model", type=Path, help="Path to GGML/GGUF Whisper model file.")
    parser.add_argument("manifest", type=Path, help="Path to local evaluation manifest JSON.")
    parser.add_argument("output", type=Path, help="Destination JSON file for trial results.")
    parser.add_argument("--threads", type=int, default=4, help="CPU thread count (default: 4).")
    args = parser.parse_args()

    clips = load_manifest(args.manifest, validate_audio=True)
    trials = []
    with tempfile.TemporaryDirectory() as directory:
        for clip in clips:
            lang = _CATEGORY_TO_LANG[clip.category]
            wav_info = validate_wav(clip.path)
            destination = Path(directory) / "transcript"
            started = time.perf_counter()
            call = subprocess.run(
                [
                    str(args.cli),
                    "-m", str(args.model),
                    "-f", str(clip.path),
                    "-l", lang,
                    "-t", str(args.threads),
                    "-ng",
                    "-otxt",
                    "-of", str(destination),
                ],
                capture_output=True,
                encoding="utf-8",
                errors="replace",
                check=True,
            )
            wall_ms = (time.perf_counter() - started) * 1000.0
            load_ms = parse_whisper_timing_ms(call.stderr, "load")
            total_ms = parse_whisper_timing_ms(call.stderr, "total")
            text = destination.with_suffix(".txt").read_text(encoding="utf-8").strip()
            trials.append({
                "Id": clip.clip_id,
                "Category": clip.category,
                "Language": lang,
                "Reference": clip.reference,
                "Result": {
                    "Text": text,
                    "FirstPartialMs": None,
                    "FinalMs": max(0.0, total_ms - load_ms),
                    "LoadMs": load_ms,
                    "WallMs": wall_ms,
                    "AudioSeconds": wav_info.duration_seconds,
                },
            })
            args.output.parent.mkdir(parents=True, exist_ok=True)
            args.output.write_text(
                json.dumps({"threads": args.threads, "trials": trials}, ensure_ascii=False, indent=2),
                encoding="utf-8",
            )
            # Log ID and timing only — never print spoken transcript text.
            print(f"{clip.clip_id} {lang} final={max(0.0, total_ms - load_ms):.0f} ms load={load_ms:.0f} ms", flush=True)


if __name__ == "__main__":
    main()
