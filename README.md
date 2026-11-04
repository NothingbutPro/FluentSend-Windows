# FluentSend Windows

A native C# / WPF / .NET 10 foundation for FluentSend. **All rewriting is a clearly labeled local mock. Live rewriting and account pairing are disabled.**

## Run locally

Open `artifacts/local-win-x64/FluentSend.exe`. Keep that entire folder together: it includes the x64 .NET and WPF runtime, so no separate runtime installation is needed. This is a local build, not an installer or a deployment. The executable is unsigned.

Enter your text or choose **Try a sample**, select a tone, then **Rewrite**. Review the result and choose **Copy text** explicitly. **Development → Simulate rewrite failure** exercises the error state. **Pair account** shows the future pairing screen without generating a QR code or identity.

The mock makes a few deterministic whitespace, greeting and phrasing edits; it is not AI and may leave some drafts essentially unchanged. Drafts and results remain in memory only and are discarded on exit. Input/tone changes clear the old result; cancellation discards late responses. The app never reads the clipboard or another application's text. Only Copy writes the clipboard; ordinary text-box copy/paste shortcuts remain user initiated.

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

The WPF smoke runner owns a native window, exercises actual bindings and routed actions, checks layouts and exports rendered client-area PNGs to `artifacts/screenshots`. Its clipboard boundary is recorded in memory so tests preserve the user's OS clipboard. These are in-process integration checks, not physical keyboard/mouse or cross-editor tests.

## Configuration

Edit `DevelopmentBackendUrl` in `appsettings.json` **beside the executable**, then restart. Change `src/FluentSend.Desktop/appsettings.json` to change the build default. `FLUENTSEND_DEV_BACKEND_URL` overrides the JSON value. HTTPS is accepted; HTTP is restricted to loopback. Credentials, query parameters and fragments are rejected. Blank means unconfigured. Configuration errors appear in Development and do not disable the mock.

The default `http://localhost:5080` is a configurable local development placeholder; no server at that address is assumed or contacted. There is no enable-live setting. Changing the URL cannot enable a transport.

## Code map

| Location | Responsibility |
| --- | --- |
| `src/FluentSend.Core/Rewrite` | Rewrite contract, tones, deterministic mock, permanently disabled live API client |
| `src/FluentSend.Core/Authentication` | Unavailable pairing boundary; no invented authentication or token scheme |
| `src/FluentSend.Core/Configuration` | Development URL parsing and validation |
| `src/FluentSend.Core/Presentation` | Async state, cancellation, generation checks, explicit Copy boundary |
| `src/FluentSend.Core/Selection` | Disabled cross-app bridge and pure future safety policy |
| `src/FluentSend.Desktop` | WPF composition, responsive screens, theme, local config, explicit clipboard write adapter |
| `tests` | xUnit behavior tests and in-process native WPF integration runner |

The app has no HTTP client, credentials, device identifiers, analytics, text logging, persistence, global keyboard hooks, UI Automation adapter or input injection. The only native interop sets the Windows title-bar color. The palette was verified read-only from FluentSend's Android color resources; Android and Backend code were not changed.

## Next integration boundaries

See [short handoff](docs/HANDOFF.md) and [selection integration contract](docs/SELECTION-INTEGRATION.md). Secure pairing must be specified and reviewed before adding a live transport, session storage or functional QR flow. Real selection capture and replacement need explicit activation, protected-field detection before text access, immediate target/selection revalidation, and per-editor testing.

## Implementation report

The complete MVP and FluentSend naming update are documented in the [Markdown report](docs/FluentSend_Windows_Implementation_Report.md) and [matching PDF](output/pdf/FluentSend_Windows_Implementation_Report.pdf). To regenerate the PDF after running the build and screenshot checks, run `python scripts/create_report.py` with ReportLab installed; the generator uses local Windows fonts and the rendered workspace image.
