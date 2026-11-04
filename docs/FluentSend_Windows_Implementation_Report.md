# FluentSend Windows

## Native MVP implementation report

**Prepared:** 4 November 2026

**Status:** Working local Windows x64 development build. Rewriting is mock only; live API and pairing remain disabled.

This report covers the native desktop foundation built in this chat and the complete Windows rebrand to FluentSend. The application uses C#, WPF and .NET 10, with a responsive navy, indigo and cyan interface.

### Delivered experience

- Editable draft input, with validation up to 10,000 characters and an optional sample.
- Selectable rewritten preview and four tones: Neutral, Professional, Friendly and Concise.
- Loading, cancellation, success and recoverable error states; a Development switch simulates mock errors.
- Explicit Copy action, with retryable clipboard errors. Editing the input or tone clears stale output.
- Pair account placeholder, development configuration screen and responsive stacked/side-by-side editor cards.

![FluentSend native workspace](../artifacts/screenshots/03-workspace-success.png)

Native WPF client-area render from the integration checks. Clipboard writes in these checks use an in-memory recording boundary.

<!-- pagebreak -->

## Architecture and safety boundaries

### Project responsibilities

| Component | Responsibility |
| --- | --- |
| FluentSend.Core | Rewrite contracts, mock transformation, view-model state, configuration validation, authentication and selection interfaces. |
| FluentSend.Desktop | WPF composition, themed screens, local configuration loading and the explicit clipboard-write adapter. |
| FluentSend.Core.Tests | xUnit tests for rewrite behavior, async state, cancellation, clipboard boundaries, URL validation and disabled adapters. |
| FluentSend.Desktop.SmokeTests | Native WPF bindings, routed actions, navigation, layout assertions and rendered screenshots. |

### Current security posture

- The mock makes deterministic local edits. It performs no AI inference or network requests.
- No HTTP transport is implemented. The live API client always refuses calls, regardless of the configured URL.
- Pairing is unavailable until the secure contract is defined. No functional QR payload or invented Windows authentication scheme exists.
- No embedded API keys, device identifiers, authentication tokens or Android device identity are used.
- Drafts and results remain in memory. The application adds no text logging, analytics or persistent draft storage.
- Only a user-initiated Copy action reaches the write-only clipboard service. There is no background clipboard capture or restoration.

### Future selection workflow

Interfaces reserve an explicit invoke, capture, review and confirmed replacement flow. The adapter is disabled: no global shortcut, external text capture, password-field access or input injection is active.

The pure safety policy rejects unknown, password or read-only fields, missing consent, expired captures and changed target/text. A future adapter must inspect field metadata before reading text and atomically revalidate the exact process, control and selection range before replacing it. Matching text alone is insufficient to identify repeated occurrences. If safe replacement cannot be guaranteed, leave the other editor unchanged and offer explicit Copy.

<!-- pagebreak -->

## Complete FluentSend naming update

The active Windows repository and regenerated deliverables now use FluentSend consistently. Existing Git history is retained; the rename applies to the current working source and outputs. Android and Backend projects were not renamed or modified.

| Area | Current name or location |
| --- | --- |
| Repository | D:\Projects\FluentSend_Windows |
| Solution | FluentSend.Windows.slnx |
| Projects and namespaces | FluentSend.Core; FluentSend.Desktop; FluentSend.Core.Tests; FluentSend.Desktop.SmokeTests |
| Local executable | artifacts/local-win-x64/FluentSend.exe |
| UI identity | FluentSend wordmark, F monogram, window title and application icon |
| Development environment variable | FLUENTSEND_DEV_BACKEND_URL |
| Local build tools | %LOCALAPPDATA%\FluentSendBuildTools\dotnet |

Project references, XAML classes, resource assembly URIs, manifest identity, assembly/product metadata, scripts, tests, README, plans and handoff documents were updated together. Previous generated outputs were moved to a temporary archive outside the deliverable, then the application was rebuilt from clean output directories.

### Configuration

Change DevelopmentBackendUrl in appsettings.json beside the executable, or set FLUENTSEND_DEV_BACKEND_URL, then restart. The build default is a local placeholder, http://localhost:5080; no server is assumed or contacted. HTTPS is accepted, with HTTP limited to loopback. URLs containing credentials, query parameters or fragments are rejected. Configuration errors do not disable the mock, and no setting can enable the live transport.

### Build and run

```powershell
cd D:\Projects\FluentSend_Windows
.\scripts\build.ps1
.\artifacts\local-win-x64\FluentSend.exe
```

The script locates dotnet on PATH or the local FluentSendBuildTools SDK. It builds Release, runs the core and WPF checks, renders screenshots and builds the self-contained Windows x64 folder. Keep the executable with all its runtime/configuration siblings. The local build is unsigned and needs no separate .NET runtime installation.

<!-- pagebreak -->

## Verification and handoff

### Completed checks after the rename

| Check | Result |
| --- | --- |
| Release solution build | Passed; 0 warnings and 0 errors. |
| Core xUnit suite | 35 passed; 0 failed; 0 skipped. |
| Native WPF integration runner | 37 checks passed, including bindings, tone, rewrite, cancellation, error recovery, Copy boundary, navigation and both layouts. |
| WPF binding diagnostics | No binding errors. |
| Client-area renders | Regenerated and visually inspected with FluentSend branding. |
| Brand audit | Active source, project paths and documentation contain no former product-name references; generated assemblies and metadata use FluentSend. Git history is preserved. |
| Local executable | Self-contained win-x64 build produced as FluentSend.exe; startup and title checked locally. |

The original foundation also received an independent read-only source review with no actionable findings. The rebrand preserves its rewrite behavior and security boundaries.

### Verification limits

The desktop automation helper could read the original application accessibility tree, but screenshot capture timed out and click geometry was unavailable. Visual checks therefore use actual native WPF in-process renders and routed actions. These do not prove physical mouse/keyboard behavior or OS clipboard availability; the clipboard checks use an injected recording boundary to preserve the user's clipboard.

Live backend calls, account pairing, functional QR generation and cross-editor replacement are intentionally unavailable. Further manual checks remain for physical input, OS clipboard contention, screen readers, high-contrast themes, multiple displays/DPI settings and additional Windows versions.

### Delivery locations

- Source and instructions: D:\Projects\FluentSend_Windows\README.md
- Executable: D:\Projects\FluentSend_Windows\artifacts\local-win-x64\FluentSend.exe
- Short continuation handoff: docs/HANDOFF.md
- Safety requirements for future editor integration: docs/SELECTION-INTEGRATION.md
- This editable report: docs/FluentSend_Windows_Implementation_Report.md
- Matching PDF: output/pdf/FluentSend_Windows_Implementation_Report.pdf

### Next work

Obtain and review the secure pairing, session and QR contract before adding any live transport or credential storage. Plan the explicit hotkey and editor-specific conditional replacement separately, including exact-range revalidation and undo behavior. No deployment, remote publication, Android changes or Backend changes were made.
