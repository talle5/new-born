using NWayland;
using NWayland.Protocols.Wayland;

namespace AvaloniaHelloWorld.Wayland;

public sealed class SeatListener : WlSeat.ServerListener
{
    private readonly ClientState _client;

    public SeatListener(ClientState client) => _client = client;

    protected override void GetPointer(WlSeat.Server resource, NewId<WlPointer.Server, WlPointer.ServerListener> id)
    {
        var pointer = id.GetAndConsume(new PointerListener());
        _client.PointerResource = pointer;
    }

    protected override void GetKeyboard(WlSeat.Server resource, NewId<WlKeyboard.Server, WlKeyboard.ServerListener> id)
    {
        var keyboard = id.GetAndConsume(new KeyboardListener());
        _client.KeyboardResource = keyboard;

        var fd = XkbKeymapProvider.CreateKeymapFd(out var format, out var size);
        if (fd >= 0)
            keyboard.Keymap(format, fd, size);

        if (_client.SeatVersion >= 4)
            keyboard.RepeatInfo(25, 600);
    }

    protected override void GetTouch(WlSeat.Server resource, NewId<WlTouch.Server, WlTouch.ServerListener> id)
        => id.GetAndConsume();

    protected override void Release(WlSeat.Server resource) => resource.Dispose();
}

public sealed class KeyboardListener : WlKeyboard.ServerListener
{
    protected override void Release(WlKeyboard.Server resource) => resource.Dispose();
}

public sealed class PointerListener : WlPointer.ServerListener
{
    protected override void SetCursor(WlPointer.Server resource, uint serial, WlSurface.Server? surface, int hotspotX, int hotspotY) { }
    protected override void Release(WlPointer.Server resource) => resource.Dispose();
}

public sealed class OutputListener : WlOutput.ServerListener
{
    protected override void Release(WlOutput.Server resource) => resource.Dispose();
}

public enum CompositorCommandKind : byte
{
    NewClientFd,
    KeyboardEnter,
    KeyboardLeave,
    KeyboardKey,
    KeyboardModifiers,
    PointerEnter,
    PointerLeave,
    PointerMotion,
    PointerButton,
    PointerAxis,
    ToplevelConfigure,
    ToplevelClose,
    PopupDismiss,
    TextInputEnter,
    TextInputLeave,
    TextInputCommit,
    BufferRelease,
    SurfaceConsumed,
    DmabufReleaseAndConsume
}

