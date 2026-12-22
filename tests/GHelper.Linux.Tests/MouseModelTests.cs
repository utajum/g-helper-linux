// Every ASUS mouse model of the port against the Windows G-Helper source.
// mouse-golden.txt holds what the Windows code sends and reads for MouseScenario;
// scripts/mouse-golden.sh writes it from ../g-helper.

using GHelper.Linux.AnimeMatrix.Communication.Platform;
using GHelper.Linux.Peripherals;
using GHelper.Linux.Peripherals.Mouse;

namespace GHelper.Linux.Tests;

public static class MouseModelTests
{
    // Models that Windows G-Helper does not have yet, and the Windows model with the same packets.
    private static readonly Dictionary<string, string> LinuxOnly = new()
    {
        ["TXGamingMiniMiku"] = "TUFGamingMiniMiku", // https://github.com/seerge/g-helper/issues/6436
    };

    // A golden section without the lines that name the model: header, display name and USB ids.
    private static string WithoutIdentity(string section) => string.Join('\n',
        section.Split('\n').Where(l => !l.StartsWith('[') && !l.StartsWith("name=") && !l.StartsWith("ids=")));

    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- ASUS mouse models ---");

        var golden = Golden();
        var models = MouseScenario.Models(typeof(AsusMouse).Assembly);

        Harness.Scenario("Mouse_SameModelsAsWindows", _ =>
        {
            var names = models.Select(m => m.Name).ToHashSet();
            var missing = golden.Keys.Where(k => !names.Contains(k)).ToList();
            var extra = names.Where(n => !golden.ContainsKey(n) && !LinuxOnly.ContainsKey(n)).ToList();
            var stale = LinuxOnly.Keys.Where(k => !names.Contains(k) || golden.ContainsKey(k)).ToList();
            Harness.Assert(missing.Count == 0 && extra.Count == 0 && stale.Count == 0,
                $"not ported: {string.Join(", ", missing)}; not in Windows: {string.Join(", ", extra)}; "
                + $"LinuxOnly out of date: {string.Join(", ", stale)}");
        });

        foreach (var model in models)
        {
            Harness.Scenario($"Mouse_{model.Name}_SameAsWindows", _ =>
            {
                string actual = Quiet(() => MouseScenario.Run(model));
                string expected = golden.GetValueOrDefault(model.Name, "");
                if (LinuxOnly.TryGetValue(model.Name, out var twin))
                {
                    actual = WithoutIdentity(actual);
                    expected = WithoutIdentity(golden[twin]);
                }
                Harness.Assert(actual == expected, FirstDifference(expected, actual));
            });
        }

