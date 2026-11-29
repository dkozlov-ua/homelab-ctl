using Avalonia.Controls;
using Avalonia.Input.Platform;

namespace HomelabCtl.App.Services;

/// <summary>The clipboard of the window (or, on Android, the activity) the app shows in.</summary>
public sealed class TopLevelClipboard(Func<TopLevel?> topLevel) : IClipboardText
{
    public async Task SetTextAsync(string text)
    {
        if (topLevel()?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
    }

    public async Task<string?> GetTextAsync() =>
        topLevel()?.Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null;
}
