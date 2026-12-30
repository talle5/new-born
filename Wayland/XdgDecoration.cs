using NWayland;
using NWayland.Protocols.XdgDecorationUnstableV1;
using NWayland.Protocols.XdgShell;

namespace AvaloniaHelloWorld.Wayland;

/// <summary>
/// Always negotiates Server-Side Decorations so GTK/Qt/Wayland apps drop redundant titlebars
/// and blend seamlessly into the kiosk/desktop shell.
/// </summary>
public sealed class XdgDecorationManagerListener : ZxdgDecorationManagerV1.ServerListener
{
    protected override void GetToplevelDecoration(
        ZxdgDecorationManagerV1.Server resource,
        NewId<ZxdgToplevelDecorationV1.Server, ZxdgToplevelDecorationV1.ServerListener> id,
        XdgToplevel.Server? toplevel)
    {
        var decoration = id.GetAndConsume(new XdgToplevelDecorationListener());
        decoration.Configure(ZxdgToplevelDecorationV1.ModeEnum.ServerSide);
    }

    protected override void Destroy(ZxdgDecorationManagerV1.Server resource) => resource.Dispose();
}

public sealed class XdgToplevelDecorationListener : ZxdgToplevelDecorationV1.ServerListener
{
    protected override void SetMode(
        ZxdgToplevelDecorationV1.Server resource,
        ZxdgToplevelDecorationV1.ModeEnum mode)
    {
        resource.Configure(ZxdgToplevelDecorationV1.ModeEnum.ServerSide);
    }

    protected override void UnsetMode(ZxdgToplevelDecorationV1.Server resource)
    {
        resource.Configure(ZxdgToplevelDecorationV1.ModeEnum.ServerSide);
    }

    protected override void Destroy(ZxdgToplevelDecorationV1.Server resource) => resource.Dispose();
}
