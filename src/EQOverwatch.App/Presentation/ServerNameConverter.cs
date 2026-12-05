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

/// <summary>"Frostreaver · 18 sharing": a server's proper name and how many players shared drops for it lately (values: server, counts).</summary>
public sealed class ServerSharersConverter : IMultiValueConverter
{
    public object? Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length == 0 || values[0] is not string server)
        {
            return values.Length > 0 ? values[0] : null;
        }

        string name = ServerNames.Display(server);
        return values.Length > 1 && values[1] is IReadOnlyDictionary<string, int> sharers && sharers.TryGetValue(server, out int n) && n > 0
            ? $"{name} · {n.ToString("N0", culture)} sharing"
            : name;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