        // Windows "mi_02&col03": interface 2 of the USB device; Linux has one hidraw node per interface.
        Harness.Scenario("Mouse_PathMatches_UsbInterfaceNumber", _ =>
        {
            string root = Path.Combine(Path.GetTempPath(), "ghelper-hidraw-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                string sysClass = AddHidrawNode(root, 3, 2);

                Harness.Assert(LinuxUsbProvider.PathMatches("/dev/hidraw3", "mi_02&col03", sysClass), "mi_02 matches interface 02");
                Harness.Assert(!LinuxUsbProvider.PathMatches("/dev/hidraw3", "mi_00", sysClass), "mi_00 does not match interface 02");
                Harness.Assert(!LinuxUsbProvider.PathMatches("/dev/hidraw4", "mi_02", sysClass), "no sysfs entry, no match");
                Harness.Assert(LinuxUsbProvider.PathMatches("/dev/hidraw3", "/dev/hidraw3", sysClass), "a full path matches as text");
                Harness.Assert(LinuxUsbProvider.PathMatches("/dev/hidraw3", "col02", sysClass), "col02 alone matches the one node of its device");
                Harness.Assert(LinuxUsbProvider.NamesCollection("col02"), "col02 names one collection");
                Harness.Assert(!LinuxUsbProvider.NamesCollection("mi_02"), "mi_02 names a whole interface");
                Harness.Assert(LinuxUsbProvider.NamesCollection("mi_02&col03"), "mi_02&col03 names one collection");
                Harness.Assert(LinuxUsbProvider.NamesCollection("/dev/hidraw3"), "an OMNI receiver node names one collection");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        });

        // Windows skips the paths that hold the command hint, so "mi_02&col03" skips one collection.
        Harness.Scenario("Mouse_EventListener_SkipsLikeWindows", _ =>
        {
            string root = Path.Combine(Path.GetTempPath(), "ghelper-hidraw-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                AddHidrawNode(root, 0, 0);
                AddHidrawNode(root, 1, 1);
                string sysClass = AddHidrawNode(root, 2, 2);

                Harness.Assert(!PeripheralEventListener.Watches("/dev/hidraw0", null, out bool drop0, sysClass) && !drop0, "pointer interface 00 is skipped");
                Harness.Assert(PeripheralEventListener.Watches("/dev/hidraw1", "mi_02&col03", out bool drop1, sysClass) && !drop1, "interface 01 is read in full");
                Harness.Assert(PeripheralEventListener.Watches("/dev/hidraw2", "mi_02&col03", out bool drop2, sysClass) && drop2,
                    "interface 02 is read without the command collection");
                // An OMNI mouse takes the receiver node as its path; on Windows it is the col03 path.
                Harness.Assert(PeripheralEventListener.Watches("/dev/hidraw2", "/dev/hidraw2", out bool dropOmni, sysClass) && dropOmni,
                    "OMNI receiver node is read without the command collection");
                Harness.Assert(!PeripheralEventListener.Watches("/dev/hidraw2", "mi_02", out bool drop3, sysClass) && !drop3, "command interface 02 is skipped");
                // Windows writes no mi_XX for a device with one interface (Balteus Qi "col02").
                Harness.Assert(PeripheralEventListener.Watches("/dev/hidraw0", "col02", out bool dropOne, sysClass) && dropOne,
                    "the one interface of a col02 device is read without the command collection");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        });

        // The main window reads the device list while a scan connects a slow mouse.
        Harness.Scenario("Mouse_ListReadsWhileMouseConnects", _ =>
        {
            var mouse = new SlowMouse();
            var scan = Task.Run(() => PeripheralsProvider.DetectMouse(mouse));
            try
            {
                Harness.Assert(mouse.Connecting.Wait(5000), "the scan connects the mouse");
                Harness.Assert(Task.Run(PeripheralsProvider.SnapshotDevices).Wait(2000), "the list is read before the mouse is connected");
            }
            finally
            {
                mouse.Connected.Set();
                scan.Wait();
                PeripheralsProvider.ConnectedMice.Remove(mouse);
            }
        });
    }

    // A mouse that stays in Connect() until Connected is set, as a Bluetooth mouse does for seconds.
    private sealed class SlowMouse() : Peripherals.Logitech.LogitechMouse(0, "", false)
    {
        public readonly ManualResetEventSlim Connecting = new(), Connected = new();

        public override bool IsDeviceConnected() => true;

        public override void Connect()
        {
            Connecting.Set();
            Connected.Wait();
        }

        public override void SynchronizeDevice() { }
    }

    // The sysfs layout: relative links, and the class entry is itself a link. Returns the class directory.
    private static string AddHidrawNode(string root, int n, int iface)
    {
        string usb = $"1-3:1.{iface}", hid = $"0003:0B05:1ACE.000{n}";
        string node = Path.Combine(root, "devices", usb, hid, "hidraw", $"hidraw{n}");
        Directory.CreateDirectory(node);
        File.WriteAllText(Path.Combine(root, "devices", usb, "bInterfaceNumber"), $"{iface:x2}\n");
        Directory.CreateSymbolicLink(Path.Combine(node, "device"), $"../../../{hid}");
        string sysClass = Path.Combine(root, "class", "hidraw");
        Directory.CreateDirectory(sysClass);
        Directory.CreateSymbolicLink(Path.Combine(sysClass, $"hidraw{n}"), $"../../devices/{usb}/{hid}/hidraw/hidraw{n}");
        return sysClass;
    }

    // Class name -> golden section (starts with "[Name]").
    private static Dictionary<string, string> Golden()
    {
        var sections = new Dictionary<string, string>();
        var lines = File.ReadAllLines(Path.Combine(HoverHelpTests.RepoRoot(), "tests", "GHelper.Linux.Tests", "mouse-golden.txt"));
        string? name = null;
        var text = new System.Text.StringBuilder();
        foreach (var line in lines.Skip(1).Append("[]"))
        {
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                if (name is not null)
                    sections[name] = text.ToString();
                name = line[1..^1];
                text.Clear();
            }
            text.Append(line).Append('\n');
        }
        return sections;
    }

    // The packet logger of the Windows code is always on in a Debug build.
    private static string Quiet(Func<string> run)
    {
        var error = Console.Error;
        Console.SetError(TextWriter.Null);
        try
        {
            return run();
        }
        finally
        {
            Console.SetError(error);
        }
    }

    private static string FirstDifference(string expected, string actual)
    {
        var e = expected.Split('\n');
        var a = actual.Split('\n');
        for (int i = 0; i < Math.Max(e.Length, a.Length); i++)
        {
            string el = i < e.Length ? e[i] : "(end)";
            string al = i < a.Length ? a[i] : "(end)";
            if (el != al)
                return $"line {i + 1}: Windows '{el}', Linux '{al}'";
        }
        return "same";
    }
}
