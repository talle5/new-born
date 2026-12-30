using System.Runtime.InteropServices;
using NWayland;
using NWayland.Protocols.Wayland;

namespace AvaloniaHelloWorld.Wayland;

/// <summary>
/// Manages a wl_shm_pool backed by mmap'd shared memory.
/// </summary>
public sealed class ShmPoolState : IDisposable
{
    private const int PROT_READ = 0x01;
    private const int MAP_SHARED = 0x01;
    private const int MREMAP_MAYMOVE = 0x01;

    private IntPtr _data;
    private int _size;
    private int _fd;
    private bool _disposed;

    public ShmPoolState(int fd, int size)
    {
        _fd = fd;
        _size = size;
        _data = Mmap(IntPtr.Zero, (nuint)size, PROT_READ, MAP_SHARED, fd, 0);
        if (_data == new IntPtr(-1))
        {
            var err = Marshal.GetLastPInvokeError();
            Close(_fd);
            _fd = -1;
            throw new InvalidOperationException($"mmap failed: errno {err}");
        }
    }

    public IntPtr Data => _data;
    public int Size => _size;
    public bool IsDisposed => _disposed;

    public void Resize(int newSize)
    {
        if (_disposed || newSize <= _size)
            return;

        var newData = Mremap(_data, (nuint)_size, (nuint)newSize, MREMAP_MAYMOVE);
        if (newData == new IntPtr(-1))
            throw new InvalidOperationException($"mremap failed: errno {Marshal.GetLastPInvokeError()}");

        _data = newData;
        _size = newSize;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_data != IntPtr.Zero && _data != new IntPtr(-1))
        {
            Munmap(_data, (nuint)_size);
            _data = IntPtr.Zero;
        }

        if (_fd >= 0)
        {
            Close(_fd);
            _fd = -1;
        }
    }

    [DllImport("libc", EntryPoint = "mmap", SetLastError = true)]
    private static extern IntPtr Mmap(IntPtr addr, nuint length, int prot, int flags, int fd, long offset);

    [DllImport("libc", EntryPoint = "munmap", SetLastError = true)]
    private static extern int Munmap(IntPtr addr, nuint length);

    [DllImport("libc", EntryPoint = "mremap", SetLastError = true)]
    private static extern IntPtr Mremap(IntPtr oldAddr, nuint oldSize, nuint newSize, int flags);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int Close(int fd);
}

/// <summary>
/// Represents a wl_buffer backed by a region of a wl_shm_pool.
/// </summary>
public sealed class ShmBufferState : IWaylandBuffer
{
    public ShmPoolState Pool { get; }
    public ClientState Client { get; }
    public WlBuffer.Server Resource { get; }
    public int Offset { get; }
    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }
    public WlShm.FormatEnum Format { get; }
    private bool _released;

    public ShmBufferState(
        ShmPoolState pool,
        ClientState client,
        WlBuffer.Server resource,
        int offset,
        int width,
        int height,
        int stride,
        WlShm.FormatEnum format)
    {
        Pool = pool;
        Client = client;
        Resource = resource;
        Offset = offset;
        Width = width;
        Height = height;
        Stride = stride;
        Format = format;
        client.Buffers[resource] = this;
    }

    public IntPtr GetData()
    {
        if (Pool.IsDisposed || Width <= 0 || Height <= 0 || Stride <= 0 || Offset < 0)
            return IntPtr.Zero;

        long end = (long)Offset + (long)Height * Stride;
        if (end > Pool.Size)
            return IntPtr.Zero;

        return Pool.Data + Offset;
    }

    public void Release()
    {
        if (_released)
            return;

        _released = true;
        try { Resource.Release(); } catch { }
    }

    public void Reattach() => _released = false;

    public void Destroy() => Client.Buffers.Remove(Resource);
}

public sealed class ShmListener : WlShm.ServerListener
{
    private readonly ClientState _client;

    public ShmListener(ClientState client) => _client = client;

    protected override void CreatePool(
        WlShm.Server resource,
        NewId<WlShmPool.Server, WlShmPool.ServerListener> id,
        WaylandFd fd,
        int size)
    {
        var poolState = new ShmPoolState(fd.Consume(), size);
        id.GetAndConsume(new ShmPoolListener(poolState, _client));
    }

    protected override void Release(WlShm.Server resource) => resource.Dispose();
}

public sealed class ShmPoolListener : WlShmPool.ServerListener
{
    private readonly ShmPoolState _pool;
    private readonly ClientState _client;

    public ShmPoolListener(ShmPoolState pool, ClientState client)
    {
        _pool = pool;
        _client = client;
    }

    protected override void CreateBuffer(
        WlShmPool.Server resource,
        NewId<WlBuffer.Server, WlBuffer.ServerListener> id,
        int offset,
        int width,
        int height,
        int stride,
        WlShm.FormatEnum format)
    {
        var listener = new BufferListener();
        var bufferServer = id.GetAndConsume(listener);
        var state = new ShmBufferState(_pool, _client, bufferServer, offset, width, height, stride, format);
        listener.Init(state);
    }

    protected override void Resize(WlShmPool.Server resource, int size) => _pool.Resize(size);

    protected override void Destroy(WlShmPool.Server resource)
    {
        _pool.Dispose();
        resource.Dispose();
    }
}

public sealed class BufferListener : WlBuffer.ServerListener
{
    private ShmBufferState _state = null!;

    public void Init(ShmBufferState state) => _state = state;

    protected override void Destroy(WlBuffer.Server resource)
    {
        _state.Destroy();
        resource.Dispose();
    }
}
