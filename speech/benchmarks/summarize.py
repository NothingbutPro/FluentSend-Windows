"""Summarize locally generated speech benchmark JSON without printing transcripts."""

from __future__ import annotations

import argparse
import json
import statistics
from collections import defaultdict
from pathlib import Path
from typing import Any

from benchmarks.metrics import GroupSummary, compute_cer, compute_wer, percentile


def summarize_payload(data: dict[str, Any]) -> tuple[float, int, list[GroupSummary]]:
    """Aggregate benchmark trial JSON (compatible with Voxora.SpeechBenchmark output)."""
    trials = data.get("trials")
    if not isinstance(trials, list) or not trials:
        raise ValueError("Benchmark payload must contain a non-empty 'trials' array.")

    threads = int(data.get("threads", 0))
    if "loadMs" in data:
        load_ms = float(data["loadMs"])
    else:
        loads = [float(trial["Result"]["LoadMs"]) for trial in trials if "LoadMs" in trial["Result"]]
        load_ms = float(statistics.median(loads)) if loads else 0.0

    groups: dict[tuple[str, str], list[dict[str, Any]]] = defaultdict(list)
    for trial in trials:
        groups[(str(trial["Category"]), str(trial["Language"]))].append(trial)

    summaries: list[GroupSummary] = []
    for (category, language), group_trials in sorted(groups.items()):
        results = [trial["Result"] for trial in group_trials]
        refs = [str(trial["Reference"]) for trial in group_trials]
        hyps = [str(result["Text"]) for result in results]
        wer = compute_wer(refs, hyps) * 100.0
        cer = compute_cer(refs, hyps) * 100.0

        partials = [float(r["FirstPartialMs"]) for r in results if r.get("FirstPartialMs") is not None]
        finals = [float(r["FinalMs"]) for r in results]

        audio_total = sum(float(r.get("AudioSeconds", 0.0)) for r in results)
        rtf = (sum(finals) / 1000.0) / audio_total if audio_total > 0 else None

        cpu_eq: float | None = None
        peak_mib: float | None = None
        if all("CpuMs" in r for r in results) and audio_total > 0:
            cpu_eq = sum(float(r["CpuMs"]) for r in results) / (1000.0 * audio_total)
        if any("PeakWorkingSetBytes" in r for r in results):
            peak_mib = max(float(r.get("PeakWorkingSetBytes", 0.0)) for r in results) / (1024 * 1024)

        summaries.append(
            GroupSummary(
                category=category,
                language=language,
                clip_count=len(group_trials),
                wer_percent=wer,
                cer_percent=cer,
                first_partial_p50_ms=percentile(partials, 50) if partials else None,
                first_partial_p95_ms=percentile(partials, 95) if partials else None,
                partial_present_count=len(partials),
                final_p50_ms=percentile(finals, 50),
                final_p95_ms=percentile(finals, 95),
                rtf=rtf,
                cpu_core_equivalents=cpu_eq,
                peak_mib=peak_mib,
            )
        )

    return load_ms, threads, summaries


def format_report(load_ms: float, threads: int, summaries: list[GroupSummary]) -> str:
    lines = [f"Load {load_ms:.0f} ms · {threads} threads"]
    for item in summaries:
        partial_text = (
            f"{item.first_partial_p50_ms:.0f}/{item.first_partial_p95_ms:.0f} ms ({item.partial_present_count})"
            if item.first_partial_p50_ms is not None and item.first_partial_p95_ms is not None
            else "n/a"
        )
        extras = []
        if item.rtf is not None:
            extras.append(f"RTF={item.rtf:.2f}x")
        if item.cpu_core_equivalents is not None:
            extras.append(f"CPU={item.cpu_core_equivalents:.2f} cores")
        if item.peak_mib is not None:
            extras.append(f"peak={item.peak_mib:.0f} MiB")
        extra_text = (" · " + " ".join(extras)) if extras else ""
        lines.append(
            f"{item.category:<9} {item.language:<8} n={item.clip_count:<3} "
            f"WER={item.wer_percent:5.1f}% CER={item.cer_percent:5.1f}% · "
            f"first P50/P95={partial_text} · "
            f"final P50/P95={item.final_p50_ms:.0f}/{item.final_p95_ms:.0f} ms{extra_text}"
        )
    return "\n".join(lines)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("results", type=Path, help="Path to local benchmark trial JSON file.")
    parser.add_argument("--json", action="store_true", help="Emit aggregated metrics as JSON.")
    args = parser.parse_args()

    payload = json.loads(args.results.read_text(encoding="utf-8-sig"))
    load_ms, threads, summaries = summarize_payload(payload)
    if args.json:
        output = {
            "load_ms": load_ms,
            "threads": threads,
            "groups": [item.__dict__ for item in summaries],
        }
        print(json.dumps(output, indent=2))
    else:
        print(format_report(load_ms, threads, summaries))


if __name__ == "__main__":
    main()
