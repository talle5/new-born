using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using Avalonia.Threading;
using NWayland.Protocols.LinuxDmabufV1;
using NWayland.Protocols.TextInputUnstableV3;
using NWayland.Protocols.Wayland;
using NWayland.Protocols.XdgDecorationUnstableV1;
using NWayland.Protocols.XdgShell;
using NWayland.Server;

namespace AvaloniaHelloWorld.Wayland;

/// <summary>
/// Single-process managed Wayland compositor built on NWayland.Server.
/// Does not touch DRM/KMS directly — Avalonia owns rendering and hardware input.
/// </summary>
public sealed class WaylandCompositor : IDisposable
{
    private readonly WaylandServer _server;
    private readonly bool _enableDmabuf;
    private readonly Dictionary<WaylandClient, ClientState> _clientStates = new();
    private readonly Dictionary<WlSurface.Server, SurfaceState> _surfaces = new();
    private readonly List<XdgToplevelState> _toplevels = new();
    private readonly ConcurrentQueue<CompositorCommand> _commandQueue = new();
    private int _wakeSignaled;

    private Socket? _listenSocket;
    private Thread? _eventThread;
    private Thread? _acceptThread;
    private uint _serial;
    private volatile bool _disposed;
    private volatile int _viewportWidth = 1024;
    private volatile int _viewportHeight = 600;

    public WaylandServer Server => _server;
    public ClipboardManager Clipboard { get; } = new();
    public string SocketName { get; }
    public string SocketPath { get; }
    public int ViewportWidth => _viewportWidth;
    public int ViewportHeight => _viewportHeight;

    public event Action<XdgToplevelState>? ToplevelMapped;
    public event Action<XdgToplevelState>? ToplevelUnmapped;
    public event Action<XdgToplevelState>? ToplevelTitleChanged;
    public event Action<bool>? TextInputActiveChanged;

    public WaylandCompositor(string? preferredSocketName = null, bool enableDmabuf = false)
    {
        _enableDmabuf = enableDmabuf;
        _server = new WaylandServer(new WaylandServerOptions
        {
            DisposedServerProxyCallIsNoOp = true
        });

        var runtimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (string.IsNullOrWhiteSpace(runtimeDir))
            runtimeDir = $"/tmp/runtime-{Environment.UserName}";

        Directory.CreateDirectory(runtimeDir);

        (SocketName, SocketPath) = ChooseSocket(runtimeDir, preferredSocketName ?? "wayland-kiosk-0");
    }

    private static (string Name, string Path) ChooseSocket(string runtimeDir, string preferredName)
    {
        var preferredPath = Path.Combine(runtimeDir, preferredName);
        if (!File.Exists(preferredPath))
            return (preferredName, preferredPath);

        if (!IsSocketActive(preferredPath))
        {
            try
            {
                File.Delete(preferredPath);
                return (preferredName, preferredPath);
            }
            catch
            {
                // Fall back to PID-scoped socket name
            }
        }

        var fallbackName = $"wayland-kiosk-{Environment.ProcessId}";
        var fallbackPath = Path.Combine(runtimeDir, fallbackName);
        if (File.Exists(fallbackPath))
        {
            try { File.Delete(fallbackPath); } catch { }
        }
        return (fallbackName, fallbackPath);
    }

