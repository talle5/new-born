using System.Runtime.InteropServices;
using NWayland;
using NWayland.Protocols.Wayland;

namespace AvaloniaHelloWorld.Wayland;

public sealed class ClipboardSelection
{
    public ClientState Owner { get; }
    public WlDataSource.Server Source { get; }
    public List<string> MimeTypes { get; }

    public ClipboardSelection(ClientState owner, WlDataSource.Server source, List<string> mimeTypes)
    {
        Owner = owner;
        Source = source;
        MimeTypes = mimeTypes;
    }
}

/// <summary>
/// Manages cross-client Wayland clipboard selection (wl_data_device_manager / wl_data_offer).
/// </summary>
public sealed class ClipboardManager
{
    private ClipboardSelection? _current;

    public ClipboardSelection? CurrentSelection => _current;

    public void SetSelection(ClientState owner, WlDataSource.Server? source, IReadOnlyCollection<ClientState> allClients)
    {
        var previous = _current;
        if (previous != null && previous.Source != source)
        {
            try { previous.Source.Cancelled(); } catch { }
        }

        if (source == null)
        {
            _current = null;
        }
        else
        {
            var mimes = owner.DataSourceMimeTypes.TryGetValue(source, out var list)
                ? new List<string>(list)
                : [];
            _current = new ClipboardSelection(owner, source, mimes);
        }

        foreach (var client in allClients)
            SendSelectionToClient(client);
    }

    public void SendSelectionToClient(ClientState client)
    {
        var device = client.DataDeviceResource;
        if (device == null)
            return;

        if (_current == null)
        {
            try { device.Selection(null); } catch { }
            return;
        }

        try
        {
            var offerListener = new DataOfferListener(_current);
            var offer = device.DataOffer(offerListener);
            foreach (var mime in _current.MimeTypes)
                offer.Offer(mime);
            device.Selection(offer);
        }
        catch
        {
            // Client disconnected or resource already disposed
        }
    }

    public void OnClientDisconnected(ClientState client, IReadOnlyCollection<ClientState> remainingClients)
    {
        if (_current?.Owner == client)
        {
            _current = null;
            foreach (var other in remainingClients)
                SendSelectionToClient(other);
        }
    }
}

public sealed class DataDeviceManagerListener : WlDataDeviceManager.ServerListener
{
    private readonly ClientState _client;

    public DataDeviceManagerListener(ClientState client) => _client = client;

    protected override void CreateDataSource(
        WlDataDeviceManager.Server resource,
        NewId<WlDataSource.Server, WlDataSource.ServerListener> id)
    {
        var listener = new DataSourceListener(_client);
        var source = id.GetAndConsume(listener);
        _client.DataSourceMimeTypes[source] = [];
    }

    protected override void GetDataDevice(
        WlDataDeviceManager.Server resource,
        NewId<WlDataDevice.Server, WlDataDevice.ServerListener> id,
        WlSeat.Server? seat)
    {
        var device = id.GetAndConsume(new DataDeviceListener(_client));
        _client.DataDeviceResource = device;
        _client.Compositor.Clipboard.SendSelectionToClient(_client);
    }

    protected override void Release(WlDataDeviceManager.Server resource) => resource.Dispose();
}

public sealed class DataSourceListener : WlDataSource.ServerListener
{
    private readonly ClientState _client;

    public DataSourceListener(ClientState client) => _client = client;

    protected override void Offer(WlDataSource.Server resource, string mimeType)
    {
        if (_client.DataSourceMimeTypes.TryGetValue(resource, out var mimes) && !mimes.Contains(mimeType))
            mimes.Add(mimeType);
    }

    protected override void SetActions(WlDataSource.Server resource, WlDataDeviceManager.DndActionEnum dndActions) { }

    protected override void Destroy(WlDataSource.Server resource)
    {
        _client.DataSourceMimeTypes.Remove(resource);
        resource.Dispose();
    }
}

public sealed class DataDeviceListener : WlDataDevice.ServerListener
{
    private readonly ClientState _client;

    public DataDeviceListener(ClientState client) => _client = client;

    protected override void StartDrag(
        WlDataDevice.Server resource,
        WlDataSource.Server? source,
        WlSurface.Server? origin,
        WlSurface.Server? icon,
        uint serial)
    {
    }

    protected override void SetSelection(
        WlDataDevice.Server resource,
        WlDataSource.Server? source,
        uint serial)
    {
        _client.Compositor.SetClipboardSelection(_client, source);
    }

    protected override void Release(WlDataDevice.Server resource)
    {
        if (_client.DataDeviceResource == resource)
            _client.DataDeviceResource = null;
        resource.Dispose();
    }
}

public sealed class DataOfferListener : WlDataOffer.ServerListener
{
    private readonly ClipboardSelection _selection;

    public DataOfferListener(ClipboardSelection selection) => _selection = selection;

    protected override void Accept(WlDataOffer.Server resource, uint serial, string? mimeType) { }

    protected override void Receive(WlDataOffer.Server resource, string mimeType, WaylandFd fd)
    {
        var rawFd = fd.Consume();
        try
        {
            _selection.Source.Send(mimeType, rawFd);
        }
        catch
        {
            Close(rawFd);
        }
    }

    protected override void Finish(WlDataOffer.Server resource) { }

    protected override void SetActions(
        WlDataOffer.Server resource,
        WlDataDeviceManager.DndActionEnum dndActions,
        WlDataDeviceManager.DndActionEnum preferredAction)
    {
    }

    protected override void Destroy(WlDataOffer.Server resource) => resource.Dispose();

    [DllImport("libc", EntryPoint = "close")]
    private static extern int Close(int fd);
}
