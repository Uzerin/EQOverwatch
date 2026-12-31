using System;
using EQOverwatch.Core.Maps;
using EQOverwatch.Core.Services;

namespace EQOverwatch.Core.Experience;

/// <summary>A <see cref="PotionClock"/> as it is kept between scans: seconds left until it surely and at the latest has ended, its bonus
/// (0: not known), the time that was counted to (ticks) and whether it was stopped by a safe zone or a death.</summary>
public sealed record PotionState(double Sure, double Latest, double Bonus, long At, bool Safe, bool Dead = false);

/// <summary>
/// Follows the experience potions on one character: Potions, Bottles and Goblets of Adventure, which add to kill experience for 15 minutes to
/// 8 hours. Like Lesson of the Devoted they stand still in safe zones, while logged out and while the character is dead. All of them land with
/// "You are filled with the spirit of adventure.", so which one it is comes from the line of its use just before; the game writes nothing
/// when one ends. Not thread-safe.
/// </summary>
public sealed class PotionClock
{
    public const string LandedLine = "You are filled with the spirit of adventure.";

    /// <summary>How long after its use a potion can land.</summary>
    private static readonly TimeSpan LandsWithin = TimeSpan.FromSeconds(15);

    /// <summary>The end isn't written, so kills around it are left out.</summary>
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(1);

    /// <summary>The longest any of them lasts.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromHours(8);

    private const string EnteredPrefix = "You have entered ";

    private TimeSpan _sure;
    private TimeSpan _latest;
    private double _bonus;
    private DateTime _at;
    private bool _safe;
    private bool _dead;
    private DateTime _usedAt;
    private (double Bonus, TimeSpan Lasts, TimeSpan Latest)? _used;

    public PotionClock(PotionState? state = null)
    {
        if (state is not null)
        {
            (_sure, _latest, _bonus) = (TimeSpan.FromSeconds(state.Sure), TimeSpan.FromSeconds(state.Latest), state.Bonus);
            (_at, _safe, _dead) = (new DateTime(state.At), state.Safe, state.Dead);
        }
    }

    public PotionState? State => _latest > TimeSpan.Zero || _safe ? new PotionState(_sure.TotalSeconds, _latest.TotalSeconds, _bonus, _at.Ticks, _safe, _dead) : null;

    public bool Running => _latest > TimeSpan.Zero;

    /// <summary>True when <see cref="Feed"/> has to see the line.</summary>
    public bool Wants(ReadOnlySpan<char> message) =>
        Running || message.SequenceEqual(LandedLine) || message.StartsWith(EnteredPrefix, StringComparison.Ordinal) || IsUse(message) || IsInterrupted(message);

    /// <summary>What a kill's experience is multiplied by: 1 without a potion, 0 when that isn't known.</summary>
    public double Factor(DateTime time)
    {
        TimeSpan gone = _safe || _dead || time <= _at ? TimeSpan.Zero : time - _at;
        return _latest <= gone ? 1 : _bonus > 0 && _sure > gone ? 1 + _bonus : 0;
    }

    public void Feed(DateTime time, ReadOnlySpan<char> message)
    {
        if (Running)
        {
            if (!_safe && !_dead && time > _at && !message.SequenceEqual("Welcome to EverQuest!")) // the time before a login was spent logged out
            {
                _sure = Less(_sure, time - _at);
                _latest = Less(_latest, time - _at);
            }

            _at = time > _at ? time : _at;
            if (LessonClock.IsOwnDeath(message))
            {
                _dead = true;
            }
            else if (_dead && LessonClock.BackAlive(message))
            {
                _dead = false;
            }
        }

        if (IsUse(message))
        {
            _used = Read(message[(message.IndexOf("casting ", StringComparison.Ordinal) + 8)..^1]);
            _usedAt = time;
        }
        else if (IsInterrupted(message))
        {
            _used = null;
        }
        else if (message.SequenceEqual(LandedLine))
        {
            (double Bonus, TimeSpan Lasts, TimeSpan Latest) potion = _used is { } used && time >= _usedAt && time - _usedAt <= LandsWithin
                ? used : (0, TimeSpan.Zero, Longest);
            _bonus = potion.Bonus;
            _sure = Less(potion.Lasts, Margin);
            _latest = potion.Latest + Margin;
            _at = time;
            _dead = false;
            _used = null;
        }
        else if (message.StartsWith(EnteredPrefix, StringComparison.Ordinal) && ZoneTracker.ParseZone(message) is { } zone)
        {
            _safe = TimerPauseService.IsDefaultSafeZone(zone);
        }
    }

    private static TimeSpan Less(TimeSpan left, TimeSpan gone) => left > gone ? left - gone : TimeSpan.Zero;

    /// <summary>
    /// "You begin casting Bottle of Adventure II." or someone else's "Alba begins casting Bottle of Shared Adventure II."; another player's
    /// potion that isn't shared lands on them alone.
    /// </summary>
    private static bool IsUse(ReadOnlySpan<char> message) =>
        message.Length > 30 && message[^1] == '.' && message[^2] is 'I' or 'V' && message.Contains("Adventure ", StringComparison.Ordinal)
        && !message.Contains('\'')
        && (message.StartsWith("You begin casting ", StringComparison.Ordinal)
            || (message.Contains(" begins casting ", StringComparison.Ordinal) && message.Contains("Shared ", StringComparison.Ordinal)));

    private static bool IsInterrupted(ReadOnlySpan<char> message) =>
        message.StartsWith("Your ", StringComparison.Ordinal) && message.EndsWith(" spell is interrupted.", StringComparison.Ordinal)
        && message.Contains("Adventure ", StringComparison.Ordinal);

    /// <summary>The bonus and length of a potion by its name, or null when it isn't one of them.</summary>
    internal static (double Bonus, TimeSpan Lasts, TimeSpan Latest)? Read(ReadOnlySpan<char> name)
    {
        int last = name.LastIndexOf(' ');
        if (last < 0 || !name[..last].EndsWith("Adventure", StringComparison.Ordinal))
        {
            return null;
        }

        (int tier, double bonus) = name[(last + 1)..] switch
        {
            "I" => (1, 0.10),
            "II" => (2, 0.25),
            "III" => (3, 0.50),
            "IV" => (4, 0.75),
            _ => (0, 0.0),
        };
        if (tier == 0)
        {
            return null;
        }

        // The third and fourth strengths last half as long as the first two, except a Potion.
        bool half = tier >= 3;
        double hours = name.Contains("Accelerated", StringComparison.Ordinal) ? half ? 0.25 : 0.5
            : name.Contains("Hastened", StringComparison.Ordinal) ? half ? 0.5 : 1
            : name.StartsWith("Potion", StringComparison.Ordinal) ? 0.5
            : name.Contains("Goblet", StringComparison.Ordinal) ? half ? 4 : 8
            : name.Contains("Bottle", StringComparison.Ordinal) ? half ? 2 : 4 : 0;
        if (hours == 0)
        {
            return (bonus, TimeSpan.Zero, Longest);
        }

        // The game files have no Goblet of the third strength: after its 4 hours it may still be on.
        double latest = half && name.Contains("Goblet", StringComparison.Ordinal) ? 8 : hours;
        return (bonus, TimeSpan.FromHours(hours), TimeSpan.FromHours(latest));
    }
}
