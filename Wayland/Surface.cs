using System.Buffers;
using Avalonia;
using NWayland;
using NWayland.Protocols.Wayland;

namespace AvaloniaHelloWorld.Wayland;

/// <summary>
/// Pooled SHM frame snapshot copied from wl_shm mmap memory to avoid per-frame Bitmap heap allocation.
/// </summary>
public readonly struct ShmFrame
{
    public readonly SurfaceState Surface;
    public readonly byte[]? Pixels;
    public readonly int Width;
    public readonly int Height;
    public readonly int RowBytes;
    public readonly bool IsOpaque;

    public ShmFrame(SurfaceState surface, byte[] pixels, int width, int height, int rowBytes, bool isOpaque)
    {
        Surface = surface;
        Pixels = pixels;
        Width = width;
        Height = height;
        RowBytes = rowBytes;
        IsOpaque = isOpaque;
    }

    public void ReturnBuffer()
    {
        if (Pixels != null)
            ArrayPool<byte>.Shared.Return(Pixels);
    }
}

/// <summary>
/// Tracks double-buffered state for a wl_surface.
/// </summary>
public sealed class SurfaceState
{
    public WlSurface.Server Resource { get; }
    public ClientState ClientState { get; }

    private IWaylandBuffer? _pendingBuffer;
    private int _pendingBufferX;
    private int _pendingBufferY;
    private bool _pendingBufferAttached;
    private readonly List<PixelRect> _pendingDamage = new();
    private readonly List<WlCallback.Server> _pendingFrameCallbacks = new();
    private readonly List<WlCallback.Server> _activeFrameCallbacks = new();
    private bool _hasPendingBitmap;

    public IWaylandBuffer? CommittedBuffer { get; private set; }
    public int BufferOffsetX { get; private set; }
    public int BufferOffsetY { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }

    public XdgSurfaceState? XdgSurface { get; set; }
    public SubsurfaceState? Subsurface { get; set; }

    public List<SubsurfaceState> ChildrenAbove { get; } = new();
    public List<SubsurfaceState> ChildrenBelow { get; } = new();

    public SurfaceState(WlSurface.Server resource, ClientState clientState)
    {
        Resource = resource;
        ClientState = clientState;
    }

    public void Attach(IWaylandBuffer? buffer, int x, int y)
    {
        _pendingBuffer = buffer;
        _pendingBufferX = x;
        _pendingBufferY = y;
        _pendingBufferAttached = true;
        buffer?.Reattach();
    }

    public void Damage(int x, int y, int width, int height)
    {
        _pendingDamage.Add(new PixelRect(x, y, width, height));
    }

    public void AddFrameCallback(WlCallback.Server callback)
    {
        _pendingFrameCallbacks.Add(callback);
    }

