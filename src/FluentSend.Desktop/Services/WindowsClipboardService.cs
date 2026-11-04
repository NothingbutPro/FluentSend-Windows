using System.Windows;
using FluentSend.Core.Presentation;

namespace FluentSend.Desktop.Services;

internal sealed class WindowsClipboardService : IClipboardService
{
    public void SetText(string text) => Clipboard.SetText(text);
}
