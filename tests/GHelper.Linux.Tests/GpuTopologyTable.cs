// GPU topology table: one row per laptop type, one column per answer the app
// takes from the PCI bus. A new laptop type is one new row, and every row
// fills every column, so a missing case shows as a missing row.

using GHelper.Linux.Gpu;
using GHelper.Linux.Helpers;
using Block = GHelper.Linux.Gpu.Block;

namespace GHelper.Linux.Tests;

public static class GpuTopologyTable
{
    // SecondGpu: GPU modes and backend panel shown. OnlyGpu: Eco refused, no auto switch.
    // Dgpu: DgpuPci.Find. EcoTarget: what the eBPF filter hides. Status: tray dGPU row.
    // NewInstall: backend a first start picks when eBPF can run.
    private sealed record Row(string Laptop, Action<Harness.Sandbox> Build, bool SecondGpu, bool OnlyGpu,
        string? Dgpu, string? EcoTarget, string? Status, GpuBackendKind NewInstall);

    private const string Nvidia = "0000:01:00.0";
    private const string Radeon = "0000:03:00.0";

    private static readonly Row[] Rows =
    [
        new("Intel iGPU only, generic thin-and-light", sb =>
        {
            sb.WriteFakeIntelIgpuDevice();
            sb.WriteFakeNouveauOnDisk();
        }, false, false, null, null, null, GpuBackendKind.Pci),

        new("AMD iGPU only, ASUS APU laptop", sb =>
        {
            sb.WriteFakeAsusPlatform();
            sb.WriteFakeAmdIgpuDevice();
            sb.WriteFakeNouveauOnDisk();
        }, false, false, null, null, null, GpuBackendKind.AsusWmi),

        new("AMD iGPU without boot_vga, ROG Ally class", sb => sb.WriteFakeAmdIgpuPanelOnly(),
            false, false, null, null, null, GpuBackendKind.Pci),

        new("Intel iGPU + NVIDIA, ASUS", sb =>
        {
            sb.WriteFakeAsusPlatform();
            sb.WriteFakeIntelIgpuDevice();
            sb.WriteFakeNvidiaPciDevice();
            Suspended(sb, Nvidia);
        }, true, false, Nvidia, Nvidia, "suspended", GpuBackendKind.Ebpf),

        new("AMD iGPU + NVIDIA, ASUS TUF A15 FA507 class", sb =>
        {
            sb.WriteFakeAsusPlatform();
            sb.WriteFakeAmdIgpuDevice();
            sb.WriteFakeNvidiaPciDevice();
            Suspended(sb, Nvidia);
        }, true, false, Nvidia, Nvidia, "suspended", GpuBackendKind.Ebpf),

        new("AMD iGPU + NVIDIA with boot_vga=1, ASUS G14 hybrid", sb =>
        {
            sb.WriteFakeAsusPlatform();
            sb.WriteFakeHybridBootVgaNvidia();
            Suspended(sb, Nvidia);
        }, true, false, Nvidia, Nvidia, "suspended", GpuBackendKind.Ebpf),

        new("AMD iGPU and NVIDIA both with boot_vga=1, panel on NVIDIA", sb =>
        {
            sb.WriteFakeAsusPlatform();
            sb.WriteFakeAmdIgpuDevice();
            sb.WriteFakeNvidiaOnlyGpu();
        }, true, false, Nvidia, null, "active", GpuBackendKind.Ebpf),

        new("NVIDIA boot_vga=1 without DRM, no panel detected", sb =>
        {
            sb.WriteFakeAsusPlatform();
            sb.WriteFakeNvidiaPciDevice();
            File.WriteAllText(Path.Combine(sb.TempRoot, "sys", "bus", "pci", "devices", Nvidia, "boot_vga"), "1\n");
            sb.WriteFakeAmdIgpuDevice();
            Suspended(sb, Nvidia);
        }, true, false, Nvidia, null, "suspended", GpuBackendKind.Ebpf),

        new("Intel iGPU + NVIDIA, generic", sb =>
        {
            sb.WriteFakeIntelIgpuDevice();
            sb.WriteFakeNvidiaPciDevice();
            Suspended(sb, Nvidia);
        }, true, false, Nvidia, Nvidia, "suspended", GpuBackendKind.Ebpf),

        new("Intel iGPU + NVIDIA, Lenovo without MUX attribute", sb =>
        {
            sb.WriteFakeIntelIgpuDevice();
            sb.WriteFakeNvidiaPciDevice();
            Suspended(sb, Nvidia);
            sb.Wmi.MuxModeSupported = false;
            sb.Wmi.DgpuDisableSupported = false;
        }, true, false, Nvidia, Nvidia, "suspended", GpuBackendKind.Ebpf),

        new("AMD iGPU + AMD dGPU, ASUS G14 GA402R class", sb =>
        {
            sb.WriteFakeAsusPlatform();
            sb.WriteFakeAmdIgpuDevice();
            sb.WriteFakeAmdDgpuDevice();
            Suspended(sb, Radeon);
        }, true, false, Radeon, Radeon, "suspended", GpuBackendKind.Ebpf),

        new("Intel iGPU + AMD dGPU, generic HP OMEN class", sb =>
        {
            sb.WriteFakeIntelIgpuDevice();
            sb.WriteFakeAmdDgpuDevice();
            Suspended(sb, Radeon);
        }, true, false, Radeon, Radeon, "suspended", GpuBackendKind.Ebpf),

        new("AMD iGPU + Intel Arc dGPU", sb =>
        {
            sb.WriteFakeAmdIgpuDevice();
            sb.WriteFakeIntelDisplayDevice();
        }, true, false, null, null, null, GpuBackendKind.Pci),

        new("CPU without iGPU + NVIDIA, ASUS TUF A15 FA506NCR", sb =>
        {
            sb.WriteFakeAsusPlatform();
            sb.WriteFakeNvidiaOnlyGpu();
            sb.Wmi.MuxModeSupported = false;
        }, false, true, Nvidia, null, "active", GpuBackendKind.AsusWmi),

        new("CPU without iGPU + Radeon, ASUS TUF A16 FA617NSR", sb =>
        {
            sb.WriteFakeAsusPlatform();
            sb.WriteFakeAmdOnlyGpu();
            sb.Wmi.MuxModeSupported = false;
        }, false, true, null, null, null, GpuBackendKind.AsusWmi),
    ];

    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- GPU topology table (one row per laptop type) ---");

