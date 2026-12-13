// Update check: the stable channel reads only the latest release, the beta channel also reads the beta build.

using GHelper.Linux.Helpers;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Tests;

public static class AppUpdateTests
{
    private const string Api = "https://api.github.com/repos/utajum/g-helper-linux/releases";

    private static string Release(string tag, string title, bool prerelease, params string[] assets) =>
        "{\"tag_name\":\"" + tag + "\",\"name\":\"" + title + "\",\"prerelease\":" + (prerelease ? "true" : "false")
        + ",\"html_url\":\"https://page/" + tag + "\",\"assets\":["
        + string.Join(",", assets.Select(a => "{\"name\":\"" + a + "\",\"browser_download_url\":\"https://dl/" + tag + "/" + a + "\"}"))
        + "]}";

    private static string Stable(string version) =>
        Release("v" + version, "Release v" + version, false, "ghelper", "GHelper-x86_64.AppImage");

    private static string Beta(string version) =>
        Release("beta-" + version[(version.LastIndexOf('.') + 1)..], "v" + version, true, "ghelper-beta", "GHelper-beta-x86_64.AppImage");

    // GitHub as the app sees it: the latest release, and the release list (null: the request fails).
    private static (AppUpdate.Release Latest, bool IsNewer, List<string> Urls) Check(
        string current, bool betaChannel, string latest, string[]? list, bool appImage = false)
    {
        var urls = new List<string>();
        var (release, isNewer) = AppUpdate.CheckAsync(url =>
        {
            urls.Add(url);
            if (url == Api + "/latest")
                return Task.FromResult(latest);
            if (url == Api + "?per_page=10" && list != null)
                return Task.FromResult("[" + string.Join(",", list) + "]");
            throw new HttpRequestException("404 " + url);
        }, current, betaChannel, appImage).GetAwaiter().GetResult();
        return (release, isNewer, urls);
    }

    // CompareVersions of v1.0.102 and older, which see only what releases/latest returns.
    private static int LegacyCompare(string a, string b)
    {
        var partsA = a.Split('.');
        var partsB = b.Split('.');
        for (int i = 0; i < Math.Max(partsA.Length, partsB.Length); i++)
        {
            int numA = i < partsA.Length && int.TryParse(partsA[i], out var na) ? na : 0;
            int numB = i < partsB.Length && int.TryParse(partsB[i], out var nb) ? nb : 0;
            if (numA != numB)
                return numA - numB;
        }
        return 0;
    }

    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- AppUpdate ---");

        // Restart to apply after an update: the old instance still holds the lock while it shuts down.
        Harness.Scenario("AppUpdate_Restart_WaitsForOldInstance", sb =>
        {
            string proc = Path.Combine(sb.TempRoot, "proc");
            Directory.CreateDirectory(Path.Combine(proc, "self"));
            Directory.CreateDirectory(Path.Combine(proc, "42"));
            File.WriteAllText(Path.Combine(proc, "self", "status"), "Name:\tghelper\nPPid:\t42\n");
            File.WriteAllText(Path.Combine(proc, "self", "comm"), "ghelper\n");
            File.WriteAllText(Path.Combine(proc, "42", "comm"), "ghelper\n");

            string path = Path.Combine(sb.TempRoot, "ghelper.lock");
            var old = InstanceLock.Take(path, TimeSpan.Zero);
            Harness.Assert(old != null, "the old instance holds the lock");
            var release = Task.Delay(1500).ContinueWith(_ => old!.Dispose());

            using var next = InstanceLock.Take(path, InstanceLock.WaitTime(proc));
            release.Wait();
            Harness.Assert(next != null, "the new instance gets the lock after the old one exits");

            File.WriteAllText(Path.Combine(proc, "42", "comm"), "plasmashell\n");
            Harness.Assert(InstanceLock.Take(path, InstanceLock.WaitTime(proc)) == null, "a second launch from the desktop does not get it");
            Harness.Assert(InstanceLock.WaitTime(proc) == TimeSpan.FromMilliseconds(500), "a second launch waits 500 ms");
        });

