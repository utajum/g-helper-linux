// Test runner entry point.
//
// We set GHELPER_TEST_ROOT before touching any SysfsHelper code so
// the static path constants resolve under the sandbox. The variable is
// read once by SysfsHelper and cannot be changed
// thereafter, which is fine because every scenario shares the same root
// and the Sandbox helper wipes the relevant subdirs between tests.

namespace GHelper.Linux.Tests;

public static class Program
{
    public static int Main(string[] args)
    {
        string testRoot = Path.Combine(Path.GetTempPath(),
            "ghelper-tests-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Environment.SetEnvironmentVariable("GHELPER_TEST_ROOT", testRoot);
        Directory.CreateDirectory(testRoot);

        Console.WriteLine("═══════════════════════════════════════════════════════");
        Console.WriteLine(" GPUModeControl scenario tests");
        Console.WriteLine($" Sandbox: {testRoot}");
        Console.WriteLine("═══════════════════════════════════════════════════════");

        try
        {
            ThinkPadKeyboardTests.RunAll();
            Scenarios.RunAll();
            GpuSwitchTests.RunAll();
            GpuTopologyTable.RunAll();
            GpuModuleTests.RunAll();
            Harness.Scenario("Z13 CPU policy events", _ =>
            {
                bool ac=true;
                var seen=new List<string>();
                using var events=new Platform.Linux.CpuPolicyEvents(()=>ac,seen.Add);
                void Supply() => events.Batch([new("change","/devices/AC0","power_supply")]);
                Supply();
                ac=false; Supply(); Supply();
                ac=true; Supply();
                events.Batch([new("offline","/devices/system/cpu/cpu11","cpu")]);
                events.Batch([new("online","/devices/system/cpu/cpu11","cpu"),
                              new("online","/devices/system/cpu/cpu12","cpu")]);
                Harness.AssertEqual("battery,AC,cpu-online",string.Join(",",seen),"transitions");
                const string signal="/org/freedesktop/login1: org.freedesktop.login1.Manager.PrepareForSleep ";
                Harness.Assert(Platform.Linux.CpuPolicyEvents.Resumed(signal+"(false,)"),"resume");
                Harness.Assert(!Platform.Linux.CpuPolicyEvents.Resumed(signal+"(true,)"),"sleep");
            });
            ManualFanTests.RunAll();
            Harness.Scenario("Z13 RPM feedback", _ =>
            {
                Harness.Assert(!Fan.RpmControl.Valid(1999) && !Fan.RpmControl.Valid(8701),"bounds");
                Harness.AssertEqual(50,Fan.RpmControl.Next(50,4500,4400),"deadband");
                Harness.AssertEqual(56,Fan.RpmControl.Next(50,4500,3000),"increase");
                Harness.AssertEqual(44,Fan.RpmControl.Next(50,4500,6000),"decrease");
                Harness.AssertEqual(20,Fan.RpmControl.Next(20,2000,4500),"floor");
                Harness.AssertEqual(100,Fan.RpmControl.Next(99,8700,7000),"ceiling");
            });
            LenovoFanTests.RunAll();
            XrandrPanelTests.RunAll();
            HidPPDecodeTests.RunAll();
            AppProfilesTests.RunAll();
            NumberPadLayoutTests.RunAll();
            BugReportTests.RunAll();
            AppUpdateTests.RunAll();
            LenovoCameraTests.RunAll();
            LenovoCatalogTests.RunAll();
            LenovoProviderTests.RunAll();
            HoverHelpTests.RunAll();
            MouseModelTests.RunAll();
            LenovoDustCleanTests.RunAll();
            ComboItemsTests.RunAll();
            Z13KeyboardTests.RunAll();
            ModeSlotTests.RunAll();
            HidIdleCloseTests.RunAll();
            PlasmaPanelLayoutTests.RunAll();
            MutterBackendTests.RunAll();
            SpeechTests.RunAll();
            LenovoRgbTests.RunAll();
            LenovoConservationTests.RunAll();
            LenovoKeyTests.RunAll();
            RyzenIGpuCurveOptimizerTests.RunAll();
            Z13ClockTests.RunAll();
            Harness.Scenario("Z13 iGPU CLI", _ =>
            {
                var examples = new[] {
                    "--gfxoff status", "--gfxoff disable", "--gfxoff allow", "--fppt 76", "--igpu-status", "--igpu-clock auto", "--igpu-clock low", "--igpu-clock high",
                    "--igpu-clock manual --min 1200 --max 2200", "--igpu-clock manual --max 2200 --min 1200",
                    "--igpu-margin -30", "--igpu-margin 0"
                };
                foreach (var line in examples)
                    Harness.Assert(Cli.IgpuRequest.Parse(line.Split(' ')) != null,line);
                foreach (var line in new[] { "--gfxoff", "--gfxoff 0", "--gfxoff allow extra", "--fppt 0", "--fppt 121", "--igpu-margin -31", "--igpu-margin 1", "--igpu-clock manual",
                    "--igpu-clock manual --min 900 --max 600", "--igpu-clock manual --min 600 --min 900",
                    "--igpu-status --igpu-margin -10", "--igpu-clock high --force" })
                    Harness.Assert(Cli.IgpuRequest.Parse(line.Split(' ')) == null,line);
            });
            LenovoCustomProfileTests.RunAll();
            HotkeyMapTests.RunAll();
            Cs35l56SoftVolumeTests.RunAll();
            LenovoRapidChargeTests.RunAll();
            HeadsetModelTests.RunAll();
            ThinkPadChargeTests.RunAll();
            CliTests.RunAll();
            MatrixTextTests.RunAll();
            LenovoFanNameTests.RunAll();
            KeyboardTests.RunAll();
            BatteryNameTests.RunAll();
            LaptopKeysTests.RunAll();
            RyzenPowerTests.RunAll();
            LenovoTurboTests.RunAll();
        }
        finally
        {
            try
            { Directory.Delete(testRoot, recursive: true); }
            catch { /* best effort */ }
        }

        Console.WriteLine();
        Console.WriteLine("═══════════════════════════════════════════════════════");
        Console.WriteLine($" Total:  {Harness.Passed + Harness.Failed}");
        Console.WriteLine($" Passed: {Harness.Passed}");
        Console.WriteLine($" Failed: {Harness.Failed}");
        if (Harness.Failed > 0)
        {
            Console.WriteLine();
            Console.WriteLine(" Failed scenarios:");
            foreach (var name in Harness.FailedNames)
                Console.WriteLine($"   - {name}");
        }
        Console.WriteLine("═══════════════════════════════════════════════════════");

        return Harness.Failed == 0 ? 0 : 1;
    }
}
