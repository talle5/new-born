using NWayland;
using NWayland.Protocols.TextInputUnstableV3;
using NWayland.Protocols.Wayland;

namespace AvaloniaHelloWorld.Wayland;

/// <summary>
/// Tracks zwp_text_input_v3 state so the shell can auto-show/hide the virtual keyboard
/// and commit UTF-8 text (including accents) directly into Wayland apps.
/// </summary>
public sealed class TextInputState
{
    public ZwpTextInputV3.Server Resource { get; }
    public ClientState ClientState { get; }

    private bool _pendingEnabled;
    private bool _committedEnabled;
    private uint _serial;

    public bool IsEnabled => _committedEnabled;
    public WlSurface.Server? FocusedSurface { get; private set; }
    public uint ContentHint { get; private set; }
    public uint ContentPurpose { get; private set; }
    public int CursorX { get; private set; }
    public int CursorY { get; private set; }
    public int CursorWidth { get; private set; }
    public int CursorHeight { get; private set; }

    public TextInputState(ZwpTextInputV3.Server resource, ClientState clientState)
    {
        Resource = resource;
        ClientState = clientState;
    }

    public void Enable() => _pendingEnabled = true;
    public void Disable() => _pendingEnabled = false;

    public void SetContentType(uint hint, uint purpose)
    {
        ContentHint = hint;
        ContentPurpose = purpose;
    }

    public void SetCursorRectangle(int x, int y, int width, int height)
    {
        CursorX = x;
        CursorY = y;
        CursorWidth = width;
        CursorHeight = height;
    }

    public void CommitState(WaylandCompositor compositor)
    {
        var changed = _pendingEnabled != _committedEnabled;
        _committedEnabled = _pendingEnabled;
        if (changed)
            compositor.NotifyTextInputActiveChanged(_committedEnabled);
    }

    public void Enter(WlSurface.Server surface)
    {
        FocusedSurface = surface;
        Resource.Enter(surface);
        Resource.Done(++_serial);
    }

    public void Leave(WlSurface.Server surface, WaylandCompositor compositor)
    {
        try
        {
            Resource.Leave(surface);
            Resource.Done(++_serial);
        }
        catch { }
        FocusedSurface = null;

        if (_committedEnabled)
        {
            _committedEnabled = false;
            _pendingEnabled = false;
            compositor.NotifyTextInputActiveChanged(false);
        }
    }

    public void CommitString(string text)
    {
        if (!_committedEnabled)
            return;
        Resource.CommitString(text);
        Resource.Done(++_serial);
    }
}

public sealed class TextInputManagerListener : ZwpTextInputManagerV3.ServerListener
{
    private readonly ClientState _client;

    public TextInputManagerListener(ClientState client) => _client = client;

    protected override void GetTextInput(
        ZwpTextInputManagerV3.Server resource,
        NewId<ZwpTextInputV3.Server, ZwpTextInputV3.ServerListener> id,
        WlSeat.Server? seat)
    {
        var listener = new TextInputListener();
        var server = id.GetAndConsume(listener);
        var state = new TextInputState(server, _client);
        listener.Init(state);
        _client.TextInput = state;
    }

    protected override void Destroy(ZwpTextInputManagerV3.Server resource) => resource.Dispose();
}

public sealed class TextInputListener : ZwpTextInputV3.ServerListener
{
    private TextInputState _state = null!;

    public void Init(TextInputState state) => _state = state;

    protected override void Enable(ZwpTextInputV3.Server resource) => _state.Enable();
    protected override void Disable(ZwpTextInputV3.Server resource) => _state.Disable();
    protected override void SetSurroundingText(ZwpTextInputV3.Server resource, string text, int cursor, int anchor) { }
    protected override void SetTextChangeCause(ZwpTextInputV3.Server resource, ZwpTextInputV3.ChangeCauseEnum cause) { }

    protected override void SetContentType(
        ZwpTextInputV3.Server resource,
        ZwpTextInputV3.ContentHintEnum hint,
        ZwpTextInputV3.ContentPurposeEnum purpose)
        => _state.SetContentType((uint)hint, (uint)purpose);

    protected override void SetCursorRectangle(ZwpTextInputV3.Server resource, int x, int y, int width, int height)
        => _state.SetCursorRectangle(x, y, width, height);

    protected override void ShowInputPanel(ZwpTextInputV3.Server resource)
        => _state.ClientState.Compositor.NotifyTextInputActiveChanged(true);

    protected override void HideInputPanel(ZwpTextInputV3.Server resource)
        => _state.ClientState.Compositor.NotifyTextInputActiveChanged(false);

    protected override void Commit(ZwpTextInputV3.Server resource)
        => _state.CommitState(_state.ClientState.Compositor);

    protected override void SetAvailableActions(ZwpTextInputV3.Server resource, ReadOnlySpan<byte> actions) { }

    protected override void Destroy(ZwpTextInputV3.Server resource)
    {
        if (_state.ClientState.TextInput == _state)
            _state.ClientState.TextInput = null;
        resource.Dispose();
    }
}
