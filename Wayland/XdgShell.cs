using Avalonia.Threading;
using NWayland;
using NWayland.Protocols.Wayland;
using NWayland.Protocols.XdgShell;

namespace AvaloniaHelloWorld.Wayland;

/// <summary>
/// Tracks xdg_surface configure/ack state, window geometry, and role (toplevel or popup).
/// </summary>
public sealed class XdgSurfaceState
{
    // XDG_TOPLEVEL_STATE_MAXIMIZED = 1, XDG_TOPLEVEL_STATE_ACTIVATED = 4 (uint32 LE)
    private static readonly byte[] MaximizedActivatedStates = [1, 0, 0, 0, 4, 0, 0, 0];

    public XdgSurface.Server Resource { get; }
    public SurfaceState Surface { get; }
    public XdgToplevelState? Toplevel { get; set; }
    public XdgPopupState? Popup { get; set; }

    public int GeometryX { get; private set; }
    public int GeometryY { get; private set; }
    public int GeometryWidth { get; private set; }
    public int GeometryHeight { get; private set; }
    public bool HasGeometry { get; private set; }

    private uint _lastConfigureSerial;
    private bool _configureAcked;
    private bool _initialConfigureSent;

    public XdgSurfaceState(XdgSurface.Server resource, SurfaceState surface)
    {
        Resource = resource;
        Surface = surface;
        Surface.XdgSurface = this;
    }

    public void SetWindowGeometry(int x, int y, int width, int height)
    {
        GeometryX = x;
        GeometryY = y;
        GeometryWidth = width;
        GeometryHeight = height;
        HasGeometry = width > 0 && height > 0;
    }

    public void AckConfigure(uint serial)
    {
        if (serial == _lastConfigureSerial)
            _configureAcked = true;
    }

    public uint SendConfigure(WaylandCompositor compositor)
    {
        var serial = compositor.NextSerial();
        _lastConfigureSerial = serial;
        Resource.Configure(serial);
        return serial;
    }

    public void SendInitialConfigure(WaylandCompositor compositor)
    {
        if (_initialConfigureSent)
            return;
        _initialConfigureSent = true;

        var width = compositor.ViewportWidth;
        var height = compositor.ViewportHeight;
        Toplevel?.SendConfigure(width, height, MaximizedActivatedStates);
        SendConfigure(compositor);
    }

    public void OnSurfaceCommit(WaylandCompositor compositor)
    {
        if (Toplevel != null)
        {
            if (!Toplevel.IsMapped && _configureAcked)
                Toplevel.Map(compositor);

            Toplevel.UpdateTitleIfNeeded(compositor);
        }
        else if (Popup != null)
        {
            if (!Popup.IsMapped && _configureAcked)
                Popup.Map();
        }
    }

    public void Destroy(WaylandCompositor compositor)
    {
        Surface.XdgSurface = null;
        Toplevel?.Unmap(compositor);
        Popup?.Unmap();
    }
}

/// <summary>
/// Tracks an xdg_toplevel window and bridges committed SHM/DMA-BUF frames to its WaylandSurfaceView.
/// </summary>
public sealed class XdgToplevelState
{
    public XdgToplevel.Server Resource { get; }
    public XdgSurfaceState XdgSurface { get; }

    public string Title { get; private set; } = "Wayland App";
    public string AppId { get; private set; } = string.Empty;
    public bool IsMapped { get; private set; }
    private bool _titleDirty;

    private readonly object _frameLock = new();
    private List<ShmFrame> _pendingShmFrames = [];
    private List<ShmFrame> _drainShmFrames = [];
    private bool _hasPendingDmabuf;
    private DmabufFrame _pendingDmabuf;
    private readonly Action _drainOnUiAction;
    private int _uiDrainScheduled;
    public WaylandSurfaceView? View { get; private set; }

    public XdgToplevelState(XdgToplevel.Server resource, XdgSurfaceState xdgSurface)
    {
        Resource = resource;
        XdgSurface = xdgSurface;
        XdgSurface.Toplevel = this;
        _drainOnUiAction = DrainPendingOnUiThread;
    }

    public void SetTitle(string title)
    {
        if (!string.IsNullOrEmpty(title))
        {
            Title = title;
            _titleDirty = true;
        }
    }

    public void SetAppId(string appId) => AppId = appId ?? string.Empty;

    public void SendConfigure(int width, int height, ReadOnlySpan<byte> states)
        => Resource.Configure(width, height, states);

    public void SendClose() => Resource.Close();

    public void AttachView(WaylandSurfaceView view)
    {
        View = view;
        DrainPendingOnUiThread();
    }

