using System.Text.Json;
using System.Text.Json.Serialization;
using EQOverwatch.Core.Discovery;

namespace EQOverwatch.Core.Characters;

/// <summary>Everything the <c>/outputfile</c> files have told the app about one character. Each part has its own capture time.</summary>
public sealed class CharacterData
{
    public string Name { get; set; } = string.Empty;
    public string Server { get; set; } = string.Empty;

    /// <summary>"CLR", from the spellbook and missing-spells file names. Empty until one of them has been read.</summary>
    public string ClassCode { get; set; } = string.Empty;

    /// <summary>The name of the other PC this character's files came from, or empty when they were read on this PC.</summary>
    public string FromPc { get; set; } = string.Empty;

    public DateTime? InventoryUtc { get; set; }
    public List<InventoryItem> Inventory { get; set; } = new();
    public List<KeyRingEntry> KeyRing { get; set; } = new();

    /// <summary>Every inventory row in file order, empty slots included (shared bank too), for the picture of the inventory.</summary>
    public List<InventoryItem> InventoryLayout { get; set; } = new();

    public DateTime? SpellbookUtc { get; set; }
    public List<SpellListEntry> Spellbook { get; set; } = new();

    public DateTime? MissingUtc { get; set; }
    public List<SpellListEntry> Missing { get; set; } = new();

    public DateTime? AchievementsUtc { get; set; }
    public List<AchievementEntry> Achievements { get; set; } = new();

