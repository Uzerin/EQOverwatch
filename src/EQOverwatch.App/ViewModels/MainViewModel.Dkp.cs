using EQOverwatch.Core.Attendance;
using EQOverwatch.Core.Dkp;
using EQOverwatch.Core.Settings;

namespace EQOverwatch.App.ViewModels;

// Guild DKP (Raid tab).
public sealed partial class MainViewModel
{
    public const int DkpRaidTab = RaidLinkRaidTab + 1;
    private static readonly Guid DkpVoice = new("6b0f6a52-5d1c-4f37-9a8e-3f4b8f5f2d11");
    private DkpViewModel? _dkp;

    public DkpViewModel Dkp => _dkp ??= new DkpViewModel(new DkpHost
    {
        Now = () => _clock(),
        Characters = () => Logs.Select(l => new DkpOwnCharacter(l.CharacterName, l.ServerName, l.FilePath, l.IsRetired)).ToList(),
        Active = () =>
        {
            DateTime utc = DateTime.UtcNow;
            return Logs.Where(l => _pipeline.Activity.IsActive(l.CharacterName, utc)).Select(l => new DkpOwnCharacter(l.CharacterName, l.ServerName, l.FilePath)).ToList();
        },
        Folder = () => EQOverwatch.Core.Discovery.EqDirectoryScanner.Normalize(EqFolderPath),
        Confirm = (title, text) => _dialogs.Confirm(title, text),
        Copy = text => _clipboard.SetText(text),
        Speak = text => _pipeline.Triggers.PublishAudio(DkpVoice, "Guild DKP", string.Empty, text, DateTime.UtcNow),
        Save = SaveUnlessRestoring,
        ItemNames = () => _lootBuckets.Buckets.SelectMany(b => b.Items.Concat(b.Mobs.SelectMany(m => m.Items.Concat(m.Common))))
            .Concat(_pipeline.Drops.ItemNames()).Concat(_pipeline.Loot.Entries.Select(e => e.Item)),
        IsZone = name => LevelingZones().ByName(name).Count > 0,
        Notify = (title, text) => LiveNoticeRequested?.Invoke(new NoticeInfo(title, text), false),
        Raids = server =>
        {
            DateTime now = _clock();
            return _pipeline.LiveDps.Party.Save().Where(p => p.InRaid && p.Server.Equals(server, StringComparison.OrdinalIgnoreCase) && now - p.RaidSeen <= EQOverwatch.Core.Services.PartyTracker.RaidIdle)
                .Select(p => new DkpRaid(p.Owner, p.RaidJoined, p.Raid)).ToList();
        },
    });

    public void SetDkpClient(IDkpClient client) => Dkp.Client = client;

    private void RefreshDkp()
    {
        Dkp.SetVisible(SelectedMainTab == RaidTab && SelectedRaidTab == DkpRaidTab);
        while (_pipeline.DkpChat.Lines.TryDequeue(out DkpChatLine line))
        {
            Dkp.OnChatLine(line);
        }

        Dkp.OnTimer();
    }

    private void ReadDkpFiles(IReadOnlyList<(string Character, string FileName)> written)
    {
        foreach ((string character, string file) in written)
        {
            if (RaidRosterStore.TryParseFileName(file, out _, out _) || GuildRoster.TryParseFileName(file, out _, out _, out _))
            {
                Dkp.OnFileWritten(character, file);
            }
        }
    }
}
