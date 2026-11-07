# Voxora Windows — Current State & Architecture Reference

**Date:** 2026-11-07  
**Branch:** `codex/windows-next`  
**Base Commit:** `48194d8`  
**Platform:** Windows 11 (x64) · .NET 10 (net10.0-windows) · WPF  
**Main Executable:** `artifacts/local-win-x64/FluentSend.exe` (brand: Voxora)

---

## 1. Architecture & Important Source Locations

The Windows application is structured into two core projects:

```
P:\Projects\FluentSendWindows\
├── src\
│   ├── FluentSend.Core\                    # Platform-agnostic core library (.NET 10)
│   │   ├── Authentication\
│   │   │   ├── WindowsSessionClient.cs     # Backend API client: pairing, refresh-token rotation, live STT, rewrite
│   │   │   └── WindowsCredentialStore.cs   # Windows DPAPI encryption for refresh credentials
│   │   ├── Rewrite\                        # AI rewrite models, tone/language contracts, safety limits
│   │   ├── Voice\                          # Voice contracts, session state machine, accuracy comparison
│   │   │   ├── VoiceContracts.cs           # VoiceClip (16kHz 16-bit PCM mono), VoiceTranscription, VoiceLanguage
│   │   │   ├── VoiceSession.cs             # State machine (Idle, Recording, Captured, Processing, Preview)
│   │   │   └── VoiceAccuracy.cs            # Development transcription accuracy & critical term scoring
│   │   └── Selection\                      # Text selection safety policies & limits
│   │
│   └── FluentSend.Desktop\                 # WPF Desktop client (.NET 10-windows)
│       ├── MainWindow.xaml / .cs           # 5-page dashboard (Home, Rewrite, Voice, Pair, Development), tray icon
│       ├── QuickRewriteWindow.xaml / .cs   # Compact floating rewrite assistant near selection
│       ├── VoiceDictationWindow.xaml / .cs # Compact floating voice dictation pill near active caret
│       ├── VoiceCapturePanel.xaml / .cs    # Reusable push-to-talk / tap-to-record voice control
│       ├── VoiceAccuracyPanel.xaml / .cs   # Developer accuracy evaluation panel
│       └── Services\
│           ├── WindowsMicrophoneCapture.cs # WASAPI 16kHz 16-bit mono audio capture (NAudio)
│           ├── WindowsSelectionCapture.cs  # Windows UI Automation text selection & caret detection
│           ├── GlobalSelectionShortcut.cs  # Win32 RegisterHotKey system-wide shortcut listener
│           ├── ClipboardPaste.cs           # Safe atomic paste with exclusion from history & clipboard restoration
│           └── ConfigurationLoader.cs      # User settings loader (shortcuts, backend URL, mock mode)
│
├── tests\
│   ├── FluentSend.Core.Tests\              # 71 xUnit unit tests (auth, DPAPI, voice session, accuracy)
│   └── FluentSend.Desktop.SmokeTests\      # 102 WPF native integration tests (UI binding, tray, selection, dictation)
│
└── docs\                                   # Architecture and agent handoff documentation
```

---

## 2. Completed Features

### UI & Presentation (Voxora Android Match)
- High-fidelity dark mode matching Voxora Android design tokens, gradients, typography, and corner radii.
- Responsive display scaling across standard and high-DPI Windows displays.
- 5-page dashboard navigation: Home, Rewrite, Voice, Account/Pairing, and Development Settings.
- System tray background operation, minimize-to-tray, single-instance enforcement via named mutex, and optional auto-start.

### Account Pairing & Security
- Android QR pairing with zero-padded 6-digit confirmation code comparison.
- DPAPI encryption (`DataProtectionScope.CurrentUser`) storing refresh credentials isolated by backend URL hash in `%LOCALAPPDATA%\FluentSend\Sessions\<SHA256>.bin`.
- Automatic refresh token rotation via `/api/v1/auth/refresh-session` on each access token renewal.
- Immediate local credential invalidation on revocation or expired session.

