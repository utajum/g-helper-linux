// Regressions found while splitting GPUModeControl into modules.

using System.Reflection;
using GHelper.Linux.Gpu;
using GHelper.Linux.Gpu.NVidia;

namespace GHelper.Linux.Tests;

public static class GpuModuleTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- GPU switching modules ---");

        Harness.Scenario("SafetyState_HasOneWriter", sb =>
        {
            // The MUX guard and the boot files only hold if nothing goes around their modules.
            string dir = AppContext.BaseDirectory;
            while (!Directory.Exists(Path.Combine(dir, "src", "Gpu")))
                dir = Path.GetDirectoryName(dir) ?? throw new Exception("repo root not found");
            var owners = new Dictionary<string, string[]>
            {
                [".SetGpuMuxMode("] = new[] { "MuxLatch.cs", "FirmwareGpuBackend.cs" },
                ["ghelper-gpu-block.conf"] = new[] { "GpuBootFiles.cs" },
                ["50-ghelper-remove-dgpu.rules"] = new[] { "GpuBootFiles.cs" },
                ["gpu-block-helper.sh\""] = new[] { "GpuBootFiles.cs", "Installer.cs", "NixOS.cs" },
            };
            foreach (var file in Directory.EnumerateFiles(Path.Combine(dir, "src"), "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains("/obj/") || file.Contains("/bin/"))
                    continue;
                foreach (var line in File.ReadLines(file))
                {
                    string code = line.TrimStart();
                    if (code.StartsWith("//"))
                        continue;
                    foreach (var (needle, allowed) in owners)
                        Harness.Assert(!code.Contains(needle) || allowed.Contains(Path.GetFileName(file)),
                            $"{Path.GetFileName(file)} uses {needle}: go through its module");
                }
            }
        });

        Harness.Scenario("NvidiaControl_DgpuAsleepAtStart_IsFound", sb =>
        {
            // nvidia-smi is not asked while the dGPU sleeps, so the name must come from the driver.
            string gpu = Path.Combine(sb.TempRoot, "proc", "driver", "nvidia", "gpus", "0000:01:00.0");
            Directory.CreateDirectory(gpu);
            File.WriteAllText(Path.Combine(gpu, "information"),
                "Model: \t\t NVIDIA GeForce RTX 5090 Laptop GPU\nIRQ:   \t\t 86\n");
            // A distro can ship the driver without nvidia-smi (Fedora RPM Fusion).
            string? path = Environment.GetEnvironmentVariable("PATH");
            string bin = Path.Combine(sb.TempRoot, "smi-bin");
            Directory.CreateDirectory(bin);
            try
            {
                Environment.SetEnvironmentVariable("PATH", bin);
                Harness.Assert(!new Gpu.NVidia.LinuxNvidiaGpuControl().IsAvailable(), "no nvidia-smi, no control");
                File.WriteAllText(Path.Combine(bin, "nvidia-smi"), "");
                var nvidia = new Gpu.NVidia.LinuxNvidiaGpuControl();
                Directory.Delete(Path.Combine(sb.TempRoot, "proc", "driver"), true);

                Harness.AssertEqual("NVIDIA GeForce RTX 5090 Laptop GPU", nvidia.GetGpuName(), "name");
                Harness.Assert(nvidia.IsAvailable(), "available");
                Harness.Assert(!new Gpu.NVidia.LinuxNvidiaGpuControl().IsAvailable(), "no driver, no control");
            }
            finally
            {
                Environment.SetEnvironmentVariable("PATH", path);
                Directory.Delete(bin, true);
            }
        });

        Harness.Scenario("Notice_EveryResultTheUserMustSee_HasText", sb =>
        {
            // Tray and main window share this map; a failed re-enable gets a dialog, not a notice.
            foreach (GpuSwitchResult r in Enum.GetValues<GpuSwitchResult>())
            {
                var notice = GpuSwitchNotice.For(r, GpuMode.Standard);
                bool silent = r == GpuSwitchResult.AlreadySet || r == GpuSwitchResult.DriverBlocking
                    || r == GpuSwitchResult.DgpuReenableFailed;
                Harness.Assert(silent == (notice == null), $"{r}: notice {(notice == null ? "missing" : "unexpected")}");
                if (notice is { } n)
                    Harness.Assert(n.Text.Length > 0 && n.Icon.Length > 0, $"{r}: empty notice");
            }
        });

        Harness.Scenario("NvidiaSmi_Slow_PausesQueriesAndComesBack", sb =>
        {
            var pauses = Enumerable.Range(4, 5).Select(i => (int)LinuxNvidiaGpuControl.SmiPause(i).TotalSeconds);
            Harness.AssertEqual("30 60 120 240 240", string.Join(" ", pauses), "pauses");

            string? path = Environment.GetEnvironmentVariable("PATH");
            string bin = Path.Combine(sb.TempRoot, "smi-bin"), smi = Path.Combine(bin, "nvidia-smi");
            Directory.CreateDirectory(bin);
            void Script(string body)
            {
                File.WriteAllText(smi, $"#!/bin/sh\n{body}\n");
                File.SetUnixFileMode(smi, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            try
            {
                Environment.SetEnvironmentVariable("PATH", bin + ":" + path);
                GpuQueryGate.Resume();
                LinuxNvidiaGpuControl.ResetSmiBreaker();
                var nvidia = new LinuxNvidiaGpuControl();
                void Fail(int times)
                {
                    for (int i = 0; i < times; i++)
                    {
                        LinuxNvidiaGpuControl._smiCooldownUntilUtc = DateTime.MinValue; // the cooldown is over
                        nvidia.GetMaxClocks();
                    }
                }
                Script("exit 9");
                Fail(4);
                Harness.Assert(!GpuQueryGate.IsPaused, "four failures: only nvidia-smi waits");
                Fail(1);
                Harness.Assert(GpuQueryGate.IsPaused, "five in a row: pause");
                Script("echo 3105, 8001");
                LinuxNvidiaGpuControl._smiCooldownUntilUtc = DateTime.MinValue;
                Harness.Assert(nvidia.GetMaxClocks() == null, "not asked in the pause");
                GpuQueryGate.Pause(TimeSpan.Zero, "the pause is over");
                Harness.AssertEqual(3105, nvidia.GetMaxClocks()?.core, "answers again");
                Script("exit 9");
                Fail(4);
                Harness.Assert(!GpuQueryGate.IsPaused, "the count starts again after an answer");

                Script("while :; do sleep 0.05; done");
                int stuck = 0;
                GHelper.Linux.Platform.Linux.SysfsHelper.RunCommandWithTimeout("nvidia-smi", "", 200, pid => stuck = pid);
                Harness.AssertEqual(0, stuck, "a slow one that could be killed is not stuck");

                // An nvidia-smi that does not end: no other one until it is gone.
                string busy = Path.Combine(bin, "busy");
                File.WriteAllText(busy, "");
                Script($"echo 3105, 8001; exec >&- 2>&-; while [ -e '{busy}' ]; do sleep 0.05; done");
                LinuxNvidiaGpuControl.ResetSmiBreaker();
                nvidia.GetMaxClocks();
                Harness.Assert(GpuQueryGate.IsPaused, "paused while it is alive");
                File.Delete(busy);
                Harness.Assert(SpinWait.SpinUntil(() => !GpuQueryGate.IsPaused, 5000), "goes on when it is gone");
            }
            finally
            {
                Environment.SetEnvironmentVariable("PATH", path);
                Directory.Delete(bin, true);
                GpuQueryGate.Resume();
                LinuxNvidiaGpuControl.ResetSmiBreaker();
            }
        });

        // Arch and Fedora kernels have no power/runtime_usage.
        Harness.Scenario("DgpuPoll_WithoutRuntimeUsage_PausesSoTheDgpuCanSleep", sb =>
        {
            string power = Path.Combine(sb.ConfigDir, "power");
            Directory.CreateDirectory(power);
            void Set(string attr, string value) => File.WriteAllText(Path.Combine(power, attr), value + "\n");
            var path = typeof(LinuxNvidiaGpuControl).GetField("_rtStatusPath", BindingFlags.NonPublic | BindingFlags.Static)!;
            object? before = path.GetValue(null);
            path.SetValue(null, Path.Combine(power, "runtime_status"));
            try
            {
                long now = 1_000_000;
                bool Skip(int seconds) => LinuxNvidiaGpuControl.ShouldSkipDgpuPoll(now + seconds * 1000L);
                Set("control", "auto");
                Set("runtime_status", "suspended");
                Harness.Assert(Skip(0), "asleep");
                Set("runtime_status", "active");
                Harness.Assert(Skip(1) && Skip(30), "paused for 30 s after it wakes");
                Harness.Assert(!Skip(31) && !Skip(90), "still awake: poll for 60 s");
                Harness.Assert(Skip(91) && Skip(120), "no load: pause");
                Harness.Assert(!Skip(121) && !Skip(240), "still awake: poll for 120 s");
                LinuxNvidiaGpuControl.NoteDgpuLoad(now + 240_000);
                Harness.Assert(!Skip(241) && !Skip(479), "load: no pause");
                Harness.Assert(Skip(480), "pause after the load");
                Set("runtime_usage", "1");
                Harness.Assert(!Skip(481), "in use");
                Set("runtime_usage", "0");
                Harness.Assert(Skip(520), "idle");
            }
            finally
            {
                path.SetValue(null, before);
            }
        });
    }
}
