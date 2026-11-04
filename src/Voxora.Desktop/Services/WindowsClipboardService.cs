using System.Windows;
using Voxora.Core.Presentation;

namespace Voxora.Desktop.Services;

internal sealed class WindowsClipboardService : IClipboardService
{
    public void SetText(string text) => Clipboard.SetText(text);
}
