namespace EQOverwatch.App.ViewModels;

// The Planes of Power checklist (Progress tab).
public sealed partial class MainViewModel
{
    public const int PopFlagsProgressTab = 7;
    private PopFlagsViewModel? _popFlags;

    public PopFlagsViewModel PopFlags => _popFlags ??= new PopFlagsViewModel(new PopHost
    {
        Progress = _pipeline.Progress,
        Characters = () => Logs.Where(l => !l.IsRetired).Select(l => (l.CharacterName, l.ServerName)).ToList(),
        IsActive = name => _pipeline.Activity.IsActive(name, DateTime.UtcNow),
        Copy = text => _clipboard.SetText(text),
        Save = SaveUnlessRestoring,
    });

    private void RefreshPopFlags()
    {
        if (SelectedMainTab == ProgressTab && SelectedProgressTab == PopFlagsProgressTab)
        {
            PopFlags.OnTimer();
        }
    }
}
