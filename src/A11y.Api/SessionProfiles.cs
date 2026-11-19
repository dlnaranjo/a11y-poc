using System.Text.Json;
using System.Text.RegularExpressions;
using A11y.Core.Models;

namespace A11y.Api;

/// <summary>
/// A saved session: a browser profile where the operator signed in by hand once (scripts/sign-in.ps1), and the hosts it may be used on.
/// A client of the API only names it; it never sees the folder, the cookies or the password, and it cannot add a host.
/// </summary>
public sealed record SessionProfile(string Name, string Folder, IReadOnlyList<string> AllowedHosts, string? Note, string? LastSignInAt)
{
    /// <summary>The user data folder of the browser, inside the folder of the profile.</summary>
    public string BrowserFolder => Path.Combine(Folder, "browser");
}

/// <summary>
/// Finds the saved sessions the operator made. Each one is a folder named like the profile, with a profile.json that says which hosts it is for.
/// The folders live outside the repository and outside the folder where the results are kept.
/// </summary>
public sealed class SessionProfiles
{
    private static readonly Regex NamePattern = new("^[a-z0-9][a-z0-9-]{0,39}$", RegexOptions.Compiled);

    private readonly string? _root;
    private readonly HashSet<string> _blocked;

    /// <param name="root">The folder that holds the profiles. Null or empty turns saved sessions off.</param>
    /// <param name="blockedHosts">Hosts a saved session must never be used on (for example production), whatever its profile.json says.</param>
    public SessionProfiles(string? root, IEnumerable<string>? blockedHosts = null)
    {
        _root = string.IsNullOrWhiteSpace(root) ? null : Path.GetFullPath(root);
        _blocked = (blockedHosts ?? Array.Empty<string>())
            .Where(host => !string.IsNullOrWhiteSpace(host))
            .Select(host => host.Trim().ToLowerInvariant())
            .ToHashSet();
    }

    public bool Enabled => _root is not null;

    public static bool IsValidName(string? name) => name is not null && NamePattern.IsMatch(name);

    public bool IsBlocked(string host) => _blocked.Contains(host.Trim().ToLowerInvariant());

    /// <summary>The profiles that can be used, by name.</summary>
    public IReadOnlyList<SessionProfile> List()
    {
        if (_root is null || !Directory.Exists(_root))
        {
            return Array.Empty<SessionProfile>();
        }

        var found = new List<SessionProfile>();
        foreach (var folder in Directory.EnumerateDirectories(_root).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            var profile = Load(Path.GetFileName(folder));
            if (profile is not null)
            {
                found.Add(profile);
            }
        }

        return found;
    }

    /// <summary>The profile with that name, or null when there is none or it cannot be used. The name is checked, so it can never be a path.</summary>
    public SessionProfile? Find(string? name) => IsValidName(name) ? Load(name!) : null;

    private SessionProfile? Load(string name)
    {
        if (_root is null || !IsValidName(name))
        {
            return null;
        }

        var folder = Path.Combine(_root, name);
        var file = Path.Combine(folder, "profile.json");
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(file);
            var data = JsonSerializer.Deserialize<ProfileFile>(stream, ScanConfig.JsonOptions);
            var hosts = (data?.AllowedHosts ?? new List<string>())
                .Where(host => !string.IsNullOrWhiteSpace(host))
                .Select(host => host.Trim().ToLowerInvariant())
                .Where(host => !_blocked.Contains(host))
                .Distinct()
                .ToList();

            // A profile with no host left (all of them blocked, or none written) cannot be used on anything.
            return hosts.Count == 0 ? null : new SessionProfile(name, folder, hosts, data?.Note, data?.LastSignInAt);
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed class ProfileFile
    {
        public List<string>? AllowedHosts { get; set; }

        public string? Note { get; set; }

        public string? LastSignInAt { get; set; }
    }
}
