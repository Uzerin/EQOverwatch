using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Settings;
using EQOverwatch.Core.Sharing.Import;

namespace EQOverwatch.App.ViewModels;

// Importing GINA, EQLogParser and NAG triggers.
public sealed partial class MainViewModel
{
    private static readonly Lazy<HttpClient> ShareHttp = new(() => new HttpClient { Timeout = TimeSpan.FromSeconds(60) });

    /// <summary>Asks the window to open the Import triggers window (with triggers already read, or null to pick a source).</summary>
    public event Action<TriggerImportViewModel>? ImportTriggersRequested;

    [RelayCommand]
    private void OpenTriggerImport() => ImportTriggersRequested?.Invoke(NewTriggerImport());

    private TriggerImportViewModel NewTriggerImport() =>
        new(Rules.Select(r => r.ToRule()), AddImportedTriggers);

    /// <summary>Adds the triggers the import window picked, in their own folders.</summary>
    private void AddImportedTriggers(IReadOnlyList<TriggerRule> rules, string note)
    {
        TriggerRuleViewModel? first = null;
        foreach (TriggerRule rule in rules)
        {
            TriggerRuleViewModel row = CreateRule(rule);
            Rules.Add(row);
            first ??= row;
        }

        if (first is not null)
        {
            SelectedRule = first;
            OnRulesChanged();
        }

        int on = rules.Count(r => r.IsEnabled);
        StatusMessage = $"Imported {rules.Count:N0} trigger{(rules.Count == 1 ? string.Empty : "s")} ({on:N0} on)."
            + (GroupTriggersByFolder ? string.Empty : " Tick \"Group by my own folders\" to see them in their groups.") + note;
    }

    /// <summary>Downloads the triggers a NAG or EQLogParser share key points to and opens them in the import window.</summary>
    private async Task OpenForeignPackAsync(ForeignShareKey key, string sender)
    {
        string app = ForeignTriggerSet.AppName(key.App);
        StatusMessage = $"Downloading {sender}'s {app} triggers…";
        try
        {
            ForeignTriggerSet set = await ForeignShareKeys.DownloadAsync(ShareHttp.Value, key);
            TriggerImportViewModel import = NewTriggerImport();
            import.Show(set with { Source = $"shared by {sender}" });
            StatusMessage = $"{sender}'s {app} triggers are ready to import.";
            ImportTriggersRequested?.Invoke(import);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException or System.Text.Json.JsonException or IOException)
        {
            StatusMessage = $"{sender}'s {app} triggers could not be downloaded: {ex.Message}";
        }
    }
}