    /// <summary>Faction files per persona class code ("WAR").</summary>
    public Dictionary<string, FactionFileData> Factions { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Each class persona's own spellbook and missing spells, by class code ("CLR", "BRD"): the file names carry it. The lists above
    /// are the newest of any persona.
    /// </summary>
    public Dictionary<string, PersonaBooks> Personas { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Each class persona's worn gear (with its augments), by class code, from the newest inventory file written while that persona
    /// was on. Bags, bank and shared bank are the character's whatever persona is on, so only the worn slots are kept here.
    /// </summary>
    public Dictionary<string, PersonaWorn> Worn { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The capture time of the inventory file last filed under a persona, the persona's class code, and whether that was sure.</summary>
    public DateTime? WornFiledUtc { get; set; }

    public string WornFiledCode { get; set; } = string.Empty;

    public bool WornFiledSure { get; set; }

    /// <summary>A persona's worn gear, or null when no inventory file was written while it was on.</summary>
    public PersonaWorn? WornFor(string classCode) =>
        classCode.Length > 0 && Worn.TryGetValue(classCode, out PersonaWorn? worn) ? worn : null;

    /// <summary>The inventory rows that are not worn gear (bags, bank, shared bank), in file order.</summary>
    [JsonIgnore]
    public IEnumerable<InventoryItem> UnwornLayout => InventoryLayout.Where(r => !EQOverwatch.Core.Characters.InventoryLayout.IsWornRow(r.Location));

    /// <summary>A persona's spellbook and missing spells, or null when none of its files has been read.</summary>
    public PersonaBooks? Books(string classCode) =>
        classCode.Length > 0 && Personas.TryGetValue(classCode, out PersonaBooks? books) ? books
        : classCode.Length > 0 && classCode.Equals(ClassCode, StringComparison.OrdinalIgnoreCase)
            ? new PersonaBooks { SpellbookUtc = SpellbookUtc, Spellbook = Spellbook, MissingUtc = MissingUtc, Missing = Missing }
            : null;

    /// <summary>The newest capture time of any part, or null when nothing has been read.</summary>
    [JsonIgnore]
    public DateTime? NewestUtc => new[] { InventoryUtc, SpellbookUtc, MissingUtc, AchievementsUtc, Factions?.Values.Max(f => (DateTime?)f.CapturedUtc) }.Max();

    public bool Has(OutputFileKind kind) => kind switch
    {
        OutputFileKind.Inventory => InventoryUtc is not null,
        OutputFileKind.Spellbook => SpellbookUtc is not null,
        OutputFileKind.Achievements => AchievementsUtc is not null,
        OutputFileKind.Factions => Factions is { Count: > 0 },
        _ => MissingUtc is not null,
    };
}

/// <summary>One class persona's worn gear: the worn rows (augment sockets included) of an inventory file.</summary>
public sealed class PersonaWorn
{
    public DateTime CapturedUtc { get; set; }
    public List<InventoryItem> Rows { get; set; } = new();
}

/// <summary>One class persona's spellbook and missing spells.</summary>
public sealed class PersonaBooks
{
    public DateTime? SpellbookUtc { get; set; }
    public List<SpellListEntry> Spellbook { get; set; } = new();
    public DateTime? MissingUtc { get; set; }
    public List<SpellListEntry> Missing { get; set; } = new();
}

/// <summary>
/// The shared bank of one account on one server, from the newest inventory file of any character on it. Characters are on one account
/// when the player gave them the same account name, or (with no name) when their files show the same shared bank.
/// </summary>
public sealed class SharedBankData
{
    public string Server { get; set; } = string.Empty;
    public DateTime? CapturedUtc { get; set; }
    public string FromCharacter { get; set; } = string.Empty;
    public List<InventoryItem> Items { get; set; } = new();

    /// <summary>The account name the player typed, or empty.</summary>
    public string Account { get; set; } = string.Empty;

    /// <summary>The characters on the account, A-Z. Empty for a bank saved before accounts existed.</summary>
    public List<string> Characters { get; set; } = new();

    /// <summary>"Ream box", "Ream, Reamii, Reamiiv", "Abundance, Gobs, Mound +2", or "Shared bank (server)" for an old bank.</summary>
    [JsonIgnore]
    public string Label => Account.Length > 0 ? Account
        : Characters.Count > 0 ? NameList(Characters)
        : $"Shared bank ({Server})";

    /// <summary>Up to three names, then "+N".</summary>
    public static string NameList(IReadOnlyList<string> names) =>
        names.Count <= 3 ? string.Join(", ", names) : $"{string.Join(", ", names.Take(3))} +{names.Count - 3}";
}

/// <summary>
/// Reads the <c>/outputfile</c> files in the game folder and keeps the newest data per character: one JSON file per character
/// (<c>Name_server.json</c>) and one per server's shared bank (<c>shared_server.json</c>) in <c>directory</c>. With no directory
/// everything stays in memory. A file is only read again when it is newer than what was stored, so scanning is cheap.
/// </summary>
public sealed class CharacterDataStore
{
    private const string SharedPrefix = "shared_";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private readonly string? _directory;
    private readonly object _gate = new();
    private readonly Dictionary<string, CharacterData> _characters = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SharedBankData> _shared = new(StringComparer.OrdinalIgnoreCase);

    public CharacterDataStore(string? directory = null)
    {
        _directory = string.IsNullOrWhiteSpace(directory) ? null : directory;
        Load();
    }

    private Func<string, string, DateTime, (string ClassCode, bool Sure)>? _personaAt;

    /// <summary>
    /// Tells which persona (class code) was on for a character at a time, and whether that is sure (the log has been read). Worn gear
    /// filed while it was not sure is filed again once it is.
    /// </summary>
    public void SetPersonaResolver(Func<string, string, DateTime, (string ClassCode, bool Sure)> personaAt) => _personaAt = personaAt;

    /// <summary>Raised after a file was read and changed what is stored. May run on any thread.</summary>
    public event Action? Changed;

    /// <summary>The character's data (the one from the newest file when the name exists on several servers), or null.</summary>
    public CharacterData? Find(string name, string? server = null)
    {
        lock (_gate)
        {
            IEnumerable<CharacterData> matches = _characters.Values.Where(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(server))
            {
                matches = matches.Where(c => c.Server.Equals(server, StringComparison.OrdinalIgnoreCase));
            }

            return matches.OrderByDescending(c => c.NewestUtc ?? DateTime.MinValue).FirstOrDefault();
        }
    }

    /// <summary>Every character whose files have been read, as a snapshot.</summary>
    public IReadOnlyList<CharacterData> All()
    {
        lock (_gate)
        {
            return _characters.Values.ToList();
        }
    }

    private Func<string, string, string?>? _accountOf;

    /// <summary>Tells the account name the player gave a character (name, server), or null/empty when none was given.</summary>
    public void SetAccountResolver(Func<string, string, string?> accountOf) => _accountOf = accountOf;

    /// <summary>The shared bank of every account that has been read, as a snapshot.</summary>
    public IReadOnlyList<SharedBankData> SharedBanks()
    {
        lock (_gate)
        {
            return BuildAccountBanks();
        }
    }

    /// <summary>The newest shared bank on a server, or null.</summary>
    public SharedBankData? FindShared(string server) =>
        SharedBanks().Where(b => b.Server.Equals(server ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(b => b.CapturedUtc ?? DateTime.MinValue).FirstOrDefault();

    /// <summary>The shared bank of the account a character is on, or null when its inventory has not been read.</summary>
    public SharedBankData? FindShared(string name, string server) =>
        SharedBanks().FirstOrDefault(b => b.Server.Equals(server ?? string.Empty, StringComparison.OrdinalIgnoreCase)
                                          && b.Characters.Contains(name ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        ?? SharedBanks().FirstOrDefault(b => b.Characters.Count == 0 && b.Server.Equals(server ?? string.Empty, StringComparison.OrdinalIgnoreCase));

    /// <summary>The shared bank rows of a character's newest inventory file, empty slots left out.</summary>
    public static List<InventoryItem> SharedRows(CharacterData character) =>
        character.InventoryLayout.Where(r => r.IsShared && !r.Name.Equals("Empty", StringComparison.OrdinalIgnoreCase)).ToList();

    private static string Fingerprint(IEnumerable<InventoryItem> rows) =>
        string.Join("\n", rows.Select(r => $"{r.Location}|{r.ItemId}|{r.Count}"));

    /// <summary>
    /// Groups each server's characters into accounts: by the account name the player gave, else by an identical shared bank. A
    /// character with no name whose bank is the same as a named account's member joins that account. Must be called under the lock.
    /// </summary>
    private List<SharedBankData> BuildAccountBanks()
    {
        var banks = new List<SharedBankData>();
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (IGrouping<string, CharacterData> server in _characters.Values
                     .Where(c => c.InventoryUtc is not null && c.InventoryLayout.Any(r => r.IsShared))
                     .GroupBy(c => c.Server, StringComparer.OrdinalIgnoreCase))
        {
            covered.Add(server.Key);
            var named = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // character -> account
            var prints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // character -> bank fingerprint
            foreach (CharacterData c in server)
            {
                prints[c.Name] = Fingerprint(SharedRows(c));
                string account = (_accountOf?.Invoke(c.Name, c.Server) ?? string.Empty).Trim();
                if (account.Length > 0)
                {
                    named[c.Name] = account;
                }
            }

            string KeyOf(CharacterData c)
            {
                if (named.TryGetValue(c.Name, out string? account))
                {
                    return "a:" + account;
                }

                List<string> matches = named.Where(n => prints[n.Key] == prints[c.Name]).Select(n => n.Value)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                return matches.Count == 1 ? "a:" + matches[0] : "f:" + prints[c.Name];
            }

            foreach (IGrouping<string, CharacterData> account in server.GroupBy(KeyOf, StringComparer.OrdinalIgnoreCase))
            {
                CharacterData newest = account.OrderByDescending(c => c.InventoryUtc).First();
                banks.Add(new SharedBankData
                {
                    Server = newest.Server,
                    CapturedUtc = newest.InventoryUtc,
                    FromCharacter = newest.Name,
                    Account = account.Key.StartsWith("a:", StringComparison.Ordinal) ? account.Key[2..] : string.Empty,
                    Characters = account.Select(c => c.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
                    Items = SharedRows(newest),
                });
            }
        }

        banks.AddRange(_shared.Values.Where(b => !covered.Contains(b.Server)));
        return banks.OrderBy(b => b.Server, StringComparer.OrdinalIgnoreCase).ThenBy(b => b.Label, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Reads the character's output files from the game folder. Returns how many files changed what is stored.</summary>
    public int Scan(string? eqFolder, string name, string? server = null)
    {
        string folder = EqDirectoryScanner.Normalize(eqFolder);
        if (folder.Length == 0 || string.IsNullOrWhiteSpace(name) || !Directory.Exists(folder))
        {
            return 0;
        }

        int imported = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(folder, name + "_*"))
            {
                if (!CharacterOutputParser.TryParseFileName(file, out OutputFileInfo info)
                    || !info.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(server) && !info.Server.Equals(server, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                if (Import(file))
                {
                    imported++;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be listed is the same as one without files.
        }

        return imported;
    }

    /// <summary>Reads every output file in the game folder (at start-up). Returns how many files changed what is stored.</summary>
    public int ScanAll(string? eqFolder)
    {
        string folder = EqDirectoryScanner.Normalize(eqFolder);
        if (folder.Length == 0 || !Directory.Exists(folder))
        {
            return 0;
        }

        int imported = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(folder, "*_*-*"))
            {
                if (CharacterOutputParser.TryParseFileName(file, out _) && Import(file))
                {
                    imported++;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return imported;
    }

    /// <summary>
    /// Drops what is saved from output files that are no longer in the game folder: per kind (inventory, spellbook, missing spells),
    /// and a character left with nothing is forgotten. Characters whose files came from another PC are left alone, and nothing is
    /// removed when the folder is not set, cannot be listed, or does not look like a game folder. Returns how many parts were dropped.
    /// </summary>
    public int PruneMissingFiles(string? eqFolder)
    {
        string folder = EqDirectoryScanner.Normalize(eqFolder);
        if (folder.Length == 0 || !Directory.Exists(folder))
        {
            return 0;
        }

        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string file in Directory.EnumerateFiles(folder, "*_*-*"))
            {
                if (CharacterOutputParser.TryParseFileName(file, out OutputFileInfo info))
                {
                    present.Add(PresenceKey(info.Name, info.Server, info.Kind));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0; // a folder that cannot be listed says nothing about its files
        }

        if (present.Count == 0 && !LooksLikeGameFolder(folder))
        {
            return 0; // probably the wrong folder rather than one with every file deleted
        }

        int dropped = 0;
        var toSave = new List<CharacterData>();
        var toDelete = new List<string>();
        var sharedToDelete = new List<SharedBankData>();
        lock (_gate)
        {
            foreach (CharacterData data in _characters.Values.Where(c => c.FromPc.Length == 0).ToList())
            {
                bool changed = false;
                if (data.InventoryUtc is not null && !present.Contains(PresenceKey(data.Name, data.Server, OutputFileKind.Inventory)))
                {
                    data.Inventory = new List<InventoryItem>();
                    data.InventoryLayout = new List<InventoryItem>();
                    data.KeyRing = new List<KeyRingEntry>();
                    data.Worn.Clear();
                    data.WornFiledUtc = null;
                    data.InventoryUtc = null;
                    changed = true;
                    dropped++;
                }

                if (data.SpellbookUtc is not null && !present.Contains(PresenceKey(data.Name, data.Server, OutputFileKind.Spellbook)))
                {
                    data.Spellbook = new List<SpellListEntry>();
                    data.SpellbookUtc = null;
                    changed = true;
                    dropped++;
                }

                if (data.MissingUtc is not null && !present.Contains(PresenceKey(data.Name, data.Server, OutputFileKind.MissingSpells)))
                {
                    data.Missing = new List<SpellListEntry>();
                    data.MissingUtc = null;
                    changed = true;
                    dropped++;
                }

                if (data.Factions is { Count: > 0 } && !present.Contains(PresenceKey(data.Name, data.Server, OutputFileKind.Factions)))
                {
                    data.Factions.Clear();
                    changed = true;
                    dropped++;
                }

                if (data.AchievementsUtc is not null && !present.Contains(PresenceKey(data.Name, data.Server, OutputFileKind.Achievements)))
                {
                    data.Achievements = new List<AchievementEntry>();
                    data.AchievementsUtc = null;
                    changed = true;
                    dropped++;
                }

                if (!changed)
                {
                    continue;
                }

                if (data.NewestUtc is null)
                {
                    _characters.Remove(Key(data.Name, data.Server));
                    toDelete.Add($"{Key(data.Name, data.Server)}.json");
                }
                else
                {
                    toSave.Add(data);
                }
            }

            // A server's shared bank comes from inventory files: when none is left for the server, the bank goes too.
            foreach (SharedBankData bank in _shared.Values.ToList())
            {
                bool stillHeld = _characters.Values.Any(c => c.InventoryUtc is not null && c.Server.Equals(bank.Server, StringComparison.OrdinalIgnoreCase));
                if (!stillHeld)
                {
                    _shared.Remove(bank.Server);
                    sharedToDelete.Add(bank);
                    dropped++;
                }
            }
        }

        foreach (CharacterData data in toSave)
        {
            Save(data);
        }

        foreach (string file in toDelete)
        {
            Remove(file);
        }

        foreach (SharedBankData bank in sharedToDelete)
        {
            Remove($"{SharedPrefix}{bank.Server}.json");
        }

        if (dropped > 0)
        {
            Changed?.Invoke();
        }

        return dropped;
    }

    /// <summary>Forgets everything saved for one character. It comes back if its files are read again. Returns false when none was saved.</summary>
    public bool Forget(string name, string server)
    {
        bool removed;
        lock (_gate)
        {
            removed = _characters.Remove(Key(name, server));
        }

        if (!removed)
        {
            return false;
        }

        Remove($"{Key(name, server)}.json");
        Changed?.Invoke();
        return true;
    }

    private static string PresenceKey(string name, string server, OutputFileKind kind) => $"{name}|{server}|{kind}";

    private static bool LooksLikeGameFolder(string folder) =>
        Directory.Exists(EqDirectoryScanner.GetLogsFolder(folder))
        || EqDirectoryScanner.HasSpellsFile(folder)
        || File.Exists(Path.Combine(folder, "eqgame.exe"))
        || File.Exists(Path.Combine(folder, "eqclient.ini"));

    private void Remove(string fileName)
    {
        if (_directory is null)
        {
            return;
        }

        try
        {
            File.Delete(Path.Combine(_directory, fileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It is read again (and dropped again) next start.
        }
    }

    /// <summary>
    /// Reads one output file. Returns false when the name is not an output file, the file cannot be read, or what is stored is
    /// already as new as the file.
    /// </summary>
    public bool Import(string filePath, string? fromPc = null)
    {
        if (!CharacterOutputParser.TryParseFileName(filePath, out OutputFileInfo info))
        {
            return false;
        }

        DateTime stamp;
        List<string> lines;
        try
        {
            if (!File.Exists(filePath))
            {
                return false;
            }

            stamp = File.GetLastWriteTimeUtc(filePath);
            lines = ReadLines(filePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        CharacterData saveCharacter;
        SharedBankData? saveShared = null;

        lock (_gate)
        {
            string key = Key(info.Name, info.Server);
            if (!_characters.TryGetValue(key, out CharacterData? data))
            {
                data = new CharacterData { Name = info.Name, Server = info.Server };
            }

            bool changed = false;
            switch (info.Kind)
            {
                case OutputFileKind.Inventory:
                    // Data saved before the layout was kept is read again once, so the picture has its empty slots.
                    if (data.InventoryUtc is { } have && have >= stamp && data.InventoryLayout.Count > 0)
                    {
                        changed = FileWorn(data, have);
                        break;
                    }

                    InventoryFile file = CharacterOutputParser.ParseInventory(lines);
                    data.Inventory = file.Items.Where(i => !i.IsShared).ToList();
                    data.InventoryLayout = (file.Layout ?? file.Items).ToList();
                    data.KeyRing = file.KeyRing.ToList();
                    data.InventoryUtc = stamp;
                    FileWorn(data, stamp);
                    changed = true;

                    List<InventoryItem> sharedItems = file.Items.Where(i => i.IsShared).ToList();
                    if (!_shared.TryGetValue(info.Server, out SharedBankData? shared) || shared.CapturedUtc is null || shared.CapturedUtc < stamp)
                    {
                        saveShared = new SharedBankData { Server = info.Server, CapturedUtc = stamp, FromCharacter = info.Name, Items = sharedItems };
                        _shared[info.Server] = saveShared;
                    }

                    break;

                case OutputFileKind.Factions:
                {
                    data.Factions ??= new Dictionary<string, FactionFileData>(StringComparer.OrdinalIgnoreCase);
                    string persona = info.ClassCode;
                    if (data.Factions.TryGetValue(persona, out FactionFileData? haveFactions) && haveFactions.CapturedUtc >= stamp)
                    {
                        break;
                    }

                    data.Factions[persona] = new FactionFileData { CapturedUtc = stamp, Rows = CharacterOutputParser.ParseFactions(lines) };
                    changed = true;
                    break;
                }

                case OutputFileKind.Achievements:
                    // Data saved before the event achievements' steps were kept is read again once.
                    if (data.AchievementsUtc is { } haveAchievements && haveAchievements >= stamp
                        && !data.Achievements.Any(a => a.Steps > 0 && a.StepList is null
                            && a.Category.StartsWith(Events.GameEvents.EventCategory, StringComparison.OrdinalIgnoreCase)))
                    {
                        break;
                    }

                    data.Achievements = CharacterOutputParser.ParseAchievements(lines);
                    data.AchievementsUtc = stamp;
                    changed = true;
                    break;

                default:
                {
                    // Each persona keeps its own list; the character's own lists are the newest of any persona.
                    bool book = info.Kind == OutputFileKind.Spellbook;
                    PersonaBooks? persona = null;
                    if (info.ClassCode.Length > 0 && !data.Personas.TryGetValue(info.ClassCode, out persona))
                    {
                        data.Personas[info.ClassCode] = persona = new PersonaBooks();
                    }

                    List<SpellListEntry>? parsed = null;
                    if (persona is not null && !((book ? persona.SpellbookUtc : persona.MissingUtc) is { } havePersona && havePersona >= stamp))
                    {
                        parsed = CharacterOutputParser.ParseSpellList(lines);
                        if (book)
                        {
                            persona.Spellbook = parsed;
                            persona.SpellbookUtc = stamp;
                        }
                        else
                        {
                            persona.Missing = parsed;
                            persona.MissingUtc = stamp;
                        }

                        changed = true;
                    }

                    if (!((book ? data.SpellbookUtc : data.MissingUtc) is { } haveNewest && haveNewest >= stamp))
                    {
                        parsed ??= CharacterOutputParser.ParseSpellList(lines);
                        if (book)
                        {
                            data.Spellbook = parsed;
                            data.SpellbookUtc = stamp;
                        }
                        else
                        {
                            data.Missing = parsed;
                            data.MissingUtc = stamp;
                        }

                        if (info.ClassCode.Length > 0)
                        {
                            data.ClassCode = info.ClassCode;
                        }

                        changed = true;
                    }

                    break;
                }
            }

            if (!changed)
            {
                return false;
            }

            data.FromPc = fromPc ?? string.Empty;

            _characters[key] = data;
            saveCharacter = data;
        }

        Save(saveCharacter);
        if (saveShared is not null)
        {
            Save(saveShared);
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Files the worn rows of the stored inventory (captured at <paramref name="stamp"/>) under the persona that was on then. True when
    /// that changed anything. A filing that was not sure moves once the persona is known.
    /// </summary>
    private bool FileWorn(CharacterData data, DateTime stamp)
    {
        (string code, bool sure) = _personaAt?.Invoke(data.Name, data.Server, stamp) ?? (data.ClassCode, true);
        if (code.Length == 0)
        {
            code = data.ClassCode;
            sure = false;
        }

        bool sameFile = data.WornFiledUtc == stamp;
        if (sameFile && (data.WornFiledSure || !sure) && (data.WornFiledCode.Equals(code, StringComparison.OrdinalIgnoreCase) || !sure))
        {
            return false;
        }

        if (sameFile && data.WornFiledCode.Length > 0 && !data.WornFiledCode.Equals(code, StringComparison.OrdinalIgnoreCase)
            && data.Worn.TryGetValue(data.WornFiledCode, out PersonaWorn? misfiled) && misfiled.CapturedUtc == stamp)
        {
            data.Worn.Remove(data.WornFiledCode);
        }

        if (code.Length > 0 && !(data.Worn.TryGetValue(code, out PersonaWorn? kept) && kept.CapturedUtc > stamp))
        {
            data.Worn[code] = new PersonaWorn
            {
                CapturedUtc = stamp,
                Rows = data.InventoryLayout.Where(r => EQOverwatch.Core.Characters.InventoryLayout.IsWornRow(r.Location)).ToList(),
            };
        }

        data.WornFiledUtc = stamp;
        data.WornFiledCode = code;
        data.WornFiledSure = sure && code.Length > 0;
        return true;
    }

    private static string Key(string name, string server) => $"{name}_{server}";

    private static List<string> ReadLines(string path)
    {
        // EverQuest may still hold the file open; share it instead of failing.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var lines = new List<string>();
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            lines.Add(line);
        }

        return lines;
    }

    private void Load()
    {
        if (_directory is null || !Directory.Exists(_directory))
        {
            return;
        }

        foreach (string file in Directory.EnumerateFiles(_directory, "*.json"))
        {
            try
            {
                string json = File.ReadAllText(file);
                if (Path.GetFileName(file).StartsWith(SharedPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    SharedBankData? shared = JsonSerializer.Deserialize<SharedBankData>(json, JsonOptions);
                    if (shared is not null && shared.Server.Length > 0)
                    {
                        shared.Items ??= new List<InventoryItem>();
                        _shared[shared.Server] = shared;
                    }
                }
                else
                {
                    CharacterData? data = JsonSerializer.Deserialize<CharacterData>(json, JsonOptions);
                    if (data is not null && data.Name.Length > 0)
                    {
                        data.Inventory ??= new List<InventoryItem>();
                        data.KeyRing ??= new List<KeyRingEntry>();
                        data.Spellbook ??= new List<SpellListEntry>();
                        data.Missing ??= new List<SpellListEntry>();
                        data.Worn = new Dictionary<string, PersonaWorn>(data.Worn ?? new(), StringComparer.OrdinalIgnoreCase);
                        data.WornFiledCode ??= string.Empty;
                        _characters[Key(data.Name, data.Server)] = data;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // A damaged file is skipped; the next /outputfile read replaces it.
            }
        }
    }

    private void Save(CharacterData data) => Write($"{Key(data.Name, data.Server)}.json", JsonSerializer.Serialize(data, JsonOptions));

    private void Save(SharedBankData data) => Write($"{SharedPrefix}{data.Server}.json", JsonSerializer.Serialize(data, JsonOptions));

    private void Write(string fileName, string json)
    {
        if (_directory is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_directory);
            string path = Path.Combine(_directory, fileName);
            string temp = path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The data stays in memory and is read from the game folder again next time.
        }
    }
}
