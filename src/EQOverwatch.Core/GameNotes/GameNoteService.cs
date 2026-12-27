using System.Text.Json;

namespace EQOverwatch.Core.GameNotes;

/// <summary>
/// Keeps a local copy of the EverQuest forums' Game Update Notes: Live board. The first check reads every list page and every note; later
/// checks read list pages from the newest until one shows a note already kept, and fetch only the new notes. Notes are saved to
/// <c>gamenotes.json</c> as they come in, so a check that stops halfway carries on next time.
/// </summary>
public sealed class GameNoteService
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>
    /// Raised when the list reader starts finding threads it used to skip, so a board read by age reads its list once more.
    /// 1: threads with a curly apostrophe in their address (1.33.3).
    /// </summary>
    private const int Reader = 1;

    private readonly Func<string, CancellationToken, Task<string>> _get;
    private readonly string? _path;
    private readonly TimeSpan _pause;
    private readonly string _forumUrl;
    private readonly TimeSpan? _firstReadAge;
    private readonly Func<DateTime> _clock;
    private readonly object _gate = new();
    private List<GameNote> _notes = new();
    private bool _complete;
    private int _running;

    /// <param name="get">Downloads a page (the full address) and returns its HTML.</param>
    /// <param name="path">Where the notes are saved; null keeps them in memory only.</param>
    /// <param name="pause">The wait between page reads, to go easy on the forum.</param>
    /// <param name="forumUrl">The board to read (the Game Update Notes board unless given).</param>
    /// <param name="firstReadAge">When given, only threads started this recently are read (and the list read stops past them).</param>
    public GameNoteService(Func<string, CancellationToken, Task<string>> get, string? path, TimeSpan pause, string forumUrl = GameNote.ForumUrl,
        TimeSpan? firstReadAge = null, Func<DateTime>? clock = null)
    {
        _get = get ?? throw new ArgumentNullException(nameof(get));
        _path = path;
        _pause = pause;
        _forumUrl = forumUrl;
        _firstReadAge = firstReadAge;
        _clock = clock ?? (() => DateTime.UtcNow);
        Load();
    }

    /// <summary>Raised (on a worker thread) after notes were added.</summary>
    public event Action? Changed;

    /// <summary>The kept notes, newest first.</summary>
    public IReadOnlyList<GameNote> Notes
    {
        get
        {
            lock (_gate)
            {
                return _notes.ToArray();
            }
        }
    }

    /// <summary>True once every list page has been read at least once.</summary>
    public bool IsComplete
    {
        get
        {
            lock (_gate)
            {
                return _complete;
            }
        }
    }

    public bool IsChecking => Volatile.Read(ref _running) == 1;

    /// <summary>
    /// Reads the board for new notes. <paramref name="progress"/> hears "Reading notes 12 of 389…". Returns how many notes were added, or
    /// -1 when a check was already running. Errors end the check early (what was read is kept) and are thrown to the caller.
    /// </summary>
    public async Task<int> CheckAsync(IProgress<string>? progress, CancellationToken cancel)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
        {
            return -1;
        }

        try
        {
            HashSet<long> known;
            bool complete;
            lock (_gate)
            {
                known = _notes.Select(n => n.Id).ToHashSet();
                complete = _complete;
            }

            // 1. Find the notes not kept yet.
            DateTime? oldest = _firstReadAge is { } age ? _clock() - age : null; // old threads (pinned ones too) are left out every time
            var missing = new List<GameNoteListing>();
            int lastPage = 1;
            for (int page = 1; page <= lastPage && page <= 200; page++)
            {
                if (page > 1)
                {
                    await Task.Delay(_pause, cancel).ConfigureAwait(false);
                }

                progress?.Report($"Reading the list of notes, page {page}{(lastPage > 1 ? " of " + lastPage : string.Empty)}…");
                string html = await _get(_forumUrl + (page > 1 ? $"page-{page}" : string.Empty), cancel).ConfigureAwait(false);
                IReadOnlyList<GameNoteListing> listed = GameNoteParser.ParseList(html);
                if (page == 1)
                {
                    lastPage = GameNoteParser.LastPage(html, _forumUrl);
                    if (listed.Count == 0)
                    {
                        throw new InvalidDataException("The forum page did not list any notes.");
                    }
                }

                bool sawKnown = false;
                foreach (GameNoteListing l in listed)
                {
                    if (known.Contains(l.Id))
                    {
                        // The pinned FAQ is on every first page; only a known note further down means the rest are kept already.
                        sawKnown |= l.Id != listed[0].Id || listed.Count == 1;
                    }
                    else if (missing.All(m => m.Id != l.Id) && (oldest is not { } from || l.PostedUtc == default || l.PostedUtc >= from))
                    {
                        missing.Add(l);
                    }
                }

                // The list is in last-reply order: once a whole page had its last reply before the cut-off, no later page has a newer thread.
                if (oldest is { } cut && listed.Count > 0 && listed.All(l => l.LastPostUtc != default && l.LastPostUtc < cut))
                {
                    break;
                }

                if (complete && sawKnown)
                {
                    break;
                }
            }

            // 2. Read each new note, oldest first, saving as it goes.
            int added = 0;
            missing.Reverse();
            for (int i = 0; i < missing.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                GameNoteListing l = missing[i];
                progress?.Report($"Reading notes {i + 1:N0} of {missing.Count:N0}…");
                await Task.Delay(_pause, cancel).ConfigureAwait(false);
                string page = await _get(new GameNote(l.Id, l.Slug, l.Title, l.PostedUtc, string.Empty).Url, cancel).ConfigureAwait(false);
                string body = GameNoteParser.ParseThreadBody(page) ?? string.Empty;
                lock (_gate)
                {
                    _notes.RemoveAll(n => n.Id == l.Id);
                    _notes.Add(new GameNote(l.Id, l.Slug, l.Title, l.PostedUtc, body));
                    Sort();
                }

                added++;
                if (added % 20 == 0)
                {
                    Save();
                    Changed?.Invoke();
                }
            }

            lock (_gate)
            {
                _complete = true;
            }

            Save();
            if (added > 0)
            {
                Changed?.Invoke();
            }

            return added;
        }
        finally
        {
            if (Notes.Count > 0)
            {
                Save();
            }

            Volatile.Write(ref _running, 0);
        }
    }

    private void Sort() => _notes = _notes.OrderByDescending(n => n.PostedUtc).ThenByDescending(n => n.Id).ToList();

    private sealed record Saved(bool Complete, List<GameNote> Notes, int Reader = 0);

    private void Load()
    {
        if (_path is null || !File.Exists(_path))
        {
            return;
        }

        try
        {
            Saved? saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(_path), Json);
            if (saved?.Notes is { } notes)
            {
                lock (_gate)
                {
                    _notes = notes.Where(n => n is not null && n.Id > 0 && n.Title is not null && n.Slug is not null)
                        .Select(n => n with { Body = n.Body ?? string.Empty })
                        .ToList();
                    _complete = saved.Complete && (_firstReadAge is null || saved.Reader >= Reader);
                    Sort();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }

    private void Save()
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            Saved saved;
            lock (_gate)
            {
                saved = new Saved(_complete, _notes.ToList(), Reader);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(saved, Json));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
