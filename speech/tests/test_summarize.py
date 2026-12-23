"""Tests for privacy-safe benchmark summarization."""

from __future__ import annotations

from benchmarks.summarize import format_report, summarize_payload


def test_summarize_aggregates_metrics_without_leaking_transcripts() -> None:
    payload = {
        "threads": 4,
        "loadMs": 850.0,
        "trials": [
            {
                "Id": "en-1",
                "Category": "English",
                "Language": "en",
                "Reference": "SUPER SECRET REFERENCE PHRASE",
                "Result": {
                    "Text": "PRIVATE SPOKEN HYPOTHESIS",
                    "FirstPartialMs": 320.0,
                    "FinalMs": 600.0,
                    "AudioSeconds": 2.0,
                    "CpuMs": 900.0,
                    "PeakWorkingSetBytes": 512 * 1024 * 1024,
                },
            },
            {
                "Id": "hi-1",
                "Category": "Hindi",
                "Language": "hi",
                "Reference": "कल मीटिंग है",
                "Result": {
                    "Text": "कल मीटिंग है",
                    "FirstPartialMs": None,
                    "FinalMs": 500.0,
                    "AudioSeconds": 1.0,
                    "CpuMs": 500.0,
                    "PeakWorkingSetBytes": 600 * 1024 * 1024,
                },
            },
        ],
    }

    load_ms, threads, groups = summarize_payload(payload)
    assert load_ms == 850.0
    assert threads == 4
    assert len(groups) == 2

    hindi = next(item for item in groups if item.category == "Hindi")
    assert hindi.wer_percent == 0.0
    assert hindi.rtf == 0.5
    assert hindi.first_partial_p50_ms is None

    report = format_report(load_ms, threads, groups)
    assert "SUPER SECRET REFERENCE PHRASE" not in report
    assert "PRIVATE SPOKEN HYPOTHESIS" not in report
    assert "कल मीटिंग है" not in report
    assert "peak=512 MiB" in report
