using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace EQOverwatch.Core.RaidLink;

/// <summary>
/// A Raid Link key such as "7KQ4-M2XD": said in any chat channel as <c>{EQO:LINK:7KQ4M2XD}</c>. The server only ever sees a hash of it
/// (the room), and everything sent through the room is encrypted with the key itself.
/// </summary>
public static partial class RaidLinkKey
{
    private const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ"; // no 0/O or 1/I
    public const int Length = 8;

    [GeneratedRegex(@"\{EQO:LINK:([2-9A-HJ-NP-Z]{8})\}", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();

    /// <summary>A new random key, "7KQ4M2XD".</summary>
    public static string New()
    {
        Span<byte> bytes = stackalloc byte[Length];
        RandomNumberGenerator.Fill(bytes);
        var chars = new char[Length];
        for (int i = 0; i < Length; i++)
        {
            chars[i] = Alphabet[bytes[i] % Alphabet.Length]; // 256 is a multiple of 32: no bias
        }

        return new string(chars);
    }

    /// <summary>"7KQ4-M2XD", how the key is shown.</summary>
    public static string Display(string key) => key.Length == Length ? key[..4] + "-" + key[4..] : key;

    /// <summary>What is said in chat: "{EQO:LINK:7KQ4M2XD}".</summary>
    public static string Token(string key) => "{EQO:LINK:" + key + "}";

    /// <summary>The key in a chat line, or null.</summary>
    public static string? Find(ReadOnlySpan<char> line)
    {
        if (line.IndexOf("{EQO:LINK:", StringComparison.Ordinal) < 0)
        {
            return null;
        }

        Match match = TokenPattern().Match(line.ToString());
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>A key typed or pasted by hand ("7kq4-m2xd", the whole chat token, or a /rsay line), or null when it isn't one.</summary>
    public static string? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (Find(text.ToUpperInvariant()) is { } inToken)
        {
            return inToken;
        }

        string plain = new string(text.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        return plain.Length == Length && plain.All(c => Alphabet.Contains(c)) ? plain : null;
    }

    /// <summary>The room the server keeps the link under: a hash of the key, so the server can't read what is sent.</summary>
    public static string Room(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("EQOverwatch raid link " + key))).ToLowerInvariant()[..40];

    /// <summary>A character's id in the room (a hash, so the server never sees the name).</summary>
    public static string Member(string key, string character) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("EQOverwatch raid member " + key + "|" + character.ToLowerInvariant()))).ToLowerInvariant()[..32];
}
