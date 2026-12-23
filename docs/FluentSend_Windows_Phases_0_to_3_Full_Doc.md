# FluentSend Windows — Complete Engineering Documentation (Phases 0–3)

> **Date:** 2026-12-23  
> **Repository:** `P:\Projects\FluentSendWindows`  
> **Remote:** `https://github.com/NothingbutPro/FluentSend-Windows.git`  
> **Linked Benchmark Worktree (Preserved Untouched):** `C:\Users\Parag\.codex\worktrees\voxora-speech-bench\FluentSendWindows` (`codex/voxora-speech-bench` @ `45d1b3c`)

---

## 1. Branch & Commit Timeline

| Phase | Branch | Commit / State | Summary |
| --- | --- | --- | --- |
| **Base** | `dev_fluentwin_v2_voice` | `79c48a2` | Baseline before re-architecture (`logo updated`) |
| **Phase 0** | Read-only audit | Archived in `docs/FluentSend_Windows_Phase0_Audit.md` | Full evidence-based audit; ~55% complete vs. commercial target |
| **Phase 1** | `feature/windows-ph1-foundation` | **`7df6e06`** (committed) | Foundation stabilization, DI/ViewModels, JSON settings, redacted log, 10/10 confirmed bugs fixed, speech engine contracts |
| **Phase 2** | `feature/windows-ph2-speech-bench` | **`2160fbd`** (committed) | Dev-only Python `speech/` benchmarking, metrics, summarizer, whisper comparison, and `model-manifest.json` SHA-256 tooling |
| **Phase 3** | `feature/windows-ph3-speech-worker` | Working tree (ready to commit) | Isolated C# `FluentSend.SpeechWorker` (`sherpa-onnx 2.0.1` CPU), Named Pipe IPC, `HybridSpeechRouter`, `ModelPackDownloader` |

---

## 2. Locked Architectural Decisions

