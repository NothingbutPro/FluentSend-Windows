"""Unicode-aware ASR accuracy and latency metrics (zero transcript logging)."""

from __future__ import annotations

import math
import re
import unicodedata
from dataclasses import dataclass
from typing import Iterable, Sequence

_BRACKET_ANNOTATION = re.compile(r"\[[^\]]*\]")


def normalize_words(text: str) -> list[str]:
    """Normalize text for WER: NFC, remove [annotations], casefold, retain script letters/marks/numbers."""
    cleaned = unicodedata.normalize("NFC", _BRACKET_ANNOTATION.sub("", text)).casefold()
    cleaned = cleaned.replace("\u2019", "'")
    return "".join(
        ch if unicodedata.category(ch)[0] in "LMN" or ch == "'" else " "
        for ch in cleaned
    ).split()


def normalize_chars(text: str) -> str:
    """Normalize text for CER: NFC, remove [annotations], casefold, collapse whitespace."""
    cleaned = unicodedata.normalize("NFC", _BRACKET_ANNOTATION.sub("", text)).casefold()
    cleaned = cleaned.replace("\u2019", "'")
    kept = "".join(
        ch if unicodedata.category(ch)[0] in "LMN" or ch == "'" else " "
        for ch in cleaned
    )
    return " ".join(kept.split())


def edit_distance(reference: Sequence[str], hypothesis: Sequence[str]) -> int:
    """Levenshtein distance computed with O(len(hypothesis)) memory."""
    row = list(range(len(hypothesis) + 1))
    for i, expected in enumerate(reference, 1):
        previous, row = row, [i]
        for j, actual in enumerate(hypothesis, 1):
            cost = 0 if actual == expected else 1
            row.append(min(row[-1] + 1, previous[j] + 1, previous[j - 1] + cost))
    return row[-1]


def compute_wer(references: Iterable[str], hypotheses: Iterable[str]) -> float:
    """Corpus-level word error rate (0.0 = exact match, can exceed 1.0 on heavy insertions)."""
    total_errors = 0
    total_words = 0
    for ref, hyp in zip(references, hypotheses, strict=True):
        ref_words = normalize_words(ref)
        hyp_words = normalize_words(hyp)
        total_errors += edit_distance(ref_words, hyp_words)
        total_words += len(ref_words)
    if total_words == 0:
        raise ValueError("Reference corpus contains zero words.")
    return total_errors / total_words


def compute_cer(references: Iterable[str], hypotheses: Iterable[str]) -> float:
    """Corpus-level character error rate."""
    total_errors = 0
    total_chars = 0
    for ref, hyp in zip(references, hypotheses, strict=True):
        ref_chars = list(normalize_chars(ref))
        hyp_chars = list(normalize_chars(hyp))
        total_errors += edit_distance(ref_chars, hyp_chars)
        total_chars += len(ref_chars)
    if total_chars == 0:
        raise ValueError("Reference corpus contains zero characters.")
    return total_errors / total_chars


def percentile(values: Sequence[float], pct: float) -> float:
    """Linear-interpolated percentile (0 <= pct <= 100)."""
    if not values:
        raise ValueError("Cannot compute percentile of empty sequence.")
    if pct < 0 or pct > 100:
        raise ValueError("Percentile must be between 0 and 100.")
    ordered = sorted(values)
    if len(ordered) == 1:
        return float(ordered[0])
    rank = (pct / 100.0) * (len(ordered) - 1)
    lower = math.floor(rank)
    upper = math.ceil(rank)
    if lower == upper:
        return float(ordered[lower])
    fraction = rank - lower
    return float(ordered[lower] + (ordered[upper] - ordered[lower]) * fraction)


@dataclass(frozen=True)
class GroupSummary:
    category: str
    language: str
    clip_count: int
    wer_percent: float
    cer_percent: float
    first_partial_p50_ms: float | None
    first_partial_p95_ms: float | None
    partial_present_count: int
    final_p50_ms: float
    final_p95_ms: float
    rtf: float | None
    cpu_core_equivalents: float | None
    peak_mib: float | None
