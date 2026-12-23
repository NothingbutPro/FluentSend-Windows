# FluentSend Windows — Phase 0: Complete Read-Only Project Audit

> **Audit Mode:** Strictly READ-ONLY. No source files, docs, configs, dependencies, or Git state in `P:\Projects\FluentSendWindows` were modified.  
> **Audit Date:** 2026-12-23  
> **Verification Boundary:** All findings below are classified from direct source inspection in `P:\Projects\FluentSendWindows` (plus read-only inspection of the linked benchmark worktree `C:\Users\Parag\.codex\worktrees\voxora-speech-bench\FluentSendWindows`). Builds and automated tests were **not** re-executed during this audit to avoid generating `bin/`/`obj/` artifacts; prior QA results are explicitly tagged as *reported in repository documentation*.

---

## 1. Executive Summary

FluentSend Windows (`0.1.2`) is a clean, security-conscious **C# / WPF / .NET 10** desktop client with strong foundational engineering in session management, fail-closed UI Automation safety, clipboard preservation, DPAPI credential protection, and background tray operation. It is **~55% complete** against the commercial-grade target architecture (weighted rubric in Section 15), and significantly further along (~70–75%) as a QR-paired AI rewrite companion.

However, **four P0 gaps** block commercial launch under the target architecture:

1. **No production-ready local CPU speech recognition engine** (and the cloud STT endpoint failed live accuracy QA on its sole recorded take; an isolated `sherpa-onnx` prototype exists only in a separate git worktree).
2. **No direct Google Sign-In or onboarding flow** (only Android QR pairing exists today; no OAuth/PKCE, no profile/email identity display, no sign-out).
3. **No subscription/billing sync or commercial usage model** (only a nullable `quota_remaining` integer is tracked; STT hard-rejects responses where `charged != false`).
4. **Unsigned, x64-only QA installer with no auto-updater, no Python/ONNX packaging, and no code signing.**

**Strategic Recommendation:** **Incrementally re-architect the existing repository** in a dedicated branch — do **not** rewrite from scratch. `FluentSend.Core` and the Win32/tray/placement/credential/safety services are production-quality building blocks worth keeping and refactoring cleanly into a C# + Python monorepo.

---

## 2. Repository and Architecture Overview

