using System.Text.Json;

namespace GHelper.Linux.Helpers;

/// <summary>Finds the update to offer. Only the beta channel reads pre-releases: GitHub's latest release is never one.</summary>
public static class AppUpdate
{
    private const string Repo = "utajum/g-helper-linux";

    public readonly record struct Release(string Version, string DownloadUrl, string PageUrl);

    /// <summary>Off by default. NixOS updates through nixos-rebuild, which installs the latest release.</summary>
    public static bool BetaChannel => AppConfig.Is("beta_channel") && !Platform.Linux.NixOS.IsNixOS;

    /// <summary>The newest release of the channel, and if a build of version current gets it. getJson reads a GitHub API URL.</summary>
    public static async Task<(Release Latest, bool IsNewer)> CheckAsync(
        Func<string, Task<string>> getJson, string current, bool betaChannel, bool appImage)
    {
        string asset = appImage ? "GHelper-x86_64.AppImage" : "ghelper";
        using var stable = JsonDocument.Parse(await getJson($"https://api.github.com/repos/{Repo}/releases/latest"));
        var latest = new Release(
            (stable.RootElement.GetProperty("tag_name").GetString() ?? "").TrimStart('v'),
            AssetUrl(stable.RootElement, asset) ?? $"https://github.com/{Repo}/releases/latest/download/{asset}",
            stable.RootElement.GetProperty("html_url").GetString() ?? $"https://github.com/{Repo}/releases/latest");

        if (!betaChannel)
        {
            // Only a release version (numbers and dots) is offered. A beta build goes back to it.
            bool isRelease = latest.Version.All(c => char.IsAsciiDigit(c) || c == '.');
            return (latest, isRelease && (Compare(latest.Version, current) > 0 || current.Contains("-beta.")));
        }

        try
        {
            using var releases = JsonDocument.Parse(await getJson($"https://api.github.com/repos/{Repo}/releases?per_page=10"));
            foreach (var release in releases.RootElement.EnumerateArray())
            {
                // A beta build: a pre-release with a beta-<number> tag and the version as its title.
                if (!release.GetProperty("prerelease").GetBoolean()
                    || !(release.GetProperty("tag_name").GetString() ?? "").StartsWith("beta-", StringComparison.Ordinal))
                {
                    continue;
                }
                string version = (release.GetProperty("name").GetString() ?? "").TrimStart('v');
                string? url = AssetUrl(release, appImage ? "GHelper-beta-x86_64.AppImage" : "ghelper-beta");
                if (url != null && Compare(version, latest.Version) > 0)
                    latest = new Release(version, url, release.GetProperty("html_url").GetString() ?? "");
            }
        }
        catch (Exception ex)
        {
            Logger.WriteLine($"Beta update check failed: {ex.Message}");
        }
        return (latest, Compare(latest.Version, current) > 0);
    }

    private static string? AssetUrl(JsonElement release, string name)
    {
        if (release.TryGetProperty("assets", out var assets))
        {
            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() == name)
                    return asset.GetProperty("browser_download_url").GetString();
            }
        }
        return null;
    }

    /// <summary>&gt;0 if a is newer. "1.0.103-beta.640" is older than "1.0.103" and newer than "1.0.102".</summary>
    internal static int Compare(string a, string b)
    {
        string[] partsA = a.Split('-', 2), partsB = b.Split('-', 2);
        int release = CompareNumbers(partsA[0], partsB[0]);
        if (release != 0)
            return release;
        if (partsA.Length != partsB.Length)
            return partsB.Length - partsA.Length;
        return partsA.Length == 1 ? 0 : CompareNumbers(partsA[1], partsB[1]);
    }

    // Dotted numbers, left to right. A part that is not a number counts as 0.
    private static int CompareNumbers(string a, string b)
    {
        var partsA = a.Split('.');
        var partsB = b.Split('.');
        var len = Math.Max(partsA.Length, partsB.Length);

        for (int i = 0; i < len; i++)
        {
            int numA = i < partsA.Length && int.TryParse(partsA[i], out var na) ? na : 0;
            int numB = i < partsB.Length && int.TryParse(partsB[i], out var nb) ? nb : 0;
            if (numA != numB)
                return numA - numB;
        }
        return 0;
    }
}
