using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.GameNotes;

namespace EQOverwatch.App.ViewModels;

/// <summary>One post in the News list.</summary>
public sealed record NewsRow(GameNote Note, string Date)
{
    public string Title => Note.Title;
}

/// <summary>One server on the Server Status tab.</summary>
public sealed record ServerStatusRow(string Name, string Type, string Status, Brush Dot, string Population, string Updated, bool IsMine);

// Game Updates' News tab (the forum's News and Announcements, opening posts only) and Server Status tab (the official status feed).
public sealed partial class MainViewModel
{
    /// <summary>News reads posts started in the last year (the board goes back to 2012).</summary>
    public static readonly TimeSpan NewsAge = TimeSpan.FromDays(365);

    public static readonly TimeSpan ServerStatusEvery = TimeSpan.FromMinutes(5);

    private static readonly Brush UpDot = Frozen(Color.FromRgb(0x3F, 0xB9, 0x50));
    private static readonly Brush DownDot = Frozen(Color.FromRgb(0xF8, 0x51, 0x49));
    private static readonly Brush LockedDot = Frozen(Color.FromRgb(0xE3, 0xB3, 0x41));
    private static readonly Brush UnknownDot = Frozen(Color.FromRgb(0x7D, 0x85, 0x90));

    private GameNoteService? _news;
    private DateTime _newsLastChecked;
    private Func<CancellationToken, Task<string>>? _serverStatusGet;
    private IReadOnlyList<ServerStatus>? _serverStatus;
    private DateTime _nextServerStatusUtc;
    private DateTime _serverStatusLastChecked;
    private bool _checkingServerStatus;

    public ObservableCollection<NewsRow> NewsRows { get; } = new();

    public ObservableCollection<GameNoteLine> NewsLines { get; } = new();

    public ObservableCollection<ServerStatusRow> ServerStatusRows { get; } = new();