        Harness.Scenario("AppUpdate_BetaChannel_OffByDefault", _ =>
        {
            Harness.Assert(!AppUpdate.BetaChannel, "off on a config without the key");
            AppConfig.Set("beta_channel", 1);
            Harness.AssertEqual(!NixOS.IsNixOS, AppUpdate.BetaChannel, "on after the user sets it");
        });

        Harness.Scenario("AppUpdate_Stable_NeverReadsBetaBuild", _ =>
        {
            var r = Check("1.0.102", betaChannel: false, Stable("1.0.102"), [Beta("1.0.103-beta.640")]);
            Harness.Assert(!r.IsNewer, "no update");
            Harness.AssertEqual("1.0.102", r.Latest.Version, "latest");
            Harness.AssertEqual(Api + "/latest", string.Join(" ", r.Urls), "requests");
        });

        Harness.Scenario("AppUpdate_Stable_OffersNewRelease", _ =>
        {
            var r = Check("1.0.102", betaChannel: false, Stable("1.0.103"), [Beta("1.0.104-beta.650")]);
            Harness.Assert(r.IsNewer, "update");
            Harness.AssertEqual(new AppUpdate.Release("1.0.103", "https://dl/v1.0.103/ghelper", "https://page/v1.0.103"), r.Latest, "release");
            r = Check("1.0.102", betaChannel: false, Stable("1.0.103"), null, appImage: true);
            Harness.AssertEqual("https://dl/v1.0.103/GHelper-x86_64.AppImage", r.Latest.DownloadUrl, "AppImage asset");
        });

        // If GitHub ever returned a beta build as the latest release, no install takes it.
        Harness.Scenario("AppUpdate_Stable_BetaTagIsNeverNewer", _ =>
        {
            string beta = Beta("1.0.103-beta.640");
            foreach (string current in new[] { "0.0.1", "1.0.0", "1.0.102", "1.0.103-beta.639", "0.0.0-pr.316.c255b13" })
            {
                Harness.Assert(!Check(current, betaChannel: false, beta, null).IsNewer, $"this build, v{current}");
                Harness.Assert(LegacyCompare("beta-640", current) <= 0, $"old build, v{current}");
            }
        });

        Harness.Scenario("AppUpdate_Beta_OffersBetaBuild", _ =>
        {
            var r = Check("1.0.102", betaChannel: true, Stable("1.0.102"), [Beta("1.0.103-beta.640"), Stable("1.0.102")]);
            Harness.Assert(r.IsNewer, "update");
            Harness.AssertEqual(new AppUpdate.Release("1.0.103-beta.640", "https://dl/beta-640/ghelper-beta", "https://page/beta-640"), r.Latest, "release");
            r = Check("1.0.102", betaChannel: true, Stable("1.0.102"), [Beta("1.0.103-beta.640")], appImage: true);
            Harness.AssertEqual("https://dl/beta-640/GHelper-beta-x86_64.AppImage", r.Latest.DownloadUrl, "AppImage asset");
        });

        Harness.Scenario("AppUpdate_Beta_DetectsRebuild", _ =>
        {
            string current = "1.0.103-beta.640";
            Harness.Assert(!Check(current, betaChannel: true, Stable("1.0.102"), [Beta(current)]).IsNewer, "same build");
            var r = Check(current, betaChannel: true, Stable("1.0.102"), [Beta("1.0.103-beta.641"), Beta(current)]);
            Harness.Assert(r.IsNewer, "next build");
            Harness.AssertEqual("1.0.103-beta.641", r.Latest.Version, "version");
        });

        // The release of a version is newer than its beta builds.
        Harness.Scenario("AppUpdate_Beta_OffersNewerRelease", _ =>
        {
            var r = Check("1.0.103-beta.640", betaChannel: true, Stable("1.0.103"), [Stable("1.0.103"), Beta("1.0.103-beta.640")]);
            Harness.Assert(r.IsNewer, "update");
            Harness.AssertEqual("https://dl/v1.0.103/ghelper", r.Latest.DownloadUrl, "release asset");
            Harness.Assert(!Check("1.0.103", betaChannel: true, Stable("1.0.103"), [Beta("1.0.103-beta.640")]).IsNewer, "release stays");
        });