| Property | Verified Value |
| --- | --- |
| **Repository Location** | `P:\Projects\FluentSendWindows` (linked secondary worktree: `C:\Users\Parag\.codex\worktrees\voxora-speech-bench\FluentSendWindows`) |
| **Origin Remote** | `https://github.com/NothingbutPro/FluentSend-Windows.git` |
| **Current Branch / HEAD** | `dev_fluentwin_v2_voice` @ `79c48a2` (`logo updated`) |
| **Git Status** | Clean (no uncommitted or untracked changes) |
| **Other Branches** | `main` (`a9b8944`), `foundation` (`37b0551`), `codex/windows-next` (`4410264`), `investigate/stt-accuracy` (`79c48a2`), `+ codex/voxora-speech-bench` (`45d1b3c` in separate worktree) |
| **Solution Format** | [FluentSend.Windows.slnx](file:///P:/Projects/FluentSendWindows/FluentSend.Windows.slnx) (4 projects: `FluentSend.Core`, `FluentSend.Desktop`, `FluentSend.Core.Tests`, `FluentSend.Desktop.SmokeTests`) |
| **SDK / Target Framework** | .NET SDK `10.0.403` ([global.json](file:///P:/Projects/FluentSendWindows/global.json)); `net10.0` (Core & Core.Tests), `net10.0-windows` (Desktop & SmokeTests). SDK is **not** on system `PATH`; located at `%LOCALAPPDATA%\FluentSendBuildTools\dotnet\sdk\10.0.403`. |
| **Build Config** | [Directory.Build.props](file:///P:/Projects/FluentSendWindows/Directory.Build.props): `Nullable=enable`, `ImplicitUsings=enable`, `TreatWarningsAsErrors=true`, `Deterministic=true`. Version `0.1.2` in [FluentSend.Desktop.csproj](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/FluentSend.Desktop.csproj#L10) (`app.manifest` still states `0.1.0.0`). |
| **NuGet Dependencies** | Production: `QRCoder 1.7.0`, `NAudio.Wasapi 2.2.1` ([FluentSend.Desktop.csproj](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/FluentSend.Desktop.csproj#L15-L16)). Tests: `Microsoft.NET.Test.Sdk 17.14.1`, `xunit 2.9.3`, `xunit.runner.visualstudio 3.1.1` ([FluentSend.Core.Tests.csproj](file:///P:/Projects/FluentSendWindows/tests/FluentSend.Core.Tests/FluentSend.Core.Tests.csproj#L8-L10)). `FluentSend.Core` has **zero** external packages. |
| **Build / Packaging Scripts** | [scripts/build.ps1](file:///P:/Projects/FluentSendWindows/scripts/build.ps1) (Release build, xUnit, WPF smoke tests + screenshots, self-contained `win-x64` output), [scripts/create_report.py](file:///P:/Projects/FluentSendWindows/scripts/create_report.py) (ReportLab PDF generator), [installer/FluentSend-Windows-Test.iss](file:///P:/Projects/FluentSendWindows/installer/FluentSend-Windows-Test.iss) (Inno Setup 7). |
| **Architecture Pattern** | Layered Core / Desktop separation with manual constructor injection in `App.xaml.cs`. Partial MVVM (`RewriteViewModel` and `VoiceSession` implement `INotifyPropertyChanged`), but `MainWindow.xaml.cs` (681 lines) acts as a monolithic controller/code-behind for navigation, pairing, hotkeys, tray, and window lifecycle. |
| **Tests (in source)** | 70 `[Fact]`/`[Theory]` attributes across 7 files in `tests/FluentSend.Core.Tests/`; 114 `Check(` assertions across 4 files in `tests/FluentSend.Desktop.SmokeTests/`. *(Docs report 98 core test cases and 147 WPF checks passed at commit `0de7ce3`; not re-run here.)* |
| **Documentation & TODOs** | Extensive docs in `docs/` (`VOXORA_WINDOWS_CURRENT_STATE.md`, `VOXORA_WINDOWS_CODEX_HANDOFF_2026-11-07.md`, `SELECTION-INTEGRATION.md`, `VERIFICATION.md`, `HANDOFF.md`, `FluentSend_Windows_Implementation_Report.md`, `docs/superpowers/`). **Note:** several docs are stale (still cite `D:\Projects\FluentSend_Windows`, mock-only status, or `codex/windows-next`). Zero `TODO`/`FIXME`/`HACK` comments found in `src/`. |
| **Recent Commit Note** | Commit `79c48a2` added `docs/FluentSend-App-Icon.ico` (verified SHA-256 identical to `src/FluentSend.Desktop/Assets/FluentSend-App-Icon.ico`: `426A705CD59FE1672F18F8369D113D60354CC4E577628CE0D0C34829E76A16A3`). |

### Repository Tree (Non-Artifact Source)

```text
FluentSendWindows/
├── Directory.Build.props, FluentSend.Windows.slnx, global.json, NuGet.Config, README.md
├── docs/                              # State, handoffs, specs, plans, implementation report, icon copy
├── installer/FluentSend-Windows-Test.iss
├── scripts/build.ps1, create_report.py
├── src/
│   ├── FluentSend.Core/               # Pure .NET 10 library (0 NuGet deps)
│   │   ├── Authentication/            # WindowsSessionClient.cs, .Transcription.cs
│   │   ├── Configuration/             # BackendSettings.cs
│   │   ├── Presentation/              # RewriteViewModel.cs
│   │   ├── Rewrite/                   # RewriteContracts.cs, MockRewriteService.cs
│   │   ├── Selection/                 # SelectionContracts.cs (unused DisabledSelectionBridge + policy)
│   │   └── Voice/                     # VoiceContracts.cs, VoiceSession.cs, VoiceAccuracy.cs, VoiceWaveform.cs
│   └── FluentSend.Desktop/            # WPF net10.0-windows host
│       ├── Assets/                    # FluentSend-App-Icon.ico (74.6 KB), FluentSend-Logo.png (45.8 KB)
│       ├── Services/                  # 15 Win32/OS/tray/capture/clipboard/credential/placement services
│       ├── Themes/Theme.xaml          # Centralized dark design system (442 lines)
│       └── App.xaml*, MainWindow.xaml*, QuickRewriteWindow.xaml*, RestingBar.xaml*,
│           VoiceCapturePanel.xaml*, VoiceDictationWindow.xaml*, VoiceAccuracyPanel.xaml*
└── tests/
    ├── FluentSend.Core.Tests/         # xUnit unit tests (7 files)
    └── FluentSend.Desktop.SmokeTests/ # In-process WPF integration & screenshot runner (4 files)
```

*(Separate worktree `codex/voxora-speech-bench` adds `experiments/Voxora.SpeechBenchmark/` — 10 files using `org.k2fsa.sherpa.onnx 2.0.1` + Nemotron 3.5 streaming 0.6B INT8 + `summarize.py` / `compare_whisper.py`.)*

---

## 3. Feature Completion Matrix

> **Legend:** **IV** = Implemented & verified (by prior QA docs + source match), **IU** = Implemented but unverified end-to-end, **PI** = Partially implemented, **PM** = Placeholder/mock, **NI** = Not implemented, **BR** = Broken. *(No runtime tests were re-executed during this read-only audit.)*

| Feature | Status | Evidence (Files & Lines) | Notes |
| --- | --- | --- | --- |
| **Splash screen** | **NI** | [App.xaml.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/App.xaml.cs#L79-L88) | Launches `MainWindow` directly or `StartInTray()`. No splash window. |
| **Login & onboarding** | **PI** | [MainWindow.xaml](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/MainWindow.xaml#L427-L454), [WindowsSessionClient.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.cs#L78-L192) | QR device pairing implemented; **no direct Google Sign-In** and **no first-run onboarding wizard**. |
| **Dashboard (Home & Rewrite)** | **IU** | [MainWindow.xaml](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/MainWindow.xaml#L143-L376), [MainWindow.xaml.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/MainWindow.xaml.cs#L120) | 5-page rail navigation. Default landing page is `RewritePage` (not `HomePage`). Prior docs report dashboard visually verified. |
| **Settings** | **PI** | [MainWindow.xaml](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/MainWindow.xaml#L457-L527), [ConfigurationLoader.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/ConfigurationLoader.cs#L9-L64) | Tray, resting bar dock, startup, pause shortcuts, mock toggles, backend URL display. Missing: in-app shortcut rebinding, mic picker, theme toggle, language/model prefs, `appsettings.json` editor. |
| **Themes** | **PI** | [Theme.xaml](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Themes/Theme.xaml#L1-L442), [App.xaml](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/App.xaml#L6) | Single dark navy/indigo/cyan theme. No light/system theme, high-contrast dictionary, or runtime theme switcher. |
| **Floating overlay** | **IU** | [RestingBar.xaml](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/RestingBar.xaml), [VoiceDictationWindow.xaml](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/VoiceDictationWindow.xaml), [QuickRewriteWindow.xaml](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/QuickRewriteWindow.xaml), [FloatingVoiceBarPlacement.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/FloatingVoiceBarPlacement.cs) | Compact no-activate resting & active dictation bars with waveform, timer, monitor-aware docking/dragging, plus Quick Rewrite popup. Cross-monitor/mixed-DPI drag unverified physically per [VOXORA_WINDOWS_CURRENT_STATE.md](file:///P:/Projects/FluentSendWindows/docs/VOXORA_WINDOWS_CURRENT_STATE.md#L48). |
| **Microphone capture** | **PI** | [WindowsMicrophoneCapture.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/WindowsMicrophoneCapture.cs#L9-L116) | WASAPI shared mode, 16 kHz / 16-bit / mono PCM, 20 ms poll, 30 s cap, zeroed on dispose. No input device selector, no VAD, no streaming pipeline, no silence/gain check. |
| **Speech-to-text** | **BR / PI** | [WindowsSessionClient.Transcription.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.Transcription.cs#L25-L91), [VOXORA_WINDOWS_CURRENT_STATE.md](file:///P:/Projects/FluentSendWindows/docs/VOXORA_WINDOWS_CURRENT_STATE.md#L46) | Cloud WAV upload wired (`/api/v1/voice/transcribe`), **no local CPU engine in main solution**. Prior live QA **failed accuracy** (hallucinated/omitted words on sole Notepad take). Requires `charged == false`. |
| **Global keyboard shortcuts** | **IU** | [GlobalSelectionShortcut.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/GlobalSelectionShortcut.cs), [SelectionShortcut.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/SelectionShortcut.cs), [MainWindow.xaml.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/MainWindow.xaml.cs#L631-L639) | Win32 `RegisterHotKey` with `MOD_NOREPEAT`, fallback (`Ctrl+Shift+F2`) for rewrite, pause/resume. Config-only (`appsettings.json`), hardcoded labels in `HomePage`, missing collision check on voice status text. |
| **System tray** | **IU** | [SystemTrayManager.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/SystemTrayManager.cs#L11-L267), [MainWindow.xaml.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/MainWindow.xaml.cs#L619-L669) | Native `Shell_NotifyIconW`, `TaskbarCreated` recovery, context menu, pause toggle, graceful drain on Quit. Prior QA reported PASS. |
| **Background operation** | **IU** | [App.xaml.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/App.xaml.cs#L16-L88), [BackgroundPreferences.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/BackgroundPreferences.cs), [WindowsStartupService.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/WindowsStartupService.cs) | Single-instance mutex, wake event, `--background`/`--tray`, HKCU Run startup (opt-in), minimize/close-to-tray. Missing `PowerModes.Suspend` handling and `StartupApproved` read check. |
| **System-wide text insertion** | **PI** | [WindowsSelectionCapture.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/WindowsSelectionCapture.cs#L106-L469), [ClipboardPaste.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/ClipboardPaste.cs#L10-L129) | Fail-closed UIA target verification + `SendInput` `Ctrl+V` with multi-format clipboard backup/restore and clipboard-history exclusion. Limited host allowlist (Notepad, Word, Chrome, Edge only); fails on unknown clipboard formats and elevated windows. |
| **AI rewriting** | **IU** | [WindowsSessionClient.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.cs#L194-L220), [MockRewriteService.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Rewrite/MockRewriteService.cs) | Authenticated `/api/v1/ai/rewrite` (`save_history: false`, 4,000-char limit) + deterministic offline mock mode (10,000-char limit). `Polish` exists on dashboard voice panel only (missing on floating dictation bar). |
| **Translation** | **PI** | [WindowsSessionClient.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.cs#L206-L211), [QuickRewriteWindow.xaml](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/QuickRewriteWindow.xaml#L100-L104), [RewriteViewModel.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Presentation/RewriteViewModel.cs#L31-L42) | Wired in backend payload (`output_language`, `language_mode: "translate"`) and exposed in `QuickRewriteWindow`, **but missing from main `RewritePage`** ([MainWindow.xaml](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/MainWindow.xaml#L309-L316)). Mock just prepends `[Language]`. |
| **Tone selection** | **IU** | [RewriteContracts.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Rewrite/RewriteContracts.cs#L3), [MainWindow.xaml](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/MainWindow.xaml#L256-L286) | 4 working tones: `Neutral` (`fix_grammar`), `Professional`, `Friendly` (`casual`), `Concise` (`shorten`). **UI mismatch:** `HomePage` cards show 5 names including `Polite` and `Direct` (not in enum). |
| **Account management** | **PI** | [MainWindow.xaml](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/MainWindow.xaml#L427-L454), [WindowsSessionClient.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.cs#L356-L391) | QR pair, session check, server revocation handling. Missing: user email/name/avatar, manual Sign out / Unpair button, linked device list/revocation. |
| **Subscription & usage quota** | **PI** | [WindowsSessionClient.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.cs#L63), [MainWindow.xaml.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/MainWindow.xaml.cs#L261-L262) | Stores only nullable `SharedCreditsRemaining` from `quota_remaining` / `cloud_remaining`. No plan/tier, renewal date, billing link, or voice-minute quota. |
| **Installer & auto-updates** | **PI** | [FluentSend-Windows-Test.iss](file:///P:/Projects/FluentSendWindows/installer/FluentSend-Windows-Test.iss#L1-L145) | Inno Setup 7 builds unsigned x64 QA setup (`FluentSend-Windows-Test-Setup.exe`) preserving legacy `AppId=Voxora.Windows.Test`, settings, and DPAPI session. **No code signing, no ARM64, no auto-updater.** |

---

## 4. UI and Design Assessment

### Existing XAML Surfaces & Assets

- **Windows (4):** `MainWindow.xaml` (531 lines), `QuickRewriteWindow.xaml` (151 lines), `VoiceDictationWindow.xaml` (77 lines), `RestingBar.xaml` (22 lines).
- **UserControls (2):** `VoiceCapturePanel.xaml` (57 lines), `VoiceAccuracyPanel.xaml` (31 lines — dev-only WER & critical-term checker).
- **Central Theme:** [Theme.xaml](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Themes/Theme.xaml) (442 lines) defines semantic colors, brushes, Android-matched gradients (`PrimaryButtonGradient`, `BrandGradient`, `ListeningGradient`, `ProcessingGradient`), typography styles, and custom templates for `Button`, `NavButton`, `TextBox`, `ComboBox`, `ScrollBar`, `ProgressBar`, `ContextMenu`, `MenuItem`, `Separator`, plus legacy compatibility brush keys (`Background`, `Surface`, etc.).
- **Brand Assets:** `Assets/FluentSend-App-Icon.ico` (74.6 KB) and `Assets/FluentSend-Logo.png` (45.8 KB). Vector icons are inline `<Path>` geometries inside XAML.
- **Typography:** `Segoe UI Variable, Segoe UI, sans-serif` (system fonts; no bundled custom font files); `Consolas` for the dictation timer.
- **Animations:** **None.** Zero `Storyboard`, `DoubleAnimation`, `ColorAnimation`, `VisualState`, or easing functions anywhere in XAML. Motion is limited to indeterminate `ProgressBar` and imperative `Rectangle.Height` updates on the 24-bar waveform via a 40 ms `DispatcherTimer` ([VoiceDictationWindow.xaml.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/VoiceDictationWindow.xaml.cs#L23-L227)).

### Key Design Findings

- **Functional vs. Static/Mock:** `RewritePage`, `VoicePage`, `PairPage`, `Settings`, `QuickRewriteWindow`, `VoiceDictationWindow`, and `RestingBar` are wired to real ViewModels/services. `HomePage` cards and tone chips are **static promotional copy** (including hardcoded `Ctrl+Shift+F2` on [MainWindow.xaml](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/MainWindow.xaml#L181) and [L242](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/MainWindow.xaml#L242) contradicting `appsettings.json`'s `Ctrl+Shift+Space`, and 5 tone cards vs. 4 real tones).
- **Design System Centralization:** Partially centralized. `Theme.xaml` is a strong token foundation, **but 48 hardcoded hex color values exist outside `Theme.xaml`** (mostly in `MainWindow.xaml` and `QuickRewriteWindow.xaml`), which will block clean light/system theming until replaced with semantic keys.
- **Legacy Branding Leak:** [QuickRewriteWindow.xaml](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/QuickRewriteWindow.xaml#L9-L26) uses an inline `DrawingImage` drawing a **`V` monogram** (legacy Voxora icon) instead of `Assets/FluentSend-App-Icon.ico`.
- **Reusable Components:** `Theme.xaml`, brand assets, `VoiceDictationWindow`, `RestingBar`, `VoiceCapturePanel`, `VoiceAccuracyPanel`, and `QuickRewriteWindow` layout are all cleanly reusable.

---

## 5. Authentication and Backend Assessment

### API Surface & Configuration

- **Default Backend URL:** `https://fluentsend-backend.onrender.com` in [appsettings.json](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/appsettings.json#L2), embedded as resource default (`FluentSend.DefaultAppSettings.json`) and overridable by `appsettings.json` beside the executable or env var `FLUENTSEND_DEV_BACKEND_URL`.
- **URL Validation:** [BackendSettings.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Configuration/BackendSettings.cs#L20-L25) enforces HTTPS (or HTTP loopback only), rejecting userinfo, query strings, and fragments.
- **HTTP Client Hardening:** [App.xaml.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/App.xaml.cs#L58-L63) disables redirects (`AllowAutoRedirect = false`), disables cookies (`UseCookies = false`), caps response buffer at 1 MB, and applies a 30 s timeout. No hardcoded API keys or client secrets exist in `src/`.

| Endpoint | Method | Purpose | File Reference |
| --- | --- | --- | --- |
| `/api/v1/pairing/sessions` | `POST` | Start QR pairing (`platform: "windows"`, `device_name`) | [WindowsSessionClient.cs:87](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.cs#L87) |
| `/api/v1/pairing/sessions/{id}` | `GET` | Poll approval with `X-Pairing-Secret` | [WindowsSessionClient.cs:134](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.cs#L134) |
| `/api/v1/pairing/sessions/{id}/exchange` | `POST` | Exchange approved session for tokens | [WindowsSessionClient.cs:178](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.cs#L178) |
| `/api/v1/auth/refresh-session` | `POST` | Rotate refresh credential & mint access token | [WindowsSessionClient.cs:361](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.cs#L361) |
| `/api/v1/usage/me` | `GET` | Verify device identity & fetch `quota_remaining` | [WindowsSessionClient.cs:333](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.cs#L333) |
| `/api/v1/ai/rewrite` | `POST` | Rewrite & optional translate (`save_history: false`) | [WindowsSessionClient.cs:214](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.cs#L214) |
| `/api/v1/voice/transcribe` | `POST` | Multipart WAV upload (`audio`, `language`, `client_request_id`) | [WindowsSessionClient.Transcription.cs:49](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.Transcription.cs#L49) |

### Key Backend & Auth Findings

- **Direct Google Sign-In:** **Not implemented.** Authentication relies exclusively on Android QR pairing (`voxora://pair?v=1&pid=...&code=pa_...` — regex still locked to `voxora://` at [WindowsSessionClient.cs:92](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.cs#L92)).
- **Session & Credential Storage (Strong):** Refresh credentials are stored per backend origin under `%LOCALAPPDATA%\FluentSend\Sessions\{SHA256(origin)}.bin` encrypted with **Windows DPAPI (`DataProtectionScope.CurrentUser`)**, protected by an exclusive `.lock` file stream, written atomically via `.new` + `Flush(true)` + `File.Move(overwrite: true)`, and plaintext bytes zeroed via `CryptographicOperations.ZeroMemory` ([WindowsCredentialStore.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/WindowsCredentialStore.cs#L15-L74)). Access tokens stay strictly in memory.
- **Rotation Safety (Strong):** `RefreshAsync` uses `CancellationToken.None` and saves the rotated credential **before** exposing the new access token, preventing lost credentials during mid-refresh cancellation.
- **Account Identity:** Only `DeviceId` (regex `\Awin-[0-9a-f]{32}\z` at [WindowsSessionClient.cs:395](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.cs#L395)) is known locally. No user ID, email, display name, or avatar is fetched or stored.
- **Subscription & Quota Sync:** No plan/tier/billing endpoints. Rewrite/transcription calls invoke `GET /api/v1/usage/me` first whenever the cached access token is valid ([WindowsSessionClient.cs:333](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.cs#L333)), adding an extra network round-trip to every user action.
- **AI Model Configuration (including Luna):** **None.** The Windows client sends no model identifier and contains zero references to `luna`, `qwen`, or provider selection. It only allowlists `stt_provider` response labels (`deepinfra`, `sarvam`, `openai`) at [WindowsSessionClient.Transcription.cs:55](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.Transcription.cs#L55).
- **Backend Changes Likely Required Later:**
  1. Direct Windows Google Sign-In endpoint (OAuth 2.0 loopback PKCE or device-code flow returning the same shared user account + Windows session tokens, alongside keeping QR pairing as fallback).
  2. Account/subscription summary endpoint (email, display name, plan/tier, rewrite credits, voice quota, renewal/entitlement status).
  3. Server-side `POST /api/v1/auth/logout` (explicit device sign-out/revocation from Windows).
  4. Optional `model` / routing support if **Luna** or user-selectable rewrite models are exposed.
  5. Relaxing/updating STT charging contract (`charged` flag) if commercial plans meter voice dictation.
  6. Updating QR payload scheme only if Android migrates off `voxora://pair`.

---

## 6. Windows System Integration Assessment

| Area | Status & Evidence | Limitations & Reliability Risks |
| --- | --- | --- |
| **Win32 APIs** | Direct P/Invoke (`user32.dll`, `shell32.dll`, `dwmapi.dll`) across 7 files (`RegisterHotKey`, `SendInput`, `Shell_NotifyIconW`, `GetMonitorInfoW`, `GetDpiForWindow`, `GetClipboardSequenceNumber`, `DwmSetWindowAttribute`, `ChangeWindowMessageFilterEx`). | Uses classic `[DllImport]` rather than `[LibraryImport]` (minor AOT/trimming readiness gap; no functional defect on .NET 10). |
| **Global Hotkeys** | `RegisterHotKey` with `MOD_NOREPEAT`, 2–3 modifiers required, F12 excluded ([SelectionShortcut.cs:26-64](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/SelectionShortcut.cs#L26-L64)). | Cannot use single-key / hold-to-talk modifiers (e.g., `Right Ctrl`, `Fn`, `CapsLock`, `Alt` double-tap) required by modern dictation apps — would need a low-level keyboard hook (`WH_KEYBOARD_LL`) or Raw Input. |
| **Active Window Detection** | `GetForegroundWindow()` + `GetWindowThreadProcessId()` + `GetAncestor(..., GA_ROOT)` + UIA `FocusedElement`. | Reliable for Win32/WPF/Chromium top-level windows; fails for UWP/sandboxed/hung processes without fallback. |
| **Focus Preservation** | `RestingBar` & `VoiceDictationWindow` use `ShowActivated="False"` + `WS_EX_NOACTIVATE` (on `RestingBar`) + `WM_MOUSEACTIVATE` → `MA_NOACTIVATE` ([RestingBar.xaml.cs:22-35](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/RestingBar.xaml.cs#L22-L35)). | `VoiceDictationWindow` does **not** set `WS_EX_NOACTIVATE` / `MA_NOACTIVATE` (clicking Stop/Transcribe can activate the bar), and polling `GetForegroundWindow()` every 40 ms cancels recording if focus shifts unexpectedly. |
| **Text Insertion** | MTA worker thread (900 ms timeout) revalidates HWND, PID, `RuntimeId`, `IsPassword`, `IsReadOnly`, `IsHidden`, and `TextPatternRange.Compare()`, then runs `ClipboardPaste.RunAsync` + `SendInput` `Ctrl+V` ([WindowsSelectionCapture.cs:323-379](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/WindowsSelectionCapture.cs#L323-L379)). | **High coverage gap:** `IsKnownDocumentHost` allowlists only `Notepad`, `WINWORD`, `chrome`, and `msedge` ([L450-L469](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/WindowsSelectionCapture.cs#L450-L469)). Apps like **VS Code, Firefox, Brave, Slack, Teams, Discord, Outlook (WebView2), Obsidian, and Terminal** fall back to Copy-only. Also `SendInput` `KEYEVENTF_UNICODE` / UIA `ValuePattern` alternatives do not exist yet, and paste timing (`40 ms` + `200 ms`) can race slow apps. |
| **Clipboard Handling** | Multi-format snapshot/restore (text, HTML, RTF, CSV, Bitmap/DIB, FileDrop, `MemoryStream`), `GetClipboardSequenceNumber` ownership check, and `ExcludeClipboardContentFromMonitorProcessing` ([ClipboardPaste.cs:27-129](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/ClipboardPaste.cs#L27-L129)). | Returns `null` (aborting paste) if **any** clipboard format is unrecognized (e.g., delayed-rendered Excel/Adobe objects). Good safety default, though it forces manual Copy in those cases. |
| **Microphone Permissions** | Catches `E_ACCESSDENIED` (`0x80070005`) and `ERROR_NOT_FOUND` (`0x80070490`) ([WindowsMicrophoneCapture.cs:11-58](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/WindowsMicrophoneCapture.cs#L11-L58)). | No link/button to open `ms-settings:privacy-microphone`, no pre-flight permission check before hotkey activation. |
| **Windows Audio Devices** | Hardcoded to `DataFlow.Capture, Role.Multimedia` default device; no `IMMNotificationClient` device-change handling. | Fails/stops silently if default mic disconnects (e.g., Bluetooth headset switching profiles). No user device selector. |
| **Startup Registration** | HKCU `Run` key `"FluentSend"` with `"--background"`, legacy `"Voxora"` migration in installer ([WindowsStartupService.cs](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/WindowsStartupService.cs)). | `IsStartupEnabled()` does **not** check `Explorer\StartupApproved\Run`, so disabling in Task Manager causes a stale checked state in Settings. |
| **Single-Instance** | Named Mutex `Local\VoxoraWindows_SingleInstance_Mutex` + `EventWaitHandle` `Local\FluentSendWindows_ShowDashboard` + legacy `Voxora_ShowApp_SingleInstance` broadcast ([App.xaml.cs:16-45](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/App.xaml.cs#L16-L45)). | Legacy mutex/message names retained intentionally for upgrade continuity with `AppId=Voxora.Windows.Test`. |
| **Sleep & Resume** | Subscribes to `SystemEvents.PowerModeChanged` for `PowerModes.Resume` → `VerifyAccount()` ([MainWindow.xaml.cs:271-274](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/MainWindow.xaml.cs#L271-L274)). | **Missing `PowerModes.Suspend`** — active mic capture and in-flight HTTP calls are not cleanly cancelled on sleep. Also only subscribes when `_session is not null`. |
| **Sensitive / Password Fields** | Checks `IsPasswordProperty`, `IsReadOnlyProperty`, `IsHiddenAttribute`, ancestry up to 32 levels; fails closed on `Mixed` or unknown ([WindowsSelectionCapture.cs:118-184, 421-448](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/WindowsSelectionCapture.cs#L118-L184)). | Strong. Note: custom-drawn password inputs that omit UIA `IsPassword` cannot be detected by any unprivileged desktop app. |
| **Elevated Applications (UIPI)** | `app.manifest` specifies `asInvoker`, `uiAccess="false"` ([app.manifest:5](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/app.manifest#L5)). | Correctly respects UIPI; cannot read from or inject into elevated apps (Task Manager, admin terminals, elevated VS Code). |
| **Windows 10 / 11 Compatibility** | `PerMonitorV2` DPI awareness, Win10/11 OS GUID in manifest, `DwmSetWindowAttribute(20)` dark titlebar with `DllNotFoundException`/`EntryPointNotFoundException` guards. | `Segoe UI Variable` falls back cleanly to `Segoe UI` on Windows 10. Minor: `DWMWA_USE_IMMERSIVE_DARK_MODE` is `20` on Win10 2004+ / Win11 (older Win10 1809–1909 used `19`). |
| **Intel / AMD / ARM64** | Self-contained `win-x64` only; installer has `ArchitecturesAllowed=x64compatible` ([FluentSend-Windows-Test.iss:32](file:///P:/Projects/FluentSendWindows/installer/FluentSend-Windows-Test.iss#L32)). | Works on Intel/AMD x64 (and ARM64 only via x64 emulation, with slower CPU ASR). No native `win-arm64` build or installer pipeline. |

---

## 7. Speech Recognition Readiness

### Existing Implementations

1. **Main Solution (`dev_fluentwin_v2_voice`):** Cloud-only WAV upload via `WindowsSessionClient.TranscribeAsync` (`/api/v1/voice/transcribe`), gated behind paired live mode. No local model, no VAD, no streaming, and live accuracy QA failed on the sole Notepad test take.
2. **Separate Benchmark Worktree (`codex/voxora-speech-bench`, commit `45d1b3c`):** Contains an isolated prototype (`experiments/Voxora.SpeechBenchmark/`) reusing `WindowsMicrophoneCapture.cs` with **`org.k2fsa.sherpa.onnx 2.0.1`** and the **NVIDIA Nemotron 3.5 streaming 0.6B INT8** ONNX export (~682 MB total: `encoder.int8.onnx` 657.6 MB, `decoder.int8.onnx` 15.0 MB, `joiner.int8.onnx` 9.5 MB, `tokens.txt` 131 KB), CPU provider, greedy search, 16 kHz / 80-dim fbank, streaming `OnlineStream`, plus Python scripts (`summarize.py`, `compare_whisper.py`). **Not integrated into the main solution.**

### Readiness Matrix

| Dimension | Current State | Assessment & Gap for Production |
| --- | --- | --- |
| **Audio capture architecture** | `IMicrophoneCapture` with `observePcm` callback (`ReadOnlySpan<byte>`). | **Good seam.** Can feed streaming ASR chunks without changing UI state logic; just needs lock-free ring buffer / `System.Threading.Channels` instead of fixed 30 s `byte[]`. |
| **Formats & sample rate** | 16 kHz, 16-bit signed PCM, mono (`VoiceClip.SampleRate = 16_000`). | Matches Whisper, Nemotron, Sherpa-ONNX, Silero VAD, and cloud STT directly. Missing software resampler fallback if driver rejects `AutoConvertPcm`. |
| **Streaming vs. recorded** | Batch-recorded (up to 30 s, `960 KB`), manual Stop → Transcribe (or `VoiceStopToTranscribe: true`). | Needs chunked streaming capture with partial transcript events and endpointing (no hard 30 s limit). |
| **Async & cancellation** | Good `CancellationToken` plumbing + `CryptographicOperations.ZeroMemory` on audio buffers. | Needs clean cancellation propagating into native/IPC inference worker. |
| **Voice activity detection (VAD)** | **Not implemented.** | Needed for auto-endpointing, noise rejection, avoiding hallucination on silence, and cutting CPU usage (e.g., Silero VAD ONNX ~2 MB). |
| **CPU-only inference** | Prototype only (separate worktree, `sherpa-onnx` CPU provider). | Realistic target on modern laptops using quantized INT8/INT4 ONNX (e.g., `sherpa-onnx`, `whisper.cpp`, or `faster-whisper`/`CTranslate2` INT8). Note: 657 MB encoder may be slow/heavy on 8 GB budget laptops — benchmark **multiple** smaller models (e.g., Whisper small/base/turbo INT8, Moonshine, SenseVoice, Nemotron) for English/Hindi/Hinglish latency & RAM. |
| **Optional GPU acceleration** | **Not implemented.** | Add opt-in DirectML (vendor-neutral AMD/Intel/NVIDIA on Windows) or CUDA EP as an optional execution provider — **never** a prerequisite. |
| **Multilingual (EN / HI / Hinglish)** | Enum defines `Auto`, `English`, `Hindi`, `Hinglish`. | Crucial differentiator: must benchmark code-switched Hinglish WER and Roman-vs-Devanagari script output locally. |
| **Local vs. cloud hybrid** | Cloud-only in main solution; local-only in benchmark worktree. | Design `ISpeechTranscriptionClient` (plus a new `IStreamingSpeechSession`) with pluggable `LocalEngine`, `CloudEngine`, and `HybridFallback` modes. |
| **Runtime packaging (no user Python/CUDA)** | Not implemented. | **Critical:** Do **not** ship raw Python + PyTorch to end users (multi-GB bloat, antivirus false positives, broken SSL/VC++ deps). Use Python for **research, training, evaluation, and ONNX/CT2 export**, and ship **either** (a) in-process/worker **C# + `sherpa-onnx` / ONNX Runtime** (smallest, fastest, zero Python runtime), **or** (b) a frozen minimal sidecar (`onnxruntime` + `numpy`, no PyTorch) only if a custom Python runtime is strictly required. |
| **Process isolation & IPC** | Not implemented. | Isolate heavy ASR inference in a dedicated worker executable (`FluentSend.SpeechWorker.exe`) over **Named Pipes** with length-prefixed JSON/MessagePack frames (so a native ONNX crash or OOM never kills the tray/UI, and memory can be unloaded when idle). |
| **Model storage & updates** | Prototype validates exact file byte sizes locally; no download/update system. | Store downloaded models in `%LOCALAPPDATA%\FluentSend\Models\<model-id>\<version>\` (separate from app installer, or optional bundle/first-run resumable download with SHA-256 verification and atomic swap). |

---

## 8. Security and Performance Risks (with Severity)

| ID | Severity | Category | Issue & Evidence |
| --- | --- | --- | --- |
| **R-01** | **P0** | Product / STT | **No reliable production STT engine.** Cloud STT failed live accuracy QA on its single recorded take ([VOXORA_WINDOWS_CURRENT_STATE.md:46](file:///P:/Projects/FluentSendWindows/docs/VOXORA_WINDOWS_CURRENT_STATE.md#L46)); local CPU engine is not in the main solution. |
| **R-02** | **P0** | Auth | **No direct Google Sign-In / account onboarding.** Windows users cannot sign in without an Android device scanning a `voxora://pair` QR code ([WindowsSessionClient.cs:78-192](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.cs#L78-L192)). |
| **R-03** | **P0** | Billing / Contract | **STT hard-rejects charged responses (`result.Charged != false`)** ([WindowsSessionClient.Transcription.cs:51](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.Transcription.cs#L51)) and no subscription/tier/voice-quota sync exists. |
| **R-04** | **P0** | Distribution | **Unsigned executable & installer, no auto-updater, no model packaging.** SmartScreen will warn/block commercial users; updates require manual reinstall ([FluentSend-Windows-Test.iss](file:///P:/Projects/FluentSendWindows/installer/FluentSend-Windows-Test.iss)). |
| **R-05** | **P1** | Compatibility | **Narrow system-wide insertion host allowlist.** Only Notepad, Word, Chrome, and Edge `Document` controls are accepted ([WindowsSelectionCapture.cs:450-469](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/Services/WindowsSelectionCapture.cs#L450-L469)). Modern editors/chat apps (VS Code, Firefox, Slack, Teams, Discord, Outlook, Obsidian) degrade to Copy-only. |
| **R-06** | **P1** | Performance | **Extra `GET /api/v1/usage/me` round-trip on every rewrite/transcription** ([WindowsSessionClient.cs:329-336](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.cs#L329-L336)). Doubles network latency on every user invocation and compounds Render cold-start latency. |
| **R-07** | **P1** | Architecture | **Monolithic `MainWindow.xaml.cs` (681 lines) & missing DI container / ViewModels.** Tight coupling makes adding Google Sign-In, subscription UI, settings, local ASR, and streaming dictation error-prone and hard to unit test. |
| **R-08** | **P1** | Concurrency | **Single `_operationGate` serializes all live API requests** ([WindowsSessionClient.cs:52, 256](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Authentication/WindowsSessionClient.cs#L52)). An active rewrite blocks transcription (and vice versa). `WindowsSessionClient` also holds two `SemaphoreSlim` instances without implementing `IDisposable`. |
| **R-09** | **P1** | Windows Power | **No `PowerModes.Suspend` handling** ([MainWindow.xaml.cs:271-274](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/MainWindow.xaml.cs#L271-L274)). Sleep during recording or API calls risks stuck WASAPI handles or orphaned tasks. |
| **R-10** | **P2** | Security | **`ChangeWindowMessageFilterEx` allows `Voxora_ShowApp_SingleInstance` from lower-integrity processes** ([MainWindow.xaml.cs:644](file:///P:/Projects/FluentSendWindows/src/FluentSend.Desktop/MainWindow.xaml.cs#L644)). Minimal impact (only calls `RestoreFromTray()`), but unnecessary once legacy upgrade compatibility ends. |
| **R-11** | **P2** | Performance / UI | **Full-object `PropertyChanged(null)` broadcast** on every keystroke/state change in [RewriteViewModel.cs:209](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Presentation/RewriteViewModel.cs#L209) and [VoiceSession.cs:326](file:///P:/Projects/FluentSendWindows/src/FluentSend.Core/Voice/VoiceSession.cs#L326), causing unnecessary WPF binding refreshes. |
| **R-12** | **P2** | Functional Bugs | **UI/config mismatches:** (a) Translation missing on main `RewritePage`; (b) `HomePage` hardcodes `Ctrl+Shift+F2` vs `appsettings.json` `Ctrl+Shift+Space`; (c) `HomePage` lists 5 tones vs 4 real enum values; (d) `UpdateVoiceShortcutStatusText` omits `HasCollision`; (e) `QuickRewriteWindow` displays legacy `V` icon; (f) `WindowsStartupService.IsStartupEnabled()` ignores `StartupApproved\Run`; (g) `app.manifest` version `0.1.0.0` vs `.csproj` `0.1.2`. |
| **R-13** | **P2** | Diagnostics / Ops | **No structured logging/telemetry/crash reporting** (by design for privacy, which is great for zero-text-logging — but commercial apps still need opt-in/local redacted ring-buffer diagnostics for crashes, audio failures, and latency). |
| **R-14** | **P3** | UX / Consistency | `VoiceDictationWindow` lacks `Polish` action (present only on dashboard `VoiceCapturePanel`), lacks `WS_EX_NOACTIVATE`/`MA_NOACTIVATE`, and `MainWindow.xaml` has 48 hardcoded hex colors outside `Theme.xaml`. |
| **R-15** | **P3** | Packaging / Docs | Multiple stale docs referencing `D:\Projects\FluentSend_Windows` and mock-only state; `win-arm64` build target missing; `FluentSend.Windows.slnx` omits `Voxora.SpeechBenchmark`. |

### Positive Engineering & Security Practices Observed (Preserve)

- **Zero hardcoded secrets/API keys** in source; `RefreshCredential`, `PairingDisplay`, `SelectionCaptureResult`, and `VoiceTranscription` override `ToString()` to prevent accidental secret/text leaks.
- **Strong DPAPI credential storage** with atomic file writes, exclusive lock file, origin-scoped entropy, and `CryptographicOperations.ZeroMemory`.
- **Fail-closed UIA password/read-only/hidden checks** and multi-format clipboard backup with `ExcludeClipboardContentFromMonitorProcessing` and sequence-number ownership checks.
- **Clean `TreatWarningsAsErrors=true` + nullable-enabled C#** and zero NuGet bloat in `FluentSend.Core`.
- **Zero-text logging posture** and explicit `save_history: false` on live rewrites.

---

## 9. Prioritized Technical Debt

1. **P0 — Local Speech Pipeline & Worker Isolation:** Benchmark and integrate a quantized CPU-compatible streaming STT + VAD engine with process isolation (no user Python install required).
2. **P0 — Auth & Account Model:** Add direct Google Sign-In (keeping QR pairing as companion option), user profile state, explicit sign-out, and subscription/quota synchronization.
3. **P0 — Release Engineering:** Code signing (EV/OV or Azure Trusted Signing), reproducible CI build, version synchronization, auto-updater (e.g., Velopack or MSIX App Installer), and model downloader with SHA-256 verification.
4. **P1 — DI & MVVM Decomposition:** Introduce `Microsoft.Extensions.DependencyInjection` and split `MainWindow.xaml.cs` into cohesive ViewModels (`MainShellViewModel`, `HomeViewModel`, `RewriteViewModel`, `VoiceViewModel`, `AccountViewModel`, `SettingsViewModel`) and services (`IHotkeyService`, `ITrayService`, `IDictationCoordinator`, `IOverlayService`).
5. **P1 — Text Insertion & Focus Reliability:** Broaden verified target support (VS Code, Firefox, Brave, Slack, Teams, Discord, Outlook, Obsidian), add configurable safe insertion modes (UIA-verified paste, optional explicit fallback paste, Copy-only), and harden `VoiceDictationWindow` no-activate behavior.
6. **P1 — HTTP & Session Performance:** Remove redundant `/api/v1/usage/me` preflight call on every rewrite/transcribe (cache quota with TTL/event refresh); decouple `_operationGate` so rewrite and transcription do not block each other; implement `IDisposable` on `WindowsSessionClient`.
7. **P1 — Audio Robustness:** Add microphone device enumeration/picker, `IMMNotificationClient` hot-plug handling, `PowerModes.Suspend` teardown, and streaming ring-buffer capture with VAD.
8. **P2 — UI Bug Fixes & Design Token Cleanup:** Add Translation to `RewritePage`, align tones/shortcut copy on `HomePage`, replace legacy `V` icon on `QuickRewriteWindow`, fix `StartupApproved` check and voice collision status, extract 48 hardcoded hex colors into `Theme.xaml` (enabling Light/System themes).
9. **P2 — Redacted Local Diagnostics & Crash Handling:** Add global unhandled exception handlers + privacy-safe rotating local diagnostic log (zero transcript/draft/token content).
10. **P3 — Repo Hygiene:** Reconcile stale docs, move `Voxora.SpeechBenchmark` concept into `speech/` research folder, replace legacy `Voxora` strings only via planned migration after user approval, and update `app.manifest` version dynamically.

---

## 10. Reuse vs. Rebuild Matrix

| Component | Classification | Rationale |
| --- | --- | --- |
| `src/FluentSend.Core/Configuration/BackendSettings.cs` | **Retain unchanged** | Clean, well-tested, strict HTTPS/loopback validation. |
| `src/FluentSend.Core/Voice/VoiceWaveform.cs` | **Retain unchanged** | Thread-safe ring buffer, zero-allocation peak calculation. |
| `src/FluentSend.Core/Voice/VoiceAccuracy.cs` | **Retain unchanged** | Well-tested Unicode-aware WER & critical-term analyzer. |
| `src/FluentSend.Core/Rewrite/RewriteContracts.cs`, `MockRewriteService.cs` | **Retain unchanged** | Useful contracts and offline QA mock; extend enum only if backend adds tones (`Polite`/`Direct`). |
| `src/FluentSend.Desktop/Assets/*` | **Retain unchanged** | Official branding assets (remove duplicate in `docs/` only with approval). |
| `src/FluentSend.Desktop/Services/WindowsCredentialStore.cs` | **Retain with minor improvements** | Excellent DPAPI/atomic/locked design; add optional multi-entry support if needed for account metadata cache. |
| `src/FluentSend.Desktop/Services/ClipboardPaste.cs` | **Retain with minor improvements** | Solid multi-format backup & history exclusion; tune paste timing and document unsupported delayed OLE formats. |
| `src/FluentSend.Desktop/Services/FloatingVoiceBarPlacement.cs` & `Location.cs` | **Retain with minor improvements** | Solid multi-monitor/DPI/dock persistence; add unit tests around negative coordinates. |
| `src/FluentSend.Desktop/Services/DashboardWindowBounds.cs` | **Retain unchanged** | Clean work-area clamping. |
| `src/FluentSend.Desktop/Services/SystemTrayManager.cs` | **Retain with minor improvements** | Reliable native tray; fix `onTogglePauseShortcuts` when rewrite hotkey is null. |
| `src/FluentSend.Desktop/Services/WindowsStartupService.cs` | **Retain with minor improvements** | Add `StartupApproved\Run` inspection so UI reflects Task Manager overrides. |
| `src/FluentSend.Desktop/Services/GlobalSelectionShortcut.cs` & `SelectionShortcut.cs` | **Retain with minor improvements** | Keep `RegisterHotKey` for chords; supplement with optional `WH_KEYBOARD_LL` adapter for hold-to-talk single/modifier keys. |
| `src/FluentSend.Desktop/Services/BackgroundPreferences.cs` & `ConfigurationLoader.cs` | **Refactor** | Migrate to unified JSON user settings store in `%LOCALAPPDATA%\FluentSend\settings.json` (with registry migration) for mic device, theme, model, hotkeys, and onboarding flags. |
| `src/FluentSend.Desktop/Themes/Theme.xaml` | **Retain with minor improvements** | Strong base; move 48 hardcoded colors into semantic tokens and add optional Light/High-Contrast theme dictionaries. |
| `src/FluentSend.Desktop/Services/WindowsSelectionCapture.cs` | **Refactor** | Keep strict safety policy & MTA timeout worker; expand host recognition, add caret/insertion adapter abstraction, and support safe `InsertAtCaret` strategies. |
| `src/FluentSend.Desktop/Services/WindowsMicrophoneCapture.cs` | **Refactor** | Keep WASAPI foundation; add device selection, hot-plug recovery, software resampling fallback, and `Channel<ReadOnlyMemory<byte>>` streaming without 30 s cap. |
| `src/FluentSend.Core/Authentication/WindowsSessionClient*.cs` | **Refactor** | Split into cohesive `AuthClient`, `PairingClient`, `AccountClient`, `RewriteClient`, `CloudSttClient`; remove per-call `/usage/me` round-trip; add Google Sign-In, sign-out, subscription sync, and configurable STT billing flag. |
| `src/FluentSend.Core/Presentation/RewriteViewModel.cs` & `VoiceSession.cs` | **Refactor** | Replace `PropertyChanged(null)` with targeted notifications; integrate streaming partial transcripts, VAD states, and `Polish` on floating bar. |
| `src/FluentSend.Desktop/MainWindow.xaml.cs` | **Refactor** | Extract monolithic code-behind into DI-wired ViewModels and coordinator services; preserve XAML design & automation IDs. |
| `src/FluentSend.Desktop/QuickRewriteWindow.xaml` (lines 9–26) | **Replace** | Replace legacy inline `V` DrawingImage with `Assets/FluentSend-App-Icon.ico`. |
| `src/FluentSend.Core/Selection/SelectionContracts.cs` (`DisabledSelectionBridge`) | **Remove only after approval** | Unused MVP stub (`SelectionSafetyPolicy` should be retained and unified with `WindowsSelectionCapture`). |
| `installer/FluentSend-Windows-Test.iss` | **Replace** | Upgrade to signed production installer (Inno Setup + Velopack auto-updater, or signed MSIX/Inno hybrid) supporting optional ARM64 and model directory preservation. |
| `docs/VOXORA_*`, `docs/HANDOFF.md`, `docs/VERIFICATION.md`, `docs/FluentSend-App-Icon.ico` | **Remove/archive only after approval** | Historical snapshots with stale paths; keep in `docs/archive/` after explicit approval. |
| Legacy `Voxora` identifiers (`AppId`, mutex, `voxora://`) | **Retain until coordinated migration** | Changing `AppId`/mutex breaks in-place upgrades; changing `voxora://` breaks Android pairing compatibility. |

### Incremental Re-Architecture vs. Rebuild Verdict

**Recommendation: Incrementally re-architect in the existing repository (on a new integration branch).**  
There is **no technical justification** for a greenfield rewrite:
- Zero broken fundamental framework choice (already C# / WPF / .NET 10, `Nullable`, `TreatWarningsAsErrors`).
- Security-critical code (`WindowsCredentialStore`, `ClipboardPaste`, `WindowsSelectionCapture`, `FloatingVoiceBarPlacement`, `VoiceAccuracy`, `SystemTrayManager`) is already thoroughly designed and heavily tested (70+ core test methods and 114+ WPF smoke checks).
- A rewrite would discard months of hard-won Win32/UIA/DPAPI/clipboard edge-case fixes and reintroduce regressions.

---

## 11. Recommended Future Monorepo Structure

```text
FluentSendWindows/
├── Directory.Build.props
├── FluentSend.Windows.slnx
├── global.json
├── NuGet.Config
├── src/
│   ├── FluentSend.Core/                 # Pure net10.0 domain, contracts, state machines, API DTOs
│   │   ├── Auth/                        # Google OAuth, QR pairing, session/refresh interfaces
│   │   ├── Account/                     # User profile, subscription, shared quota models
│   │   ├── Rewrite/                     # Rewrite/translate/tone/model contracts + mock
│   │   ├── Speech/                      # IStreamingSpeechEngine, IVadEngine, model manifest contracts
│   │   ├── Selection/                   # SelectionSafetyPolicy & insertion contracts
│   │   └── Settings/                    # Typed app settings model & validation
│   ├── FluentSend.Infrastructure/       # HTTP clients, DPAPI store, settings JSON, logging, updater
│   ├── FluentSend.Platform.Windows/     # Win32, hotkeys/hooks, UIA capture, insertion, clipboard, WASAPI, tray
│   ├── FluentSend.SpeechWorker/         # Isolated CPU-only ONNX/sherpa-onnx inference process (IPC over Named Pipes)
│   └── FluentSend.Desktop/              # Thin WPF shell, XAML views, ViewModels, Theme.xaml, Assets
├── speech/                              # Python workspace (research, training, evaluation, export ONLY)
│   ├── pyproject.toml                   # Managed via uv/venv; NOT bundled into installer
│   ├── benchmarks/                      # EN / HI / Hinglish WER, latency, RAM/CPU benchmarks (port from speech-bench)
│   ├── eval/                            # Corpus loaders & regression suites (no redistributed audio in Git)
│   ├── training/                        # Fine-tuning, LoRA/adaptation, Hinglish normalization experiments
│   ├── export/                          # ONNX / INT8 quantization scripts + manifest & SHA-256 generator
│   └── tests/                           # Python unit tests for preprocessing & export validation
├── tests/
│   ├── FluentSend.Core.Tests/
│   ├── FluentSend.Infrastructure.Tests/
│   ├── FluentSend.SpeechWorker.Tests/
│   └── FluentSend.Desktop.SmokeTests/
├── installer/                           # Signed Inno Setup + auto-updater packaging scripts
├── scripts/                             # build.ps1, publish.ps1, verify-models.ps1, ci/
└── docs/                                # Active architecture specs + docs/archive/ for historical handoffs
```

---

## 12. Proposed C# and Python Integration Architecture

The **critical design principle** is separating *development-time Python* from *runtime Windows execution* so end users **never** install Python, CUDA, or dev tools, and the installer stays compact, fast, and antivirus-friendly.

```mermaid
flowchart LR
    subgraph Dev["Development / CI (Python Workspace)"]
        PY["speech/ (PyTorch, fine-tuning, eval, Hinglish tuning)"]
        EXP["speech/export/ (ONNX INT8 + Silero VAD + manifest.json + SHA-256)"]
        PY --> EXP
    end

    EXP -->|"Published to CDN / Release Assets"| CDN["Model Distribution (versioned, signed manifest)"]

    subgraph App["End-User Windows PC (Single Signed Installer)"]
        UI["FluentSend.Desktop (WPF + MVVM + Tray + Overlay)"]
        PLAT["FluentSend.Platform.Windows (WASAPI 16kHz stream, Hotkeys, UIA, Paste)"]
        CORE["FluentSend.Core + Infrastructure (Auth, Quota, Rewrite, Hybrid Router)"]
        WORK["FluentSend.SpeechWorker.exe (Isolated Process: sherpa-onnx / ONNX Runtime CPU)"]
        MOD["%LOCALAPPDATA%\\FluentSend\\Models\\ (Downloaded & SHA-256 verified)"]
        API["FluentSend Backend (Auth, Subscriptions, Rewrite/Translate, Optional Cloud STT)"]

        UI <--> CORE
        UI <--> PLAT
        PLAT -->|"PCM16 20ms frames"| CORE
        CORE <-->|"Named Pipe (IPC: Audio chunks, Control, Partials, Final, Health)"| WORK
        WORK --> MOD
        CORE <-->|"HTTPS (Bearer + DPAPI refresh)"| API
    end

    CDN -->|"First-run / opt-in resumable download"| MOD
```

### Why This Architecture Wins

- **Zero Python runtime shipped to users** — `FluentSend.SpeechWorker.exe` runs `sherpa-onnx` / ONNX Runtime directly in native C++ bindings from C# (same proven runtime already tested in `codex/voxora-speech-bench`), cutting installer size dramatically compared to bundling Python. *(If a future custom model genuinely has no ONNX export, the exact same Named Pipe IPC contract lets us swap in a frozen minimal `onnxruntime`/`ctranslate2` sidecar without touching UI or Core.)*
- **Crash & memory isolation** — If the inference engine crashes, leaks memory, or times out, only `SpeechWorker.exe` restarts; the WPF tray app, hotkeys, and active session stay alive.
- **CPU-first, GPU-optional** — Default provider is quantized INT8 CPU (`num_threads` tuned to physical cores). DirectML/CUDA can be added later as an opt-in accelerator in the worker without changing the app.
- **Low-latency streaming** — `WASAPI` → lock-free channel → worker pipe → Silero VAD endpointing → partial transcripts in floating bar → final punctuation/optional cloud polish → verified target insertion.
- **Single-installer UX** — Base installer (~50–80 MB compressed) includes the signed WPF app, worker, and small VAD model; ASR model packs (e.g., Lite / Balanced / High Accuracy) are either bundled as an optional offline pack or downloaded cleanly on first run with resumable download + SHA-256 validation.

---

## 13. Phase-Wise Implementation Roadmap

| Phase | Goal | Key Deliverables | Exit Criteria |
| --- | --- | --- | --- |
| **Phase 1: Stabilization & Clean Foundation** | Fix quick P1/P2 bugs & establish DI/MVVM + monorepo layout | New branch; add `DI`, split `MainWindow.xaml.cs` into ViewModels; fix Translation on `RewritePage`, `HomePage` tones/shortcuts, legacy `V` icon, `StartupApproved`, `PowerModes.Suspend`; migrate settings JSON; extract hardcoded hex colors; add redacted local diagnostic log. | Existing tests green + new ViewModel/settings tests; zero behavioral regressions. |
| **Phase 2: Speech Research & Benchmarking (Python)** | Pick the best CPU-compatible EN/HI/Hinglish model | Integrate `speech/` workspace (porting `codex/voxora-speech-bench`); benchmark 3–5 INT8 streaming/chunked candidates (e.g., Nemotron 3.5, Whisper INT8/turbo, SenseVoice, Moonshine) + Silero VAD across target laptop CPUs (8/16 GB RAM); pick winner and freeze ONNX export + manifest format. | Documented WER (EN/HI/Hinglish), P50/P95 first-partial latency, finalization latency, RAM & CPU budget on ordinary laptops. |
| **Phase 3: Isolated Local Speech Engine (`SpeechWorker`)** | Ship end-to-end streaming local dictation in C# | Build `FluentSend.SpeechWorker.exe` + Named Pipe IPC + streaming `WASAPI` capture + mic device picker + hot-plug recovery + model downloader/verifier + hybrid router (local CPU + optional cloud STT fallback). | Crash-recovery test passes; live EN/HI/Hinglish Notepad/Chrome dictation meets target latency/WER with no Python installed. |
| **Phase 4: Direct Google Sign-In & Shared Subscriptions** | Unify Windows + Android account commercial experience | Direct Google OAuth 2.0 loopback PKCE sign-in (keeping QR pairing as secondary option), onboarding flow, profile/email UI, Sign-out/Unpair, subscription tier + shared quota sync, relaxed STT billing contract, remove redundant `/usage/me` preflight call, optional Luna/model config if supported by backend. | Fresh Windows user signs in with Google, sees same Android plan/credits, uses rewrite + voice seamlessly; revocation works end-to-end. |
| **Phase 5: System-Wide Dictation Polish & Compatibility** | Make dictation reliable across everyday Windows apps | Broaden verified insertion hosts (VS Code, Firefox, Brave, Slack, Teams, Discord, Outlook, Obsidian); optional `WH_KEYBOARD_LL` hold-to-talk trigger; `WS_EX_NOACTIVATE` on active dictation bar; floating-bar `Polish` action; Light/System/High-Contrast themes; full multi-monitor/mixed-DPI QA. | Compatibility matrix verified across top 10 Windows apps + Win10/11 + dual-monitor mixed DPI. |
| **Phase 6: Commercial Packaging & Release** | Production single-executable distribution | Code-signed installer (Inno Setup + Velopack auto-updater, or signed MSIX strategy), optional `win-arm64` build, privacy policy/consent & license notices (e.g., Apache 2.0 / OpenMDW 1.1), CI/CD build + automated release verification, staged rollout. | Clean-VM install (no SDK, no Python, no CUDA), SmartScreen clean, seamless auto-update from `N` to `N+1`. |

---

## 14. Critical Decisions Requiring Approval

1. **Speech Runtime Strategy:** Confirm whether production inference should use **C# `sherpa-onnx` / ONNX Runtime worker** (recommended: zero Python shipped, tiny footprint) vs. freezing a Python sidecar executable.
2. **Model Delivery in Installer:** Single installer with **first-run resumable model download** (~60 MB installer + ~150–680 MB model download) vs. **all-in-one bundled offline installer** (larger download, works offline immediately)?
3. **Auth & Pairing Coexistence:** Keep **QR pairing** alongside **Direct Google Sign-In** (recommended for transition & zero Android breakage), or deprecate QR pairing once Google Sign-In ships?
4. **Backend Coordination:** Approve scoping the companion backend API additions (`Google Sign-In for Windows`, `account/subscription summary`, `logout`, optional `Luna` model routing, `STT charging` contract) — as a separate backend phase?
5. **Installer & Auto-Updater Choice:** Signed **Inno Setup + Velopack** (matches existing per-user installer & preserves legacy `AppId=Voxora.Windows.Test` upgrade path) vs. **MSIX** (stronger Windows identity/updates, stricter virtualization/filesystem constraints)?
6. **Hardware Target:** Ship **`win-x64` first** and add **`win-arm64`** in Phase 6, or require native `win-arm64` from Phase 3?
7. **Legacy Worktree Handling:** Confirm how you want to incorporate or archive the existing `codex/voxora-speech-bench` worktree (`45d1b3c`) before Phase 2.
8. **Legacy Branding & Docs:** Approve keeping `AppId=Voxora.Windows.Test` / `voxora://` until coordinated Android+backend migration, and archiving stale `docs/VOXORA_*` docs into `docs/archive/`.

---

## 15. Estimated Completion Percentage & Methodology

### Method

Each of the 18 audited functional areas is assigned a commercial-product **weight** (summing to **100**) reflecting effort/risk toward the full target architecture (C# + WPF + local CPU speech + direct Google Sign-In + shared subscriptions + signed auto-updating installer). Each area is scored **0–100%** strictly from verified source evidence.

| Functional Area | Weight | Score | Weighted Contribution |
| --- | ---: | ---: | ---: |
| Splash screen | 2 | 0% | 0.00 |
| Login (Direct Google Sign-In) & onboarding | 8 | 20% | 1.60 |
| Dashboard (Home + Rewrite workspace) | 6 | 75% | 4.50 |
| Settings | 5 | 60% | 3.00 |
| Themes | 3 | 50% | 1.50 |
| Floating overlay | 8 | 80% | 6.40 |
| Microphone capture | 7 | 65% | 4.55 |
| Speech-to-text (local CPU + cloud target) | 12 | 35% | 4.20 |
| Global keyboard shortcuts | 5 | 80% | 4.00 |
| System tray | 4 | 90% | 3.60 |
| Background operation | 5 | 80% | 4.00 |
| System-wide text insertion | 9 | 55% | 4.95 |
| AI rewriting | 5 | 80% | 4.00 |
| Translation | 4 | 55% | 2.20 |
| Tone selection | 3 | 70% | 2.10 |
| Account management | 5 | 40% | 2.00 |
| Subscription & usage quota | 5 | 25% | 1.25 |
| Installer & automatic updates | 4 | 35% | 1.40 |
| **Total** | **100** | — | **55.25% (~55%)** |

> **Summary Estimate:** **~55% complete** toward the commercial-grade target product (**~70–75% complete** as a QR-paired rewrite companion MVP). Confidence: **High** (100% of `src/` files inspected).

---

## Read-Only Confirmation

- `git -C P:\Projects\FluentSendWindows status -s -b` confirmed `## dev_fluentwin_v2_voice` with **zero modifications, zero untracked files, and zero branch changes**.
- No dependencies were installed, no builds or tests were executed, no repository files were created/edited/deleted, no backend requests were made, and no secrets were printed.
