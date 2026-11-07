# Voxora Windows — Codex Continuation Handoff

**Prepared:** 2026-11-07  
**Purpose:** Resume Windows development after work performed by Antigravity (Gemini-based agent) without redoing, overwriting, or assuming the status of its changes.

## 0. Mandatory first actions for Codex

1. Open the **existing Windows repository** at `P:\Projects\FluentSendWindows`.
2. Inspect its current Git state **before writing code**:
   ```powershell
   cd P:\Projects\FluentSendWindows
   git status --short
   git branch --show-current
   git log --oneline -8
   git show --stat ef9354e
   git show --stat 86be491
   ```
3. Expected latest local branch: `codex/windows-next`, with commit `86be491` on top of `ef9354e`. If actual state differs, report it and use the actual working tree as the source of truth. Do **not** reset, cherry-pick, force-checkout, or overwrite local changes.
4. Read the app code, `README.md`, build scripts, tests and screenshots before planning further work. If available, inspect `artifacts/screenshots/` and run `scripts/build.ps1` with the project's documented invocation.
5. Verify the existing functionality; do not represent a reported test as independently rerun or a fixture as a physical desktop test.

## 1. Project environment and responsibilities

| Surface | Repository | Existing role | Preferred coding agent |
| --- | --- | --- | --- |
| Windows | `P:\Projects\FluentSendWindows` | C# / WPF / .NET 10; app, tray, hotkeys, selection, rewrite, pairing | **Codex GPT-6 High** |
| Android | `P:\Projects\Voxora` | Android keyboard, Google sign-in, QR approval, connected devices | Codex (separate task) |
| Backend | `P:\Projects\VoxoraBackend` | FastAPI, Qwen3 235B via DeepInfra, auth, accounts, billing, pairing | **Claude Opus 5.5** |

Development backend used in live tests: `https://fluentsend-backend.onrender.com`. Confirm environment and configuration before live tests; **never hardcode credentials**. App binaries may retain `FluentSend` names (for example `FluentSend.exe`), while the user-facing brand is Voxora. Do not mass-rename working components.

## 2. Already working before Antigravity's Phase 3B changes

- Android-to-Windows QR pairing via backend and explicit Android approval, with code comparison.
- Windows session persists across application restart; DPAPI-protected refresh credential, credential rotation, and invalidation after Android revocation.
- Live authenticated rewriting with DeepInfra `Qwen/Qwen3-235B-A22B-Instruct-2507` through the existing backend.
- Account-shared credits between Android and Windows; successful rewrite deducted one credit in live test.
- Local Development mock rewrite mode for offline UI testing.
- Windows main WPF application built with a premium design derived from Voxora Android: semantic color tokens, dark theme, 5-page navigation (Home, Rewrite, Voice placeholder, Account, Settings), responsive scaling, compact Quick Rewrite view.
- Background tray icon, minimize-to-tray behavior, optional auto-start (off by default), and single-instance enforcement.

**Voice page is a placeholder.** No production-ready microphone capture, speech transcription, voice insertion or always-on listening was implemented.

## 3. Antigravity Windows Phase 3B implementation

**Design/base commit:** `781c0a8` — Android-inspired design, background tray and single-instance behavior.  
**Phase 3B feature commit:** `ef9354e` (reported on `codex/windows-next`) — global shortcut + floating assistant and selected-text rewrite/replace behavior.  
**Phase 3B QA fix commit:** `86be491` — `Fix single-instance wake from tray, multi-format clipboard restoration, and Chromium document hosts`.

Feature coverage reported for `ef9354e`:

- Default global hotkey `Ctrl+Shift+Space`, fallback `Ctrl+Shift+F2` on `ERROR_HOTKEY_ALREADY_REGISTERED` (1409). Register on correct dispatcher thread, unregister when paused or shut down.
- Works when main app is in tray or launched with `--tray` / `--background`.
- Pause/resume global hotkeys in Settings and tray context menu.
- Floating `QuickRewriteWindow` near selection or cursor, DPI and multi-monitor aware, with editable draft, Tone and Language options, explicit Rewrite, loading/error states, output preview, Copy and optional Replace.
- Existing authenticated backend; no request sent merely by opening the assistant.
- UI Automation text selection capture. Protected password fields rejected.
- In-place Replace guarded by target HWND/process/focus/selected-text revalidation. If verification fails, offer Copy instead.
- Clipboard backup and restoration around explicit replacement.

Fixes in `86be491`:

1. **Single-instance wake from tray:** Broadcast wake message did not reliably restore hidden top-level window. App now directly targets the existing Voxora HWND; it reportedly also uses `ChangeWindowMessageFilterEx`. Review the exception's security scope rather than broadening it.
2. **Clipboard format preservation:** Earlier implementation preserved only plaintext, losing rich clipboard content; changed to backup/restore WPF `IDataObject`, including HTML and plain text in tests. Audit delayed-rendered clipboard formats and concurrent clipboard ownership as residual compatibility risks.
3. **Chromium document hosts:** Added Chrome/Edge `Chrome_RenderWidgetHostHWND` to recognized document hosts. Complex contenteditable/iframes still require safe Copy fallback when selection cannot be revalidated.

## 4. Latest Antigravity QA report (reported results, not independently re-run by ChatGPT)

**Reported executable:** `artifacts/local-win-x64/FluentSend.exe` (.NET 10 win-x64 standalone).  
**Reported counts:** 45/45 Core tests and 90/90 WPF smoke tests; Release build: 0 warnings and 0 errors.  
**Reported live model test:** `i might finish this by monday` -> `I might finish this by Monday.`; preserves uncertainty and date. Backend Qwen3 235B; one credit deducted.

Reported checks:

