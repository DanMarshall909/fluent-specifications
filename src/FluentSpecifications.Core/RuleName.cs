using System.Text;

namespace FluentSpecifications;

/// <summary>Turns the name of a rule's defining member into the name people read.</summary>
internal static class RuleName
{
    private const char WordSeparator = ' ';
    private const char IdentifierSeparator = '_';

    /// <summary>
    /// Writes a member name as a sentence: <c>HasDeliveryAddress</c> becomes
    /// <c>Has delivery address</c>. Acronyms keep their capitals and numbers
    /// become their own word.
    /// </summary>
    public static string FromMember(string member)
    {
        var name = new StringBuilder(member.Length + 8);
        var start = 0;

        for (var index = 1; index <= member.Length; index++)
        {
            if (index < member.Length && !StartsWord(member, index))
            {
                continue;
            }

            AppendWord(name, member.AsSpan(start, index - start).Trim(IdentifierSeparator));
            start = index;
        }

        return name.ToString();
    }

    private static bool StartsWord(string member, int index)
    {
        var previous = member[index - 1];
        var current = member[index];

        if (current == IdentifierSeparator || previous == IdentifierSeparator)
        {
            return true;
        }

        if (char.IsDigit(current) != char.IsDigit(previous))
        {
            return true;
        }

        if (!char.IsUpper(current))
        {
            return false;
        }

        var endsAcronym = index + 1 < member.Length && char.IsLower(member[index + 1]);

        return char.IsLower(previous) || endsAcronym;
    }

    private static void AppendWord(StringBuilder name, ReadOnlySpan<char> word)
    {
        if (word.IsEmpty)
        {
            return;
        }

        if (name.Length == 0)
        {
            name.Append(char.ToUpperInvariant(word[0])).Append(word[1..]);
            return;
        }

        name.Append(WordSeparator);

        if (IsAcronym(word))
        {
            name.Append(word);
            return;
        }

        name.Append(char.ToLowerInvariant(word[0])).Append(word[1..]);
    }

    private static bool IsAcronym(ReadOnlySpan<char> word)
    {
        if (word.Length < 2)
        {
            return false;
        }

        foreach (var character in word)
        {
            if (!char.IsUpper(character))
            {
                return false;
            }
        }

        return true;
    }
}