        Harness.Scenario("AppUpdate_Beta_NoBetaBuild_UsesRelease", _ =>
        {
            var r = Check("1.0.102", betaChannel: true, Stable("1.0.103"), null);
            Harness.Assert(r.IsNewer, "update when the list fails");
            Harness.AssertEqual("1.0.103", r.Latest.Version, "version");
            Harness.Assert(!Check("1.0.103", betaChannel: true, Stable("1.0.103"), []).IsNewer, "empty list");
        });

        Harness.Scenario("AppUpdate_Beta_IgnoresOtherReleases", _ =>
        {
            string[] list =
            [
                Release("v9.0.0-rc1", "v9.0.0", true, "ghelper-beta"),      // pre-release, not a beta tag
                Release("beta-999", "v9.0.0-beta.999", false, "ghelper-beta"), // beta tag, not a pre-release
                Release("beta-998", "v9.0.0-beta.998", true, "ghelper"),     // no beta asset
                Release("beta-997", "Beta build", true, "ghelper-beta"),     // title is not a version
            ];
            Harness.Assert(!Check("1.0.102", betaChannel: true, Stable("1.0.102"), list).IsNewer, "no update");
        });

        Harness.Scenario("AppUpdate_BetaBuild_ChannelOff_GoesBackToRelease", _ =>
        {
            var r = Check("1.0.103-beta.640", betaChannel: false, Stable("1.0.102"), [Beta("1.0.103-beta.641")]);
            Harness.Assert(r.IsNewer, "update");
            Harness.AssertEqual("https://dl/v1.0.102/ghelper", r.Latest.DownloadUrl, "release asset");
        });

        Harness.Scenario("AppUpdate_Compare", _ =>
        {
            Harness.Assert(AppUpdate.Compare("1.0.103", "1.0.102") > 0, "patch");
            Harness.Assert(AppUpdate.Compare("1.1.0", "1.0.102") > 0, "minor");
            Harness.AssertEqual(0, AppUpdate.Compare("1.0.102", "1.0.102"), "same");
            Harness.Assert(AppUpdate.Compare("1.0.103-beta.640", "1.0.102") > 0, "beta of the next release");
            Harness.Assert(AppUpdate.Compare("1.0.103-beta.640", "1.0.103") < 0, "beta before its release");
            Harness.Assert(AppUpdate.Compare("1.0.103-beta.641", "1.0.103-beta.640") > 0, "build number");
            Harness.Assert(AppUpdate.Compare("1.0.104-beta.641", "1.0.103-beta.999") > 0, "release number first");
            Harness.Assert(AppUpdate.Compare("1.0.102", "0.0.0-pr.316.c255b13") > 0, "PR build");
        });

        // releases/latest is never a pre-release, so the workflow must publish nothing else.
        Harness.Scenario("AppUpdate_Workflow_PublishesOnlyPrereleases", _ =>
        {
            string yml = File.ReadAllText(Path.Combine(HoverHelpTests.RepoRoot(), ".github", "workflows", "beta.yml"));
            var creates = yml.Split('\n').Select((line, i) => (line, i)).Where(l => l.line.Contains("gh release create")).ToList();
            Harness.AssertEqual(1, creates.Count, "gh release create calls");
            string create = creates[0].line + yml.Split('\n')[creates[0].i + 1];
            Harness.Assert(create.Contains("--prerelease") && create.Contains("--latest=false"), "pre-release, not latest: " + create);
            Harness.Assert(yml.Contains("TAG=\"beta-${BUILD}\""), "beta-<number> tag");
            Harness.Assert(yml.Contains("release/ghelper-beta") && yml.Contains("release/GHelper-beta-x86_64.AppImage"), "beta asset names");
            Harness.Assert(yml.Contains("if: github.repository == 'utajum/g-helper-linux' && github.ref == 'refs/heads/master'"), "not in forks");
            Harness.AssertEqual(2, yml.Split("contents: write").Length, "one job with a write token");
        });
    }
}
