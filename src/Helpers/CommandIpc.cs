using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace GHelper.Linux.Helpers;

/// <summary>
/// Command channel between ghelper invocations, over a unix socket in
/// XDG_RUNTIME_DIR (user-private, cleaned by logind). A single line ("show",
/// "toggle-osk") gets no answer. A command-line call ("cli", one argument per
/// line, an empty line) gets the exit code, a line break and the text back.
/// Only processes of the same user may connect. No daemon, no bus: the socket
/// lives and dies with the app process.
/// </summary>
public static class CommandIpc
{
    private const int MaxRequest = 16 * 1024;

    [DllImport("libc")]
    private static extern uint geteuid();

    private static Socket? _server;
    internal static bool ControlServer { get; set; }
    internal static Func<int,string,string>? ForwardCurve { get; set; }
    internal static Action<int>? ForwardThermal { get; set; }
    internal static string ControlPath => Path.Combine($"/run/user/{geteuid()}", "ghelper-control.sock");
    private static string SocketPath => ControlServer ? ControlPath :
        Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? "/tmp",
            "ghelper.sock");

    /// <summary>Send one command to a running instance. False when none is
    /// listening (caller then proceeds with a normal startup).</summary>
    public static bool TrySend(string command)
    {
        try
        {
            using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            client.Connect(new UnixDomainSocketEndPoint(SocketPath));
            client.Send(Encoding.UTF8.GetBytes(command + "\n"));
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>True when a running instance accepts connections.</summary>
    public static bool IsListening()
    {
        try
        {
            using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            client.Connect(new UnixDomainSocketEndPoint(SocketPath));
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Send a call and wait for the reply. Null when no instance listens, or
    /// it closed the connection without an answer (an older version that does
    /// not know the call). Check the arguments with <see cref="EncodeCall"/>.
    /// </summary>
    public static (int Exit, string Text)? Call(IReadOnlyList<string> args, TimeSpan timeout, string? path = null)
    {
        string payload = EncodeCall(args) ?? throw new ArgumentException("argument cannot be sent", nameof(args));
        try
        {
            using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            client.Connect(new UnixDomainSocketEndPoint(path ?? SocketPath));
            // With no XDG_RUNTIME_DIR the socket is in /tmp: talk only to our own app.
            if (!SameUser(client))
                return null;
            client.ReceiveTimeout = (int)timeout.TotalMilliseconds;
            client.Send(Encoding.UTF8.GetBytes(payload));
            client.Shutdown(SocketShutdown.Send);
            return DecodeReply(ReadAll(client, int.MaxValue));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Start the accept loop. Called once after the single-instance
    /// lock is held, so a leftover socket file is always stale. A single line
    /// goes to <paramref name="onCommand"/>; the arguments of a call go to
    /// <paramref name="onCall"/> on their own thread, and its result is the reply.</summary>
    public static void StartServer(Action<string> onCommand, Func<IReadOnlyList<string>, (int Exit, string Text)> onCall)
    {
        try
        {
            if (File.Exists(SocketPath))
                File.Delete(SocketPath);

            _server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _server.Bind(new UnixDomainSocketEndPoint(SocketPath));
            _server.Listen(4);
        }
        catch (Exception ex)
        {
            Logger.WriteLine($"CommandIpc: bind failed: {ex.Message}");
            _server = null;
            return;
        }

        var thread = new Thread(() =>
        {
            while (_server is { } server)
            {
                Socket conn;
                try
                {
                    conn = server.Accept();
                }
                catch (Exception ex)
                {
                    if (_server == null)
                        return; // Stop() closed the socket
                    Logger.WriteLine($"CommandIpc: accept failed: {ex.Message}");
                    return;
                }
                if (!SameUser(conn))
                {
                    Logger.WriteLine("CommandIpc: refused a connection from another user");
                    conn.Dispose();
                    continue;
                }
                // A call can take a minute (GPU switch): do not hold the accept loop.
                Task.Run(() => Serve(conn, onCommand, onCall));
            }
        })
        { IsBackground = true, Name = "ghelper-ipc" };
        thread.Start();
    }

    private static void Serve(Socket conn, Action<string> onCommand, Func<IReadOnlyList<string>, (int Exit, string Text)> onCall)
    {
        using (conn)
        {
            try
            {
                conn.ReceiveTimeout = 5000;
                string request = ReadRequest(conn);
                if (DecodeCall(request) is { } args)
                {
                    Logger.WriteLine($"CommandIpc: received call '{string.Join(" ", args)}'");
                    var (exit, text) = onCall(args);
                    conn.Send(Encoding.UTF8.GetBytes(EncodeReply(exit, text)));
                    return;
                }
                string line = request.Split('\n')[0].Trim();
                if (line.Length == 0)
                    return;
                Logger.WriteLine($"CommandIpc: received '{line}'");
                onCommand(line);
            }
            catch (Exception ex)
            {
                Logger.WriteLine($"CommandIpc: command failed: {ex.Message}");
            }
        }
    }

    // A single line ends at its line break; a call at its empty line.
    private static string ReadRequest(Socket conn)
    {
        var bytes = new List<byte>();
        var buf = new byte[1024];
        while (bytes.Count < MaxRequest)
        {
            int n = conn.Receive(buf);
            if (n <= 0)
                break;
            bytes.AddRange(buf.AsSpan(0, n));
            if (IsComplete(bytes))
                break;
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private static string ReadAll(Socket conn, int max)
    {
        using var ms = new MemoryStream();
        var buf = new byte[4096];
        int n;
        while (ms.Length < max && (n = conn.Receive(buf)) > 0)
            ms.Write(buf, 0, n);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private const string CallLine = "cli\n";

    /// <summary>A call on the wire, or null when an argument is empty or holds a line break.</summary>
    public static string? EncodeCall(IReadOnlyList<string> args)
    {
        if (args.Any(a => a.Length == 0 || a.Contains('\n') || a.Contains('\r')))
            return null;
        return CallLine + string.Concat(args.Select(a => a + "\n")) + "\n";
    }

    /// <summary>The arguments of a call, or null when the request is a single line.</summary>
    internal static IReadOnlyList<string>? DecodeCall(string request)
    {
        if (!request.StartsWith(CallLine, StringComparison.Ordinal))
            return null;
        var args = new List<string>();
        foreach (var line in request[CallLine.Length..].Split('\n'))
        {
            if (line.Length == 0)
                break;
            args.Add(line);
        }
        return args;
    }

    // A single line ends at its line break; a call at its empty line.
    internal static bool IsComplete(IReadOnlyList<byte> bytes)
    {
        bool call = bytes.Count >= CallLine.Length && Encoding.ASCII.GetString(bytes.Take(CallLine.Length).ToArray()) == CallLine;
        return call ? bytes.Count > CallLine.Length && bytes[^1] == '\n' && bytes[^2] == '\n' : bytes.Contains((byte)'\n');
    }

    internal static string EncodeReply(int exit, string text) =>
        exit.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n" + text;

    /// <summary>The exit code and text of a reply; null without an exit code.</summary>
    internal static (int Exit, string Text)? DecodeReply(string reply)
    {
        int nl = reply.IndexOf('\n');
        if (!int.TryParse(nl < 0 ? reply : reply[..nl], System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out int exit))
            return null;
        return (exit, nl < 0 ? "" : reply[(nl + 1)..]);
    }

    // SO_PEERCRED: struct ucred { pid_t pid; uid_t uid; gid_t gid; }. Works on both ends.
    private static bool SameUser(Socket conn)
    {
        try
        {
            var cred = new byte[12];
            conn.GetRawSocketOption(1 /* SOL_SOCKET */, 17 /* SO_PEERCRED */, cred);
            return BitConverter.ToUInt32(cred, 4) == geteuid();
        }
        catch
        {
            return false;
        }
    }

    public static void Stop()
    {
        var server = _server;
        _server = null;
        try
        {
            server?.Close();
            if (File.Exists(SocketPath))
                File.Delete(SocketPath);
        }
        catch { }
    }
}
