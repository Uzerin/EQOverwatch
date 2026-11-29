using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Services;
using EQOverwatch.Core.Settings;

namespace EQOverwatch.App.ViewModels;

/// <summary>A chat channel tick box in the CH chain's Listen in list.</summary>
public sealed partial class ChainChannelOption : ObservableObject
{
    private readonly Action _changed;

    public ChainChannelOption(string key, string label, bool isChecked, Action changed)
    {
        Key = key;
        Label = label;
        _isChecked = isChecked;
        _changed = changed;
    }

    public string Key { get; }

    public string Label { get; }

    [ObservableProperty]
    private bool _isChecked;

    partial void OnIsCheckedChanged(bool value) => _changed();
}

// The CH chain's Listen in: which chat channels a call counts in (Raid to start), from the built-in ones and the channels the
// characters joined (read from "Channels:" lines in the logs).
public sealed partial class MainViewModel
{
    private readonly HashSet<string> _chainChannels = new(StringComparer.Ordinal) { "raid" };
    private int _chatChannelsChanged;

    public ObservableCollection<ChainChannelOption> ChainBuiltInChannels { get; } = new();

    public ObservableCollection<ChainChannelOption> ChainJoinedChannels { get; } = new();

    /// <summary>"Raid, Auction and chchain".</summary>
    private string ChainChannelsText()
    {
        var labels = ChChainSettings.BuiltInChannels.Where(c => _chainChannels.Contains(c.Key)).Select(c => c.Label)
            .Concat(_chainChannels.Where(c => !ChChainSettings.BuiltInChannels.Any(b => b.Key == c)).Order()).ToList();
        return labels.Count <= 1 ? string.Concat(labels) : string.Join(", ", labels.Take(labels.Count - 1)) + " and " + labels[^1];
    }

    private void RestoreChainChannels(ChChainSettings chain)
    {
        _chainChannels.Clear();
        foreach (string c in chain.Channels)
        {
            _chainChannels.Add(c);
        }

        _pipeline.ChatChannels.Add(chain.KnownChannels);
        _pipeline.ChatChannels.Changed += () => Interlocked.Exchange(ref _chatChannelsChanged, 1);
        RebuildChainChannelOptions();
    }

    private void RebuildChainChannelOptions()
    {
        ChainBuiltInChannels.Clear();
        foreach ((string key, string label) in ChChainSettings.BuiltInChannels)
        {
            ChainBuiltInChannels.Add(new ChainChannelOption(key, label, _chainChannels.Contains(key), OnChainChannelsTicked));
        }

        ChainJoinedChannels.Clear();
        foreach (string name in _pipeline.ChatChannels.Known.Concat(_chainChannels.Where(c => !ChChainSettings.BuiltInChannels.Any(b => b.Key == c)))
                     .Distinct().Order())
        {
            ChainJoinedChannels.Add(new ChainChannelOption(name, name, _chainChannels.Contains(name), OnChainChannelsTicked));
        }
    }

    private void OnChainChannelsTicked()
    {
        _chainChannels.Clear();
        foreach (ChainChannelOption option in ChainBuiltInChannels.Concat(ChainJoinedChannels).Where(o => o.IsChecked))
        {
            _chainChannels.Add(option.Key);
        }

        UpdateChainCheck();
        OnChainSettingChanged();
    }

    /// <summary>At start: the channels named near the end of each log, in the background.</summary>
    private void ReadJoinedChannels()
    {
        IReadOnlyList<string> paths = ExistingLogPaths();
        ChatChannelBook book = _pipeline.ChatChannels;
        _ = Task.Run(() =>
        {
            foreach (string path in paths)
            {
                book.Add(ChatChannelBook.FromLogTail(path));
            }
        });
    }

    /// <summary>Every tick: newly seen channels join the list.</summary>
    private void RefreshChainChannels()
    {
        if (Interlocked.Exchange(ref _chatChannelsChanged, 0) == 1)
        {
            RebuildChainChannelOptions();
            RequestSave();
        }
    }
}
