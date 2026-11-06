# Quick rewrite from a Windows editor

1. Keep FluentSend open and select one passage in an editable field.
2. Press **Ctrl+Shift+F2**. Quick rewrite loads the selection when the editor provides it safely. For other fields, copy the passage in the editor and paste it into the compact draft yourself. You can also open a blank draft with **Quick rewrite** in the full app.
3. Choose a tone and select **Rewrite**. Live mode uses the same Windows session, backend, and shared credits as the full app. Development mock mode also applies to the compact window.
4. Review the preview. **Copy** copies it to the clipboard. **Paste to replace…** asks for confirmation before copying it. Switch to the original editor, verify that the intended text is still selected, and press **Ctrl+V**.

Change `SelectionShortcut` in `appsettings.json` beside the executable and restart. Use two or three distinct modifiers from Ctrl, Alt, and Shift with a letter, number, Space, or F1–F24 except F12. **Development** reports whether the shortcut registered. The sidebar action remains available if the shortcut is invalid or already taken.

## Editor and clipboard boundaries

- Automatic capture depends on the focused editor exposing one editable selection through Windows UI Automation. This includes supported Notepad and Word document controls and compatible Chrome text fields. App versions, field types, protected documents, and elevated or inaccessible windows can require manual copy and paste.
- Capture runs on explicit invocation. Windows checks the original window, focused control and its protection metadata before reading a bounded range. Password fields, read-only or hidden ranges, unknown providers, and multiple ranges fail closed. An unresponsive provider returns a fallback without blocking the rewrite window.
- Opening Quick rewrite leaves the clipboard untouched. Manual paste into the draft reads whatever the user chooses to paste. Copy and confirmed Paste to replace overwrite the clipboard with the reviewed preview. FluentSend does not save or restore previous clipboard contents.
- The final replacement is a paste you perform in the editor. You choose the target window and confirm the range because the supported editors do not expose an atomic selection replacement to FluentSend.
- Captured text stays in memory. The same explicit **Rewrite** action and error handling apply to both windows. Closing the compact window discards its draft.
