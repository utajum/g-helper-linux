namespace GHelper.Linux.Speech;

/// <summary>
/// Lines between the app and "ghelper --asr-worker", one per message.
/// App to worker: <see cref="Start"/>, <see cref="Stop"/>, <see cref="Quit"/>.
/// Worker to app: a <see cref="Kind"/> name, a space and the text.
/// </summary>
internal static class AsrProtocol
{
    internal const string Start = "start";
    internal const string Stop = "stop";
    internal const string Quit = "quit";

    /// <summary>Ready: model loaded. Partial: open phrase so far. Final: finished
    /// phrase. Done: the stopped session sent its last phrase. Error: why it failed.</summary>
    internal enum Kind { Ready, Partial, Final, Done, Error }

    internal static string Encode(Kind kind, string text = "")
    {
        string name = kind.ToString().ToLowerInvariant();
        return text.Length == 0 ? name : name + " " + text.ReplaceLineEndings(" ");
    }

    internal static bool TryDecode(string line, out Kind kind, out string text)
    {
        int space = line.IndexOf(' ');
        text = space < 0 ? "" : line[(space + 1)..];
        return Enum.TryParse(space < 0 ? line : line[..space], ignoreCase: true, out kind);
    }
}
