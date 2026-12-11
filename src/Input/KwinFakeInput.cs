using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace GHelper.Linux.Input;

/// <summary>
/// Types characters through KWin's fake input protocol (org_kde_kwin_fake_input, version 6).
/// It sends keysyms, not key codes: KWin finds the key on the active layout, or maps a
/// spare key to the keysym, so the active layout does not matter.
/// </summary>
internal sealed unsafe class KwinFakeInput : IDisposable
{
    private const string Lib = "libwayland-client.so.0";
    private const uint Version = 6;
    private const uint OpGetRegistry = 1, OpBind = 0, OpAuthenticate = 0, OpKeyboardKeysym = 12;

    // The requests in protocol order, as "name:signature"; a leading digit is the version that added it.
    private static readonly string[] Requests =
    [
        "authenticate:ss", "pointer_motion:ff", "button:uu", "axis:uf", "touch_down:2uff",
        "touch_motion:2uff", "touch_up:2u", "touch_cancel:2", "touch_frame:2",
        "pointer_motion_absolute:3ff", "keyboard_key:4uu", "destroy:5", "keyboard_keysym:6uu",
    ];

    private static readonly IntPtr Interface = BuildInterface();
    private static readonly IntPtr Listener = BuildListener();
    private static readonly IntPtr AppName = Marshal.StringToCoTaskMemUTF8("G-Helper");
    private static readonly IntPtr Reason = Marshal.StringToCoTaskMemUTF8("Speech to text");
    private static bool _absent;

    private IntPtr _display;
    private readonly IntPtr _device;

    private KwinFakeInput(IntPtr display, IntPtr device)
    {
        _display = display;
        _device = device;
    }

    private sealed class Global
    {
        public uint Name, Version;
    }