### Global Shortcuts & Floating Assistants
- **Quick Rewrite (`Ctrl+Shift+Space` by default, fallback `Ctrl+Shift+F2` on conflict)**:
  - Captures selected text via UI Automation across Notepad, Chrome, Edge, and standard edit controls.
  - Rejects protected/password fields (`IsPassword == true`).
  - Opens floating assistant near selection without triggering automatic backend requests.
  - Explicit Rewrite, Tone selection, Translation, Copy, and guarded in-place Replacement.
- **Voice Dictation (`Ctrl+Shift+F9` by default)**:
  - Invokes floating dictation pill near the active text caret.
  - Verifies caret via UI Automation (`TextPattern` collapsed range).
  - Degrades to `CopyOnly` when text is non-empty/selected to prevent destructive overwrite.
  - Rejects protected password fields (`SelectionCaptureStatus.Protected`).

### Voice Capture & Transcription (Phase 3C-4)
- Push-to-talk / tap-to-record audio capture using WASAPI shared mode (`WindowsMicrophoneCapture`).
- Strictly captures 16 kHz, 16-bit mono PCM audio in memory. Audio is discarded immediately on cancel or close.
- Zero background listening: microphone is NEVER accessed unless user explicitly initiates recording.
- Live backend speech transcription via authenticated `POST /api/v1/voice/transcribe`.
- Cloud transcription powered by DeepInfra Whisper Large v3 Turbo (`openai/whisper-large-v3-turbo`).
- Zero credit charge: speech-to-text transcription returns `charged: false` and does NOT consume user rewrite credits.
- Caret text insertion with temporary exclusion from Windows Clipboard History (`CanIncludeInClipboardHistory = false`) and full restoration of pre-existing user clipboard data.

---

## 3. Automated & Physical QA Evidence

| Test Suite / Scenario | Result | Details |
|---|---|---|
| **Core Unit Tests** (`FluentSend.Core.Tests`) | **PASS (71/71)** | Duration: 7s. Covers DPAPI encryption, credential isolation, token rotation, voice session state transitions, recording limits, audio format serialization, and accuracy evaluation. |
| **Desktop Smoke Tests** (`FluentSend.Desktop.SmokeTests`) | **PASS (102/102)** | In-process WPF integration suite. 0 binding errors. Covers theme rendering, quick rewrite, floating dictation, clipboard restoration, and target safety. |
| **Release Build** | **PASS** | `dotnet build FluentSend.Windows.slnx -c Release`: 0 warnings, 0 errors. Local win-x64 executable built at `artifacts/local-win-x64/FluentSend.exe`. |
| **Physical Microphone Check** | **PASS** | Real USB microphone detected and accessed via WASAPI: `Microphone (AB13X USB Audio)`. |
| **Real Backend Live STT Test** | **PASS (1 live call)** | Spoken audio: 3.225s WAV. Transcribed by DeepInfra Whisper in 1953 ms (3270 ms roundtrip). Transcript: `"This is a voice dictation test for Voxera."`. `charged: false`. Quota before: 25. Quota after: 25. Exactly **0** credits deducted. |
| **DPAPI Session Persistence** | **PASS** | Session saved to `%LOCALAPPDATA%\FluentSend\Sessions\4D7A8B603B40F4DA423A58336FA0C7A582DC001F7B2127253D00865A98BCB747.bin` (linked to `device-8a15de44-2eba-4bab-a91f-de06f0742da3`). App displays `"Windows session saved"`. |
| **Selection Fallback Guard** | **PASS (Simulated)** | Non-collapsed selection is strictly downgraded to `CopyOnly`, blocking destructive caret insertion (`CanAttemptInsertion == false`). |
| **Password Field Guard** | **PASS (Simulated)** | Protected edit fields (`IsPassword == true`) return `Protected`, blocking capture and insertion. |
| **Clipboard MemoryStream & Chrome Regression** | **PASS** | While Google Chrome is actively running, seeded multi-format clipboard with HTML, Unicode text, and Chromium `MemoryStream` tokens (`Chromium internal source RFH token`, `Chromium internal source URL`). Verified complete byte-for-byte restoration after both successful paste and rejected failure paths. |
| **Security: Target Changed Guard** | **PASS (Fixture)** | Recheck detecting target control identity change after recording immediately aborts insertion (`Sent == false`, `ClipboardRestored == true`) without dispatching input. |
| **Security: Target Closed Guard** | **PASS (Fixture)** | Recheck detecting target window closure/unavailability immediately aborts insertion (`Sent == false`, `ClipboardRestored == true`) and never redirects paste into another application. |
| **Security: Selection & Protected Guards** | **PASS (Fixture)** | Protected password input refuses recording (`microphone.Starts == 0`). Existing non-collapsed selection forces `CopyOnly` and disables in-place insertion. |
| **Interactive Desktop Notepad End-to-End** | **NOT TESTED (Agent Environment Limit)** | Agent operates in a headless/background console session without an active interactive console focus (`GetForegroundWindow() == 0`). Physical keyboard hotkey invocation and physical speech in an active desktop session must be executed by a user at the display. |

