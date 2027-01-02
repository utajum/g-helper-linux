namespace GHelper.Linux.Cli;

// The test runner exercises local sysfs paths and never starts the control service.
internal static class ControlHost
{
    internal static bool Client => false;

    internal static string Require(params string[] args) =>
        throw new InvalidOperationException("The control service is unavailable in the test runner.");
}
