# FluentSend Windows current state

FluentSend is a C# WPF application on .NET 10 for Windows x64. The local QA installer is version 0.1.2 and contains the application built from commit 0de7ce3 on codex/windows-next. The installer and executable expose their full source revision in Windows file properties. The dashboard also displays it in Settings.

## Build and installation

- [Installer source](../installer/FluentSend-Windows-Test.iss) requires a fresh self-contained x64 Release publish. See the [build commands](../README.md#build-and-check).
- Output is artifacts/installer/FluentSend-Windows-Test-Setup.exe. The QA package is unsigned.
- The Inno application ID remains Voxora.Windows.Test for in-place updates. Setup reuses the registered directory, replaces legacy shortcuts, and consolidates opted-in startup entries under FluentSend. The desktop shortcut is optional.
- Quit the running app from its tray before updating. Setup checks the application mutex. It keeps existing appsettings.json and per-user DPAPI session data. The uninstaller removes the installed program, its shortcuts, and a startup command that points to that installation. The protected session remains in the user profile.

## Desktop and voice workflow

- The dashboard can hide to the tray on X or minimize. Tray Quit drains active capture, transcription and the owned windows. A second launch restores the running dashboard. The dashboard clamps normal bounds to the current monitor work area and leaves native maximize behavior in place.
- Ctrl+Shift+F9 explicitly starts a take in a verified editable field and stops it on the next press. The resting bar also has a Dictate action. Showing the resting or active bar alone does not start capture.
- The floating bar keeps the original editor focused on open. It shows a microphone icon, PCM-derived waveform and timer while recording, a processing strip while submitting, and an editable review when a transcript arrives. A capture stops after 30 seconds or when focus leaves the editor and recording bar. Dismiss cancels pending work.
- With default settings, Stop leaves a take ready for explicit Transcribe. The existing optional setting submits on an explicit Stop. The microphone retry button starts a fresh local capture after a capture failure. Cloud failures have no replay action.
- Drag the grip to reposition. Settings can hide the resting bar or select free, bottom, left or right placement. Both bar states use the same saved monitor and relative position. Placement uses the monitor's usable area and accounts for DPI, size changes and unavailable monitors.
- Copy uses the reviewed transcript. Insert revalidates the original empty caret before dispatching paste. Existing selections use Copy only. Protected or unverified fields block floating recording and insertion. Windows queues paste input, so the final focus check and key delivery are separate operations.

## Authentication and diagnostics

- The desktop validates saved sessions when opening Account, resuming, and before live requests. A confirmed refresh rejection clears the protected credential and blocks live rewrite and transcription. Temporary unavailability retains the credential and reports that the connection could not be verified.
- Dictation reuses WASAPI, the authenticated voice endpoint and its existing provider. Audio is held in memory and released after cancel or processing. Speech transcription uses the shared account and does not deduct rewrite credits.
- The optional Request details view shows status, allowlisted error codes and response field names, timings, and build version. It omits speech content, raw audio, and credentials.

## Root causes addressed

- The old popup always used a 530-DIP tool window and hosted the dashboard voice panel, even for an unavailable editor. It also activated when opened. The floating surface now presents only the controls relevant to its state.
- The previous resting window anchored itself to the primary work area and discarded its position. The two bar states now share a persistent monitor-aware anchor.
- The previous installer accepted any existing Release directory and added branded shortcuts without removing the legacy direct shortcuts. The current installer explicitly receives a clean publish directory and migrates the existing installation identity, shortcuts and startup entry.
- The prior generic transcription error combined failures from session validation and the STT response. The checked-in voice schema matched the client. The original response that produced the report was unavailable.

## Verification

| Scenario | Result and evidence |
|---|---|
| Release build | PASS. Zero warnings and errors. |
| Core and WPF | PASS. 98 core tests and 147 WPF checks. Fixtures include protected fields, no capture on show, PCM waveform, processing cancel, failure dismissal, safe insertion, revocation and shared placement. |
| Installer payload | PASS. The setup payload matches all 406 files in the fresh Release publish. |
| Legacy upgrade and uninstall | PASS in isolated legacy and fresh-install fixtures. Verified mutex guard, in-place upgrade, shortcut migration, optional desktop shortcut, startup deduplication, Windows startup approval, removal of installed startup entries, and preservation of decryptable DPAPI data. |
| Actual installed upgrade | PASS. Updated 0.1.1 to 0.1.2 in the same directory. The installed EXE and DLL matched the publish by hash. The protected credential survived unchanged. Verified Start menu and selected desktop shortcuts, uninstall registration, and a single installed process. |
| Installed dashboard and account | PASS. The titlebar controls were accessible, X hid the dashboard, and the tester restored it from the tray. Account reported Connected and showed 15 shared credits after the take. |
| Installed tray Quit | PASS. After the tester selected Quit, zero FluentSend processes and zero installed app windows remained. |
| Installed dictation hotkey and response parsing | PASS in one user-assisted Notepad take with the dashboard closed. The live service response produced a transcript preview in the installed bar. The parser requires the documented no-charge flag. |
| Live speech accuracy | FAIL for the one take. The preview added unrelated text and omitted part of the utterance. The cause was not established. The request was not repeated. |
| Revoked session and failure handling | PASS with local fixtures. A rejected refresh prevents live rewriting and audio upload. The recording, processing and error dismissal checks passed. |
| Physical cross-monitor or mixed-DPI drag | NOT TESTED. Monitor geometry and display-change recovery were covered with fixtures. |

The local screenshots in artifacts/screenshots/installed show the installed Account and bar Settings screens. The separately named voice fixture screenshots use simulated audio and responses. Live QR re-pairing, device revocation and a charged rewrite were not repeated on the paired account.
