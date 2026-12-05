// Lenovo update catalog: package list of both Windows catalogs, one entry per package XML.

using GHelper.Linux.Helpers;

namespace GHelper.Linux.Tests;

public static class LenovoCatalogTests
{
    private const string Base = "https://download.lenovo.com/catalog/";
    private const string Mobiles = "https://download.lenovo.com/consumer/mobiles/";

    // Shape of download.lenovo.com/catalog/83DX_Win11.xml, with its byte order mark.
    private static string Catalog(params (string File, string Category)[] packages) =>
        "\uFEFF<?xml version=\"1.0\" encoding=\"utf-8\"?><packages count=\"" + packages.Length + "\">"
        + string.Concat(packages.Select(p => "<package><location>" + Mobiles + p.File + "</location><category>"
            + p.Category + "</category><oslangs></oslangs><checksum type=\"sha256\">00</checksum></package>"))
        + "</packages>";

    private static string Package(string version, string title, string? file, string date) =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?><Package name=\"P\" id=\"p\" version=\"" + version + "\">"
        + "<Title default=\"EN\"><Desc id=\"EN\">" + title + "</Desc></Title><ReleaseDate>" + date + "</ReleaseDate>"
        + "<Files>" + (file == null ? "" : "<Installer><File><Name>" + file + "</Name><Size>1</Size></File></Installer>")
        + "<Readme default=\"EN\"><File id=\"EN\"><Name>readme.txt</Name></File></Readme></Files></Package>";

    private static readonly string Bios = Package("NZCN42WW", "BIOS Update Utility - 11", "nzcn42ww.exe", "2026-09-24");

    // Lenovo as the app sees it: URL -> body; a missing URL fails like a 404.
    private static (List<LenovoCatalog.Entry> Entries, List<string> Urls) Fetch(string machineType, Dictionary<string, string> site)
    {
        var urls = new List<string>();
        var entries = LenovoCatalog.FetchAsync(url =>
        {
            lock (urls)
                urls.Add(url);
            return site.TryGetValue(url, out var body)
                ? Task.FromResult(body)
                : throw new HttpRequestException("404 " + url, null, System.Net.HttpStatusCode.NotFound);
        }, machineType).GetAwaiter().GetResult();
        return (entries, urls);
    }

    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- LenovoCatalog ---");

        Harness.Scenario("LenovoCatalog_BiosPackage", _ =>
        {
            var (entries, _) = Fetch("83DX", new()
            {
                [Base + "83DX_Win11.xml"] = Catalog(("nzcn42ww_2_.xml", "BIOS UEFI")),
                [Base + "83DX_Win10.xml"] = Catalog(),
                [Mobiles + "nzcn42ww_2_.xml"] = Bios,
            });
            Harness.AssertEqual(1, entries.Count, "entries");
            Harness.AssertEqual(new LenovoCatalog.Entry("BIOS UEFI", "BIOS Update Utility - 11", "NZCN42WW",
                Mobiles + "nzcn42ww.exe", "2026/09/24"), entries[0], "BIOS entry");
        });

        // 81SY: the Windows 11 catalog has only utilities, the BIOS is in the Windows 10 one.
        Harness.Scenario("LenovoCatalog_MergesWin10Catalog", _ =>
        {
            var (entries, _) = Fetch("81SY", new()
            {
                [Base + "81SY_Win11.xml"] = Catalog(("patch_2_.xml", "Patch")),
                [Base + "81SY_Win10.xml"] = Catalog(("patch_2_.xml", "Patch"), ("bhcn45ww_2_.xml", "BIOS UEFI")),
                [Mobiles + "patch_2_.xml"] = Package("1.0", "Patch", "patch.exe", "2025-01-02"),
                [Mobiles + "bhcn45ww_2_.xml"] = Package("BHCN45WW", "BIOS", "bhcn45ww.exe", "2024-03-04"),
            });
            Harness.AssertEqual("Patch 1.0, BIOS BHCN45WW", string.Join(", ", entries.Select(e => e.Title + " " + e.Version)),
                "each package once, catalog order");
        });

        Harness.Scenario("LenovoCatalog_SkipsBrokenPackages", _ =>
        {
            var (entries, _) = Fetch("83DX", new()
            {
                [Base + "83DX_Win11.xml"] = Catalog(("gone_2_.xml", "Audio"), ("bad_2_.xml", "Audio"),
                    ("nofile_2_.xml", "Audio"), ("nzcn42ww_2_.xml", "BIOS UEFI")),
                [Mobiles + "bad_2_.xml"] = "<Package",
                [Mobiles + "nofile_2_.xml"] = Package("1.0", "No installer", null, "2025-01-02"),
                [Mobiles + "nzcn42ww_2_.xml"] = Bios,
            });
            Harness.AssertEqual("NZCN42WW", string.Join(", ", entries.Select(e => e.Version)), "deleted, broken, no installer skipped");
        });

        Harness.Scenario("LenovoCatalog_NoCatalogFails", _ =>
        {
            try
            {
                Fetch("83DX", new());
                Harness.Assert(false, "throws");
            }
            catch (HttpRequestException ex)
            {
                Harness.AssertEqual(System.Net.HttpStatusCode.NotFound, ex.StatusCode, "the catalog error");
            }
        });

        Harness.Scenario("LenovoCatalog_ThinkPadMachineType", _ =>
        {
            var (entries, urls) = Fetch("20U9CTO1WW", new()
            {
                [Base + "20U9_Win10.xml"] = Catalog(("nzcn42ww_2_.xml", "BIOS UEFI")),
                [Mobiles + "nzcn42ww_2_.xml"] = Bios,
            });
            Harness.AssertEqual(1, entries.Count, "the Windows 10 catalog without a Windows 11 one");
            Harness.AssertEqual(Base + "20U9_Win11.xml " + Base + "20U9_Win10.xml " + Mobiles + "nzcn42ww_2_.xml",
                string.Join(" ", urls), "machine type from a ThinkPad product name");
        });
    }
}