    public unsafe void Commit(WaylandCompositor compositor)
    {
        if (_pendingBufferAttached)
        {
            var oldBuffer = CommittedBuffer;
            CommittedBuffer = _pendingBuffer;
            BufferOffsetX = _pendingBufferX;
            BufferOffsetY = _pendingBufferY;
            _pendingBufferAttached = false;
            _pendingBuffer = null;

            if (oldBuffer != null && oldBuffer != CommittedBuffer)
                oldBuffer.Release();
        }

        _activeFrameCallbacks.AddRange(_pendingFrameCallbacks);
        _pendingFrameCallbacks.Clear();
        _pendingDamage.Clear();

        bool hasShmFrame = false;
        ShmFrame newShmFrame = default;
        bool hasDmabuf = false;
        DmabufFrame newDmabuf = default;
        if (CommittedBuffer is ShmBufferState shmBuffer)
        {
            Width = shmBuffer.Width;
            Height = shmBuffer.Height;

            var src = shmBuffer.GetData();
            if (src != IntPtr.Zero && shmBuffer.Format is WlShm.FormatEnum.Argb8888 or WlShm.FormatEnum.Xrgb8888)
            {
                var isOpaque = shmBuffer.Format == WlShm.FormatEnum.Xrgb8888;
                int rowBytes = shmBuffer.Width * 4;
                int byteCount = shmBuffer.Height * rowBytes;
                var rented = ArrayPool<byte>.Shared.Rent(byteCount);
                fixed (byte* dstPtr = rented)
                {
                    if (shmBuffer.Stride == rowBytes)
                    {
                        Buffer.MemoryCopy((void*)src, dstPtr, rented.Length, byteCount);
                    }
                    else
                    {
                        byte* s = (byte*)src;
                        byte* d = dstPtr;
                        int copyLen = Math.Min(shmBuffer.Stride, rowBytes);
                        for (int y = 0; y < shmBuffer.Height; y++)
                        {
                            Buffer.MemoryCopy(s, d, rowBytes, copyLen);
                            s += shmBuffer.Stride;
                            d += rowBytes;
                        }
                    }
                }
                newShmFrame = new ShmFrame(this, rented, shmBuffer.Width, shmBuffer.Height, rowBytes, isOpaque);
                hasShmFrame = true;
            }

            shmBuffer.Release();
            CommittedBuffer = null;
        }
        else if (CommittedBuffer is DmabufBufferState dmabufBuffer)
        {
            Width = dmabufBuffer.Width;
            Height = dmabufBuffer.Height;
            hasDmabuf = dmabufBuffer.CreateFrameSnapshot(this, out newDmabuf);
            if (!hasDmabuf)
                dmabufBuffer.Release();
            CommittedBuffer = null;
        }

        XdgSurface?.OnSurfaceCommit(compositor);

        for (int i = 0; i < ChildrenAbove.Count; i++)
        {
            var child = ChildrenAbove[i];
            if (child.IsSync)
                child.ApplyCachedState(compositor);
        }
        for (int i = 0; i < ChildrenBelow.Count; i++)
        {
            var child = ChildrenBelow[i];
            if (child.IsSync)
                child.ApplyCachedState(compositor);
        }

        if (hasDmabuf)
        {
            var toplevel = FindToplevel();
            if (toplevel != null && ReferenceEquals(toplevel.XdgSurface.Surface, this))
            {
                _hasPendingBitmap = true;
                toplevel.DeliverDmabuf(in newDmabuf);
            }
            else
            {
                newDmabuf.Buffer!.Release();
                newDmabuf.ClosePlanes();
                if (_activeFrameCallbacks.Count > 0 && !_hasPendingBitmap)
                    SendPendingFrameCallbacks();
            }
        }
        else if (hasShmFrame)
        {
            var toplevel = FindToplevel();
            if (toplevel != null)
            {
                _hasPendingBitmap = true;
                toplevel.DeliverShmFrame(in newShmFrame);
            }
            else
            {
                newShmFrame.ReturnBuffer();
                if (_activeFrameCallbacks.Count > 0 && !_hasPendingBitmap)
                    SendPendingFrameCallbacks();
            }
        }
        else if (_activeFrameCallbacks.Count > 0 && !_hasPendingBitmap)
        {
            SendPendingFrameCallbacks();
        }
    }

    public XdgToplevelState? FindToplevel()
    {
        if (XdgSurface?.Toplevel != null)
            return XdgSurface.Toplevel;
        if (XdgSurface?.Popup != null)
            return XdgSurface.Popup.RootToplevel;
        return Subsurface?.Parent.FindToplevel();
    }

    public void OnBitmapConsumed()
    {
        _hasPendingBitmap = false;
        if (_activeFrameCallbacks.Count > 0)
            SendPendingFrameCallbacks();
    }

    public void SendPendingFrameCallbacks()
    {
        var timestamp = (uint)(Environment.TickCount64 & 0xFFFFFFFF);
        foreach (var callback in _activeFrameCallbacks)
        {
            try
            {
                callback.Done(timestamp);
                callback.Dispose();
            }
            catch { }
        }
        _activeFrameCallbacks.Clear();
    }

    public void Destroy(WaylandCompositor compositor)
    {
        if (XdgSurface != null)
        {
            XdgSurface.Destroy(compositor);
            XdgSurface = null;
        }

        if (Subsurface != null)
        {
            Subsurface.Destroy();
            Subsurface = null;
        }

        foreach (var cb in _activeFrameCallbacks)
        {
            try { cb.Dispose(); } catch { }
        }
        _activeFrameCallbacks.Clear();

        foreach (var cb in _pendingFrameCallbacks)
        {
            try { cb.Dispose(); } catch { }
        }
        _pendingFrameCallbacks.Clear();

        compositor.UnregisterSurface(Resource);
        ClientState.Surfaces.Remove(this);
    }
}