---

## 4. Pending Features & Known Limitations

1. **Physical Voice Dictation UI End-to-End Test on Interactive Session**:
   - Automated in-process smoke checks pass (102 checks).
   - Live backend transcription passes (DeepInfra Whisper, 0 credits charged).
   - Physical Notepad caret paste requires an interactive user desktop session where Notepad owns `GetForegroundWindow()`.
2. **Streaming / Real-Time Dictation**:
   - Current implementation is turn-based (record take -> stop -> transcribe -> insert). Real-time streaming WebSocket transcription (e.g. Gemini Live or streaming Whisper) is not yet implemented on the Windows client.
3. **Microsoft Word Interactive QA**:
   - Word host `_WwG` is implemented in `IsKnownDocumentHost`, but full interactive QA with an active Office license remains untested.
4. **Custom Personal Dictionary / Snippets**:
   - Scaffolding exists in core contracts, but no desktop UI or persistence is wired up yet.
5. **Code Signing & Installer**:
   - Binaries are built as standalone Release win-x64, but no MSIX / Inno Setup installer or Authenticode code signing is configured.

---

## 5. Backend Dependencies & Contracts

- **Base URL**: `https://fluentsend-backend.onrender.com` (configured in `appsettings.json`).
- **Pairing**: `POST /api/v1/pairing/sessions`, `GET /api/v1/pairing/sessions/{id}`.
- **Session Refresh**: `POST /api/v1/auth/refresh-session` (rotates refresh token; returns `access_token`, `refresh_token`, `quota_remaining`).
- **Rewrite**: `POST /api/v1/ai/rewrite` (Qwen3 235B via DeepInfra; charges 1 rewrite credit).
- **Voice Transcription**: `POST /api/v1/voice/transcribe` (multipart/form-data upload: `audio` WAV 16kHz mono, `language`, `client_request_id`; returns `transcript`, `stt_provider`, `stt_latency_ms`, `charged: false`; charges 0 rewrite credits).

---

## 6. Exact Next Development Milestone

**Milestone: Phase 3E — Polish & Windows Packaging**
1. **Interactive Tray Verification**: Verify manual dictation shortcut `Ctrl+Shift+F9` when triggered by a human user sitting at an active Windows session.
2. **Auto-Update & Installer**: Package `FluentSend.exe` using an Inno Setup script or MSIX bundle with desktop shortcut and startup registration.
3. **Voice UI Polish**: Add visual sound-wave / mic level animation to `VoiceDictationWindow` during active recording.
4. **Accessibility & Windows Narrator Audit**: Ensure all custom XAML buttons have appropriate `AutomationProperties.Name` and high-contrast theme support.
