# FluentSend Windows

A native C# / WPF / .NET 10 client for FluentSend. Live rewriting requires a paired Windows session and uses the linked account's shared credits.

## Run locally

Open `artifacts/local-win-x64/FluentSend.exe`. Keep that entire folder together: it includes the x64 .NET and WPF runtime, so no separate runtime installation is needed. This is a local build, not an installer or a deployment. The executable is unsigned.

1. Configure a backend with Google sign-in and device pairing enabled. Open **Pair account → Start pairing**.
2. Scan the QR from the Google-linked account on your primary Android device. Compare the six-digit confirmation code before approving. If the QR expires or you cancel, start a new pairing session.
3. Enter your text or choose **Try a sample**, select a tone, and choose **Rewrite**. Live requests accept up to 4,000 characters. Review the result and choose **Copy text**.

**Development → Use local mock** switches to deterministic offline rewriting without an account or credit usage. The mock accepts up to 10,000 characters. **Simulate rewrite failure** exercises its error state.

## Quick rewrite

With FluentSend running, select a passage in an editor and press **Ctrl+Shift+F2**. If the editor cannot safely expose its selection, copy the passage yourself and paste it into the compact draft. Choose a tone, then select **Rewrite**. After reviewing the output, use **Copy** or **Paste to replace…** and paste into the original editor after verifying the selection.

Set `SelectionShortcut` in `appsettings.json` beside the executable to change the shortcut. The full app's **Quick rewrite** button always opens the compact editor without capturing a selection. See the [selection workflow](docs/SELECTION-INTEGRATION.md) for editor and clipboard limits.

## Voice capture

Open **Voice**, or focus an editable field and press **Ctrl+Shift+F9** while FluentSend runs in the tray. The optional resting bar also offers **Dictate**. The floating bar shows the microphone waveform and timer after you start. Press the shortcut again or choose **Stop**, then choose **Transcribe** to submit the take. Select English, Hindi, Hinglish or Auto before submitting.

Review the editable transcript, then choose **Copy** or **Insert at original caret**. Insert requires a verified empty selection at the original caret. An existing selection or an unverified caret falls back to Copy. Protected and unverified input fields cannot start floating recording. Recording uses the Windows default microphone, stops at 30 seconds, and cancels when focus leaves the original editor and the recording bar. Audio stays in memory and is released on cancellation or after processing.

Drag the grip to move the bar. Settings can keep it freely placed or dock it to the bottom, left, or right edge of a monitor’s work area. The resting and active bars share the saved placement. Use **Esc** while the bar is focused or click **×** to dismiss it.

Set these keys in `appsettings.json` beside the executable, then restart.

- `VoiceShortcut` sets the dictation chord. An empty string disables it. A conflict leaves the Quick Rewrite shortcut in place and appears in Settings.
- `VoiceStopToTranscribe` defaults to `false`. Set it to `true` to submit on an explicit Stop. Reaching the recording limit still requires Transcribe.
- `EnableVoiceAccuracyQa` defaults to `false`. Enable it for development to compare the raw transcript with the words actually spoken. The comparison and tester-entered critical phrases stay in memory. Use the separate client end-to-end and provider times when evaluating latency.

The app keeps drafts, results, pairing secrets and access tokens in memory. It sends live requests with `save_history: false`. Windows DPAPI protects the per-backend refresh credential under the current Windows user, and the client saves each rotated credential before using its new access token. The client does not log credentials or draft/result text. Copy and confirmed Paste to replace write to the clipboard.

## Build and check

Requires Windows and the .NET SDK version specified by `global.json` (10.0.403, with patch roll-forward). Microsoft download: [official .NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).

```powershell
cd D:\Projects\FluentSend_Windows
.\scripts\build.ps1
```

The script uses `dotnet` on PATH, or the local SDK installed for this task at `%LOCALAPPDATA%\FluentSendBuildTools\dotnet\dotnet.exe`. You can also supply `-DotNetPath 'C:\path\to\dotnet.exe'`. It builds Release, runs xUnit and native WPF integration checks, renders screenshots, and builds the self-contained executable locally. It performs no deployment or remote publication. Close a running copy of the output executable before rebuilding the same folder.