    [ObservableProperty]
    private string _newsSearch = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenNewsCommand))]
    private NewsRow? _selectedNews;

    [ObservableProperty]
    private string _newsHeader = string.Empty;

    [ObservableProperty]
    private string _newsStatus = "News has not been read yet.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckNewsNowCommand))]
    private bool _isCheckingNews;

    [ObservableProperty]
    private string _serverStatusText = "Server status has not been checked yet.";

    /// <summary>A pop-up when a server you play goes down or comes back up.</summary>
    [ObservableProperty]
    private bool _serverStatusAlerts = true;

    /// <summary>0 = News, 1 = Patch Notes, 2 = Server Status, 3 = Events.</summary>
    [ObservableProperty]
    private int _selectedGameUpdatesTab;

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public void ConfigureNews(GameNoteService service)
    {
        _news = service;
        service.Changed += () => System.Windows.Application.Current?.Dispatcher.BeginInvoke(RebuildNews);
        RebuildNews();
    }

    /// <summary>Switches on Server Status with what downloads the feed.</summary>
    public void ConfigureServerStatus(Func<CancellationToken, Task<string>> get)
    {
        _serverStatusGet = get;
        _nextServerStatusUtc = DateTime.MinValue;
    }

    partial void OnNewsSearchChanged(string value) => RebuildNews();

    partial void OnSelectedNewsChanged(NewsRow? value) => ShowNews(value);

    partial void OnServerStatusAlertsChanged(bool value)
    {
        if (!_restoring)
        {
            RequestSave();
        }
    }

    partial void OnSelectedGameUpdatesTabChanged(int value)
    {
        if (value == 2 && DateTime.UtcNow - _serverStatusLastChecked.ToUniversalTime() > TimeSpan.FromMinutes(1))
        {
            _ = CheckServerStatusAsync(); // fresh when the tab is opened
        }
        else if (value == EventsTab)
        {
            RefreshEventCharacters();
        }
    }

    // ───────────── News ─────────────

    /// <summary>Reads the board for new posts (with the patch notes check and by Check now).</summary>
    public async Task CheckNewsAsync()
    {
        if (_news is null || IsCheckingNews)
        {
            return;
        }

        IsCheckingNews = true;
        var progress = new Progress<string>(text => NewsStatus = text.Replace("notes", "posts", StringComparison.Ordinal));
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(_news.IsComplete ? 5 : 20));
            await _news.CheckAsync(progress, cancel.Token);
            _newsLastChecked = DateTime.Now;
            RebuildNews();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or System.IO.InvalidDataException)
        {
            RebuildNews();
            NewsStatus = "Couldn't read the EverQuest forums right now; trying again later. " + NewsSummary();
        }
        finally
        {
            IsCheckingNews = false;
        }
    }

    private bool CanCheckNews() => _news is not null && !IsCheckingNews;

    [RelayCommand(CanExecute = nameof(CanCheckNews))]
    private Task CheckNewsNow() => CheckNewsAsync();

    private bool CanOpenNews() => SelectedNews is not null;

    [RelayCommand(CanExecute = nameof(CanOpenNews))]
    private void OpenNews()
    {
        if (SelectedNews is { } row)
        {
            _openUrl?.Invoke(row.Note.Url);
        }
    }

    private void RebuildNews()
    {
        if (_news is null)
        {
            return;
        }

        IReadOnlyList<GameNote> posts = _news.Notes;
        string[] words = NewsSearch.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        CultureInfo c = CultureInfo.CurrentCulture;
        long keep = SelectedNews is { } chosen && NewsRows.IndexOf(chosen) > 0 ? chosen.Note.Id : 0;
        var rows = posts
            .Where(n => words.All(w => n.Title.Contains(w, StringComparison.OrdinalIgnoreCase) || n.Body.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .Select(n => new NewsRow(n, n.PostedUtc == default ? string.Empty : n.PostedUtc.ToLocalTime().ToString("MMM d, yyyy", c)))
            .ToList();
        if (!rows.Select(r => r.Note.Id).SequenceEqual(NewsRows.Select(r => r.Note.Id)))
        {
            NewsRows.Clear();
            foreach (NewsRow row in rows)
            {
                NewsRows.Add(row);
            }

            SelectedNews = NewsRows.FirstOrDefault(r => r.Note.Id == keep) ?? NewsRows.FirstOrDefault();
        }

        ShowNews(SelectedNews);
        if (!IsCheckingNews)
        {
            NewsStatus = NewsSummary();
        }
    }

    private string NewsSummary()
    {
        if (_news is null || _news.Notes.Count == 0)
        {
            return "News has not been read yet.";
        }

        CultureInfo c = CultureInfo.CurrentCulture;
        int all = _news.Notes.Count;
        string shown = NewsRows.Count == all ? $"{all:N0} posts" : $"{NewsRows.Count:N0} of {all:N0} posts";
        string check = _newsLastChecked == default ? string.Empty : $" · checked {_newsLastChecked.ToString("t", c)}";
        return $"{shown} from the last year{check}. The opening post of each thread from the EverQuest forums' News and Announcements.";
    }

    private void ShowNews(NewsRow? row)
    {
        NewsLines.Clear();
        if (row is null)
        {
            NewsHeader = string.Empty;
            return;
        }

        NewsHeader = row.Note.Title;
        string[] words = NewsSearch.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (GameNoteLine line in NoteLines(row.Note.Body, words))
        {
            NewsLines.Add(line);
        }

        if (row.Note.Body.Length == 0)
        {
            NewsLines.Add(new GameNoteLine("This post has no text; open it on the forums.", false, 0, false, false));
        }
    }

    /// <summary>A post's text as lines for the reader (shared by Patch Notes and News).</summary>
    private static IEnumerable<GameNoteLine> NoteLines(string body, string[] words)
    {
        foreach (string raw in body.Split('\n'))
        {
            bool heading = raw.StartsWith("## ", StringComparison.Ordinal);
            string text = heading ? raw[3..] : raw;
            int spaces = text.Length - text.TrimStart(' ').Length;
            text = text.TrimStart(' ');
            bool bullet = text.StartsWith("• ", StringComparison.Ordinal);
            bool match = words.Length > 0 && words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
            yield return new GameNoteLine(text, heading, bullet ? 8 + (spaces * 8) : 0, bullet, match);
        }
    }

    // ───────────── Server Status ─────────────

    [RelayCommand]
    private Task CheckServerStatusNow() => CheckServerStatusAsync();

    /// <summary>Called on the app's regular refresh: reads the feed every 5 minutes.</summary>
    private void RefreshServerStatus(DateTime nowUtc)
    {
        if (_serverStatusGet is null || nowUtc < _nextServerStatusUtc)
        {
            return;
        }

        _nextServerStatusUtc = nowUtc + ServerStatusEvery;
        _ = CheckServerStatusAsync();
    }

    /// <summary>The servers you play: those with a log written in the last 14 days (log names such as "frostreaver" or "bertox").</summary>
    private IReadOnlyList<string> MyServers()
    {
        DateTime now = DateTime.UtcNow;
        if (_myServers is { } kept && now - _myServersAt < TimeSpan.FromMinutes(1))
        {
            return kept;
        }

        DateTime since = now.AddDays(-14);
        _myServersAt = now;
        return _myServers = Logs.Where(l => l.ServerName.Length > 0 && SafeLastWrite(l.FilePath) >= since)
            .Select(l => l.ServerName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private IReadOnlyList<string>? _myServers;
    private DateTime _myServersAt;

    /// <summary>
    /// The servers shared data is downloaded for: those played in the last two weeks (all of them when none were), so logs left over
    /// from other servers don't each download it.
    /// </summary>
    private List<string> DownloadServers(IEnumerable<string> servers)
    {
        List<string> all = servers.ToList();
        IReadOnlyList<string> mine = MyServers();
        List<string> recent = all.Where(s => mine.Contains(s, StringComparer.OrdinalIgnoreCase)).ToList();
        return recent.Count > 0 ? recent : all;
    }

    public async Task CheckServerStatusAsync()
    {
        if (_serverStatusGet is not { } get || _checkingServerStatus)
        {
            return;
        }

        _checkingServerStatus = true;
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            string json = await get(cancel.Token);
            IReadOnlyList<ServerStatus> now = ServerStatus.Parse(json);
            IReadOnlyList<string> mine = MyServers();
            foreach ((ServerStatus server, bool cameUp) in ServerStatus.Changes(_serverStatus, now, mine))
            {
                if (ServerStatusAlerts)
                {
                    NoticeRequested?.Invoke(new NoticeInfo(cameUp ? $"{server.Name} is up" : $"{server.Name} is down",
                        cameUp ? $"{server.Name} came back up ({server.StatusText}{(server.Population == "—" ? string.Empty : ", " + server.Population.ToLowerInvariant() + " population")})."
                               : $"{server.Name} went down."));
                }
            }

            _serverStatus = now;
            _serverStatusLastChecked = DateTime.Now;
            ShowServerStatus();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or System.IO.InvalidDataException
            or System.Text.Json.JsonException)
        {
            ServerStatusText = "Couldn't read the server status right now; trying again in 5 minutes."
                + (_serverStatusLastChecked == default ? string.Empty : $" Shown: as of {_serverStatusLastChecked.ToString("t", CultureInfo.CurrentCulture)}.");
        }
        finally
        {
            _checkingServerStatus = false;
        }
    }

    private void ShowServerStatus()
    {
        if (_serverStatus is not { } list)
        {
            return;
        }

        IReadOnlyList<string> mine = MyServers();
        var rows = list
            .Select(s => new ServerStatusRow(s.Name, s.Group, s.StatusText,
                s.Status == "down" ? DownDot : s.Status == "locked" ? LockedDot : s.IsUp ? UpDot : UnknownDot,
                s.Population, Ago(s.AgeSeconds), s.IsOneOf(mine)))
            .OrderBy(r => r.IsMine ? 0 : 1)
            .ToList();
        ServerStatusRows.Clear();
        foreach (ServerStatusRow row in rows)
        {
            ServerStatusRows.Add(row);
        }

        int down = list.Count(s => s.Status == "down");
        ServerStatusText = $"{list.Count(s => s.IsUp):N0} of {list.Count:N0} servers up{(down > 0 ? $" · {down:N0} down" : string.Empty)} · "
            + $"checked {_serverStatusLastChecked.ToString("t", CultureInfo.CurrentCulture)}, every 5 minutes. ★ servers you played on in the last two weeks are listed first.";
    }

    private static string Ago(int seconds) =>
        seconds < 90 ? "1 min ago"
        : seconds < 3600 ? $"{seconds / 60} min ago"
        : seconds < 172800 ? $"{seconds / 3600} h ago"
        : $"{seconds / 86400} days ago";
}
