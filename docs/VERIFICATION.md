# Local verification — 4 November 2026

## Evidence

- SDK installed locally from Microsoft's official installer script: .NET SDK 10.0.403 at `%LOCALAPPDATA%\FluentSendBuildTools\dotnet`. No system PATH change was required.
- Core tests were first run against placeholder implementations: 35 failed, 0 passed. After implementation: 35 passed, 0 failed.
- Release solution build: 0 warnings, 0 errors, with warnings treated as errors.
- Native WPF smoke runner: 37 checks passed, covering sample/edit binding, tone selection, loading/success/error/recovery, cancellation, explicit Copy boundary, no incidental clipboard writes, disabled pairing, navigation, compact/wide layout and zero WPF binding errors. Rendered client-area PNGs are in `artifacts/screenshots` and were visually inspected.
- Self-contained win-x64 local build includes `FluentSend.exe`, `coreclr.dll`, WPF assemblies and appsettings.json. The executable was started and exposed the expected native window and accessibility tree; Windows reported the process responsive.
- Independent read-only review of all source, tests, build configuration and handoff: approved for the local mock-only MVP, with no actionable Critical, Important or Minor findings. Production pairing, real editor integration and physical input/clipboard behavior remain outside the verified scope.
- Following the complete FluentSend rename, a clean Release rebuild again passed with 35 xUnit tests, 37 WPF checks and zero warnings/errors. Project and namespace names, resource URIs, manifest and product metadata, icon/wordmark, executable, environment variable, build-tool path and documentation were updated together. Previous generated outputs were preserved in a temporary archive outside the current repository before regeneration. Existing Git history is retained.

## Practical limits

Desktop screenshot capture through the automation helper failed with `FrameArrived timed out: timed out waiting on channel`, then `window capture timed out: timed out waiting on channel`. Its click helper also reported `coordinate input geometry is unavailable`. Native WPF in-process rendering and routed UI actions were used for visual/layout/interaction verification; this does not prove physical mouse/keyboard behavior or live OS clipboard availability. Copy is tested through the injected write-only boundary; the OS clipboard was preserved throughout verification.

Live backend, pairing, QR generation, external hotkeys and cross-editor replacement are deliberately unavailable and have no runtime integration to validate. Additional Windows versions, high-contrast themes, screen readers, hardware keyboard layouts, multi-monitor DPI and editor-specific behavior require later manual testing.
