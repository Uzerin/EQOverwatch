using System.Text.Json;
using System.Text.Json.Serialization;

namespace EQOverwatch.Core.Dkp;

/// <summary>What a tick is worth and the lowest bid from an expansion's start on; no value keeps the one before it.</summary>
public sealed record DkpValue([property: JsonPropertyName("x")] int Expansion, [property: JsonPropertyName("f")] long From, [property: JsonPropertyName("d")] double? Dkp, [property: JsonPropertyName("m")] double? Minimum = null);

/// <summary>What the guild leader has set. Roles: officer, raid (raid leader) or member, by guild rank.</summary>
public sealed record DkpSettings(
    [property: JsonPropertyName("share")] bool Share,
    [property: JsonPropertyName("interval")] int Interval,
    [property: JsonPropertyName("values")] IReadOnlyList<DkpValue> Values,
    [property: JsonPropertyName("ranks")] IReadOnlyDictionary<string, string> Ranks,
    [property: JsonPropertyName("leaderRank")] string LeaderRank,
    [property: JsonPropertyName("bid")] int BidSeconds = 120,
    [property: JsonPropertyName("asks")] IReadOnlyList<DkpRankAsk>? Asks = null);

/// <summary>A rank that may have been renamed in the game, which the guild leader has to say. Role: what the old one may do.</summary>
public sealed record DkpRankAsk(
    [property: JsonPropertyName("old")] string Old,
    [property: JsonPropertyName("now")] string Now,
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("role")] string Role);

/// <summary>A character of the guild's roster with its DKP and how many of the ticks its player was there for.</summary>
public sealed record DkpMember(
    [property: JsonPropertyName("n")] string Name,
    [property: JsonPropertyName("l")] int Level,
    [property: JsonPropertyName("c")] string Class,
    [property: JsonPropertyName("r")] string Rank,
    [property: JsonPropertyName("a")] bool IsAlt,
    [property: JsonPropertyName("o")] string Note,
    [property: JsonPropertyName("m")] string Main,
    [property: JsonPropertyName("b")] bool LinkedByLeader,
    [property: JsonPropertyName("d")] double Dkp,
    [property: JsonPropertyName("x")] double? Percent30,
    [property: JsonPropertyName("y")] double? Percent90,
    [property: JsonPropertyName("j")] bool Joined,
    [property: JsonPropertyName("e")] string State,
    [property: JsonPropertyName("me")] bool IsMine,
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("g")] bool Earns = true);

/// <summary>An awarded tick. Only the newest ticks carry their names. Idle: those of them that didn't earn DKP.</summary>
public sealed record DkpTick(
    [property: JsonPropertyName("i")] long Id,
    [property: JsonPropertyName("t")] long Time,
    [property: JsonPropertyName("d")] double Dkp,
    [property: JsonPropertyName("by")] string By,
    [property: JsonPropertyName("c")] int Count,
    [property: JsonPropertyName("n")] IReadOnlyList<string> Names,
    [property: JsonPropertyName("u")] bool Undone,
    [property: JsonPropertyName("z")] IReadOnlyList<string>? Idle = null);

/// <summary>An item someone won.</summary>
public sealed record DkpItem(
    [property: JsonPropertyName("i")] long Id,
    [property: JsonPropertyName("t")] long Time,
    [property: JsonPropertyName("n")] string Winner,
    [property: JsonPropertyName("d")] double Dkp,
    [property: JsonPropertyName("item")] string Item,
    [property: JsonPropertyName("by")] string By,
    [property: JsonPropertyName("u")] bool Undone);

/// <summary>
/// What another member has to confirm: who leads a new guild and who may do what (<see cref="IsNew"/>), or a new guild leader. Number: changes with the
/// question. To: who leads; empty until an officer named the new leader. Said: this player's answer (yes, no or none).
/// </summary>
public sealed record DkpLeaderChange(
    [property: JsonPropertyName("new")] bool IsNew,
    [property: JsonPropertyName("n")] int Number,
    [property: JsonPropertyName("from")] string From,
    [property: JsonPropertyName("left")] bool Left,
    [property: JsonPropertyName("to")] string To,
    [property: JsonPropertyName("who")] string Who,
    [property: JsonPropertyName("no")] IReadOnlyList<string> No,
    [property: JsonPropertyName("can")] bool CanConfirm,
    [property: JsonPropertyName("said")] string Said);

/// <summary>A player waiting to be let in. <see cref="AnotherPc"/>: some of the characters (Has) belong to a player who is in already. CanPart: the leader may say it is another player.</summary>
public sealed record DkpWaiting(
    [property: JsonPropertyName("i")] string Id,
    [property: JsonPropertyName("n")] IReadOnlyList<string> Names,
    [property: JsonPropertyName("t")] long Asked,
    [property: JsonPropertyName("more")] bool MoreCharacters,
    [property: JsonPropertyName("pc")] bool AnotherPc,
    [property: JsonPropertyName("lead")] bool IsLeader,
    [property: JsonPropertyName("at")] long HappensAt,
    [property: JsonPropertyName("has")] IReadOnlyList<string>? Has = null,
    [property: JsonPropertyName("apart")] bool CanPart = false);

