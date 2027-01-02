namespace GHelper.Linux.Platform;

public enum CurveOptimizerApplyStatus
{
    Accepted,
    Unsupported,
    InvalidOffset,
    ReadFailed,
    Rejected,
    Busy,
    WriteFailed,
    ReadbackFailed,
    Mismatch
}

public sealed record CurveOptimizerApplyResult(
    CurveOptimizerApplyStatus Status,
    int RequestedOffset,
    int? PreviousOffset = null,
    int? ReadbackOffset = null,
    string? Detail = null)
{
    public bool Accepted => Status == CurveOptimizerApplyStatus.Accepted;
}

/// <summary>Backend contract for an explicitly requested integrated-GPU curve offset.</summary>
public interface IGpuCurveOptimizer
{
    bool IsSupported { get; }
    int MinimumOffset { get; }
    int MaximumOffset { get; }
    CurveOptimizerApplyResult Apply(int offset);
}
