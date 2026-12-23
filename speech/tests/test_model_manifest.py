"""Tests for versioned model-pack manifest generation and SHA-256 verification."""

from __future__ import annotations

import json
from pathlib import Path

import pytest

from export.model_manifest import build_manifest, verify_manifest


def test_build_and_verify_model_manifest_round_trip(tmp_path: Path) -> None:
    model_dir = tmp_path / "model"
    model_dir.mkdir()
    (model_dir / "encoder.int8.onnx").write_bytes(b"encoder-bytes")
    (model_dir / "tokens.txt").write_text("a\nb\n", encoding="utf-8")

    manifest = build_manifest(
        model_dir,
        model_id="test-asr-int8",
        version="1.0.0",
        runtime="sherpa-onnx",
        license_name="Apache-2.0",
        languages=["auto", "en", "hi", "hinglish"],
        streaming=True,
        vad_required=True,
    )
    manifest_path = model_dir / "model-manifest.json"
    manifest_path.write_text(json.dumps(manifest, indent=2), encoding="utf-8")

    roles = {item["path"]: item["role"] for item in manifest["files"]}
    assert roles == {"encoder.int8.onnx": "encoder", "tokens.txt": "tokens"}
    assert verify_manifest(manifest_path, model_dir) == []

    # Tamper with an asset and confirm verification fails.
    (model_dir / "encoder.int8.onnx").write_bytes(b"corrupted-bytes")
    errors = verify_manifest(manifest_path, model_dir)
    assert any("Size mismatch" in err or "SHA-256 mismatch" in err for err in errors)


def test_verify_manifest_blocks_path_traversal(tmp_path: Path) -> None:
    model_dir = tmp_path / "model"
    model_dir.mkdir()
    secret = tmp_path / "secret.txt"
    secret.write_text("top-secret", encoding="utf-8")

    manifest_path = model_dir / "model-manifest.json"
    manifest_path.write_text(
        json.dumps({
            "schema_version": 1,
            "model_id": "bad",
            "version": "1.0.0",
            "runtime": "sherpa-onnx",
            "total_bytes": 10,
            "sha256_tree": "deadbeef",
            "files": [{"path": "../secret.txt", "size_bytes": 10, "sha256": "00", "role": "model"}],
        }),
        encoding="utf-8",
    )
    errors = verify_manifest(manifest_path, model_dir)
    assert any("Unsafe model file path" in err for err in errors)


def test_build_manifest_rejects_empty_dir_and_bad_runtime(tmp_path: Path) -> None:
    empty = tmp_path / "empty"
    empty.mkdir()
    with pytest.raises(ValueError, match="no asset files"):
        build_manifest(
            empty, model_id="x", version="1", runtime="sherpa-onnx",
            license_name="MIT", languages=["en"], streaming=False,
        )
    with pytest.raises(ValueError, match="Unsupported runtime"):
        build_manifest(
            empty, model_id="x", version="1", runtime="pytorch-raw",
            license_name="MIT", languages=["en"], streaming=False,
        )