public sealed class SubsurfaceState
{
    public WlSubsurface.Server Resource { get; private set; } = null!;
    public SurfaceState Surface { get; }
    public SurfaceState Parent { get; }

    public int X { get; private set; }
    public int Y { get; private set; }
    public bool IsSync { get; private set; } = true;

    private int _cachedX;
    private int _cachedY;
    private bool _hasCachedPosition;

    public SubsurfaceState(SurfaceState surface, SurfaceState parent)
    {
        Surface = surface;
        Parent = parent;
        Surface.Subsurface = this;
        parent.ChildrenAbove.Add(this);
    }

    public void Attach(WlSubsurface.Server resource) => Resource = resource;

    public void SetPosition(int x, int y)
    {
        if (IsSync)
        {
            _cachedX = x;
            _cachedY = y;
            _hasCachedPosition = true;
        }
        else
        {
            X = x;
            Y = y;
        }
    }

    public void PlaceAbove(SurfaceState sibling)
    {
        RemoveFromParent();
        var idx = Parent.ChildrenAbove.FindIndex(s => s.Surface == sibling);
        if (idx >= 0)
            Parent.ChildrenAbove.Insert(idx + 1, this);
        else
            Parent.ChildrenAbove.Add(this);
    }

    public void PlaceBelow(SurfaceState sibling)
    {
        RemoveFromParent();
        var idx = Parent.ChildrenBelow.FindIndex(s => s.Surface == sibling);
        if (idx >= 0)
            Parent.ChildrenBelow.Insert(idx, this);
        else
            Parent.ChildrenBelow.Add(this);
    }

    public void SetSync() => IsSync = true;
    public void SetDesync() => IsSync = false;

    public void ApplyCachedState(WaylandCompositor compositor)
    {
        if (_hasCachedPosition)
        {
            X = _cachedX;
            Y = _cachedY;
            _hasCachedPosition = false;
        }

        Surface.Commit(compositor);
    }

    public void Destroy()
    {
        RemoveFromParent();
        Surface.Subsurface = null;
    }

    private void RemoveFromParent()
    {
        Parent.ChildrenAbove.Remove(this);
        Parent.ChildrenBelow.Remove(this);
    }
}

public sealed class RegionState
{
    private readonly List<PixelRect> _rects = new();

    public void Add(int x, int y, int width, int height) => _rects.Add(new PixelRect(x, y, width, height));
    public void Subtract(int x, int y, int width, int height) { }
}

public sealed class CompositorListener : WlCompositor.ServerListener
{
    private readonly ClientState _client;

    public CompositorListener(ClientState client) => _client = client;

    protected override void CreateSurface(
        WlCompositor.Server resource,
        NewId<WlSurface.Server, WlSurface.ServerListener> surface)
    {
        var listener = new SurfaceListener();
        var surfaceServer = surface.GetAndConsume(listener);
        var state = new SurfaceState(surfaceServer, _client);
        listener.Init(state);
        _client.Surfaces.Add(state);
        _client.Compositor.RegisterSurface(surfaceServer, state);
    }

    protected override void CreateRegion(
        WlCompositor.Server resource,
        NewId<WlRegion.Server, WlRegion.ServerListener> region)
    {
        region.GetAndConsume(new RegionListener(new RegionState()));
    }

    protected override void Release(WlCompositor.Server resource) => resource.Dispose();
}

public sealed class SurfaceListener : WlSurface.ServerListener
{
    private SurfaceState _state = null!;

    public void Init(SurfaceState state) => _state = state;

    protected override void Attach(WlSurface.Server resource, WlBuffer.Server? buffer, int x, int y)
    {
        if (buffer != null && _state.ClientState.Buffers.TryGetValue(buffer, out var bufferState))
            _state.Attach(bufferState, x, y);
        else
            _state.Attach(null, x, y);
    }