    public void DetachView()
    {
        View = null;
        bool hadDmabuf;
        DmabufFrame dmabuf;
        lock (_frameLock)
        {
            for (int i = 0; i < _pendingShmFrames.Count; i++)
                _pendingShmFrames[i].ReturnBuffer();
            _pendingShmFrames.Clear();
            hadDmabuf = _hasPendingDmabuf;
            dmabuf = _pendingDmabuf;
            _hasPendingDmabuf = false;
            _pendingDmabuf = default;
        }
        if (hadDmabuf)
            dmabuf.ClosePlanes();
    }

    public void DeliverShmFrame(in ShmFrame frame)
    {
        bool shouldPost;
        lock (_frameLock)
        {
            bool replaced = false;
            for (int i = 0; i < _pendingShmFrames.Count; i++)
            {
                if (ReferenceEquals(_pendingShmFrames[i].Surface, frame.Surface))
                {
                    _pendingShmFrames[i].ReturnBuffer();
                    _pendingShmFrames[i] = frame;
                    replaced = true;
                    break;
                }
            }
            if (!replaced)
                _pendingShmFrames.Add(frame);

            shouldPost = View != null && Interlocked.Exchange(ref _uiDrainScheduled, 1) == 0;
        }

        if (shouldPost)
            Dispatcher.UIThread.Post(_drainOnUiAction);
    }

    public void DeliverDmabuf(in DmabufFrame frame)
    {
        bool hadDropped = false;
        DmabufFrame dropped = default;
        bool shouldPost;
        lock (_frameLock)
        {
            if (_hasPendingDmabuf)
            {
                hadDropped = true;
                dropped = _pendingDmabuf;
            }
            _pendingDmabuf = frame;
            _hasPendingDmabuf = true;
            shouldPost = View != null && Interlocked.Exchange(ref _uiDrainScheduled, 1) == 0;
        }

        if (hadDropped)
        {
            dropped.Buffer!.Release();
            dropped.Surface!.OnBitmapConsumed();
            dropped.ClosePlanes();
        }

        if (shouldPost)
            Dispatcher.UIThread.Post(_drainOnUiAction);
    }

    private void DrainPendingOnUiThread()
    {
        Volatile.Write(ref _uiDrainScheduled, 0);

        List<ShmFrame> toDeliver;
        bool hasDmabuf;
        DmabufFrame dmabuf;
        lock (_frameLock)
        {
            toDeliver = _pendingShmFrames;
            _pendingShmFrames = _drainShmFrames;
            _drainShmFrames = toDeliver;
            _pendingShmFrames.Clear();

            hasDmabuf = _hasPendingDmabuf;
            dmabuf = _pendingDmabuf;
            _hasPendingDmabuf = false;
            _pendingDmabuf = default;
        }

        var view = View;
        if (toDeliver.Count > 0)
        {
            if (view != null)
            {
                for (int i = 0; i < toDeliver.Count; i++)
                    view.UpdateShmFrame(toDeliver[i]);
            }
            else
            {
                for (int i = 0; i < toDeliver.Count; i++)
                    toDeliver[i].ReturnBuffer();
            }
            toDeliver.Clear();
        }

        if (hasDmabuf)
        {
            if (view != null)
            {
                view.UpdateDmabuf(in dmabuf);
            }
            else
            {
                dmabuf.Buffer.Release();
                dmabuf.ClosePlanes();
            }
        }
    }

    public void NotifyPopupMapped(XdgPopupState popup)
        => Dispatcher.UIThread.Post(() => View?.AddPopup(popup));

    public void NotifyPopupUnmapped(XdgPopupState popup)
        => Dispatcher.UIThread.Post(() => View?.RemovePopup(popup));

    public void Map(WaylandCompositor compositor)
    {
        if (IsMapped)
            return;
        IsMapped = true;
        compositor.RegisterToplevel(this);
        compositor.NotifyToplevelMapped(this);
    }

    public void Unmap(WaylandCompositor compositor)
    {
        if (!IsMapped)
            return;
        IsMapped = false;
        compositor.UnregisterToplevel(this);
        compositor.NotifyToplevelUnmapped(this);
    }

    public void UpdateTitleIfNeeded(WaylandCompositor compositor)
    {
        if (_titleDirty)
        {
            _titleDirty = false;
            compositor.NotifyToplevelTitleChanged(this);
        }
    }

    public void Destroy(WaylandCompositor compositor)
    {
        XdgSurface.Toplevel = null;
        Unmap(compositor);
    }
}

/// <summary>
/// Tracks positioned xdg_popup surfaces (menus, dropdowns, tooltips) attached to a toplevel.
/// </summary>
public sealed class XdgPopupState
{
    public XdgPopup.Server Resource { get; }
    public XdgSurfaceState XdgSurface { get; }
    public XdgSurfaceState Parent { get; }
    public XdgToplevelState? RootToplevel { get; }