        foreach (var row in Rows)
            Harness.Scenario("Topology " + row.Laptop, sb =>
            {
                row.Build(sb);
                Harness.AssertEqual(row.SecondGpu, GPUModeControl.HasSecondGpu(), "second GPU");
                Harness.AssertEqual(row.OnlyGpu, DgpuPci.IsOnlyGpu(), "only GPU");
                Harness.AssertEqual(row.Dgpu, DgpuPci.Find()?.bdf, "dGPU");
                Harness.AssertEqual(row.EcoTarget, Block.DgpuPowerMonitor.DiscreteBdf(rescan: true), "Eco filter target");
                Harness.AssertEqual(row.Status, GPUModeControl.DgpuRuntimeStatus(), "dGPU status");
                GpuBackendChoice.ResolveAtStartup(sb.Wmi, () => true);
                Harness.AssertEqual(row.NewInstall, AppConfig.GetGpuBackend(), "new-install backend");
                Harness.AssertEqual(row.NewInstall == GpuBackendKind.Ebpf, sb.BackendPresent(), "backend marker");
            });
    }

    private static void Suspended(Harness.Sandbox sb, string bdf)
    {
        string power = Path.Combine(sb.TempRoot, "sys", "bus", "pci", "devices", bdf, "power");
        Directory.CreateDirectory(power);
        File.WriteAllText(Path.Combine(power, "runtime_status"), "suspended\n");
    }
}