/// <summary>
/// Value-type command posted from UI/accept threads to the Wayland dispatch thread without heap allocation.
/// </summary>
public readonly struct CompositorCommand
{
    private static readonly byte[] MaximizedStates = [1, 0, 0, 0];
    private static readonly byte[] MaximizedActivatedStates = [1, 0, 0, 0, 4, 0, 0, 0];

    public readonly CompositorCommandKind Kind;
    public readonly object? Obj0;
    public readonly object? Obj1;
    public readonly object? Obj2;
    public readonly int Int0;
    public readonly int Int1;
    public readonly int Int2;
    public readonly uint UInt0;
    public readonly uint UInt1;
    public readonly uint UInt2;
    public readonly uint UInt3;
    public readonly double Double0;
    public readonly double Double1;

    private CompositorCommand(
        CompositorCommandKind kind,
        object? obj0 = null,
        object? obj1 = null,
        object? obj2 = null,
        int int0 = 0,
        int int1 = 0,
        int int2 = 0,
        uint uInt0 = 0,
        uint uInt1 = 0,
        uint uInt2 = 0,
        uint uInt3 = 0,
        double double0 = 0,
        double double1 = 0)
    {
        Kind = kind;
        Obj0 = obj0;
        Obj1 = obj1;
        Obj2 = obj2;
        Int0 = int0;
        Int1 = int1;
        Int2 = int2;
        UInt0 = uInt0;
        UInt1 = uInt1;
        UInt2 = uInt2;
        UInt3 = uInt3;
        Double0 = double0;
        Double1 = double1;
    }

    public static CompositorCommand NewClientFd(int fd)
        => new(CompositorCommandKind.NewClientFd, int0: fd);

    public static CompositorCommand KeyboardEnter(WlKeyboard.Server keyboard, WlSurface.Server surface, ClientState client)
        => new(CompositorCommandKind.KeyboardEnter, obj0: keyboard, obj1: surface, obj2: client);

    public static CompositorCommand KeyboardLeave(WlKeyboard.Server keyboard, WlSurface.Server surface)
        => new(CompositorCommandKind.KeyboardLeave, obj0: keyboard, obj1: surface);

    public static CompositorCommand KeyboardKey(WlKeyboard.Server keyboard, uint time, uint key, WlKeyboard.KeyStateEnum state)
        => new(CompositorCommandKind.KeyboardKey, obj0: keyboard, uInt0: time, uInt1: key, uInt2: (uint)state);

    public static CompositorCommand KeyboardModifiers(
        WlKeyboard.Server keyboard,
        uint modsDepressed,
        uint modsLatched,
        uint modsLocked,
        uint group)
        => new(CompositorCommandKind.KeyboardModifiers, obj0: keyboard, uInt0: modsDepressed, uInt1: modsLatched, uInt2: modsLocked, uInt3: group);

    public static CompositorCommand PointerEnter(WlPointer.Server pointer, int seatVersion, WlSurface.Server surface, double x, double y)
        => new(CompositorCommandKind.PointerEnter, obj0: pointer, obj1: surface, int0: seatVersion, double0: x, double1: y);

    public static CompositorCommand PointerLeave(WlPointer.Server pointer, int seatVersion, WlSurface.Server surface)
        => new(CompositorCommandKind.PointerLeave, obj0: pointer, obj1: surface, int0: seatVersion);

    public static CompositorCommand PointerMotion(WlPointer.Server pointer, int seatVersion, uint time, double x, double y)
        => new(CompositorCommandKind.PointerMotion, obj0: pointer, int0: seatVersion, uInt0: time, double0: x, double1: y);

    public static CompositorCommand PointerButton(WlPointer.Server pointer, int seatVersion, uint time, uint button, WlPointer.ButtonStateEnum state)
        => new(CompositorCommandKind.PointerButton, obj0: pointer, int0: seatVersion, uInt0: time, uInt1: button, uInt2: (uint)state);

    public static CompositorCommand PointerAxis(WlPointer.Server pointer, int seatVersion, uint time, WlPointer.AxisEnum axis, double value)
        => new(CompositorCommandKind.PointerAxis, obj0: pointer, int0: seatVersion, uInt0: time, uInt1: (uint)axis, double0: value);

    public static CompositorCommand ToplevelConfigure(XdgToplevelState toplevel, int width, int height, bool activated = true)
        => new(CompositorCommandKind.ToplevelConfigure, obj0: toplevel, int0: width, int1: height, int2: activated ? 1 : 0);

    public static CompositorCommand ToplevelClose(XdgToplevelState toplevel)
        => new(CompositorCommandKind.ToplevelClose, obj0: toplevel);

    public static CompositorCommand PopupDismiss(XdgPopupState popup)
        => new(CompositorCommandKind.PopupDismiss, obj0: popup);

    public static CompositorCommand TextInputEnter(TextInputState textInput, WlSurface.Server surface)
        => new(CompositorCommandKind.TextInputEnter, obj0: textInput, obj1: surface);

    public static CompositorCommand TextInputLeave(TextInputState textInput, WlSurface.Server surface)
        => new(CompositorCommandKind.TextInputLeave, obj0: textInput, obj1: surface);

    public static CompositorCommand TextInputCommit(TextInputState textInput, string text)
        => new(CompositorCommandKind.TextInputCommit, obj0: textInput, obj1: text);

    public static CompositorCommand BufferRelease(IWaylandBuffer buffer)
        => new(CompositorCommandKind.BufferRelease, obj0: buffer);

    public static CompositorCommand SurfaceConsumed(SurfaceState surface)
        => new(CompositorCommandKind.SurfaceConsumed, obj0: surface);

    public static CompositorCommand DmabufReleaseAndConsume(IWaylandBuffer buffer, SurfaceState surface)
        => new(CompositorCommandKind.DmabufReleaseAndConsume, obj0: buffer, obj1: surface);

    public void Deliver(WaylandCompositor compositor)
    {
        switch (Kind)
        {
            case CompositorCommandKind.KeyboardEnter:
            {
                var keyboard = (WlKeyboard.Server)Obj0!;
                var surface = (WlSurface.Server)Obj1!;
                var client = (ClientState)Obj2!;
                keyboard.Enter(compositor.NextSerial(), surface, ReadOnlySpan<byte>.Empty);
                compositor.Clipboard.SendSelectionToClient(client);
                break;
            }
            case CompositorCommandKind.KeyboardLeave:
            {
                var keyboard = (WlKeyboard.Server)Obj0!;
                var surface = (WlSurface.Server)Obj1!;
                try { keyboard.Leave(compositor.NextSerial(), surface); } catch { }
                break;
            }
            case CompositorCommandKind.KeyboardKey:
            {
                var keyboard = (WlKeyboard.Server)Obj0!;
                keyboard.Key(compositor.NextSerial(), UInt0, UInt1, (WlKeyboard.KeyStateEnum)UInt2);
                break;
            }
            case CompositorCommandKind.KeyboardModifiers:
            {
                var keyboard = (WlKeyboard.Server)Obj0!;
                keyboard.Modifiers(compositor.NextSerial(), UInt0, UInt1, UInt2, UInt3);
                break;
            }
            case CompositorCommandKind.PointerEnter:
            {
                var pointer = (WlPointer.Server)Obj0!;
                var surface = (WlSurface.Server)Obj1!;
                pointer.Enter(compositor.NextSerial(), surface, new WlFixed(Double0), new WlFixed(Double1));
                if (Int0 >= 5)
                    pointer.Frame();
                break;
            }
            case CompositorCommandKind.PointerLeave:
            {
                var pointer = (WlPointer.Server)Obj0!;
                var surface = (WlSurface.Server)Obj1!;
                try
                {
                    pointer.Leave(compositor.NextSerial(), surface);
                    if (Int0 >= 5)
                        pointer.Frame();
                }
                catch { }
                break;
            }
            case CompositorCommandKind.PointerMotion:
            {
                var pointer = (WlPointer.Server)Obj0!;
                pointer.Motion(UInt0, new WlFixed(Double0), new WlFixed(Double1));
                if (Int0 >= 5)
                    pointer.Frame();
                break;
            }
            case CompositorCommandKind.PointerButton:
            {
                var pointer = (WlPointer.Server)Obj0!;
                pointer.Button(compositor.NextSerial(), UInt0, UInt1, (WlPointer.ButtonStateEnum)UInt2);
                if (Int0 >= 5)
                    pointer.Frame();
                break;
            }
            case CompositorCommandKind.PointerAxis:
            {
                var pointer = (WlPointer.Server)Obj0!;
                pointer.Axis(UInt0, (WlPointer.AxisEnum)UInt1, new WlFixed(Double0));
                if (Int0 >= 5)
                    pointer.Frame();
                break;
            }
            case CompositorCommandKind.ToplevelConfigure:
            {
                var toplevel = (XdgToplevelState)Obj0!;
                if (!toplevel.IsMapped)
                    break;
                toplevel.SendConfigure(Int0, Int1, Int2 != 0 ? MaximizedActivatedStates : MaximizedStates);
                toplevel.XdgSurface.SendConfigure(compositor);
                break;
            }
            case CompositorCommandKind.ToplevelClose:
                ((XdgToplevelState)Obj0!).SendClose();
                break;
            case CompositorCommandKind.PopupDismiss:
                ((XdgPopupState)Obj0!).SendPopupDone();
                break;
            case CompositorCommandKind.TextInputEnter:
                ((TextInputState)Obj0!).Enter((WlSurface.Server)Obj1!);
                break;
            case CompositorCommandKind.TextInputLeave:
                ((TextInputState)Obj0!).Leave((WlSurface.Server)Obj1!, compositor);
                break;
            case CompositorCommandKind.TextInputCommit:
                ((TextInputState)Obj0!).CommitString((string)Obj1!);
                break;
            case CompositorCommandKind.BufferRelease:
                ((IWaylandBuffer)Obj0!).Release();
                break;
            case CompositorCommandKind.SurfaceConsumed:
                ((SurfaceState)Obj0!).OnBitmapConsumed();
                break;
            case CompositorCommandKind.DmabufReleaseAndConsume:
                ((IWaylandBuffer)Obj0!).Release();
                ((SurfaceState)Obj1!).OnBitmapConsumed();
                break;
        }
    }
}