Individual commands:

```powershell
dotnet build FluentSend.Windows.slnx -c Release
dotnet test tests/FluentSend.Core.Tests/FluentSend.Core.Tests.csproj -c Release
dotnet run --project tests/FluentSend.Desktop.SmokeTests -c Release
dotnet build src/FluentSend.Desktop/FluentSend.Desktop.csproj -c Release -r win-x64 --self-contained true -o artifacts/local-win-x64
```

The WPF smoke runner exercises bindings and routed actions, checks layouts and exports rendered client-area PNGs to `artifacts/screenshots`. It uses an in-memory clipboard adapter for application actions. The clipboard preservation fixture performs a WPF paste with the OS clipboard and restores its original contents in cleanup. Run cross-editor keyboard and mouse checks separately.

The dashboard’s **X** hides it when **Keep running when I close the dashboard** is enabled. The tray menu can reopen the dashboard or **Quit FluentSend**. Settings controls closing to the tray, minimizing to the tray, the resting bar, and starting with Windows.

To build the local QA installer, publish Release into a fresh directory and pass it to Inno Setup 7.

```powershell
$stage = Join-Path $env:TEMP ('FluentSendRelease-' + [Guid]::NewGuid().ToString('N'))
dotnet publish src/FluentSend.Desktop/FluentSend.Desktop.csproj -c Release -r win-x64 --self-contained true -o $stage
if ($LASTEXITCODE -ne 0) { throw 'Release publish failed.' }
& 'C:\Program Files\Inno Setup 7\ISCC.exe' "/DBuildDir=$stage" installer/FluentSend-Windows-Test.iss
```

Open `artifacts/installer/FluentSend-Windows-Test-Setup.exe` to install or update. If the app is running, choose **Quit FluentSend** or **Exit** from its Windows tray icon when Setup prompts you. The installer takes its version from the published executable and upgrades an existing Voxora or FluentSend test install in its original directory. It keeps the existing `appsettings.json` and Windows-protected session.

## Configuration

Edit `DevelopmentBackendUrl` in `appsettings.json` **beside the executable**, then restart. Change `src/FluentSend.Desktop/appsettings.json` to change the build default. `FLUENTSEND_DEV_BACKEND_URL` overrides the JSON value. HTTPS is accepted; HTTP is restricted to loopback. Credentials, query parameters and fragments are rejected. Blank means unconfigured. Configuration errors appear in Development and do not disable the mock.

The embedded defaults apply when `appsettings.json` is missing. The default backend is `https://fluentsend-backend.onrender.com`. Account opening, resume, and live actions verify the server session. If the server is temporarily unreachable, FluentSend keeps the protected credential. A confirmed rejection disconnects the PC and offers **Pair again**. If a pairing poll loses its connection, Windows retries while the QR is valid.

## Code map

| Location | Responsibility |
| --- | --- |
| `src/FluentSend.Core/Rewrite` | Rewrite contract, tones and deterministic mock |
| `src/FluentSend.Core/Authentication` | Pairing, Windows session refresh and authenticated rewrite transport |
| `src/FluentSend.Core/Configuration` | Development URL parsing and validation |
| `src/FluentSend.Core/Presentation` | Async state, cancellation, generation checks, explicit Copy boundary |
| `src/FluentSend.Core/Selection` | Disabled cross-app bridge and pure future safety policy |
| `src/FluentSend.Desktop` | WPF composition, QR rendering, DPAPI credential storage, local config and clipboard write adapter |
| `tests` | xUnit behavior tests and in-process native WPF integration runner |

## Implementation report

The complete MVP and FluentSend naming update are documented in the [Markdown report](docs/FluentSend_Windows_Implementation_Report.md) and [matching PDF](output/pdf/FluentSend_Windows_Implementation_Report.pdf). To regenerate the PDF after running the build and screenshot checks, run `python scripts/create_report.py` with ReportLab installed; the generator uses local Windows fonts and the rendered workspace image.
