namespace EQOverwatch.Core.Parsing;

/// <summary>The spells a mob casts that players want to interrupt.</summary>
public enum InterruptSpell
{
    None,
    Gate,
    CompleteHeal,
}

/// <summary>How a line names the cast: the gate line ("begins to cast the gate spell."), or the spell line ("begins casting Gate.").</summary>
public enum MobCastForm
{
    SpellName,
    GateLine,
}

/// <summary>A mob starting (or having interrupted) a Gate or Complete Heal cast.</summary>
public readonly record struct MobCastLine(string Caster, InterruptSpell Spell, bool Interrupted, MobCastForm Form);

/// <summary>
/// Reads "X begins to cast the gate spell.", "X begins casting Gate." / "X begins casting Complete Heal." (and the older
/// "X begins to cast a spell. &lt;Complete Heal&gt;"), and "X's Gate spell is interrupted." / "X's Complete Heal spell is interrupted.".
/// </summary>
public static class MobCastLineParser
{
    private const string GateLine = " begins to cast the gate spell.";
    private const string Casting = " begins casting ";
    private const string OldCasting = " begins to cast a spell. <";
    private const string Interrupted = " spell is interrupted.";

    public static bool TryParse(ReadOnlySpan<char> message, out MobCastLine line)
    {
        line = default;
        if (message.Length < 12 || message.StartsWith("You", StringComparison.Ordinal))
        {
            return false;
        }

        if (message.EndsWith(GateLine, StringComparison.Ordinal))
        {
            return Make(message[..^GateLine.Length], InterruptSpell.Gate, false, MobCastForm.GateLine, out line);
        }

        int at = message.IndexOf(Casting, StringComparison.Ordinal);
        if (at > 0 && message[^1] == '.')
        {
            return Make(message[..at], SpellFrom(message[(at + Casting.Length)..^1]), false, MobCastForm.SpellName, out line);
        }

        at = message.IndexOf(OldCasting, StringComparison.Ordinal);
        if (at > 0 && message[^1] == '>')
        {
            return Make(message[..at], SpellFrom(message[(at + OldCasting.Length)..^1]), false, MobCastForm.SpellName, out line);
        }

        if (message.EndsWith(Interrupted, StringComparison.Ordinal))
        {
            ReadOnlySpan<char> rest = message[..^Interrupted.Length];
            int owner = rest.IndexOf("'s ", StringComparison.Ordinal);
            if (owner > 0)
            {
                return Make(rest[..owner], SpellFrom(rest[(owner + 3)..]), true, MobCastForm.SpellName, out line);
            }
        }

        return false;
    }

    private static InterruptSpell SpellFrom(ReadOnlySpan<char> spell) =>
        spell.SequenceEqual("Gate") ? InterruptSpell.Gate
        : spell.SequenceEqual("Complete Heal") ? InterruptSpell.CompleteHeal
        : InterruptSpell.None;

    private static bool Make(ReadOnlySpan<char> caster, InterruptSpell spell, bool interrupted, MobCastForm form, out MobCastLine line)
    {
        line = default;
        if (spell == InterruptSpell.None || caster.Length is 0 or > 64)
        {
            return false;
        }

        line = new MobCastLine(caster.ToString(), spell, interrupted, form);
        return true;
    }
}