| Scenario | Reported result | Notes |
| --- | --- | --- |
| Tray + single instance | PASS | Hidden primary instance restored via second launch |
| Global hotkey + fallback | PASS | Registration, collision and pause/unregister |
| Floating assistant | PASS | No automatic API call on opening |
| Authenticated live rewrite | PASS | Short English sentence; one credit |
| Notepad capture + replace | PASS | Surrounding text unchanged |
| Chrome / Edge inputs and contenteditable | PASS / conditional | Code-path/host tests are reported; verify the exact depth of real browser interaction independently |
| Microsoft Word | **NOT TESTED end-to-end** | Installed but interactive activation/license setup blocked QA |
| Rich clipboard restoration | PASS in reported test | HTML + plain text payload |
| Protected/password input | PASS | UIA `IsPassword` check |
| Empty, altered, closed selection | PASS | Replacement blocked safely |
| Multi-monitor & DPI | **PARTIAL** | Report explicitly mentions only primary display at 125% scale; don't claim multiple monitors verified |
| Credits and failures | PASS | Live successful charge once; mock failures charge zero |

Reported screenshots, to inspect if they exist locally:
`artifacts/screenshots/15-floating-assistant.png`, `16-floating-assistant-rewriting.png`, `17-floating-assistant-result.png`, `18-floating-assistant-error.png`, `qa_scenario1_restored.png`, `real_session_saved.png`.

## 5. Product guardrails: DO NOT BREAK

- No unnecessary changes in backend or Android from a Windows-only task.
- Keep Google/Android QR pairing, refresh-token DPAPI storage, session revocation, shared credits and backend contract unchanged.
- Never put DeepInfra API keys, OAuth JSON/client secrets, refresh tokens or pairing secrets into the Windows app or Git commits.
- No automatic text scraping, cloud request or microphone capture in the background. All capture/processing must be initiated by a visible user action.
- Do not read password fields, secure desktop/UAC prompts or elevated application content. Respect UIPI.
- Never silently replace text; verify HWND/process/control/selection and offer safe Copy fallback when uncertain.
- Treat clipboard preservation as best effort when other apps modify the clipboard concurrently.
- Reuse current theme tokens and controls; avoid a second design system or duplicate API client.
- Maintain local mock mode, tray operation, shortcuts and the existing test suite.
- Do not push, publish, build an installer or change billing without explicit authorization.

## 6. Current status / what is still missing

### Complete or implemented and QA-reported

- Windows dashboard and Android-aligned theme.
- Background tray behavior, single-instance, startup option.
- Android QR pairing and Windows session, DPAPI, revocation.
- Authenticated Qwen3 235B rewriting with shared credits.
- Global hotkey, floating assistant, UIA selection capture, explicit copy/replace for supported targets.

### Not complete

- **System-wide voice dictation** (push-to-talk microphone capture, STT service, real-time or near-real-time transcription, punctuation and safe insertion).
- Dictionary/snippets/personalization beyond existing UI scaffolding.
- True Word interactive QA; extensive Chrome/Edge web-app compatibility; full multi-monitor QA; broader clipboard format handling.
- Release packaging, code signing, privacy disclosures, reproducible installer, production rollout and accessibility audit.

## 7. Recommended next work: Phase 3C — voice, staged and contract-driven

**Before implementing voice:** Codex must inventory the Windows project and confirm `86be491` is present and tests remain green. Then propose a concrete Windows-only voice capture milestone, not an unbounded Wispr Flow clone.

Suggested **Windows 3C-1** scope:

1. Add explicit push-to-talk hotkey with conflict handling and user-visible recording indicator.
2. Use the Windows microphone permission model; clearly show selected input device, recording duration, cancel/stop states.
3. Capture short audio **only after user activation**, in memory or securely temporary storage with deletion. Never auto-record on startup or as part of tray background execution.
4. Define an `ISpeechTranscriptionClient` interface from an agreed authenticated backend contract. **Do not invent an endpoint, ship an API key, or silently bill rewrite credits for transcription.**
5. Provide an explicitly labeled mock transcription mode for end-to-end Windows UI, with no implied live STT support.
6. Preview the transcript and require user confirmation for Copy/Insert; respect target-selection safety rules.
7. Add tests for permission denied, no mic, cancel, recording limit, session expiry, malformed audio, keyboard conflict, safe insertion and privacy/log redaction.
8. Build Release, run all core and WPF tests, and verify the real executable.
9. If backend STT is not yet implemented, **stop at client/UI contract boundaries**. Prepare a separate handoff for **Claude Opus 5.5** to implement and validate authenticated backend STT with its own cost and usage policy.

Do not touch backend auth, billing or Google integration in this Windows task.

## 8. Codex deliverable for the first continuation turn

1. Identify actual branch, HEAD, working-tree changes and presence of commits `781c0a8`, `ef9354e`, `86be491`.
2. Summarize existing architecture and relevant code files/services after **reading them**, not extrapolating from the handoff.
3. Re-run `scripts/build.ps1` or the documented build/test commands and distinguish automated results from physical app tests.
4. Flag any discrepancy with the Gemini QA report and suggest a safe fix only if supported by evidence.
5. Confirm Windows 3C-1 design and implementation plan, including the backend STT contract gap.
6. If conditions are clean, implement **Windows 3C-1** scoped capture/UI interfaces and tests. Leave live backend voice transcription disabled until backend contract is ready.
7. Give changed files, tests, screenshots, commit hash and remaining risks; commit locally only. No push/publish.

## 9. Original report provided by user

Source: user-pasted **VOXORA WINDOWS — Phase 3B Real-Application QA Report** with commit `86be491`, 45 core + 90 WPF passes. All precise claims in sections 3–4 above are *reported* claims that Codex should independently verify against source, tests, and a real Windows desktop where possible.
