using System.Globalization;
using System.Windows.Data;
using EQOverwatch.Core.Tlp;

namespace EQOverwatch.App.Presentation;

/// <summary>Shows a server's log name as its proper name ("frostreaver" → "Frostreaver") without changing the value behind it.</summary>
public sealed class ServerNameConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string server ? ServerNames.Display(server) : value;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>"Frostreaver · 31 players · 4 today": a server's proper name, its players in the last 30 days and today (values: server, counts).</summary>
public sealed class ServerPlayersConverter : IMultiValueConverter
{
    public object? Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length == 0 || values[0] is not string server)
        {
            return values.Length > 0 ? values[0] : null;
        }

        string name = ServerNames.Display(server);
        if (values.Length < 2 || values[1] is not IReadOnlyDictionary<string, ServerPlayerCount> counts
            || !counts.TryGetValue(server, out ServerPlayerCount n) || n.Total <= 0)
        {
            return name;
        }

        string text = $"{name} · {n.Total.ToString("N0", culture)} player{(n.Total == 1 ? string.Empty : "s")}";
        return n.Today > 0 ? $"{text} · {n.Today.ToString("N0", culture)} today" : text;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A server's app players in the last 30 days and today.</summary>
public readonly record struct ServerPlayerCount(int Total, int Today);
