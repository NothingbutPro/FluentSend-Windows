"""Versioned model-pack manifest generator and SHA-256 verifier for FluentSend.SpeechWorker."""

from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
from typing import Any

SCHEMA_VERSION = 1
ALLOWED_RUNTIMES = frozenset({"sherpa-onnx", "onnxruntime", "whisper-cpp"})
CHUNK_BYTES = 1024 * 1024


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        while chunk := stream.read(CHUNK_BYTES):
            digest.update(chunk)
    return digest.hexdigest()


def _validate_relative_path(raw: str) -> str:
    normalized = raw.replace("\\", "/")
    posix = PurePosixPath(normalized)
    if posix.is_absolute() or ".." in posix.parts or not posix.parts:
        raise ValueError(f"Unsafe model file path in manifest: {raw!r}")
    return posix.as_posix()


def _infer_role(relative_path: str) -> str:
    name = PurePosixPath(relative_path).name.lower()
    if "encoder" in name:
        return "encoder"
    if "decoder" in name:
        return "decoder"
    if "joiner" in name:
        return "joiner"
    if "token" in name or "vocab" in name:
        return "tokens"
    if "vad" in name:
        return "vad"
    return "model"


def _compute_tree_digest(files: list[dict[str, Any]]) -> str:
    canonical = "\n".join(
        f"{item['path']}:{item['size_bytes']}:{item['sha256']}"
        for item in sorted(files, key=lambda entry: entry["path"])
    )
    return hashlib.sha256(canonical.encode("utf-8")).hexdigest()


def build_manifest(
    model_dir: Path,
    *,
    model_id: str,
    version: str,
    runtime: str,
    license_name: str,
    languages: list[str],
    streaming: bool,
    display_name: str | None = None,
    vad_required: bool = False,
) -> dict[str, Any]:
    """Build a canonical SHA-256 manifest for all files inside model_dir (excluding model-manifest.json)."""
    if runtime not in ALLOWED_RUNTIMES:
        raise ValueError(f"Unsupported runtime '{runtime}'. Expected one of: {sorted(ALLOWED_RUNTIMES)}")
    if not model_dir.is_dir():
        raise FileNotFoundError(f"Model directory not found: {model_dir}")

    files: list[dict[str, Any]] = []
    for path in sorted(p for p in model_dir.rglob("*") if p.is_file()):
        rel = _validate_relative_path(path.relative_to(model_dir).as_posix())
        if rel == "model-manifest.json":
            continue
        files.append({
            "path": rel,
            "size_bytes": path.stat().st_size,
            "sha256": sha256_file(path),
            "role": _infer_role(rel),
        })

    if not files:
        raise ValueError(f"Model directory contains no asset files: {model_dir}")

    return {
        "schema_version": SCHEMA_VERSION,
        "model_id": model_id,
        "version": version,
        "display_name": display_name or model_id,
        "runtime": runtime,
        "license": license_name,
        "languages": languages,
        "streaming": streaming,
        "vad_required": vad_required,
        "total_bytes": sum(item["size_bytes"] for item in files),
        "sha256_tree": _compute_tree_digest(files),
        "files": files,
    }


def verify_manifest(manifest_path: Path, model_dir: Path) -> list[str]:
    """Verify every file in a model-pack manifest against model_dir. Returns a list of error strings (empty = valid)."""
    errors: list[str] = []
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    if manifest.get("schema_version") != SCHEMA_VERSION:
        errors.append(f"Unsupported schema_version: {manifest.get('schema_version')!r}")
    if manifest.get("runtime") not in ALLOWED_RUNTIMES:
        errors.append(f"Unsupported runtime: {manifest.get('runtime')!r}")

    files = manifest.get("files")
    if not isinstance(files, list) or not files:
        return errors + ["Manifest 'files' must be a non-empty list."]

    expected_total = 0
    validated_entries: list[dict[str, Any]] = []
    root = model_dir.resolve()
    for item in files:
        try:
            rel = _validate_relative_path(str(item["path"]))
        except (KeyError, ValueError) as exc:
            errors.append(str(exc))
            continue

        target = (root / rel).resolve()
        if root not in target.parents:
            errors.append(f"Path escapes model directory: {rel}")
            continue
        if not target.is_file():
            errors.append(f"Missing model file: {rel}")
            continue

        size = target.stat().st_size
        expected_size = int(item.get("size_bytes", -1))
        if size != expected_size:
            errors.append(f"Size mismatch for {rel}: expected {expected_size}, found {size}")
        expected_total += expected_size

        digest = sha256_file(target)
        expected_digest = str(item.get("sha256", "")).lower()
        if digest != expected_digest:
            errors.append(f"SHA-256 mismatch for {rel}")
        validated_entries.append({"path": rel, "size_bytes": expected_size, "sha256": expected_digest})

    if manifest.get("total_bytes") != expected_total:
        errors.append("Manifest total_bytes does not match sum of file sizes.")
    if validated_entries and manifest.get("sha256_tree") != _compute_tree_digest(validated_entries):
        errors.append("Manifest sha256_tree digest mismatch.")
    return errors


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    subparsers = parser.add_subparsers(dest="command", required=True)

    build_cmd = subparsers.add_parser("build", help="Generate model-manifest.json for a local model directory.")
    build_cmd.add_argument("model_dir", type=Path)
    build_cmd.add_argument("--model-id", required=True)
    build_cmd.add_argument("--version", required=True)
    build_cmd.add_argument("--runtime", required=True, choices=sorted(ALLOWED_RUNTIMES))
    build_cmd.add_argument("--license", dest="license_name", required=True)
    build_cmd.add_argument("--languages", nargs="+", default=["auto", "en", "hi", "hinglish"])
    build_cmd.add_argument("--streaming", action="store_true")
    build_cmd.add_argument("--vad-required", action="store_true")
    build_cmd.add_argument("--display-name")
    build_cmd.add_argument("--output", type=Path)

    verify_cmd = subparsers.add_parser("verify", help="Verify a local model directory against its manifest.")
    verify_cmd.add_argument("manifest", type=Path)
    verify_cmd.add_argument("model_dir", type=Path)

    args = parser.parse_args()
    if args.command == "build":
        manifest = build_manifest(
            args.model_dir,
            model_id=args.model_id,
            version=args.version,
            runtime=args.runtime,
            license_name=args.license_name,
            languages=args.languages,
            streaming=args.streaming,
            display_name=args.display_name,
            vad_required=args.vad_required,
        )
        out = args.output or (args.model_dir / "model-manifest.json")
        out.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
        print(f"Wrote {out} ({len(manifest['files'])} files, {manifest['total_bytes']} bytes)")
    else:
        errors = verify_manifest(args.manifest, args.model_dir)
        if errors:
            for error in errors:
                print(f"ERROR: {error}")
            raise SystemExit(1)
        print("OK: model manifest verified.")


if __name__ == "__main__":
    main()
