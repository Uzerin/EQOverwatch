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
