// Minimal stubs for types the SUT references but the tests do not exercise.
// These let GPUModeControl compile in isolation without dragging Avalonia,
// libusb, SkiaSharp etc. into the test binary.

namespace GHelper.Linux.USB;

/// <summary>
/// Stub for the AURA keyboard colour helper. Counts calls; production
/// code talks to the HID device which is absent in the test environment.
/// </summary>
public static class CustomRgb
{
    public static int Calls;

    public static void ApplyGpuColor() => Calls++;
}

/// <summary>Stub for the AURA lighting. Counts the full reapplies the Z13 keyboard asks for.</summary>
public static class Aura
{
    public static int Reapplied;

    public static void Reapply(string reason) => Reapplied++;
}
