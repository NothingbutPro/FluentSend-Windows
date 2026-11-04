# Future explicit selection workflow

This build registers no global shortcut and captures or replaces no external text. `DisabledSelectionBridge` always refuses operations. `SelectionSafetyPolicy` is a pure guard for future work, not a secure editor integration by itself.

1. User explicitly invokes FluentSend while selecting text in another application. No background capture or clipboard polling.
2. An approved adapter inspects target metadata first. Reject password fields, unknown safety, read-only controls and missing identity **before requesting text**. For inaccessible/custom controls, fail closed.
3. Capture a bounded, ephemeral selection snapshot tied to a process and control. Never synthesize Ctrl+C, read clipboard contents, temporarily replace clipboard contents, or promise automatic clipboard restoration.
4. Open FluentSend and show captured input. User rewrites and reviews the output. Do not send text anywhere until the secure pairing and live API work has separately been authorized and implemented.
5. User explicitly approves the reviewed text and chooses Replace. Immediately revalidate the original process, control, field safety, editable state, exact text and selection range/version. The current policy requires matching target/text and a capture age of at most two minutes; it also rejects future-dated captures. A future adapter must add an editor-specific range identity/version check: matching text alone cannot distinguish two identical occurrences.
6. Perform conditional replacement only if the same selection is still active. If atomic revalidation/replacement cannot be guaranteed, leave the editor unchanged and let the user use explicit Copy. Reject focus changes, process exits, stale ranges, changed selection, inaccessible/protected controls and privilege boundary mismatches.

The existing interface reserves capture and replacement seams without choosing a Windows hotkey, UI Automation strategy, editor API or authentication mechanism. Review those choices and clipboard/privacy behavior explicitly in the later integration task. Test each supported editor and define undo behavior before enabling replacement. No adapters may identify this Windows installation using Android's device identity.