    /// <summary>Connects to the compositor; null when it is not KWin 6 on Wayland.</summary>
    internal static KwinFakeInput? Open()
    {
        if (_absent || Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") == null)
            return null;
        IntPtr display = IntPtr.Zero;
        try
        {
            display = wl_display_connect(IntPtr.Zero);
            if (display == IntPtr.Zero)
                return null;
            IntPtr registry = Request(display, OpGetRegistry, RegistryInterface(), wl_proxy_get_version(display), 0);
            var global = new Global();
            var handle = GCHandle.Alloc(global);
            IntPtr device;
            try
            {
                wl_proxy_add_listener(registry, Listener, GCHandle.ToIntPtr(handle));
                if (wl_display_roundtrip(display) < 0)
                    return null;
                if (global.Version < Version)
                {
                    _absent = true;
                    return null;
                }
                IntPtr name = ((WlInterface*)Interface)->Name;
                device = Request(registry, OpBind, Interface, Version, global.Name, (ulong)name, Version, 0);
            }
            finally
            {
                // A destroyed proxy gets no more events, so the handle can go.
                wl_proxy_destroy(registry);
                handle.Free();
            }
            Request(device, OpAuthenticate, IntPtr.Zero, Version, (ulong)AppName, (ulong)Reason);
            if (wl_display_roundtrip(display) < 0)
                return null;
            var input = new KwinFakeInput(display, device);
            display = IntPtr.Zero;
            return input;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _absent = true;
            return null;
        }
        finally
        {
            if (display != IntPtr.Zero)
                wl_display_disconnect(display);
        }
    }

    /// <summary>Presses and releases the key of each character, in order.</summary>
    internal void Type(string text)
    {
        foreach (char c in text)
        {
            // Latin-1 keysyms equal the code point; the others are 0x01000000 + the code point.
            uint keysym = c < 0x100 ? c : 0x01000000u | c;
            Request(_device, OpKeyboardKeysym, IntPtr.Zero, Version, keysym, 1);
            Request(_device, OpKeyboardKeysym, IntPtr.Zero, Version, keysym, 0);
            wl_display_flush(_display);
            // Some apps drop keys that come faster than this.
            Thread.Sleep(3);
        }
    }

    /// <summary>Waits until KWin has handled every key sent; false when the connection is lost.</summary>
    internal bool Sync() => wl_display_roundtrip(_display) >= 0;

    public void Dispose()
    {
        if (_display != IntPtr.Zero)
            wl_display_disconnect(_display);
        _display = IntPtr.Zero;
    }

    private static IntPtr Request(IntPtr proxy, uint opcode, IntPtr iface, uint version, params ReadOnlySpan<ulong> args)
    {
        Span<ulong> buf = stackalloc ulong[Math.Max(1, args.Length)];
        args.CopyTo(buf);
        fixed (ulong* p = buf)
            return wl_proxy_marshal_array_flags(proxy, opcode, iface, version, 0, p);
    }

    private static IntPtr RegistryInterface() =>
        NativeLibrary.GetExport(NativeLibrary.Load(Lib), "wl_registry_interface");

    [StructLayout(LayoutKind.Sequential)]
    private struct WlMessage
    {
        public IntPtr Name, Signature, Types;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WlInterface
    {
        public IntPtr Name;
        public int Version, MethodCount;
        public IntPtr Methods;
        public int EventCount;
        public IntPtr Events;
    }

    // The protocol description libwayland needs to send requests; it lives as long as the app.
    private static IntPtr BuildInterface()
    {
        // No request has object arguments, so every type entry is null.
        var types = (IntPtr)NativeMemory.AllocZeroed(4, (nuint)sizeof(IntPtr));
        var methods = (WlMessage*)NativeMemory.Alloc((nuint)Requests.Length, (nuint)sizeof(WlMessage));
        for (int i = 0; i < Requests.Length; i++)
        {
            var parts = Requests[i].Split(':');
            methods[i] = new WlMessage
            {
                Name = Marshal.StringToCoTaskMemUTF8(parts[0]),
                Signature = Marshal.StringToCoTaskMemUTF8(parts[1]),
                Types = types,
            };
        }
        var iface = (WlInterface*)NativeMemory.Alloc((nuint)sizeof(WlInterface));
        *iface = new WlInterface
        {
            Name = Marshal.StringToCoTaskMemUTF8("org_kde_kwin_fake_input"),
            Version = (int)Version,
            MethodCount = Requests.Length,
            Methods = (IntPtr)methods,
        };
        return (IntPtr)iface;
    }

    private static IntPtr BuildListener()
    {
        var listener = (IntPtr*)NativeMemory.Alloc(2, (nuint)sizeof(IntPtr));
        listener[0] = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, IntPtr, uint, void>)&OnGlobal;
        listener[1] = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, void>)&OnGlobalRemove;
        return (IntPtr)listener;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnGlobal(IntPtr data, IntPtr registry, uint name, IntPtr iface, uint version)
    {
        if (Marshal.PtrToStringUTF8(iface) == "org_kde_kwin_fake_input" && GCHandle.FromIntPtr(data).Target is Global g)
        {
            g.Name = name;
            g.Version = version;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnGlobalRemove(IntPtr data, IntPtr registry, uint name) { }

    [DllImport(Lib)] private static extern IntPtr wl_display_connect(IntPtr name);
    [DllImport(Lib)] private static extern void wl_display_disconnect(IntPtr display);
    [DllImport(Lib)] private static extern int wl_display_roundtrip(IntPtr display);
    [DllImport(Lib)] private static extern int wl_display_flush(IntPtr display);
    [DllImport(Lib)] private static extern uint wl_proxy_get_version(IntPtr proxy);
    [DllImport(Lib)] private static extern int wl_proxy_add_listener(IntPtr proxy, IntPtr listener, IntPtr data);
    [DllImport(Lib)] private static extern void wl_proxy_destroy(IntPtr proxy);
    [DllImport(Lib)] private static extern IntPtr wl_proxy_marshal_array_flags(IntPtr proxy, uint opcode, IntPtr iface, uint version, uint flags, ulong* args);
}
