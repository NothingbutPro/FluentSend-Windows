"""Tests for Unicode-aware WER, CER, and latency percentiles."""

from __future__ import annotations

import pytest

from benchmarks.metrics import compute_cer, compute_wer, edit_distance, normalize_words, percentile


def test_normalize_words_preserves_hindi_and_hinglish_scripts() -> None:
    assert normalize_words("[laughter] Hello, I’m sending the draft!") == ["hello", "i'm", "sending", "the", "draft"]
    hindi = normalize_words("कल मीटिंग सुबह 10 बजे है।")
    assert hindi == ["कल", "मीटिंग", "सुबह", "10", "बजे", "है"]
    hinglish = normalize_words("Yaar, kal meeting 10 baje hai.")
    assert hinglish == ["yaar", "kal", "meeting", "10", "baje", "hai"]


def test_wer_and_cer_calculations() -> None:
    assert edit_distance(["a", "b", "c"], ["a", "x", "c"]) == 1
    assert compute_wer(["I might finish Monday"], ["I might finish Monday."]) == 0.0
    assert compute_wer(["one two three four"], ["one too three four"]) == pytest.approx(0.25)
    assert compute_cer(["cat"], ["bat"]) == pytest.approx(1 / 3)


def test_percentile_linear_interpolation() -> None:
    values = [10.0, 20.0, 30.0, 40.0, 50.0]
    assert percentile(values, 0) == 10.0
    assert percentile(values, 50) == 30.0
    assert percentile(values, 95) == pytest.approx(48.0)
    assert percentile([42.0], 95) == 42.0
    with pytest.raises(ValueError):
        percentile([], 50)