    private static bool IsSocketActive(string socketPath)
    {
        try
        {
            using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            probe.Connect(new UnixDomainSocketEndPoint(socketPath));
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void UpdateViewport(int width, int height)
    {
        if (width > 0)
            _viewportWidth = width;
        if (height > 0)
            _viewportHeight = height;
    }

    public void Start()
    {
        _listenSocket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _listenSocket.Bind(new UnixDomainSocketEndPoint(SocketPath));
        _listenSocket.Listen(16);
        _listenSocket.Blocking = true;

        _eventThread = new Thread(RunLoop) { Name = "WaylandCompositor", IsBackground = true };
        _eventThread.Start();

        _acceptThread = new Thread(AcceptLoop) { Name = "WaylandAccept", IsBackground = true };
        _acceptThread.Start();

        Console.WriteLine($"[WaylandCompositor] Listening on {SocketPath} (WAYLAND_DISPLAY={SocketName})");
    }

    public Process? LaunchApp(string fileName, string? arguments = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments ?? string.Empty,
            UseShellExecute = false
        };

        psi.Environment["WAYLAND_DISPLAY"] = SocketName;
        psi.Environment["GDK_BACKEND"] = "wayland";
        psi.Environment["QT_QPA_PLATFORM"] = "wayland";
        psi.Environment["SDL_VIDEODRIVER"] = "wayland";
        psi.Environment.Remove("DISPLAY");

        if (!_enableDmabuf)
        {
            // Nested SHM mode: force GTK4/Qt/WebKit to render via wl_shm instead of Vulkan/EGL dmabuf
            psi.Environment["GSK_RENDERER"] = "cairo";
            psi.Environment["QT_QUICK_BACKEND"] = "software";
            psi.Environment["WEBKIT_DISABLE_DMABUF_RENDERER"] = "1";
        }

        try
        {
            return Process.Start(psi);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[WaylandCompositor] Failed to launch '{fileName}': {ex.Message}");
            return null;
        }
    }

    private void AcceptLoop()
    {
        while (!_disposed)
        {
            try
            {
                var clientSocket = _listenSocket!.Accept();
                int fd = (int)clientSocket.SafeHandle.DangerousGetHandle();
                clientSocket.SafeHandle.SetHandleAsInvalid();
                PostCommand(CompositorCommand.NewClientFd(fd));
            }
            catch (SocketException) when (_disposed)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!_disposed)
                    Console.Error.WriteLine($"[WaylandCompositor] Accept error: {ex.Message}");
            }
        }
    }

    private void RunLoop()
    {
        while (!_disposed)
        {
            try
            {
                WaylandServerEvent evt;
                try
                {
                    evt = _server.NextEvent();
                }
                catch (ObjectDisposedException) when (_disposed)
                {
                    break;
                }

                HandleEvent(evt);
            }
            catch (ObjectDisposedException)
            {
                // Client resource disposed during dispatch — keep running
            }
            catch (Exception ex)
            {
                if (!_disposed)
                    Console.Error.WriteLine($"[WaylandCompositor] Event loop error: {ex.Message}");
            }
        }
    }

    private void HandleEvent(WaylandServerEvent evt)
    {
        switch (evt)
        {
            case WaylandCustomEvent custom:
                HandleCustomEvent(custom);
                break;

            case WaylandClientDisconnectEvent disconnect:
                HandleClientDisconnect(disconnect);
                break;

            case WaylandServerSyncEvent sync:
                sync.Complete(NextSerial());
                break;

            case WaylandServerRegistryBindEvent bind:
                HandleRegistryBind(bind);
                break;

            case WaylandServerRequestEvent request:
                try
                {
                    request.Dispatch();
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[WaylandCompositor] Request error: {ex.Message}");
                }
                finally
                {
                    request.Dispose();
                }
                break;
        }
    }

    private void SetupClientGlobals(WaylandClient client)
    {
        var state = new ClientState(this, client);
        _clientStates[client] = state;

        client.AddGlobal("wl_compositor", 6);
        client.AddGlobal("wl_subcompositor", 1);
        client.AddGlobal("wl_shm", 1);
        client.AddGlobal("wl_output", 2);
        client.AddGlobal("wl_seat", 5);
        client.AddGlobal("wl_data_device_manager", 3);
        client.AddGlobal("xdg_wm_base", 2);
        client.AddGlobal("zxdg_decoration_manager_v1", 1);
        if (_enableDmabuf)
            client.AddGlobal("zwp_linux_dmabuf_v1", 3);
        client.AddGlobal("zwp_text_input_manager_v3", 1);
    }

    private void HandleRegistryBind(WaylandServerRegistryBindEvent bind)
    {
        if (bind.Client == null || !_clientStates.TryGetValue(bind.Client, out var state))
            return;

        switch (bind.Global.Interface)
        {
            case "wl_compositor":
                bind.Accept<WlCompositor.Server>(state.CompositorListener);
                break;
            case "wl_subcompositor":
                bind.Accept<WlSubcompositor.Server>(state.SubcompositorListener);
                break;
            case "wl_shm":
                var shm = bind.Accept<WlShm.Server>(state.ShmListener);
                shm.Format(WlShm.FormatEnum.Argb8888);
                shm.Format(WlShm.FormatEnum.Xrgb8888);
                break;
            case "wl_output":
                var output = bind.Accept<WlOutput.Server>(state.OutputListener);
                output.Geometry(
                    0, 0,
                    320, 180,
                    WlOutput.SubpixelEnum.Unknown,
                    "AvaloniaKiosk",
                    "Virtual",
                    WlOutput.TransformEnum.Normal);
                output.Mode(WlOutput.ModeEnum.Current, _viewportWidth, _viewportHeight, 60000);
                if (bind.RequestedVersion >= 2)
                {
                    output.Scale(1);
                    output.Done();
                }
                break;
            case "wl_seat":
                state.SeatVersion = (int)bind.RequestedVersion;
                var seat = bind.Accept<WlSeat.Server>(state.SeatListener);
                state.SeatResource = seat;
                seat.Capabilities(WlSeat.CapabilityEnum.Pointer | WlSeat.CapabilityEnum.Keyboard);
                if (bind.RequestedVersion >= 2)
                    seat.Name("seat0");
                break;
            case "wl_data_device_manager":
                bind.Accept<WlDataDeviceManager.Server>(state.DataDeviceManagerListener);
                break;
            case "xdg_wm_base":
                bind.Accept<XdgWmBase.Server>(state.XdgWmBaseListener);
                break;
            case "zxdg_decoration_manager_v1":
                bind.Accept<ZxdgDecorationManagerV1.Server>(state.XdgDecorationManagerListener);
                break;
            case "zwp_linux_dmabuf_v1":
                var dmabuf = bind.Accept<ZwpLinuxDmabufV1.Server>(state.LinuxDmabufListener);
                AdvertiseDmabufFormats(dmabuf, (int)bind.RequestedVersion);
                break;
            case "zwp_text_input_manager_v3":
                bind.Accept<ZwpTextInputManagerV3.Server>(state.TextInputManagerListener);
                break;
        }
    }

    public void PostCommand(in CompositorCommand command)
    {
        _commandQueue.Enqueue(command);
        if (Interlocked.Exchange(ref _wakeSignaled, 1) == 0)
        {
            try { _server.Post(); } catch { }
        }
    }

    private void DrainCommandQueue()
    {
        while (true)
        {
            Volatile.Write(ref _wakeSignaled, 0);
            while (_commandQueue.TryDequeue(out var cmd))
            {
                try
                {
                    if (cmd.Kind == CompositorCommandKind.NewClientFd)
                    {
                        var client = _server.AddClient(cmd.Int0);
                        SetupClientGlobals(client);
                    }
                    else
                    {
                        cmd.Deliver(this);
                    }
                }
                catch (ObjectDisposedException)
                {
                    // Client disconnected concurrently
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[WaylandCompositor] Command {cmd.Kind} error: {ex.Message}");
                }
            }

            if (_commandQueue.IsEmpty)
                break;
        }
    }

    private void HandleCustomEvent(WaylandCustomEvent custom)
        => DrainCommandQueue();

    private static void AdvertiseDmabufFormats(ZwpLinuxDmabufV1.Server dmabuf, int version)
    {
        ReadOnlySpan<uint> formats = [DmabufFormats.DrmFormatArgb8888, DmabufFormats.DrmFormatXrgb8888];
        foreach (var fmt in formats)
        {
            if (version >= 3)
            {
                dmabuf.Modifier(fmt,
                    (uint)(DmabufFormats.DrmFormatModLinear >> 32),
                    (uint)(DmabufFormats.DrmFormatModLinear & 0xFFFFFFFF));
                dmabuf.Modifier(fmt,
                    (uint)(DmabufFormats.DrmFormatModInvalid >> 32),
                    (uint)(DmabufFormats.DrmFormatModInvalid & 0xFFFFFFFF));
            }
            else
            {
                dmabuf.Format(fmt);
            }
        }
    }

    internal void SetClipboardSelection(ClientState owner, WlDataSource.Server? source)
        => Clipboard.SetSelection(owner, source, _clientStates.Values);

    private void HandleClientDisconnect(WaylandClientDisconnectEvent disconnect)
    {
        if (disconnect.Client != null && _clientStates.Remove(disconnect.Client, out var state))
        {
            Clipboard.OnClientDisconnected(state, _clientStates.Values);
            state.Dispose(this);
        }
    }

    public uint NextSerial() => ++_serial;

    public void RegisterSurface(WlSurface.Server resource, SurfaceState state) => _surfaces[resource] = state;
    public void UnregisterSurface(WlSurface.Server resource) => _surfaces.Remove(resource);
    public SurfaceState? GetSurface(WlSurface.Server resource) => _surfaces.GetValueOrDefault(resource);

    public void RegisterToplevel(XdgToplevelState toplevel) => _toplevels.Add(toplevel);
    public void UnregisterToplevel(XdgToplevelState toplevel) => _toplevels.Remove(toplevel);

    internal void NotifyToplevelMapped(XdgToplevelState toplevel)
        => Dispatcher.UIThread.Post(() => ToplevelMapped?.Invoke(toplevel));

    internal void NotifyToplevelUnmapped(XdgToplevelState toplevel)
        => Dispatcher.UIThread.Post(() => ToplevelUnmapped?.Invoke(toplevel));

    internal void NotifyToplevelTitleChanged(XdgToplevelState toplevel)
        => Dispatcher.UIThread.Post(() => ToplevelTitleChanged?.Invoke(toplevel));

    internal void NotifyTextInputActiveChanged(bool active)
        => Dispatcher.UIThread.Post(() => TextInputActiveChanged?.Invoke(active));

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        try { _listenSocket?.Dispose(); } catch { }
        _acceptThread?.Join(1500);

        try { _server.Post(); } catch { }
        _eventThread?.Join(1500);

        try { _server.DisposeAsync().AsTask().Wait(1500); } catch { }

        if (File.Exists(SocketPath))
        {
            try { File.Delete(SocketPath); } catch { }
        }
    }
}

