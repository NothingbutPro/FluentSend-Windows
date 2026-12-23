"""Tests for evaluation manifest loading and WAV format validation."""

from __future__ import annotations

import json
import wave
from pathlib import Path

import pytest

from benchmarks.manifest import load_manifest, validate_wav


def _write_wav(path: Path, *, rate: int = 16_000, channels: int = 1, width: int = 2, duration_s: float = 0.5) -> None:
    frames = int(rate * duration_s)
    with wave.open(str(path), "wb") as audio:
        audio.setnchannels(channels)
        audio.setsampwidth(width)
        audio.setframerate(rate)
        audio.writeframes(b"\x00" * frames * channels * width)


def test_load_manifest_accepts_valid_clip(tmp_path: Path) -> None:
    wav = tmp_path / "en-001.wav"
    _write_wav(wav, duration_s=1.0)
    manifest = tmp_path / "manifest.json"
    manifest.write_text(
        json.dumps([
            {
                "Id": "en-001",
                "Category": "English",
                "Path": "en-001.wav",
                "Reference": "I might finish by Monday.",
                "CriticalTerms": [{"Kind": "Date", "Text": "Monday"}],
            }
        ]),
        encoding="utf-8",
    )

    clips = load_manifest(manifest)
    assert len(clips) == 1
    assert clips[0].clip_id == "en-001"
    assert clips[0].path == wav.resolve()
    assert clips[0].critical_terms[0].text == "Monday"


def test_validate_wav_rejects_invalid_formats(tmp_path: Path) -> None:
    stereo = tmp_path / "stereo.wav"
    _write_wav(stereo, channels=2)
    with pytest.raises(ValueError, match="mono"):
        validate_wav(stereo)

    wrong_rate = tmp_path / "48k.wav"
    _write_wav(wrong_rate, rate=48_000)
    with pytest.raises(ValueError, match="16000 Hz"):
        validate_wav(wrong_rate)

    too_short = tmp_path / "short.wav"
    _write_wav(too_short, duration_s=0.1)
    with pytest.raises(ValueError, match="duration"):
        validate_wav(too_short)


def test_load_manifest_rejects_duplicates_and_bad_category(tmp_path: Path) -> None:
    manifest = tmp_path / "bad.json"
    manifest.write_text(
        json.dumps([
            {"Id": "a", "Category": "English", "Path": "a.wav", "Reference": "hello"},
            {"Id": "a", "Category": "English", "Path": "b.wav", "Reference": "world"},
        ]),
        encoding="utf-8",
    )
    with pytest.raises(ValueError, match="Duplicate"):
        load_manifest(manifest, validate_audio=False)

    manifest.write_text(
        json.dumps([{"Id": "a", "Category": "Klingon", "Path": "a.wav", "Reference": "qapla"}]),
        encoding="utf-8",
    )
    with pytest.raises(ValueError, match="unsupported Category"):
        load_manifest(manifest, validate_audio=False)
