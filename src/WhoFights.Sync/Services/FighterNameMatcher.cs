using System.Globalization;
using System.Text;
using WhoFights.Data.Models.Domain;

namespace WhoFights.Sync.Services;

// Links a ranking source name to one of our Tapology fighters using O(1)
// indexed buckets across all four match tiers, accepting only unambiguous matches.
public class FighterNameMatcher
{
    private readonly Dictionary<string, Fighter?> _byName;
    private readonly Dictionary<string, Fighter?> _byLetters;
    private readonly Dictionary<(string First, string Second), List<(Fighter Fighter, string[] Tokens)>> _byAddressPrefix;
    private readonly Dictionary<(int Length, string Surname), List<(Fighter Fighter, string[] Tokens)>> _bySurname;

    public FighterNameMatcher(IEnumerable<Fighter> fighters)
    {
        var capacity = fighters.TryGetNonEnumeratedCount(out var n) ? n : 64;
        _byName = new(capacity, StringComparer.Ordinal);
        _byLetters = new(capacity, StringComparer.Ordinal);
        _byAddressPrefix = new(capacity);
        _bySurname = new(capacity);

        foreach (var fighter in fighters)
        {
            var tokens = Tokens(fighter.Name);
            if (tokens.Length == 0) continue;

            AddUnique(_byName, string.Join(' ', tokens), fighter);
            AddUnique(_byLetters, string.Concat(tokens), fighter);

            if (tokens.Length >= 2)
                AddBucket(_bySurname, (tokens.Length, tokens[^1]), fighter, tokens);

            var addr = AddressTokens(fighter.TapologyLink);
            if (addr.Length >= 2)
                AddBucket(_byAddressPrefix, (addr[0], addr[1]), fighter, addr);
        }
    }

    public Fighter? Match(string name)
    {
        var tokens = Tokens(name);
        if (tokens.Length == 0) return null;

        if (_byName.TryGetValue(string.Join(' ', tokens), out var hit) && hit is not null) return hit;
        if (_byLetters.TryGetValue(string.Concat(tokens), out hit) && hit is not null) return hit;

        if (tokens.Length >= 2)
        {
            if (_byAddressPrefix.TryGetValue((tokens[0], tokens[1]), out var addr) && Single(addr, tokens, StartsWith) is { } a)
                return a;
            if (_bySurname.TryGetValue((tokens.Length, tokens[^1]), out var fam))
                return Single(fam, tokens, IsShortForm);
        }

        return null;
    }

    private static void AddUnique(Dictionary<string, Fighter?> dict, string key, Fighter fighter)
    {
        if (!dict.TryGetValue(key, out var existing)) dict[key] = fighter;
        else if (existing is not null && existing.Id != fighter.Id) dict[key] = null;
    }

    private static void AddBucket<TKey>(Dictionary<TKey, List<(Fighter, string[])>> dict, TKey key, Fighter fighter, string[] tokens)
        where TKey : notnull =>
        (dict.TryGetValue(key, out var list) ? list : dict[key] = []).Add((fighter, tokens));

    private static Fighter? Single(List<(Fighter Fighter, string[] Tokens)> candidates, string[] query, Func<string[], string[], bool> predicate)
    {
        Fighter? found = null;
        foreach (var (fighter, tokens) in candidates)
        {
            if (!predicate(tokens, query)) continue;
            if (found is null) found = fighter;
            else if (found.Id != fighter.Id) return null;
        }
        return found;
    }

    private static bool IsShortForm(string[] a, string[] b)
    {
        for (int i = 0; i < a.Length - 1; i++)
        {
            if (a[i] == b[i]) continue;
            if (Math.Min(a[i].Length, b[i].Length) < 3) return false;
            if (!a[i].StartsWith(b[i], StringComparison.Ordinal) && !b[i].StartsWith(a[i], StringComparison.Ordinal)) return false;
        }
        return true;
    }

    private static bool StartsWith(string[] tokens, string[] prefix)
    {
        if (tokens.Length < prefix.Length) return false;
        for (int i = 2; i < prefix.Length; i++)
            if (tokens[i] != prefix[i]) return false;
        return true;
    }

    private static string[] AddressTokens(string link)
    {
        var span = link.AsSpan().TrimEnd('/');
        var slug = span[(span.LastIndexOf('/') + 1)..];
        int i = 0;
        while (i < slug.Length && (uint)(slug[i] - '0') <= 9) i++;
        return i < slug.Length ? Tokens(slug[i..]) : [];
    }

    private static string[] Tokens(ReadOnlySpan<char> name)
    {
        var sb = new StringBuilder(name.Length);
        bool isAscii = true;
        foreach (var c in name) if (c > 127) { isAscii = false; break; }

        if (isAscii)
        {
            foreach (var c in name)
            {
                if ((uint)(c - 'A') <= 25) sb.Append((char)(c | 32));
                else if ((uint)(c - 'a') <= 25 || (uint)(c - '0') <= 9) sb.Append(c);
                else if (c is ' ' or '-' or '\t' or '\r' or '\n') sb.Append(' ');
            }
        }
        else
        {
            foreach (var c in name.ToString().Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
                else if (char.IsWhiteSpace(c) || c == '-') sb.Append(' ');
            }
        }
        return sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }
}