public sealed class ClientState
{
    public WaylandCompositor Compositor { get; }
    public WaylandClient Client { get; }

    public CompositorListener CompositorListener { get; }
    public SubcompositorListener SubcompositorListener { get; }
    public ShmListener ShmListener { get; }
    public OutputListener OutputListener { get; }
    public SeatListener SeatListener { get; }
    public DataDeviceManagerListener DataDeviceManagerListener { get; }
    public XdgWmBaseListener XdgWmBaseListener { get; }
    public XdgDecorationManagerListener XdgDecorationManagerListener { get; }
    public LinuxDmabufListener LinuxDmabufListener { get; }
    public TextInputManagerListener TextInputManagerListener { get; }

    public WlSeat.Server? SeatResource { get; set; }
    public WlKeyboard.Server? KeyboardResource { get; set; }
    public WlPointer.Server? PointerResource { get; set; }
    public WlDataDevice.Server? DataDeviceResource { get; set; }
    public TextInputState? TextInput { get; set; }
    public int SeatVersion { get; set; } = 1;

    public Dictionary<WlBuffer.Server, IWaylandBuffer> Buffers { get; } = new();
    public Dictionary<XdgSurface.Server, XdgSurfaceState> XdgSurfaces { get; } = new();
    public Dictionary<XdgPositioner.Server, Xdg.XdgPositionerState> Positioners { get; } = new();
    public Dictionary<WlDataSource.Server, List<string>> DataSourceMimeTypes { get; } = new();
    public List<SurfaceState> Surfaces { get; } = [];

    public ClientState(WaylandCompositor compositor, WaylandClient client)
    {
        Compositor = compositor;
        Client = client;
        CompositorListener = new CompositorListener(this);
        SubcompositorListener = new SubcompositorListener(this);
        ShmListener = new ShmListener(this);
        OutputListener = new OutputListener();
        SeatListener = new SeatListener(this);
        DataDeviceManagerListener = new DataDeviceManagerListener(this);
        XdgWmBaseListener = new XdgWmBaseListener(this);
        XdgDecorationManagerListener = new XdgDecorationManagerListener();
        LinuxDmabufListener = new LinuxDmabufListener(this);
        TextInputManagerListener = new TextInputManagerListener(this);
    }

    public void Dispose(WaylandCompositor compositor)
    {
        for (int i = Surfaces.Count - 1; i >= 0; i--)
            Surfaces[i].Destroy(compositor);
        foreach (var buffer in Buffers.Values.ToArray())
            buffer.Destroy();
        Buffers.Clear();
        XdgSurfaces.Clear();
        Positioners.Clear();
        DataSourceMimeTypes.Clear();
    }
}
