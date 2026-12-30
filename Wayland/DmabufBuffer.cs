using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NWayland;
using NWayland.Protocols.LinuxDmabufV1;
using NWayland.Protocols.Wayland;

namespace AvaloniaHelloWorld.Wayland;

/// <summary>
/// Common contract for wl_buffer backends (wl_shm and zwp_linux_dmabuf_v1).
/// </summary>
public interface IWaylandBuffer
{
    WlBuffer.Server Resource { get; }
    int Width { get; }
    int Height { get; }
    void Release();
    void Reattach();
    void Destroy();
}

public readonly record struct DmabufPlane(
    int Fd,
    uint PlaneIdx,
    uint Offset,
    uint Stride,
    uint ModifierHi,
    uint ModifierLo);

[InlineArray(4)]
public struct DmabufPlaneArray
{
    private DmabufPlane _element0;
}

/// <summary>
/// Value-type snapshot of a DMA-BUF frame handed to the OpenGL render thread without heap allocation.
/// Owns dup()'d file descriptors that are closed in ClosePlanes() after eglCreateImageKHR imports them.
/// </summary>
public struct DmabufFrame
{
    public SurfaceState Surface;
    public DmabufBufferState Buffer;
    public int Width;
    public int Height;
    public uint DrmFormat;
    public bool YInvert;
    public DmabufPlaneArray Planes;
    public int PlaneCount;

    public void ClosePlanes()
    {
        for (int i = 0; i < PlaneCount; i++)
        {
            var fd = Planes[i].Fd;
            if (fd >= 0)
                DmabufNative.Close(fd);
        }
        PlaneCount = 0;
    }
}

public sealed class DmabufBufferState : IWaylandBuffer
{
    public ClientState Client { get; }
    public WlBuffer.Server Resource { get; }
    public int Width { get; }
    public int Height { get; }
    public uint DrmFormat { get; }
    public ZwpLinuxBufferParamsV1.FlagsEnum Flags { get; }
    public DmabufPlaneArray Planes { get; }
    public int PlaneCount { get; }

    private bool _released;
    private bool _destroyed;

    public DmabufBufferState(
        ClientState client,
        WlBuffer.Server resource,
        int width,
        int height,
        uint drmFormat,
        ZwpLinuxBufferParamsV1.FlagsEnum flags,
        DmabufPlaneArray planes,
        int planeCount)
    {
        Client = client;
        Resource = resource;
        Width = width;
        Height = height;
        DrmFormat = drmFormat;
        Flags = flags;
        Planes = planes;
        PlaneCount = planeCount;
        client.Buffers[resource] = this;
    }

    public bool CreateFrameSnapshot(SurfaceState surface, out DmabufFrame frame)
    {
        frame = default;
        if (_destroyed || PlaneCount == 0)
            return false;

        DmabufPlaneArray duped = default;
        for (int i = 0; i < PlaneCount; i++)
        {
            var src = Planes[i];
            var dupFd = DmabufNative.Dup(src.Fd);
            if (dupFd < 0)
            {
                for (int j = 0; j < i; j++)
                    DmabufNative.Close(duped[j].Fd);
                return false;
            }

            duped[i] = src with { Fd = dupFd };
        }

        frame = new DmabufFrame
        {
            Surface = surface,
            Buffer = this,
            Width = Width,
            Height = Height,
            DrmFormat = DrmFormat,
            YInvert = Flags.HasFlag(ZwpLinuxBufferParamsV1.FlagsEnum.YInvert),
            Planes = duped,
            PlaneCount = PlaneCount
        };
        return true;
    }

    public void Release()
    {
        if (_released || _destroyed)
            return;
        _released = true;
        try { Resource.Release(); } catch { }
    }

    public void Reattach() => _released = false;

    public void Destroy()
    {
        if (_destroyed)
            return;
        _destroyed = true;
        Client.Buffers.Remove(Resource);
        for (int i = 0; i < PlaneCount; i++)
        {
            var fd = Planes[i].Fd;
            if (fd >= 0)
                DmabufNative.Close(fd);
        }
    }
}

public static class DmabufFormats
{
    public const uint DrmFormatArgb8888 = 0x34325241u; // 'AR24'
    public const uint DrmFormatXrgb8888 = 0x34325258u; // 'XR24'
    public const ulong DrmFormatModLinear = 0UL;
    public const ulong DrmFormatModInvalid = 0x00ffffffffffffffUL;
}

internal static class DmabufNative
{
    [DllImport("libc", EntryPoint = "dup", SetLastError = true)]
    internal static extern int Dup(int oldfd);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    internal static extern int Close(int fd);
}

public sealed class LinuxDmabufListener : ZwpLinuxDmabufV1.ServerListener
{
    private readonly ClientState _client;

    public LinuxDmabufListener(ClientState client) => _client = client;