    public int X { get; private set; }
    public int Y { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public bool IsMapped { get; private set; }

    public XdgPopupState(
        XdgPopup.Server resource,
        XdgSurfaceState xdgSurface,
        XdgSurfaceState parent,
        XdgToplevelState? rootToplevel,
        int x,
        int y,
        int width,
        int height)
    {
        Resource = resource;
        XdgSurface = xdgSurface;
        Parent = parent;
        RootToplevel = rootToplevel;
        X = x;
        Y = y;
        Width = width;
        Height = height;
        XdgSurface.Popup = this;
    }

    public void UpdateGeometry(int x, int y, int width, int height)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    public void Map()
    {
        if (IsMapped)
            return;
        IsMapped = true;
        RootToplevel?.NotifyPopupMapped(this);
    }

    public void Unmap()
    {
        if (!IsMapped)
            return;
        IsMapped = false;
        RootToplevel?.NotifyPopupUnmapped(this);
    }

    public void SendPopupDone()
    {
        try { Resource.PopupDone(); } catch { }
    }

    public void Destroy()
    {
        XdgSurface.Popup = null;
        Unmap();
    }
}

public sealed class XdgWmBaseListener : XdgWmBase.ServerListener
{
    private readonly ClientState _client;

    public XdgWmBaseListener(ClientState client) => _client = client;

    protected override void GetXdgSurface(
        XdgWmBase.Server resource,
        NewId<XdgSurface.Server, XdgSurface.ServerListener> id,
        WlSurface.Server? surface)
    {
        if (surface == null)
            return;

        var surfaceState = _client.Compositor.GetSurface(surface);
        if (surfaceState == null)
            return;

        var listener = new XdgSurfaceListener(_client);
        var server = id.GetAndConsume(listener);
        var state = new XdgSurfaceState(server, surfaceState);
        listener.Init(state);
        _client.XdgSurfaces[server] = state;
    }

    protected override void CreatePositioner(
        XdgWmBase.Server resource,
        NewId<XdgPositioner.Server, XdgPositioner.ServerListener> id)
    {
        var state = new Xdg.XdgPositionerState();
        var server = id.GetAndConsume(new XdgPositionerListener(_client, state));
        _client.Positioners[server] = state;
    }

    protected override void Pong(XdgWmBase.Server resource, uint serial) { }

    protected override void Destroy(XdgWmBase.Server resource) => resource.Dispose();
}

public sealed class XdgSurfaceListener : XdgSurface.ServerListener
{
    private readonly ClientState _client;
    private XdgSurfaceState _state = null!;

    public XdgSurfaceListener(ClientState client) => _client = client;

    public void Init(XdgSurfaceState state) => _state = state;

    protected override void GetToplevel(
        XdgSurface.Server resource,
        NewId<XdgToplevel.Server, XdgToplevel.ServerListener> id)
    {
        var listener = new XdgToplevelListener(_client.Compositor);
        var server = id.GetAndConsume(listener);
        var state = new XdgToplevelState(server, _state);
        listener.Init(state);
        _state.SendInitialConfigure(_client.Compositor);
    }

    protected override void GetPopup(
        XdgSurface.Server resource,
        NewId<XdgPopup.Server, XdgPopup.ServerListener> id,
        XdgSurface.Server? parent,
        XdgPositioner.Server? positioner)
    {
        var compositor = _client.Compositor;
        XdgSurfaceState? parentState = parent != null ? _client.XdgSurfaces.GetValueOrDefault(parent) : null;
        Xdg.XdgPositionerState? posState = positioner != null ? _client.Positioners.GetValueOrDefault(positioner) : null;

        var (px, py, pw, ph) = posState != null
            ? posState.ComputeRect(compositor.ViewportWidth, compositor.ViewportHeight)
            : (0, 0, 160, 120);

        if (parentState?.Popup != null)
        {
            px += parentState.Popup.X;
            py += parentState.Popup.Y;
        }

        var rootToplevel = parentState?.Toplevel ?? parentState?.Popup?.RootToplevel;

        var listener = new XdgPopupListener(_client);
        var popupServer = id.GetAndConsume(listener);

        if (parentState != null)
        {
            var popupState = new XdgPopupState(popupServer, _state, parentState, rootToplevel, px, py, pw, ph);
            listener.Init(popupState);
        }

        popupServer.Configure(px, py, pw, ph);
        _state.SendConfigure(compositor);
    }

    protected override void SetWindowGeometry(XdgSurface.Server resource, int x, int y, int width, int height)
        => _state.SetWindowGeometry(x, y, width, height);

    protected override void AckConfigure(XdgSurface.Server resource, uint serial)
        => _state.AckConfigure(serial);

