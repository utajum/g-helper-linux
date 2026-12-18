// AMD SMU tuning through ryzenadj: probe readers, a silent SMU, PPT on
// models with an asus-armoury power table, and the panel values.

using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Tests;

public static class RyzenPowerTests
{
    private const string Table = """
        CPU Family: Strix Halo
        |        Name         |   Value   |     Parameter      |
        |---------------------|-----------|--------------------|
        | STAPM LIMIT         |    80.000 | stapm-limit        |
        | PPT LIMIT FAST      |   110.000 | fast-limit         |
        | TDC LIMIT VDD       |       nan | vrm-current        |
        """;

    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Ryzen power ---");

        // IsRyzenCpu reads cpuinfo once, on the first RyzenPower access.
        string cpuinfo = SysfsHelper.HostPath("/proc/cpuinfo");
        Directory.CreateDirectory(Path.GetDirectoryName(cpuinfo)!);
        File.WriteAllText(cpuinfo, "vendor_id\t: AuthenticAMD\nmodel name\t: AMD RYZEN AI MAX+ 395 w/ Radeon 8060S\n");

        Harness.Scenario("RyzenPower_ReaderDuringProbe_GetsTheResult", _ =>
        {
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var power = new RyzenPower((_, _) =>
            {
                entered.Set();
                release.Wait(5000);
                return (Table, "", 0);
            });
            var probe = Task.Run(power.Probe);
            Harness.Assert(entered.Wait(5000), "probe started");
            bool supported = false;
            var reader = new Thread(() => supported = power.IsSupported("stapm-limit"));
            reader.Start();
            bool waiting = SpinWait.SpinUntil(() => !reader.IsAlive ||
                reader.ThreadState.HasFlag(ThreadState.WaitSleepJoin), 3000);
            release.Set();
            Harness.Assert(waiting && reader.Join(5000) && probe.Wait(5000) && supported, "reader sees the probe result");
        });

        Harness.Scenario("RyzenPower_TimerDuringApplyUsesNewTemperature", _ =>
        {
            RyzenPower.SaveValue("tctl-temp", 80);
            string reapplied = "";
            var power = new RyzenPower((args, interactive) =>
            {
                if (args[0] == "-i")
                    return ("| CPU TEMP | 80 | tctl-temp |", "", 0);
                if (!interactive)
                    reapplied = args[0];
                return ("", "", 0);
            });
            power.Probe();
            var timer = new Thread(power.ReapplyTempLimit);
            lock (power.SmuLock)
            {
                timer.Start();
                Harness.Assert(SpinWait.SpinUntil(() => timer.ThreadState.HasFlag(ThreadState.WaitSleepJoin), 3000),
                    "timer waiting for the mailbox");
                Harness.Assert(power.ApplyPanel([("tctl-temp", 90)]), "new temperature applied");
            }
            Harness.Assert(timer.Join(5000), "timer finished");
            Harness.AssertEqual("--tctl-temp=90", reapplied, "timer temperature");
        });

        Harness.Scenario("RyzenPower_AfterTimeout_NoMoreRyzenadjCalls", _ =>
        {
            int calls = 0;
            var power = new RyzenPower((_, _) =>
            {
                calls++;
                return ("", "timeout", -1);
            });
            Harness.Assert(!power.Apply([("stapm-limit", 50000)], interactive: false), "first apply fails");
            Harness.Assert(!power.Apply([("stapm-limit", 50000)], interactive: false), "second apply fails");
            Harness.Assert(power.Probe() == null, "probe after the timeout");
            Harness.Assert(power.TimedOut, "mailbox disabled");
            Harness.AssertEqual(1, calls, "ryzenadj calls");
        });

