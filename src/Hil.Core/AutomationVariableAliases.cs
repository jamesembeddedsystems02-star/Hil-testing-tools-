namespace Hil.Core;

/// <summary>Project-local variable indirection for native Automation recipes. Not an ASAM XIL mapping file.</summary>
public static class AutomationVariableAliases
{
    public const int MaxAliases = 256;

    public static bool ValidName(string name) => name.Length is > 0 and <= 64 &&
        (char.IsAsciiLetter(name[0]) || name[0] == '_') &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    public static string? Resolve(string reference, IReadOnlyDictionary<string, string>? aliases)
    {
        if (!reference.StartsWith('$')) return reference;
        // Use exact case even when a caller supplies a map with a custom comparer.
        string key = reference[1..];
        if (aliases is not null)
            foreach (var pair in aliases)
                if (string.Equals(pair.Key, key, StringComparison.Ordinal)) return pair.Value;
        return null;
    }

    public static string? Validate(IReadOnlyDictionary<string, string> aliases, VariableRegistry? registry = null)
    {
        if (aliases.Count > MaxAliases) return $"At most {MaxAliases} Automation aliases are supported.";
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, path) in aliases)
        {
            if (!ValidName(name)) return $"Invalid Automation alias '{name}'. Use letters, digits and underscore, starting with a letter or underscore.";
            if (!names.Add(name)) return $"Duplicate Automation alias '{name}' (names differing only by case are not allowed).";
            if (string.IsNullOrWhiteSpace(path) || path.StartsWith('$') || path != path.Trim())
                return $"Automation alias '${name}' needs a direct variable path, not another alias.";
            if (registry is not null && !registry.Contains(path))
                return $"Automation alias '${name}' targets unknown variable '{path}'.";
        }
        return null;
    }

    public static IReadOnlyList<KeyValuePair<string, string>> Snapshot(IReadOnlyDictionary<string, string>? aliases) =>
        Array.AsReadOnly(aliases?.OrderBy(x => x.Key, StringComparer.Ordinal).ToArray() ??
            Array.Empty<KeyValuePair<string, string>>());
}