    protected override void Destroy(XdgSurface.Server resource)
    {
        _client.XdgSurfaces.Remove(resource);
        _state.Destroy(_client.Compositor);
        resource.Dispose();
    }
}

public sealed class XdgToplevelListener : XdgToplevel.ServerListener
{
    private readonly WaylandCompositor _compositor;
    private XdgToplevelState _state = null!;

    public XdgToplevelListener(WaylandCompositor compositor) => _compositor = compositor;

    public void Init(XdgToplevelState state) => _state = state;

    protected override void SetTitle(XdgToplevel.Server resource, string title) => _state.SetTitle(title);
    protected override void SetAppId(XdgToplevel.Server resource, string appId) => _state.SetAppId(appId);
    protected override void SetParent(XdgToplevel.Server resource, XdgToplevel.Server? parent) { }
    protected override void ShowWindowMenu(XdgToplevel.Server resource, WlSeat.Server? seat, uint serial, int x, int y) { }
    protected override void Move(XdgToplevel.Server resource, WlSeat.Server? seat, uint serial) { }
    protected override void Resize(XdgToplevel.Server resource, WlSeat.Server? seat, uint serial, XdgToplevel.ResizeEdgeEnum edges) { }
    protected override void SetMaxSize(XdgToplevel.Server resource, int width, int height) { }
    protected override void SetMinSize(XdgToplevel.Server resource, int width, int height) { }
    protected override void SetMaximized(XdgToplevel.Server resource) { }
    protected override void UnsetMaximized(XdgToplevel.Server resource) { }
    protected override void SetFullscreen(XdgToplevel.Server resource, WlOutput.Server? output) { }
    protected override void UnsetFullscreen(XdgToplevel.Server resource) { }
    protected override void SetMinimized(XdgToplevel.Server resource) { }

    protected override void Destroy(XdgToplevel.Server resource)
    {
        _state.Destroy(_compositor);
        resource.Dispose();
    }
}

public sealed class XdgPositionerListener : XdgPositioner.ServerListener
{
    private readonly ClientState _client;
    private readonly Xdg.XdgPositionerState _state;

    public XdgPositionerListener(ClientState client, Xdg.XdgPositionerState state)
    {
        _client = client;
        _state = state;
    }

    protected override void SetSize(XdgPositioner.Server resource, int width, int height)
    {
        _state.Width = width;
        _state.Height = height;
    }

    protected override void SetAnchorRect(XdgPositioner.Server resource, int x, int y, int width, int height)
    {
        _state.AnchorX = x;
        _state.AnchorY = y;
        _state.AnchorWidth = width;
        _state.AnchorHeight = height;
    }

    protected override void SetAnchor(XdgPositioner.Server resource, XdgPositioner.AnchorEnum anchor)
        => _state.Anchor = anchor;

    protected override void SetGravity(XdgPositioner.Server resource, XdgPositioner.GravityEnum gravity)
        => _state.Gravity = gravity;

    protected override void SetConstraintAdjustment(XdgPositioner.Server resource, XdgPositioner.ConstraintAdjustmentEnum constraintAdjustment) { }

    protected override void SetOffset(XdgPositioner.Server resource, int x, int y)
    {
        _state.OffsetX = x;
        _state.OffsetY = y;
    }

    protected override void SetReactive(XdgPositioner.Server resource) { }
    protected override void SetParentSize(XdgPositioner.Server resource, int parentWidth, int parentHeight) { }
    protected override void SetParentConfigure(XdgPositioner.Server resource, uint serial) { }

    protected override void Destroy(XdgPositioner.Server resource)
    {
        _client.Positioners.Remove(resource);
        resource.Dispose();
    }
}

public sealed class XdgPopupListener : XdgPopup.ServerListener
{
    private readonly ClientState _client;
    private XdgPopupState? _state;

    public XdgPopupListener(ClientState client) => _client = client;

    public void Init(XdgPopupState state) => _state = state;

    protected override void Grab(XdgPopup.Server resource, WlSeat.Server? seat, uint serial) { }

    protected override void Reposition(XdgPopup.Server resource, XdgPositioner.Server? positioner, uint token)
    {
        if (_state == null)
            return;

        var posState = positioner != null ? _client.Positioners.GetValueOrDefault(positioner) : null;
        if (posState != null)
        {
            var (px, py, pw, ph) = posState.ComputeRect(_client.Compositor.ViewportWidth, _client.Compositor.ViewportHeight);
            _state.UpdateGeometry(px, py, pw, ph);
            resource.Configure(px, py, pw, ph);
        }

        resource.Repositioned(token);
        _state.XdgSurface.SendConfigure(_client.Compositor);
    }

    protected override void Destroy(XdgPopup.Server resource)
    {
        _state?.Destroy();
        resource.Dispose();
    }
}