    protected override void CreateParams(
        ZwpLinuxDmabufV1.Server resource,
        NewId<ZwpLinuxBufferParamsV1.Server, ZwpLinuxBufferParamsV1.ServerListener> paramsId)
    {
        paramsId.GetAndConsume(new LinuxBufferParamsListener(_client));
    }

    protected override void GetDefaultFeedback(
        ZwpLinuxDmabufV1.Server resource,
        NewId<ZwpLinuxDmabufFeedbackV1.Server, ZwpLinuxDmabufFeedbackV1.ServerListener> id)
    {
        var feedback = id.GetAndConsume(new LinuxDmabufFeedbackListener());
        feedback.Done();
    }

    protected override void GetSurfaceFeedback(
        ZwpLinuxDmabufV1.Server resource,
        NewId<ZwpLinuxDmabufFeedbackV1.Server, ZwpLinuxDmabufFeedbackV1.ServerListener> id,
        WlSurface.Server? surface)
    {
        var feedback = id.GetAndConsume(new LinuxDmabufFeedbackListener());
        feedback.Done();
    }

    protected override void Destroy(ZwpLinuxDmabufV1.Server resource) => resource.Dispose();
}

public sealed class LinuxDmabufFeedbackListener : ZwpLinuxDmabufFeedbackV1.ServerListener
{
    protected override void Destroy(ZwpLinuxDmabufFeedbackV1.Server resource) => resource.Dispose();
}

public sealed class LinuxBufferParamsListener : ZwpLinuxBufferParamsV1.ServerListener
{
    private readonly ClientState _client;
    private readonly List<DmabufPlane> _planes = [];
    private bool _used;

    public LinuxBufferParamsListener(ClientState client) => _client = client;

    protected override void Add(
        ZwpLinuxBufferParamsV1.Server resource,
        WaylandFd fd,
        uint planeIdx,
        uint offset,
        uint stride,
        uint modifierHi,
        uint modifierLo)
    {
        var rawFd = fd.Consume();
        if (_used || planeIdx >= 4)
        {
            DmabufNative.Close(rawFd);
            return;
        }

        _planes.RemoveAll(p => p.PlaneIdx == planeIdx);
        _planes.Add(new DmabufPlane(rawFd, planeIdx, offset, stride, modifierHi, modifierLo));
    }

    protected override void Create(
        ZwpLinuxBufferParamsV1.Server resource,
        int width,
        int height,
        uint format,
        ZwpLinuxBufferParamsV1.FlagsEnum flags)
    {
        if (_used || width <= 0 || height <= 0 || _planes.Count == 0 ||
            format is not (DmabufFormats.DrmFormatArgb8888 or DmabufFormats.DrmFormatXrgb8888))
        {
            CloseUnusedPlanes();
            resource.Failed();
            return;
        }

        _used = true;
        _planes.Sort(static (a, b) => a.PlaneIdx.CompareTo(b.PlaneIdx));
        DmabufPlaneArray ordered = default;
        int count = _planes.Count;
        for (int i = 0; i < count; i++)
            ordered[i] = _planes[i];
        _planes.Clear();

        var bufferListener = new DmabufBufferListener();
        var bufferResource = resource.Created(bufferListener);
        var state = new DmabufBufferState(_client, bufferResource, width, height, format, flags, ordered, count);
        bufferListener.Init(state);
    }

    protected override void CreateImmed(
        ZwpLinuxBufferParamsV1.Server resource,
        NewId<WlBuffer.Server, WlBuffer.ServerListener> bufferId,
        int width,
        int height,
        uint format,
        ZwpLinuxBufferParamsV1.FlagsEnum flags)
    {
        _used = true;
        _planes.Sort(static (a, b) => a.PlaneIdx.CompareTo(b.PlaneIdx));
        DmabufPlaneArray ordered = default;
        int count = _planes.Count;
        for (int i = 0; i < count; i++)
            ordered[i] = _planes[i];
        _planes.Clear();

        var bufferListener = new DmabufBufferListener();
        var bufferResource = bufferId.GetAndConsume(bufferListener);
        var state = new DmabufBufferState(_client, bufferResource, width, height, format, flags, ordered, count);
        bufferListener.Init(state);
    }

    protected override void Destroy(ZwpLinuxBufferParamsV1.Server resource)
    {
        CloseUnusedPlanes();
        resource.Dispose();
    }

    private void CloseUnusedPlanes()
    {
        foreach (var plane in _planes)
        {
            if (plane.Fd >= 0)
                DmabufNative.Close(plane.Fd);
        }
        _planes.Clear();
    }
}

public sealed class DmabufBufferListener : WlBuffer.ServerListener
{
    private DmabufBufferState _state = null!;

    public void Init(DmabufBufferState state) => _state = state;

    protected override void Destroy(WlBuffer.Server resource)
    {
        _state.Destroy();
        resource.Dispose();
    }
}
