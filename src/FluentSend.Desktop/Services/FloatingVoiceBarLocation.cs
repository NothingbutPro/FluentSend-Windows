using System.Text.Json;
using System.Windows;

namespace FluentSend.Desktop.Services;

internal enum FloatingVoiceBarDock { Free, Bottom, Left, Right }

internal sealed record FloatingVoiceBarLocation(FloatingVoiceBarDock Dock, string? Monitor, double X, double Y)
{
    internal static FloatingVoiceBarLocation Default { get; } = new(FloatingVoiceBarDock.Free, null, 0.5, 0.5);

    internal Point Place(Rect workArea, Size size, double dpiScale)
    {
        var travel = Travel(workArea, size);
        if (Monitor is null && Dock == FloatingVoiceBarDock.Free)
        {
            var inset = 18 * dpiScale;
            return Round(workArea.Left + Math.Max(0, travel.Width - inset),
                workArea.Top + Math.Max(0, travel.Height - inset));
        }

        var x = Dock switch
        {
            FloatingVoiceBarDock.Left => 0,
            FloatingVoiceBarDock.Right => 1,
            _ => X
        };
        var y = Dock == FloatingVoiceBarDock.Bottom ? 1 : Y;
        return Round(workArea.Left + x * travel.Width, workArea.Top + y * travel.Height);
    }

    internal FloatingVoiceBarLocation WithPosition(string monitor, Rect workArea, Size size, Point position)
    {
        var travel = Travel(workArea, size);
        return this with
        {
            Monitor = monitor,
            X = travel.Width == 0 ? X : Math.Clamp((position.X - workArea.Left) / travel.Width, 0, 1),
            Y = travel.Height == 0 ? Y : Math.Clamp((position.Y - workArea.Top) / travel.Height, 0, 1)
        };
    }

    private static Size Travel(Rect workArea, Size size) =>
        new(Math.Max(0, workArea.Width - size.Width), Math.Max(0, workArea.Height - size.Height));

    private static Point Round(double x, double y) => new(Math.Round(x), Math.Round(y));

    internal string Serialize() => JsonSerializer.Serialize(this);

    internal static FloatingVoiceBarLocation Parse(string? value)
    {
        if (value is null) return Default;
        try
        {
            var location = JsonSerializer.Deserialize<FloatingVoiceBarLocation>(value);
            return location is not null && Enum.IsDefined(location.Dock) &&
                   location.X is >= 0 and <= 1 && location.Y is >= 0 and <= 1
                ? location
                : Default;
        }
        catch (JsonException)
        {
            return Default;
        }
    }

    internal static FloatingVoiceBarLocation Load(UserSettingsStore? store = null)
    {
        var settings = (store ?? new UserSettingsStore()).Load();
        return settings.FloatingBarPlacement ?? Default;
    }

    internal void Save(UserSettingsStore? store = null)
    {
        (store ?? new UserSettingsStore()).Update(current => current with
        {
            FloatingBarPlacement = this
        });
    }
}