1. **Speech Runtime Strategy:** Production CPU speech inference runs in an isolated **C# `FluentSend.SpeechWorker` process using `sherpa-onnx 2.0.1` / ONNX Runtime**. Python stays strictly **development/research/export-only** — end users never install Python, CUDA, or dev tools.
2. **Installer & Model Delivery:** Target a signed **Inno Setup + Velopack** auto-updating installer with **first-run resumable model download** (~60 MB base installer + SHA-256-verified model packs stored in `%LOCALAPPDATA%\FluentSend\Models\{modelId}\{version}\`).
3. **Auth & Legacy Compatibility:** Keep **QR pairing** (`voxora://pair`), `AppId=Voxora.Windows.Test`, legacy mutex, and DPAPI session storage intact alongside future **Direct Google Sign-In** (Phase 4).
4. **Hardware Target:** **`win-x64` first**; native `win-arm64` packaging deferred to Phase 6 (note: `org.k2fsa.sherpa.onnx.runtime.win-arm64` `2.0.1` is already available).
5. **Repository Discipline:** Incremental re-architecture only; Android app, backend, and `codex/voxora-speech-bench` worktree untouched.

---

## 3. Target System Architecture (Implemented Through Phase 3)

```mermaid
flowchart LR
    subgraph Dev["Development / CI Only (speech/)"]
        PY["speech/benchmarks/ (manifest, metrics, summarize, compare_whisper)"]
        EXP["speech/export/model_manifest.py (SHA-256 + sha256_tree)"]
        PY --> EXP
    end

    EXP -->|"Published model pack + model-manifest.json"| CDN["HTTPS Model Hosting"]

    subgraph App["End-User Windows PC"]
        UI["FluentSend.Desktop (WPF + ViewModels + Tray + Overlays)"]
        PLAT["Windows Services (WASAPI, Hotkeys, UIA Capture, ClipboardPaste, Startup)"]
        CORE["FluentSend.Core (Contracts, HybridSpeechRouter, ModelPackVerifier, RedactedLog)"]
        DL["ModelPackDownloader (Resumable HTTPS + SHA-256 atomic swap)"]
        WORK["FluentSend.SpeechWorker.exe (Isolated Process: sherpa-onnx CPU)"]
        MOD["%LOCALAPPDATA%\\FluentSend\\Models\\"]
        API["FluentSend Backend (QR Pairing, Auth Refresh, Rewrite/Translate, Optional Cloud STT)"]

        UI <--> CORE
        UI <--> PLAT
        UI <--> DL
        CORE <-->|"Named Pipe (CurrentUserOnly ACL, 4 MiB cap)"| WORK
        WORK -->|"Verified via ModelPackVerifier"| MOD
        DL -->|"HTTPS Range + .part -> atomic move"| MOD
        CORE <-->|"HTTPS Bearer + DPAPI refresh"| API
    end

    CDN --> DL
```

---

## 4. Phase 0 Summary — Read-Only Audit Highlights

Full audit report: [FluentSend_Windows_Phase0_Audit.md](file:///P:/Projects/FluentSendWindows/docs/FluentSend_Windows_Phase0_Audit.md).

- **Completion estimate:** **~55%** toward the full commercial target (~70–75% as a QR-paired rewrite companion MVP).
- **Strong existing foundations retained:** `WindowsCredentialStore` (DPAPI + atomic write + lock file + zeroed plaintext), `ClipboardPaste` (multi-format backup + `ExcludeClipboardContentFromMonitorProcessing`), `WindowsSelectionCapture` (fail-closed UIA password/read-only/hidden checks), `FloatingVoiceBarPlacement`, `DashboardWindowBounds`, `SystemTrayManager`, `VoiceAccuracy`, `VoiceWaveform`, `BackendSettings`.
- **Key gaps identified (P0):** No production local CPU STT engine; no direct Google Sign-In/onboarding; no subscription/billing sync (`charged != false` hard check); unsigned x64-only QA installer without auto-updater.

---

## 5. Phase 1 — Foundation Stabilization & Re-Architecture (`7df6e06`)

### Architectural Changes

| Component | File(s) | Responsibility |
| --- | --- | --- |
| **DI Composition Root** | [AppServices.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/AppServices.cs), [App.xaml.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/App.xaml.cs) | Zero-dependency lifetime manager tracking `IDisposable` resources (`DiagnosticLogger`, `WindowsCredentialStore`, `HttpClient`, `WindowsSessionClient`, `SpeechWorkerClient`). Global unhandled exception handlers log exception type names only. |
| **Extracted ViewModels** | [AccountViewModel.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/ViewModels/AccountViewModel.cs), [SettingsViewModel.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/ViewModels/SettingsViewModel.cs), [MainShellViewModel.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/ViewModels/MainShellViewModel.cs) | Extracted presentation logic from monolithic `MainWindow.xaml.cs` while keeping existing constructor overload and all `AutomationProperties.Name` / `x:Name` contracts compatible. |
| **Unified Settings Store** | [UserSettingsStore.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/UserSettingsStore.cs) | Atomic JSON storage at `%LOCALAPPDATA%\FluentSend\settings.json` with automatic first-load migration from legacy `HKCU\Software\FluentSend\Windows`. `BackgroundPreferences` and `FloatingVoiceBarLocation` delegate to it. |
| **Redacted Diagnostics** | [RedactedLog.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Diagnostics/RedactedLog.cs), [DiagnosticLogger.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/DiagnosticLogger.cs) | Bounded 256-entry ring buffer + rotating 512 KB file (`%LOCALAPPDATA%\FluentSend\Logs\fluentsend.log`). Strictly forbids drafts, transcripts, audio, tokens, or raw exception messages. |
| **Speech Engine Contracts** | [SpeechEngineContracts.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Voice/SpeechEngineContracts.cs) | Minimal contracts (`ISpeechEngine`, `IStreamingSpeechSession`, `SpeechEngineCapabilities`, `SpeechEngineHealth`, `SpeechTranscriptSegment`) coexisting cleanly with `ISpeechTranscriptionClient`. |
| **Theme Tokenization** | [Theme.xaml](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Themes/Theme.xaml), [MainWindow.xaml](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/MainWindow.xaml), [QuickRewriteWindow.xaml](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/QuickRewriteWindow.xaml) | Extracted **all 48 hardcoded hex colors** into 18 new semantic tokens (**0 remaining** outside `Theme.xaml`), preserving exact dark theme appearance. |

### Confirmed Audit Issues Fixed (10 / 10)

1. Hardcoded `Ctrl+Shift+F2` on `HomePage` → bound dynamically via `MainShellViewModel`.
2. `HomePage` tone mismatch (`Polite`/`Direct`) → aligned to real 4 tones (`Neutral`, `Professional`, `Friendly`, `Concise`).
3. Missing translation selector on main `RewritePage` → added `LANGUAGE` `ComboBox` bound to `SelectedLanguage`.
4. Legacy Voxora inline `V` icon in `QuickRewriteWindow` → replaced with `Assets/FluentSend-App-Icon.ico`.
5. Missing voice shortcut collision feedback → `SettingsViewModel.FormatVoiceShortcutStatus` reports `HasCollision`.
6. System tray pause/resume ignoring `_voiceHotkey` when `_hotkey` is null → fixed.
7. Startup checkbox ignoring Task Manager overrides → `WindowsStartupService` checks `Explorer\StartupApproved\Run` (`IsApprovedFlag`) and clears stale disable flags on re-enable.
8. Missing `PowerModes.Suspend` lifecycle teardown → cancels pending capture/selection and closes active dictation bar on sleep; subscribes unconditionally to `PowerModeChanged`.
9. Floating dictation overlay stealing editor focus → added `WM_MOUSEACTIVATE` → `MA_NOACTIVATE` hook on `VoiceDictationWindow` for all non-`Preview` states (remains activatable in `Preview` for editing and `Insert`).
10. `app.manifest` (`0.1.0.0`) vs `.csproj` (`0.1.2`) version mismatch → synced to `0.1.2.0`.

Additional hardening: `IDisposable` on `WindowsSessionClient`, targeted `Notify(params string[])` in `RewriteViewModel` & `VoiceSession`, `_isClosed` stale-callback guards on `MainWindow` & `VoiceDictationWindow`, and `canStartExternal` guard on `VoiceCapturePanel` preventing duplicate mic sessions.

---

## 6. Phase 2 — Python Speech Research & Benchmarking Workspace (`2160fbd`)

Location: [speech/](file:///P:/Projects/FluentSendWindows/speech/README.md) (stdlib-only, development-only, excluded from Windows installer).

| File | Purpose |
| --- | --- |
| [pyproject.toml](file:///P:/Projects/FluentSendWindows/speech/pyproject.toml), [.gitignore](file:///P:/Projects/FluentSendWindows/speech/.gitignore) | Optional extras (`dev`, `sherpa`, `whisper`, `export`); ignores local models, WAVs, datasets, and raw results |
| [benchmarks/manifest.py](file:///P:/Projects/FluentSendWindows/speech/benchmarks/manifest.py) | Strict manifest loader & WAV validator (mono, 16 kHz, PCM16, 0.3–30.0 s, unique IDs, `English`/`Hindi`/`Hinglish`) |
| [benchmarks/metrics.py](file:///P:/Projects/FluentSendWindows/speech/benchmarks/metrics.py) | Unicode-aware WER/CER (NFC, Devanagari marks, bracket-annotation stripping, curly apostrophe handling), Levenshtein distance, P50/P95 percentiles |
| [benchmarks/summarize.py](file:///P:/Projects/FluentSendWindows/speech/benchmarks/summarize.py) | Privacy-safe CLI summarizer compatible with `Voxora.SpeechBenchmark` JSON (omits transcripts; prints WER/CER, first-partial/final P50/P95, RTF, CPU cores, peak MiB) |
| [benchmarks/compare_whisper.py](file:///P:/Projects/FluentSendWindows/speech/benchmarks/compare_whisper.py) | CPU-only `whisper.cpp` CLI batch comparison runner |
| [benchmarks/candidate_matrix.json](file:///P:/Projects/FluentSendWindows/speech/benchmarks/candidate_matrix.json) | 5 shortlisted CPU candidates (`nemotron-3.5-asr-streaming-0.6b-560ms-int8`, `sensevoice-small-int8`, `whisper-small-int8`, `whisper-large-v3-turbo-q5`, `moonshine-base-int8`) + `silero-vad-v5-onnx` |
| [export/model_manifest.py](file:///P:/Projects/FluentSendWindows/speech/export/model_manifest.py) | Canonical `model-manifest.json` builder & SHA-256 verifier (path-traversal protection, per-file SHA-256, `sha256_tree` digest) |
| [eval/README.md](file:///P:/Projects/FluentSendWindows/speech/eval/README.md) | External corpus hygiene guidelines (no redistributed audio in Git) |
| `tests/` | `test_manifest.py`, `test_metrics.py`, `test_summarize.py`, `test_model_manifest.py` (**10/10 passed in 0.17s**) |

---

## 7. Phase 3 — Isolated Local Speech Worker & Model Delivery (`feature/windows-ph3-speech-worker`)

### Core Contracts (`FluentSend.Core`, zero external dependencies)
- [ModelPackManifest.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Voice/ModelPackManifest.cs) — exact C# parity with `speech/export/model_manifest.py` (`ModelPackVerifier.VerifyDirectory`, path-traversal rejection, `sha256_tree`).
- [SpeechWorkerProtocol.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Voice/SpeechWorkerProtocol.cs) — length-prefixed JSON IPC envelope (4 MiB hard cap, redacted `ToString()`).
- [HybridSpeechRouter.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Voice/HybridSpeechRouter.cs) — `LocalPreferred`, `CloudPreferred`, `LocalOnly`, `CloudOnly` routing with automatic health-based fallback.

### Worker Process (`src/FluentSend.SpeechWorker`)
- [FluentSend.SpeechWorker.csproj](file:///P:/Projects/FluentSendWindows/src/FluentSend.SpeechWorker/FluentSend.SpeechWorker.csproj) — standalone `net10.0-windows` executable referencing `org.k2fsa.sherpa.onnx 2.0.1` (from local NuGet cache; added to [FluentSend.Windows.slnx](file:///P:/Projects/FluentSendWindows/FluentSend.Windows.slnx)).
- [SherpaOnlineEngine.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.SpeechWorker/SherpaOnlineEngine.cs) — verifies `model-manifest.json` + SHA-256 before loading ONNX files on CPU, zeros temporary PCM buffers immediately after float32 conversion, streams partial segments, and flushes with a 700 ms silence tail on `CompleteSession`.
- [Program.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.SpeechWorker/Program.cs) — current-user-only Named Pipe (`PipeOptions.CurrentUserOnly`), orphan-proof exit on pipe EOF, `--check` self-test mode, zero network/credentials/logging.

### Desktop Integration (`src/FluentSend.Desktop/Services`)
- [SpeechWorkerClient.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/SpeechWorkerClient.cs) — implements `ISpeechEngine` + `IDisposable`, spawns worker lazily, handles crash cleanup, and streams `SpeechTranscriptSegment`s via `ChannelReader`. Registered in [AppServices.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/AppServices.cs).
- [ModelPackDownloader.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/ModelPackDownloader.cs) — resumable HTTPS downloader (`Range` header + `.part` files), HTTPS/loopback-only URL guard, SHA-256 verification via `ModelPackVerifier`, atomic install into `%LOCALAPPDATA%\FluentSend\Models\{modelId}\{version}\`.

### Tests Added
- [ModelPackAndProtocolTests.cs](file:///P:/Projects/FluentSendWindows/tests/FluentSend.Core.Tests/ModelPackAndProtocolTests.cs) — manifest round-trip, tamper/traversal rejection, protocol framing/redaction/size-cap, and hybrid routing fallback tests.

---

## 8. Latest Verification Matrix

| Suite / Check | Result | Notes |
| --- | --- | --- |
| Release solution build (all 5 projects, `TreatWarningsAsErrors=true`) | **PASS** — `0 Warning(s), 0 Error(s)` | .NET SDK `10.0.403` |
| `FluentSend.Core.Tests` (xUnit) | **PASS** — `108 passed, 0 failed, 0 skipped` | Includes Phase 1 & Phase 3 regression tests |
| `FluentSend.SpeechWorker.exe --check` | **PASS** — `runtime=sherpa-onnx, engine=sherpa-onnx-cpu, cpu_cores=20` | Run with `DOTNET_ROOT` pointing to local SDK |
| `FluentSend.Desktop.SmokeTests --skip-os-clipboard` | **PASS** — `164 checks passed, 0 WPF binding errors` | Screenshots regenerated in `artifacts/screenshots` |
| Python `speech/` test suite (`python -m pytest -v`) | **PASS** — `10 passed in 0.17s` | Python `3.11.9`, pytest `9.0.3` |
| Hardcoded hex scan (`MainWindow.xaml`, `QuickRewriteWindow.xaml`) | **PASS** — `0 remaining` | All moved to `Theme.xaml` |
| `codex/voxora-speech-bench` worktree | **Clean & untouched** | Commit `45d1b3c` |

### Not Yet Verified in Non-Interactive Agent Session
- **OS clipboard preservation fixture** (live host clipboard contention during automated run).
- **Hidden tray launch & tray minimize/close/resting bar checks** (`Shell_NotifyIconW` requires an interactive Explorer taskbar).
- **Interactive desktop focus check** clicking `Stop`/`Dismiss` on `VoiceDictationWindow` while typing in Notepad/Chrome.
- **Live local ONNX model benchmark** (requires selecting/downloading an external EN/HI/Hinglish model pack and evaluation corpus).

Run `.\scripts\build.ps1` from your normal Windows desktop session to verify the Explorer/clipboard checks end-to-end.

---

## 9. Security & Privacy Guarantees Preserved

- **Zero hardcoded secrets/API keys**; DPAPI refresh credential storage, origin-scoped entropy, exclusive lock file, atomic writes, and `CryptographicOperations.ZeroMemory` unchanged.
- **Session refresh rotation** (`CancellationToken.None` + save-before-use) and `/api/v1/usage/me` revocation pre-check unchanged.
- **Fail-closed UIA password/read-only/hidden checks** and multi-format clipboard backup/ownership/history exclusion unchanged.
- **Zero-text logging** enforced across `RedactedLog`, `DiagnosticLogger`, `SpeechTranscriptSegment`, `SpeechWorkerMessage`, `compare_whisper.py`, and `summarize.py`.
- **Current-user-only Named Pipe ACL** (`PipeOptions.CurrentUserOnly`), **4 MiB IPC frame limit**, and **SHA-256 + path-traversal validation** on every model pack before native loading.

---

## 10. Remaining Roadmap (Phases 4–6)

| Phase | Scope | Key Deliverables |
| --- | --- | --- |
| **Phase 4** | Direct Google Sign-In & Shared Subscriptions | OAuth 2.0 loopback PKCE sign-in (keeping QR pairing intact), onboarding flow, profile/email UI, Sign-out/Unpair, subscription/quota sync, configurable STT billing (`charged`) policy, optional Luna/model selection if exposed by backend |
| **Phase 5** | System-Wide Dictation Polish & Compatibility | Wire live streaming `VoiceSession` to `HybridSpeechRouter` + `SpeechWorkerClient` + Silero VAD; broaden verified insertion hosts (VS Code, Firefox, Brave, Slack, Teams, Discord, Outlook, Obsidian); optional `WH_KEYBOARD_LL` hold-to-talk; floating-bar `Polish`; Light/System/High-Contrast themes |
| **Phase 6** | Commercial Packaging & Release | Code-signed Inno Setup + Velopack auto-updater bundling `FluentSend.exe` + `FluentSend.SpeechWorker.exe` side-by-side self-contained; first-run model download UI; optional native `win-arm64` build; license notices & CI/CD |

---

## 11. Current Working State & Immediate Next Actions

1. Review and commit **`feature/windows-ph3-speech-worker`** (currently uncommitted).
2. Run `.\scripts\build.ps1` interactively on Windows desktop to clear the 3 Explorer/clipboard checks.
3. Run Phase 2 live model benchmarks on an external EN/HI/Hinglish corpus (or download the chosen `sherpa-onnx` INT8 pack + Silero VAD) before wiring `SpeechWorkerClient` into live dictation UI in Phase 5.
4. Approve starting **Phase 4** (Direct Google Sign-In & Shared Account/Subscription layer).
