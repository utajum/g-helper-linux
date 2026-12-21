using GHelper.Linux.Platform;

namespace GHelper.Linux.Platform.Linux;

/// <summary>RSMU implementation of the optional iGPU curve-offset backend.</summary>
public sealed class RyzenIGpuCurveOptimizer : IGpuCurveOptimizer
{
    private const uint ReturnOk = 0x01;
    private const uint ReturnFailed = 0xFF;
    private const uint ReturnUnknownCommand = 0xFE;
    private const uint ReturnRejected = 0xFD;
    private const uint ReturnBusy = 0xFC;
    private const uint GetGfxMarginCommand = 0x20;
    private const uint SetGfxMarginCommand = 0x1F;
    private readonly Func<bool> _isSupported;
    private readonly Func<uint, uint, (uint status, uint[]? results)> _send;

    public RyzenIGpuCurveOptimizer(
        Func<bool> isSupported,
        Func<uint, uint, (uint status, uint[]? results)> send)
    {
        _isSupported = isSupported;
        _send = send;
    }

    public bool IsSupported => _isSupported();
    public int MinimumOffset => -30;
    public int MaximumOffset => 0;

    internal int? ReadMargin()
    {
        if (!IsSupported) return null;
        var (status, args) = _send(GetGfxMarginCommand, 0);
        if (status != ReturnOk || args is not { Length: > 0 }) return null;
        int value = (short)(args[0] & 0xFFFF);
        return value >= MinimumOffset && value <= MaximumOffset ? value : null;
    }

    public CurveOptimizerApplyResult Apply(int offset)
    {
        if (!IsSupported)
            return Result(CurveOptimizerApplyStatus.Unsupported, offset, "Backend unavailable");
        if (offset < MinimumOffset || offset > MaximumOffset)
            return Result(CurveOptimizerApplyStatus.InvalidOffset, offset, "Offset outside supported range");

        var (readStatus, beforeArgs) = _send(GetGfxMarginCommand, 0);
        if (readStatus != ReturnOk || beforeArgs is not { Length: > 0 })
            return Result(readStatus == ReturnUnknownCommand ? CurveOptimizerApplyStatus.Unsupported : CurveOptimizerApplyStatus.ReadFailed,
                offset, $"Initial read failed (SMU 0x{readStatus:X2})");
        int previous = (short)(beforeArgs[0] & 0xFFFF);

        if (previous < MinimumOffset || previous > MaximumOffset)
            return Result(CurveOptimizerApplyStatus.ReadFailed, offset, "Invalid initial margin");
        uint encoded = unchecked((uint)(ushort)(short)offset);
        var (writeStatus, _) = _send(SetGfxMarginCommand, encoded);
        if (writeStatus != ReturnOk)
        {
            var failure = writeStatus switch
            {
                ReturnUnknownCommand => CurveOptimizerApplyStatus.Unsupported,
                ReturnRejected => CurveOptimizerApplyStatus.Rejected,
                ReturnBusy => CurveOptimizerApplyStatus.Busy,
                _ => CurveOptimizerApplyStatus.WriteFailed
            };
            return Result(failure, offset, $"Write failed (SMU 0x{writeStatus:X2})", previous);
        }

        var (afterStatus, afterArgs) = _send(GetGfxMarginCommand, 0);
        if (afterStatus != ReturnOk || afterArgs is not { Length: > 0 })
            return Result(CurveOptimizerApplyStatus.ReadbackFailed, offset,
                $"Write accepted, readback failed (SMU 0x{afterStatus:X2})", previous);
        int readback = (short)(afterArgs[0] & 0xFFFF);
        return readback == offset
            ? new(CurveOptimizerApplyStatus.Accepted, offset, previous, readback)
            : Result(CurveOptimizerApplyStatus.Mismatch, offset,
                $"Readback was {readback}", previous, readback);
    }

    private static CurveOptimizerApplyResult Result(
        CurveOptimizerApplyStatus status, int requested, string detail,
        int? previous = null, int? readback = null) =>
        new(status, requested, previous, readback, detail);
}
