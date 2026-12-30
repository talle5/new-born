using System.Runtime.InteropServices;
using System.Text;
using NWayland.Protocols.Wayland;

namespace AvaloniaHelloWorld.Wayland;

/// <summary>
/// Generates a real XKB keymap via libxkbcommon.so.0 and writes it into an anonymous memfd
/// so Wayland clients like foot and GTK can decode keyboard events cleanly.
/// </summary>
public static class XkbKeymapProvider
{
    private const uint MfdCloexec = 1;
    private const int O_RDONLY = 0;
    private const int SEEK_SET = 0;
    private const int XkbKeymapFormatTextV1 = 1;

    private static readonly object Sync = new();
    private static bool _initialized;
    private static byte[]? _cachedKeymap;

    /// <summary>
    /// Creates a fresh file descriptor containing the keymap.
    /// Ownership of the returned fd is transferred to NWayland.Server when passed to wl_keyboard.keymap.
    /// </summary>
    public static int CreateKeymapFd(out WlKeyboard.KeymapFormatEnum format, out uint size)
    {
        var keymapBytes = GetCachedKeymap();
        if (keymapBytes != null && keymapBytes.Length > 0)
        {
            var fd = MemfdCreate("avalonia-kiosk-keymap", MfdCloexec);
            if (fd >= 0)
            {
                if (WriteAll(fd, keymapBytes) && Lseek(fd, 0, SEEK_SET) == 0)
                {
                    format = WlKeyboard.KeymapFormatEnum.XkbV1;
                    size = (uint)keymapBytes.Length;
                    return fd;
                }

                Close(fd);
            }
        }

        // Graceful fallback when libxkbcommon or memfd_create is unavailable
        format = WlKeyboard.KeymapFormatEnum.NoKeymap;
        size = 0;
        return Open("/dev/null", O_RDONLY, 0);
    }

    private static byte[]? GetCachedKeymap()
    {
        lock (Sync)
        {
            if (_initialized)
                return _cachedKeymap;

            _initialized = true;
            _cachedKeymap = TryBuildXkbKeymap();
            return _cachedKeymap;
        }
    }

    private static byte[]? TryBuildXkbKeymap()
    {
        IntPtr ctx = IntPtr.Zero;
        IntPtr keymap = IntPtr.Zero;
        IntPtr strPtr = IntPtr.Zero;

        try
        {
            ctx = XkbContextNew(0);
            if (ctx == IntPtr.Zero)
                return null;

            keymap = XkbKeymapNewFromNames(ctx, IntPtr.Zero, 0);
            if (keymap == IntPtr.Zero)
                return null;

            strPtr = XkbKeymapGetAsString(keymap, XkbKeymapFormatTextV1);
            if (strPtr == IntPtr.Zero)
                return null;

            var text = Marshal.PtrToStringUTF8(strPtr);
            if (string.IsNullOrEmpty(text))
                return null;

            var utf8 = Encoding.UTF8.GetBytes(text);
            var nullTerminated = new byte[utf8.Length + 1];
            Buffer.BlockCopy(utf8, 0, nullTerminated, 0, utf8.Length);
            nullTerminated[^1] = 0;
            return nullTerminated;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Console.Error.WriteLine($"libxkbcommon unavailable, falling back to NoKeymap: {ex.Message}");
            return null;
        }
        finally
        {
            if (strPtr != IntPtr.Zero)
                Free(strPtr);
            if (keymap != IntPtr.Zero)
                XkbKeymapUnref(keymap);
            if (ctx != IntPtr.Zero)
                XkbContextUnref(ctx);
        }
    }

    private static unsafe bool WriteAll(int fd, byte[] data)
    {
        fixed (byte* ptr = data)
        {
            int offset = 0;
            while (offset < data.Length)
            {
                nint written = Write(fd, ptr + offset, (nuint)(data.Length - offset));
                if (written <= 0)
                    return false;
                offset += (int)written;
            }
        }
        return true;
    }

    [DllImport("libxkbcommon.so.0", EntryPoint = "xkb_context_new")]
    private static extern IntPtr XkbContextNew(int flags);

    [DllImport("libxkbcommon.so.0", EntryPoint = "xkb_context_unref")]
    private static extern void XkbContextUnref(IntPtr context);

    [DllImport("libxkbcommon.so.0", EntryPoint = "xkb_keymap_new_from_names")]
    private static extern IntPtr XkbKeymapNewFromNames(IntPtr context, IntPtr names, int flags);

    [DllImport("libxkbcommon.so.0", EntryPoint = "xkb_keymap_get_as_string")]
    private static extern IntPtr XkbKeymapGetAsString(IntPtr keymap, int format);

    [DllImport("libxkbcommon.so.0", EntryPoint = "xkb_keymap_unref")]
    private static extern void XkbKeymapUnref(IntPtr keymap);

    [DllImport("libc", EntryPoint = "memfd_create", SetLastError = true)]
    private static extern int MemfdCreate([MarshalAs(UnmanagedType.LPUTF8Str)] string name, uint flags);

    [DllImport("libc", EntryPoint = "write", SetLastError = true)]
    private static extern unsafe nint Write(int fd, byte* buf, nuint count);

    [DllImport("libc", EntryPoint = "lseek", SetLastError = true)]
    private static extern long Lseek(int fd, long offset, int whence);

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, int mode);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int Close(int fd);

    [DllImport("libc", EntryPoint = "free")]
    private static extern void Free(IntPtr ptr);
}
