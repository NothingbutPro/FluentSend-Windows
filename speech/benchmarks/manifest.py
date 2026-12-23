"""Strict evaluation manifest loader and WAV format validation."""

from __future__ import annotations

import json
import wave
from dataclasses import dataclass, field
from pathlib import Path

REQUIRED_SAMPLE_RATE = 16_000
REQUIRED_CHANNELS = 1
REQUIRED_SAMPLE_WIDTH_BYTES = 2
MIN_DURATION_SECONDS = 0.3
MAX_DURATION_SECONDS = 30.0
ALLOWED_CATEGORIES = frozenset({"English", "Hindi", "Hinglish"})


@dataclass(frozen=True)
class CriticalTerm:
    kind: str
    text: str


@dataclass(frozen=True)
class EvaluationClip:
    clip_id: str
    category: str
    path: Path
    reference: str
    critical_terms: tuple[CriticalTerm, ...] = field(default_factory=tuple)


@dataclass(frozen=True)
class WavMetadata:
    sample_rate: int
    channels: int
    sample_width_bytes: int
    frame_count: int
    duration_seconds: float


def validate_wav(path: Path) -> WavMetadata:
    """Validate that a WAV file is mono 16 kHz PCM16 between 0.3 s and 30.0 s."""
    if not path.is_file():
        raise FileNotFoundError(f"Audio clip not found: {path}")
    with wave.open(str(path), "rb") as audio:
        sample_rate = audio.getframerate()
        channels = audio.getnchannels()
        sample_width = audio.getsampwidth()
        frames = audio.getnframes()
        comp_type = audio.getcomptype()

    if comp_type != "NONE":
        raise ValueError(f"Expected uncompressed PCM WAV, got compression '{comp_type}': {path}")
    if channels != REQUIRED_CHANNELS:
        raise ValueError(f"Expected {REQUIRED_CHANNELS} channel (mono), got {channels}: {path}")
    if sample_rate != REQUIRED_SAMPLE_RATE:
        raise ValueError(f"Expected {REQUIRED_SAMPLE_RATE} Hz sample rate, got {sample_rate}: {path}")
    if sample_width != REQUIRED_SAMPLE_WIDTH_BYTES:
        raise ValueError(f"Expected 16-bit PCM ({REQUIRED_SAMPLE_WIDTH_BYTES} bytes), got {sample_width}: {path}")

    duration = frames / float(sample_rate)
    if duration < MIN_DURATION_SECONDS or duration > MAX_DURATION_SECONDS:
        raise ValueError(
            f"Clip duration {duration:.2f}s outside [{MIN_DURATION_SECONDS}, {MAX_DURATION_SECONDS}]s: {path}"
        )

    return WavMetadata(
        sample_rate=sample_rate,
        channels=channels,
        sample_width_bytes=sample_width,
        frame_count=frames,
        duration_seconds=duration,
    )


def load_manifest(manifest_path: Path, *, validate_audio: bool = True) -> list[EvaluationClip]:
    """Load and validate an evaluation manifest JSON array."""
    raw = json.loads(manifest_path.read_text(encoding="utf-8-sig"))
    if not isinstance(raw, list) or not raw:
        raise ValueError("Evaluation manifest must be a non-empty JSON array.")

    clips: list[EvaluationClip] = []
    seen_ids: set[str] = set()
    for index, entry in enumerate(raw):
        if not isinstance(entry, dict):
            raise ValueError(f"Manifest entry {index} must be a JSON object.")
        clip_id = str(entry.get("Id", "")).strip()
        category = str(entry.get("Category", "")).strip()
        raw_path = str(entry.get("Path", "")).strip()
        reference = str(entry.get("Reference", "")).strip()

        if not clip_id:
            raise ValueError(f"Manifest entry {index} is missing 'Id'.")
        if clip_id in seen_ids:
            raise ValueError(f"Duplicate clip Id '{clip_id}' in manifest.")
        seen_ids.add(clip_id)

        if category not in ALLOWED_CATEGORIES:
            raise ValueError(f"Clip '{clip_id}' has unsupported Category '{category}'.")
        if not raw_path:
            raise ValueError(f"Clip '{clip_id}' is missing 'Path'.")
        if not reference:
            raise ValueError(f"Clip '{clip_id}' is missing 'Reference'.")

        path = Path(raw_path)
        if not path.is_absolute():
            path = (manifest_path.parent / path).resolve()
        if validate_audio:
            validate_wav(path)

        raw_terms = entry.get("CriticalTerms") or []
        terms = tuple(
            CriticalTerm(kind=str(term["Kind"]).strip(), text=str(term["Text"]).strip())
            for term in raw_terms
            if isinstance(term, dict) and str(term.get("Text", "")).strip()
        )
        clips.append(
            EvaluationClip(
                clip_id=clip_id,
                category=category,
                path=path,
                reference=reference,
                critical_terms=terms,
            )
        )

    return clips