/// <summary>What one character gets when shared DKP is given to each: earned, its part in percent, its part of what was spent, and its new DKP.</summary>
public sealed record DkpSplitLine(
    [property: JsonPropertyName("n")] string Name,
    [property: JsonPropertyName("e")] double Earned,
    [property: JsonPropertyName("p")] double Percent,
    [property: JsonPropertyName("s")] double Spent,
    [property: JsonPropertyName("d")] double Dkp);

/// <summary>A player's characters when shared DKP is given to each.</summary>
public sealed record DkpSplit([property: JsonPropertyName("n")] string Main, [property: JsonPropertyName("rows")] IReadOnlyList<DkpSplitLine> Rows);

/// <summary>A line of the history every member sees. Kind: award and delete (a whole tick: Names, and At is the raid dump's time), item, adjust, import, undo or guild.</summary>
public sealed record DkpLogLine(
    [property: JsonPropertyName("i")] long Id,
    [property: JsonPropertyName("t")] long Time,
    [property: JsonPropertyName("n")] string Name,
    [property: JsonPropertyName("d")] double Change,
    [property: JsonPropertyName("r")] string Text,
    [property: JsonPropertyName("by")] string By,
    [property: JsonPropertyName("k")] string Kind,
    [property: JsonPropertyName("at")] long At,
    [property: JsonPropertyName("w")] IReadOnlyList<string> Names,
    [property: JsonPropertyName("u")] bool Undone,
    [property: JsonPropertyName("z")] IReadOnlyList<string>? Idle = null);

/// <summary>A change of one player's DKP.</summary>
public sealed record DkpChange(
    [property: JsonPropertyName("t")] long Time,
    [property: JsonPropertyName("n")] string Name,
    [property: JsonPropertyName("d")] double Change,
    [property: JsonPropertyName("r")] string Reason,
    [property: JsonPropertyName("by")] string By,
    [property: JsonPropertyName("i")] long Id = 0,
    [property: JsonPropertyName("k")] string Kind = "",
    [property: JsonPropertyName("item")] string Item = "",
    [property: JsonPropertyName("u")] bool Undone = false);

/// <summary>What the service tells a member about the guild. Status: waiting, declined or active; Same: nothing changed since the last look.</summary>
public sealed record DkpState(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("server")] string Server,
    [property: JsonPropertyName("test")] bool IsTest,
    [property: JsonPropertyName("rev")] long Rev,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("same")] bool Same = false,
    [property: JsonPropertyName("full")] int Full = 0,
    [property: JsonPropertyName("settings")] DkpSettings? Settings = null,
    [property: JsonPropertyName("members")] IReadOnlyList<DkpMember>? Members = null,
    [property: JsonPropertyName("ticks")] IReadOnlyList<DkpTick>? Ticks = null,
    [property: JsonPropertyName("items")] IReadOnlyList<DkpItem>? Items = null,
    [property: JsonPropertyName("change")] DkpLeaderChange? Change = null,
    [property: JsonPropertyName("code")] string Code = "",
    [property: JsonPropertyName("waiting")] IReadOnlyList<DkpWaiting>? Waiting = null,
    [property: JsonPropertyName("asked")] IReadOnlyList<string>? Asked = null);

/// <summary>A guild this PC joined: its id, the random key only this guild knows, and the character last acted as.</summary>
public sealed class DkpGuildSetting
{
    public string Id { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Server { get; set; } = string.Empty;
    public bool IsTest { get; set; }
    public string? ActingAs { get; set; }
    public string? BidAs { get; set; }

    /// <summary>Where you link the loot (a <see cref="LootChannels"/> value, or "channel" for the chat channel below). Null is raid chat.</summary>
    public string? LinkIn { get; set; }

    /// <summary>The chat channel's name.</summary>
    public string? LinkChannel { get; set; }

    /// <summary>Characters of this PC that are on the roster and shouldn't be offered again.</summary>
    public List<string>? NotAdded { get; set; }
}

/// <summary>The service said no; the message is meant for the player.</summary>
public sealed class DkpRefusedException : Exception
{
    public DkpRefusedException(string message, int status) : base(message) => Status = status;

    public int Status { get; }
}

/// <summary>Who is asking: this PC's key for the guild and the character acted as.</summary>
public readonly record struct DkpCaller(string Key, string? ActingAs);

/// <summary>The Guild DKP service.</summary>
public interface IDkpClient
{
    Task<JsonElement> PostAsync(string path, DkpCaller caller, object body);

    Task<JsonElement> GetAsync(string path, DkpCaller caller);
}
