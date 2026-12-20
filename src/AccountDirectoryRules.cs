using System.Globalization;
using System.Text.RegularExpressions;

namespace DirectoryAccounts;

/// <summary>
/// The request rules every <see cref="IAccountDirectory"/> applies the same way, whether the
/// directory checks them itself or not, so a search refused in one mode is refused in all of them
/// with the same message.
/// </summary>
public static partial class AccountDirectoryRules
{
    /// <summary>The largest identifier authority: its binary form has 48 bits.</summary>
    private const ulong MaxAuthority = 0xFFFF_FFFF_FFFF;

    /// <summary>
    /// Whether a value is a Windows security identifier in its string form, <c>S-1-5-21-...</c>,
    /// with numbers that fit its binary form: 48 bits for the authority and 32 for each sub-authority.
    /// </summary>
    public static bool IsSid(string? value) => value is not null && SidPattern().IsMatch(value) && FitsBinaryForm(value);

    /// <summary>Refuses anything but a SID, before it gets anywhere near a directory query.</summary>
    /// <exception cref="DirectoryQueryException">The value is not a SID.</exception>
    public static void EnsureSid(string? sid)
    {
        if (!IsSid(sid))
            throw new DirectoryQueryException("The person must be identified by the SID of their Windows account (S-1-5-21-...).");
    }

    /// <summary>
    /// Splits a search into its terms, as the people lookup does (spaces and commas, at most eight
    /// terms and 256 characters), and requires at least one term, each of at least
    /// <see cref="IAccountDirectory.MinTermLength"/> characters.
    /// </summary>
    /// <exception cref="DirectoryQueryException">The search is empty, too long, or has a term that is too short.</exception>
    public static IReadOnlyList<string> SearchTerms(string? query)
    {
        var terms = DirectoryQuery.Tokenize(query);
        DirectoryQuery.EnsureGlobalTerms(terms, IAccountDirectory.MinTermLength);
        return terms;
    }

    /// <summary>
    /// The pattern counts digits, and ten digits can spell a number one past what a sub-authority
    /// holds, as in <c>S-1-5-21-4294967296</c>. No account has such a SID, so it is refused here like
    /// any other value that is not one. The pattern has left only ASCII digits, few enough to parse.
    /// </summary>
    private static bool FitsBinaryForm(string sid)
    {
        // S, the revision, the authority, then the sub-authorities.
        var numbers = sid.Split('-');
        if (Number(numbers[2]) > MaxAuthority) return false;
        for (var index = 3; index < numbers.Length; index++)
        {
            if (Number(numbers[index]) > uint.MaxValue) return false;
        }
        return true;

        static ulong Number(string digits) => ulong.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The pattern the people lookup accepts as a SID, held to ASCII digits and to the whole value:
    /// <c>\d</c> also matches the digits of other scripts, and <c>$</c> also matches before a final line feed.
    /// </summary>
    [GeneratedRegex(@"^S-1-[0-9]{1,15}(-[0-9]{1,10}){1,15}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SidPattern();
}
