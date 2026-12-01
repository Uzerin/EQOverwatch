using System.Collections.ObjectModel;

namespace EQOverwatch.App.ViewModels;

public partial class MainViewModel
{
    /// <summary>The DPS overlay's mob HP bar color unless changed in the Colors window.</summary>
    public const string DefaultMobHpBarHex = "#C62828";

    /// <summary>Overlay colors edited in the Colors window (the mob HP bar).</summary>
    public ObservableCollection<AttackColorEditorViewModel> OverlayColors { get; } = new();

    /// <summary>The mob HP bar's color, #RRGGBB.</summary>
    public string MobHpBarHex => OverlayColors.FirstOrDefault()?.Hex ?? DefaultMobHpBarHex;

    /// <summary>Raised with the new color when the mob HP bar's color is changed.</summary>
    public event Action<string>? MobHpBarColorChanged;

    private void RestoreOverlayColors(string? saved)
    {
        OverlayColors.Clear();
        OverlayColors.Add(new AttackColorEditorViewModel("MobHpBar", "Mob HP bar", DefaultMobHpBarHex, saved ?? string.Empty, (_, _) =>
        {
            MobHpBarColorChanged?.Invoke(MobHpBarHex);
            SaveUnlessRestoring();
        }));
        MobHpBarColorChanged?.Invoke(MobHpBarHex);
    }
}
