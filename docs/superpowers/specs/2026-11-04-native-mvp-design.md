# FluentSend Windows native MVP

Build a local C# / WPF / .NET 10 desktop foundation at D:\Projects\FluentSend_Windows. The user's request is the implementation authorization; routine UI and architecture choices below are builder decisions.

## Experience
Use FluentSend's existing #040814 navy, #5D61FF indigo, #20D4FF cyan, and #9AA8C7 secondary text, verified read-only in the Android color resources. A compact navigation rail leads to Rewrite, Pair account, and Development. The main workspace has generous typography, input and result cards side by side, stacked below 1000 logical pixels. Native window controls, keyboard focus, text selection, scrolling and accessible names remain available.

Start empty with an optional sample. The user enters up to 10,000 UTF-16 code units, chooses Neutral, Professional, Friendly or Concise, and requests a rewrite. Show busy, cancel, success, validation and recoverable error states. Result is read-only but selectable. Copy is explicit; no background clipboard reads or writes. Clear and source/tone changes invalidate old results so stale text cannot be copied as current. Mock errors can be selected in Development for UI verification.

## Approaches
Chosen by builder: WPF with a small dependency-free MVVM core, interfaces and constructor injection. This permits useful portable tests without pulling a UI framework into the domain. An all-code-behind app would be initially shorter but makes async and privacy behavior harder to test. A larger DI/UI toolkit is unnecessary for this MVP. Use built-in WPF styling and vector marks, with no downloaded visual assets.

## Boundaries
Core owns rewrite contracts, mock transformation, settings validation, presentation state, pairing and selection seams. Desktop owns XAML, composition, explicit clipboard writes and local JSON loading. Tests own async state, validation, disabled live calls, configuration and future selection policy checks.

The mock performs deterministic illustrative editing, never an AI claim. A persistent MOCK badge and local processing note appear in the workspace. No HTTP transport is implemented or registered. The live API client always fails closed regardless of backend URL. Authentication has only an unavailable pairing interface: no QR payload, fake credentials, session storage, device identifiers, or invented endpoint contract.

Backend URL is development configuration only, with an environment override. Accept HTTPS without credentials/query/fragment and loopback HTTP for local development. Invalid configuration shows an error; mock rewriting remains usable. No text, credentials or clipboard contents are logged or persisted.

## Future cross-app workflow
No global hook, UI Automation capture, SendInput, or replacement is enabled. Interfaces reserve explicit invocation, capture, review and conditional replacement. A policy rejects unknown/password/read-only fields, missing explicit consent, expired captures, missing review approval and changed selection. Future adapters must revalidate the same process, control and exact selection immediately before replacement. Never use the clipboard as transport or restore it automatically. Detailed contract still requires a later security review and per-editor validation.

## Delivery and verification
Build Release, run xUnit tests, and produce a local self-contained win-x64 build in artifacts/local-win-x64 (no deployment or remote publishing). Launch the executable and check editing, tones, rewrite, error/recovery, navigation, resizing, cancellation and explicit Copy where feasible. Deliver README and short handoff with exact verification and outstanding secure pairing / editor integration work. Android and Backend remain unchanged.