        Harness.Scenario("RyzenPower_ArmouryPowerTable_LeavesPptToFirmware", _ =>
        {
            int applies = 0;
            var power = new RyzenPower((args, _) =>
            {
                if (args[0] == "-i")
                    return (Table, "", 0);
                applies++;
                return ("", "", 0);
            });
            string FirmwareFile(string name)
            {
                string dir = SysfsHelper.HostPath(Path.Combine(SysfsHelper.FirmwareAttributes, name));
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "current_value");
            }
            string file = FirmwareFile("ppt_pl1_spl");
            File.WriteAllText(file, "50");
            Harness.Assert(LinuxAsusWmi.WritePpt(AsusAttributes.PptPl1Spl, 60, power), "firmware PL1");
            Harness.AssertEqual("60", File.ReadAllText(file).Trim(), "firmware received PL1");
            Harness.AssertEqual(0, applies, "no SMU write for PL1");
            Harness.Assert(LinuxAsusWmi.WritePpt(AsusAttributes.PptFppt, 70, power), "missing fPPT uses SMU");
            File.Delete(file);
            File.CreateSymbolicLink(file, "/dev/full");
            Harness.Assert(LinuxAsusWmi.WritePpt(AsusAttributes.PptPl1Spl, 60, power), "failed PL1 uses SMU");
            Harness.AssertEqual(2, applies, "ryzenadj applies");

            File.CreateSymbolicLink(FirmwareFile("ppt_pl3_fppt"), "/dev/full");
            string alias = FirmwareFile("ppt_fppt");
            File.WriteAllText(alias, "50");
            Harness.Assert(LinuxAsusWmi.WritePpt(AsusAttributes.PptFppt, 80, power), "fPPT alias");
            Harness.AssertEqual("80", File.ReadAllText(alias), "firmware alias received fPPT");
            Harness.AssertEqual(2, applies, "no SMU write when the alias accepts fPPT");
        });

        Harness.Scenario("RyzenPower_StartupSkipsUnreadableCurrent", _ =>
        {
            RyzenPower.SaveValue("vrm-current", 45);
            RyzenPower.SaveValue("fast-limit", 110);
            string sent = "";
            var power = new RyzenPower((args, _) =>
            {
                if (args[0] == "-i")
                    return (Table, "", 0);
                sent = string.Join(" ", args);
                return ("", "", 0);
            });
            power.ApplySavedOnStart();
            Harness.AssertEqual("--fast-limit=110000", sent, "startup batch");
        });

        Harness.Scenario("RyzenPower_ResetSkipsTimeAndNewlyUnreadableCurrent", _ =>
        {
            const string table = "CPU Family: Hawk Point\n| STAPM LIMIT | 54 | stapm-limit |\n"
                + "| StapmTimeConst | 65.927 | stapm-time |\n| SlowPPTTimeConst | 79.434 | slow-time |";
            string current = "70";
            string sent = "";
            var power = new RyzenPower((args, _) =>
            {
                if (args[0] == "-i")
                    return ($"{table}\n| TDC LIMIT VDD | {current} | vrm-current |", "", 0);
                sent = string.Join(" ", args);
                return ("", "", 0);
            });
            Harness.AssertEqual(70f, power.ReadInfo()!["vrm-current"], "initial current");
            current = "nan";
            RyzenPower.SaveValue("slow-time", 60);
            Harness.Assert(power.ResetToStock(), "reset succeeded");
            Harness.AssertEqual("--stapm-limit=54000", sent, "reset batch");
            Harness.Assert(RyzenPower.SavedValue("slow-time") == null, "reset cleared saved time");
        });

        Harness.Scenario("RyzenPower_ApplySkipsUnrepresentableLimitsAndTimes", _ =>
        {
            var live = new Dictionary<string, float>
            {
                ["vrmmax-current"] = 210, ["vrmsoc-current"] = 15,
                ["stapm-limit"] = 54.5f, ["fast-limit"] = 65.8f,
            };
            foreach (var (param, value) in live)
            {
                var shown = RyzenPower.ShownValue(param, live);
                Harness.AssertEqual((float?)value, shown, param);
                Harness.Assert(!RyzenPower.CanApplyUnedited(param, shown), param);
            }
            Harness.Assert(RyzenPower.CanApplyUnedited("vrmmax-current", 140), "normal current");
            Harness.Assert(RyzenPower.CanApplyUnedited("fast-limit", 65), "whole watts");
            Harness.Assert(!RyzenPower.CanApplyUnedited("vrm-current", null), "unknown current");
            Harness.Assert(!RyzenPower.CanApplyUnedited("stapm-time", 66), "STAPM time");
            Harness.Assert(!RyzenPower.CanApplyUnedited("slow-time", 79), "slow time");
        });

        Harness.Scenario("RyzenPower_ApplyRefreshesUntouchedLimits", _ =>
        {
            int watts = 54;
            string sent = "";
            var power = new RyzenPower((args, _) =>
            {
                if (args[0] == "-i")
                    return ($"| STAPM LIMIT | {watts} | stapm-limit |\n| CPU TEMP | 100 | tctl-temp |\n"
                        + "| APU SKIN | 38 | apu-skin-temp |\n| DGPU SKIN | 43.5 | dgpu-skin-temp |", "", 0);
                sent = string.Join(" ", args);
                return ("", "", 0);
            });
            Harness.AssertEqual(54f, power.ReadInfo()!["stapm-limit"], "panel opened");
            watts = 45;
            Harness.Assert(power.ApplyPanel([("stapm-limit", null), ("tctl-temp", 90),
                ("apu-skin-temp", null), ("dgpu-skin-temp", null)]), "apply");
            Harness.AssertEqual("--stapm-limit=45000 --tctl-temp=90", sent, "fresh power and edited temperature");
            Harness.AssertEqual((int?)45, RyzenPower.SavedValue("stapm-limit"), "saved power");
            Harness.Assert(RyzenPower.SavedValue("apu-skin-temp") == null, "no clamped skin temperature saved");
        });

        Harness.Scenario("RyzenPower_PanelShowsLiveValues", _ =>
        {
            var power = new RyzenPower((_, _) => (Table, "", 0));
            var live = power.ReadInfo();
            RyzenPower.SaveValue("stapm-limit", 60);
            Harness.AssertEqual((float?)80, RyzenPower.ShownValue("stapm-limit", live), "live value over saved");
            Harness.AssertEqual(110f, RyzenPower.Clamp("fast-limit", 110), "fast limit above 100 W");
            Harness.AssertEqual((float?)null, RyzenPower.ShownValue("vrm-current", live), "nan current");
            RyzenPower.SaveValue("vrm-current", 100);
            Harness.AssertEqual((float?)null, RyzenPower.ShownValue("vrm-current", live), "saved current");
        });
    }
}
