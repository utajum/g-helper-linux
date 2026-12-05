using System.Runtime.ExceptionServices;
using System.Xml.Linq;

namespace GHelper.Linux.Helpers;

/// <summary>Lenovo's public update catalog, the source of Lenovo System Update. One catalog per
/// machine type and Windows version lists one package XML per update.</summary>
public static class LenovoCatalog
{
    public sealed record Entry(string Category, string Title, string Version, string DownloadUrl, string Date);

    /// <summary>The packages of the Windows 11 and Windows 10 catalogs: older models list most updates
    /// only for Windows 10. getText reads a URL. A package that fails is skipped.</summary>
    public static async Task<List<Entry>> FetchAsync(Func<string, Task<string>> getText, string machineType)
    {
        // The catalog key is the 4-character machine type (ThinkPad product_name: 20U9CTO1WW).
        string mt = machineType.Length > 4 ? machineType[..4] : machineType;
        var packages = new List<(string Location, string Category)>();
        Exception? error = null;
        foreach (string os in new[] { "Win11", "Win10" })
        {
            try
            {
                foreach (var p in ParseCatalog(await getText($"https://download.lenovo.com/catalog/{mt}_{os}.xml")))
                    if (!packages.Exists(q => q.Location == p.Location))
                        packages.Add(p);
            }
            catch (Exception ex)
            {
                error ??= ex;
            }
        }
        if (packages.Count == 0 && error != null)
            ExceptionDispatchInfo.Throw(error);

        using var gate = new SemaphoreSlim(4);
        var entries = await Task.WhenAll(packages.Select(async p =>
        {
            await gate.WaitAsync();
            try
            {
                return ParsePackage(await getText(p.Location), p.Location, p.Category);
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                gate.Release();
            }
        }));
        return entries.OfType<Entry>().ToList();
    }

    /// <summary>The package XML locations and categories in a catalog.</summary>
    private static List<(string Location, string Category)> ParseCatalog(string xml) =>
        XDocument.Parse(xml.TrimStart('\uFEFF')).Root?.Elements("package")
            .Select(p => (Location: (string?)p.Element("location") ?? "", Category: (string?)p.Element("category") ?? ""))
            .Where(p => p.Location.StartsWith("https://", StringComparison.Ordinal))
            .ToList() ?? [];

    /// <summary>One package XML from location. Null when it has no installer file.</summary>
    private static Entry? ParsePackage(string xml, string location, string category)
    {
        var package = XDocument.Parse(xml.TrimStart('\uFEFF')).Root;
        string? file = (string?)package?.Element("Files")?.Element("Installer")?.Element("File")?.Element("Name");
        if (package == null || string.IsNullOrWhiteSpace(file))
            return null;
        return new Entry(
            category,
            (string?)package.Element("Title")?.Element("Desc") ?? file,
            (string?)package.Attribute("version") ?? "",
            location[..(location.LastIndexOf('/') + 1)] + file,
            ((string?)package.Element("ReleaseDate") ?? "").Replace('-', '/'));
    }
}
