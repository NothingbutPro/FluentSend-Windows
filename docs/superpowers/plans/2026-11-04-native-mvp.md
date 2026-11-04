# FluentSend Windows Native MVP Implementation Plan

> Execute inline using superpowers:executing-plans. The user explicitly requested creation, build and test; continue within that scope.

**Goal:** Deliver a usable local mock-only Windows executable and an extensible native source repository.

**Architecture:** WPF shell with a portable MVVM core and injected service boundaries. Production network and cross-app adapters are absent and replaced by fail-closed implementations.

**Tech Stack:** C#, WPF, .NET 10, xUnit.

**Spec:** ../specs/2026-11-04-native-mvp-design.md

## Global Constraints
- Work only in D:\Projects\FluentSend_Windows; use a local SDK if none is installed.
- No live rewriting, invented authentication, identifiers, tokens, deployment or remote publish.
- Clipboard writes only after explicit Copy. No password-field access or automatic selection replacement.

## Review Focus
- Changed input/tone during an async operation must not expose a stale result.
- Cancellation and repeated clicks must not strand busy state or race a later result.
- Invalid or credential-bearing development URLs must not become network requests.
- Clipboard contention must report a recoverable error without losing text.
- Unknown/password/expired/changed cross-app targets must be rejected.

## Task 1: Core boundaries and state
Files: src/FluentSend.Core/{Rewrite,Authentication,Configuration,Selection,Presentation}/*.cs; tests/FluentSend.Core.Tests/*.cs.
Interfaces: IRewriteService.RewriteAsync(RewriteRequest, CancellationToken), IClipboardService.SetText(string), IAuthenticationService.GetPairingAvailability(), ISelectionBridge with disabled adapter.
- [x] Write behavior tests for mock rewrite and cancellation, permanently disabled live/auth services, URL validation, selection policy and view-model busy/success/error/copy/invalidation paths.
- [x] Run tests against placeholder behavior; observe expected failures (35 failed).
- [x] Implement minimal behavior and run full suite successfully (35 passed).

## Task 2: WPF workspace
Files: src/FluentSend.Desktop/{App,MainWindow}.xaml and code-behind, Themes/Colors.xaml, Services/*.cs, appsettings.json.
Consumes Task 1 interfaces; composes mock and disabled clients only.
- [x] Add responsive dark editor, tone selection, selectable preview, loading/cancel/status/explicit Copy.
- [x] Add honest unavailable pairing screen and Development URL/error simulation controls.
- [x] Build and inspect the launched app, including compact layout and input/error/recovery paths. Startup/accessibility checked on executable; 37 in-process native WPF checks and rendered layout inspection used because desktop capture/input geometry was unavailable.

## Task 3: Local delivery
Files: scripts/build.ps1, README.md, docs/HANDOFF.md, verification notes.
- [x] Run Release build and whole test suite. Independent source review approved with no actionable findings.
- [x] Build a local self-contained win-x64 executable (no remote publication), launch and verify it.
- [x] Document source/executable paths, startup/build instructions, safety boundaries, exact verification and remaining work.
