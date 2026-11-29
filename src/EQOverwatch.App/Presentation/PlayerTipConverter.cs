using System.Globalization;
using System.Windows.Data;

namespace EQOverwatch.App.Presentation;

/// <summary>A player name cell's tooltip ("Quillwick · 65 Magician · &lt;Quiet Lantern&gt;"); none when nothing is known about the name.</summary>
public sealed class PlayerTipConverter : IValueConverter
{
    /// <summary>Set by the main view model: the tip for a name, or null.</summary>
    public static Func<string, string?>? Lookup { get; set; }

    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string name && Lookup is { } lookup ? lookup(name) : null;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