    protected override void Damage(WlSurface.Server resource, int x, int y, int width, int height)
        => _state.Damage(x, y, width, height);

    protected override void DamageBuffer(WlSurface.Server resource, int x, int y, int width, int height)
        => _state.Damage(x, y, width, height);

    protected override void Frame(WlSurface.Server resource, NewId<WlCallback.Server, WlCallback.ServerListener> callback)
        => _state.AddFrameCallback(callback.GetAndConsume());

    protected override void GetRelease(WlSurface.Server resource, NewId<WlCallback.Server, WlCallback.ServerListener> callback)
    {
        callback.GetAndConsume();
        resource.Dispose();
    }

    protected override void SetOpaqueRegion(WlSurface.Server resource, WlRegion.Server? region) { }
    protected override void SetInputRegion(WlSurface.Server resource, WlRegion.Server? region) { }
    protected override void SetBufferTransform(WlSurface.Server resource, WlOutput.TransformEnum transform) { }
    protected override void SetBufferScale(WlSurface.Server resource, int scale) { }
    protected override void Offset(WlSurface.Server resource, int x, int y) { }

    protected override void Commit(WlSurface.Server resource)
        => _state.Commit(_state.ClientState.Compositor);

    protected override void Destroy(WlSurface.Server resource)
    {
        _state.Destroy(_state.ClientState.Compositor);
        resource.Dispose();
    }
}

public sealed class RegionListener : WlRegion.ServerListener
{
    private readonly RegionState _state;

    public RegionListener(RegionState state) => _state = state;

    protected override void Add(WlRegion.Server resource, int x, int y, int width, int height)
        => _state.Add(x, y, width, height);

    protected override void Subtract(WlRegion.Server resource, int x, int y, int width, int height)
        => _state.Subtract(x, y, width, height);

    protected override void Destroy(WlRegion.Server resource) => resource.Dispose();
}

public sealed class SubcompositorListener : WlSubcompositor.ServerListener
{
    private readonly ClientState _client;

    public SubcompositorListener(ClientState client) => _client = client;

    protected override void GetSubsurface(
        WlSubcompositor.Server resource,
        NewId<WlSubsurface.Server, WlSubsurface.ServerListener> id,
        WlSurface.Server? surface,
        WlSurface.Server? parent)
    {
        if (surface == null || parent == null)
            return;

        var surfaceState = _client.Compositor.GetSurface(surface);
        var parentState = _client.Compositor.GetSurface(parent);
        if (surfaceState == null || parentState == null)
            return;

        var state = new SubsurfaceState(surfaceState, parentState);
        var subsurfaceServer = id.GetAndConsume(new SubsurfaceListener(state, _client.Compositor));
        state.Attach(subsurfaceServer);
    }

    protected override void Destroy(WlSubcompositor.Server resource) => resource.Dispose();
}

public sealed class SubsurfaceListener : WlSubsurface.ServerListener
{
    private readonly SubsurfaceState _state;
    private readonly WaylandCompositor _compositor;

    public SubsurfaceListener(SubsurfaceState state, WaylandCompositor compositor)
    {
        _state = state;
        _compositor = compositor;
    }

    protected override void SetPosition(WlSubsurface.Server resource, int x, int y)
        => _state.SetPosition(x, y);

    protected override void PlaceAbove(WlSubsurface.Server resource, WlSurface.Server? sibling)
    {
        if (sibling == null)
            return;
        var siblingState = _compositor.GetSurface(sibling);
        if (siblingState != null)
            _state.PlaceAbove(siblingState);
    }

    protected override void PlaceBelow(WlSubsurface.Server resource, WlSurface.Server? sibling)
    {
        if (sibling == null)
            return;
        var siblingState = _compositor.GetSurface(sibling);
        if (siblingState != null)
            _state.PlaceBelow(siblingState);
    }

    protected override void SetSync(WlSubsurface.Server resource) => _state.SetSync();
    protected override void SetDesync(WlSubsurface.Server resource) => _state.SetDesync();

    protected override void Destroy(WlSubsurface.Server resource)
    {
        _state.Destroy();
        resource.Dispose();
    }
}
