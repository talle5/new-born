using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using NWayland.Protocols.Wayland;

namespace AvaloniaHelloWorld.Wayland;

/// <summary>
/// Avalonia host panel for a Wayland xdg_toplevel supporting both:
/// - Zero-copy GPU rendering via DmabufGlView (zwp_linux_dmabuf_v1 / EGLImage)
/// - SHM surfaces, subsurfaces, and xdg_popup overlays via ShmSurfaceCanvas
/// Plus pointer/keyboard routing, popup hit-testing/dismiss, and virtual keyboard input.
/// </summary>
public sealed class WaylandSurfaceView : Panel
{
    private const uint BtnLeft = 0x110;
    private const uint BtnRight = 0x111;
    private const uint BtnMiddle = 0x112;
    private const uint EvdevKeyEsc = 1;

    private static readonly long StartTicks = Environment.TickCount64;
    private static uint GetTimestamp() => (uint)(Environment.TickCount64 - StartTicks);

    private readonly XdgToplevelState _toplevel;
    private readonly WaylandCompositor _compositor;
    private readonly DmabufGlView _dmabufView;
    private readonly ShmSurfaceCanvas _shmCanvas;
    private readonly Dictionary<SurfaceState, WriteableBitmap> _bitmaps = new();
    private readonly Dictionary<SurfaceState, AlphaFormat> _bitmapFormats = new();
    private readonly HashSet<SurfaceState> _unconsumed = [];
    private readonly List<XdgPopupState> _activePopups = [];

    private bool _stopped;
    private bool _keyboardFocused;
    private WlSurface.Server? _pointerSurface;

    public XdgToplevelState Toplevel => _toplevel;
    public Bitmap? LatestBitmap => _bitmaps.GetValueOrDefault(_toplevel.XdgSurface.Surface);

    public WaylandSurfaceView(XdgToplevelState toplevel, WaylandCompositor compositor)
    {
        _toplevel = toplevel;
        _compositor = compositor;

        Focusable = true;
        ClipToBounds = true;
        Background = Brushes.Transparent;

        _dmabufView = new DmabufGlView(compositor)
        {
            IsVisible = false,
            IsHitTestVisible = false
        };

        _shmCanvas = new ShmSurfaceCanvas(this)
        {
            IsHitTestVisible = false
        };

        Children.Add(_dmabufView);
        Children.Add(_shmCanvas);

        PointerEntered += OnPointerEntered;
        PointerExited += OnPointerExited;
        PointerMoved += OnPointerMoved;
        PointerPressed += OnPointerPressed;
        PointerReleased += OnPointerReleased;
        PointerWheelChanged += OnPointerWheelChanged;
        KeyDown += OnKeyDown;
        KeyUp += OnKeyUp;
        TextInput += OnTextInput;
        GotFocus += OnGotFocus;
        LostFocus += OnLostFocus;
        SizeChanged += OnSizeChanged;

        _toplevel.AttachView(this);
    }

    public unsafe void UpdateShmFrame(in ShmFrame frame)
    {
        try
        {
            if (_stopped || frame.Pixels == null)
                return;

            var alphaFormat = frame.IsOpaque ? AlphaFormat.Opaque : AlphaFormat.Premul;
            if (!_bitmaps.TryGetValue(frame.Surface, out var wb) ||
                wb.PixelSize.Width != frame.Width ||
                wb.PixelSize.Height != frame.Height ||
                _bitmapFormats.GetValueOrDefault(frame.Surface) != alphaFormat)
            {
                wb?.Dispose();
                wb = new WriteableBitmap(
                    new PixelSize(frame.Width, frame.Height),
                    new Vector(96, 96),
                    PixelFormat.Bgra8888,
                    alphaFormat);
                _bitmaps[frame.Surface] = wb;
                _bitmapFormats[frame.Surface] = alphaFormat;
            }

            using (var locked = wb.Lock())
            {
                fixed (byte* srcPtr = frame.Pixels)
                {
                    if (locked.RowBytes == frame.RowBytes)
                    {
                        Buffer.MemoryCopy(srcPtr, (void*)locked.Address, locked.RowBytes * frame.Height, frame.RowBytes * frame.Height);
                    }
                    else
                    {
                        byte* s = srcPtr;
                        byte* d = (byte*)locked.Address;
                        int copyLen = Math.Min(frame.RowBytes, locked.RowBytes);
                        for (int y = 0; y < frame.Height; y++)
                        {
                            Buffer.MemoryCopy(s, d, locked.RowBytes, copyLen);
                            s += frame.RowBytes;
                            d += locked.RowBytes;
                        }
                    }
                }
            }

            _unconsumed.Add(frame.Surface);
            _shmCanvas.InvalidateVisual();
        }
        finally
        {
            frame.ReturnBuffer();
        }
    }

    public void UpdateDmabuf(in DmabufFrame frame)
    {
        if (_stopped)
        {
            _compositor.PostCommand(CompositorCommand.BufferRelease(frame.Buffer));
            var copy = frame;
            copy.ClosePlanes();
            return;
        }

        if (!_dmabufView.IsVisible)
            _dmabufView.IsVisible = true;

        _dmabufView.UpdateFrame(in frame);
    }

    public void AddPopup(XdgPopupState popup)
    {
        if (_stopped || _activePopups.Contains(popup))
            return;
        _activePopups.Add(popup);
        _shmCanvas.InvalidateVisual();
    }

    public void RemovePopup(XdgPopupState popup)
    {
        if (_activePopups.Remove(popup))
        {
            if (_pointerSurface == popup.XdgSurface.Surface.Resource)
                _pointerSurface = null;
            _shmCanvas.InvalidateVisual();
        }
    }

    public void Activate()
    {
        var width = (int)Bounds.Width;
        var height = (int)Bounds.Height;
        if (width <= 0 || height <= 0)
        {
            width = _compositor.ViewportWidth;
            height = _compositor.ViewportHeight;
        }

        _compositor.PostCommand(CompositorCommand.ToplevelConfigure(_toplevel, width, height, activated: true));
        Focus();
    }

    public void Deactivate()
    {
        var width = (int)Bounds.Width;
        var height = (int)Bounds.Height;
        if (width <= 0 || height <= 0)
        {
            width = _compositor.ViewportWidth;
            height = _compositor.ViewportHeight;
        }

        _compositor.PostCommand(CompositorCommand.ToplevelConfigure(_toplevel, width, height, activated: false));
    }

    public void SendEscapeKey() => SendEvdevKey(EvdevKeyEsc);

    public void SendEvdevKey(uint keycode)
    {
        var clientState = _toplevel.XdgSurface.Surface.ClientState;
        if (clientState.KeyboardResource == null || keycode == 0)
            return;

        var time = GetTimestamp();
        _compositor.PostCommand(CompositorCommand.KeyboardKey(clientState.KeyboardResource, time, keycode, WlKeyboard.KeyStateEnum.Pressed));
        _compositor.PostCommand(CompositorCommand.KeyboardKey(clientState.KeyboardResource, time + 10, keycode, WlKeyboard.KeyStateEnum.Released));
    }

    public void SendVirtualText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return;

        var clientState = _toplevel.XdgSurface.Surface.ClientState;
        if (clientState.TextInput is { IsEnabled: true } textInput)
        {
            _compositor.PostCommand(CompositorCommand.TextInputCommit(textInput, text));
            return;
        }

        // Fallback: synthesize evdev key presses for printable ASCII characters
        foreach (var ch in text)
        {
            var (keycode, shift) = CharToLinuxKey(ch);
            if (keycode == 0)
                continue;

            if (clientState.KeyboardResource == null)
                continue;

            var time = GetTimestamp();
            if (shift)
                _compositor.PostCommand(CompositorCommand.KeyboardModifiers(clientState.KeyboardResource, 1, 0, 0, 0));

            _compositor.PostCommand(CompositorCommand.KeyboardKey(clientState.KeyboardResource, time, keycode, WlKeyboard.KeyStateEnum.Pressed));
            _compositor.PostCommand(CompositorCommand.KeyboardKey(clientState.KeyboardResource, time + 5, keycode, WlKeyboard.KeyStateEnum.Released));

            if (shift)
                _compositor.PostCommand(CompositorCommand.KeyboardModifiers(clientState.KeyboardResource, 0, 0, 0, 0));
        }
    }

    public void RequestClose()
        => _compositor.PostCommand(CompositorCommand.ToplevelClose(_toplevel));

    public void Stop()
    {
        if (_stopped)
            return;
        _stopped = true;
        _toplevel.DetachView();
        _dmabufView.ClearFrames();
        _activePopups.Clear();

        foreach (var bitmap in _bitmaps.Values)
            bitmap.Dispose();
        _bitmaps.Clear();
        _bitmapFormats.Clear();
        _unconsumed.Clear();
    }

    private void RenderShm(DrawingContext context)
    {
        var xdgSurface = _toplevel.XdgSurface;
        var rootSurface = xdgSurface.Surface;

        var geoX = xdgSurface.HasGeometry ? xdgSurface.GeometryX : 0;
        var geoY = xdgSurface.HasGeometry ? xdgSurface.GeometryY : 0;

        var clipRect = new Rect(0, 0, Math.Max(0, Bounds.Width), Math.Max(0, Bounds.Height));
        using (context.PushClip(clipRect))
        {
            foreach (var child in rootSurface.ChildrenBelow)
                DrawSurface(context, child.Surface, child.X - geoX, child.Y - geoY);

            DrawSurface(context, rootSurface, -geoX, -geoY);

            foreach (var child in rootSurface.ChildrenAbove)
                DrawSurface(context, child.Surface, child.X - geoX, child.Y - geoY);

            // Draw mapped xdg_popups on top
            foreach (var popup in _activePopups)
            {
                var pSurface = popup.XdgSurface.Surface;
                var pGeoX = popup.XdgSurface.HasGeometry ? popup.XdgSurface.GeometryX : 0;
                var pGeoY = popup.XdgSurface.HasGeometry ? popup.XdgSurface.GeometryY : 0;
                DrawSurface(context, pSurface, popup.X - pGeoX, popup.Y - pGeoY);
            }
        }

        if (_unconsumed.Count > 0)
        {
            foreach (var surface in _unconsumed)
                _compositor.PostCommand(CompositorCommand.SurfaceConsumed(surface));
            _unconsumed.Clear();
        }
    }

    private void DrawSurface(DrawingContext context, SurfaceState surface, int offsetX, int offsetY)
    {
        if (_bitmaps.TryGetValue(surface, out var bitmap))
        {
            var destRect = new Rect(offsetX, offsetY, bitmap.PixelSize.Width, bitmap.PixelSize.Height);
            context.DrawImage(bitmap, destRect);
        }

        foreach (var child in surface.ChildrenBelow)
            DrawSurface(context, child.Surface, offsetX + child.X, offsetY + child.Y);
        foreach (var child in surface.ChildrenAbove)
            DrawSurface(context, child.Surface, offsetX + child.X, offsetY + child.Y);
    }

    private (WlSurface.Server Surface, Point LocalPos, XdgPopupState? HitPopup) HitTestSurface(Point hostPos)
    {
        for (int i = _activePopups.Count - 1; i >= 0; i--)
        {
            var popup = _activePopups[i];
            var pSurface = popup.XdgSurface.Surface;
            var pw = popup.Width > 0 ? popup.Width : pSurface.Width;
            var ph = popup.Height > 0 ? popup.Height : pSurface.Height;
            var rect = new Rect(popup.X, popup.Y, pw, ph);
            if (rect.Contains(hostPos))
            {
                var pGeoX = popup.XdgSurface.HasGeometry ? popup.XdgSurface.GeometryX : 0;
                var pGeoY = popup.XdgSurface.HasGeometry ? popup.XdgSurface.GeometryY : 0;
                return (pSurface.Resource, new Point(hostPos.X - popup.X + pGeoX, hostPos.Y - popup.Y + pGeoY), popup);
            }
        }

        var xdgSurface = _toplevel.XdgSurface;
        var rootPos = xdgSurface.HasGeometry
            ? new Point(hostPos.X + xdgSurface.GeometryX, hostPos.Y + xdgSurface.GeometryY)
            : hostPos;
        return (xdgSurface.Surface.Resource, rootPos, null);
    }

    private void UpdatePointerFocusAndMotion(PointerEventArgs e, bool forceMotion)
    {
        var clientState = _toplevel.XdgSurface.Surface.ClientState;
        if (clientState.PointerResource == null)
            return;

        var (target, localPos, _) = HitTestSurface(e.GetPosition(this));
        if (_pointerSurface != target)
        {
            if (_pointerSurface != null)
            {
                _compositor.PostCommand(CompositorCommand.PointerLeave(
                    clientState.PointerResource,
                    clientState.SeatVersion,
                    _pointerSurface));
            }

            _pointerSurface = target;
            _compositor.PostCommand(CompositorCommand.PointerEnter(
                clientState.PointerResource,
                clientState.SeatVersion,
                target,
                localPos.X,
                localPos.Y));
        }
        else if (forceMotion)
        {
            _compositor.PostCommand(CompositorCommand.PointerMotion(
                clientState.PointerResource,
                clientState.SeatVersion,
                GetTimestamp(),
                localPos.X,
                localPos.Y));
        }
    }

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var width = (int)e.NewSize.Width;
        var height = (int)e.NewSize.Height;
        if (width > 0 && height > 0)
            _compositor.PostCommand(CompositorCommand.ToplevelConfigure(_toplevel, width, height, activated: _keyboardFocused));
    }

    private void OnPointerEntered(object? sender, PointerEventArgs e)
        => UpdatePointerFocusAndMotion(e, forceMotion: false);

    private void OnPointerExited(object? sender, PointerEventArgs e)
    {
        var clientState = _toplevel.XdgSurface.Surface.ClientState;
        if (clientState.PointerResource == null || _pointerSurface == null)
            return;

        _compositor.PostCommand(CompositorCommand.PointerLeave(
            clientState.PointerResource,
            clientState.SeatVersion,
            _pointerSurface));
        _pointerSurface = null;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
        => UpdatePointerFocusAndMotion(e, forceMotion: true);

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        Focus();

        var (_, _, hitPopup) = HitTestSurface(e.GetPosition(this));
        if (hitPopup == null && _activePopups.Count > 0)
        {
            for (int i = _activePopups.Count - 1; i >= 0; i--)
                _compositor.PostCommand(CompositorCommand.PopupDismiss(_activePopups[i]));
        }

        UpdatePointerFocusAndMotion(e, forceMotion: true);

        var clientState = _toplevel.XdgSurface.Surface.ClientState;
        if (clientState.PointerResource == null)
            return;

        var point = e.GetCurrentPoint(this);
        uint button = point.Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonPressed => BtnLeft,
            PointerUpdateKind.RightButtonPressed => BtnRight,
            PointerUpdateKind.MiddleButtonPressed => BtnMiddle,
            _ => BtnLeft
        };

        _compositor.PostCommand(CompositorCommand.PointerButton(
            clientState.PointerResource,
            clientState.SeatVersion,
            GetTimestamp(),
            button,
            WlPointer.ButtonStateEnum.Pressed));
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var clientState = _toplevel.XdgSurface.Surface.ClientState;
        if (clientState.PointerResource == null)
            return;

        var point = e.GetCurrentPoint(this);
        uint button = point.Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonReleased => BtnLeft,
            PointerUpdateKind.RightButtonReleased => BtnRight,
            PointerUpdateKind.MiddleButtonReleased => BtnMiddle,
            _ => BtnLeft
        };

        _compositor.PostCommand(CompositorCommand.PointerButton(
            clientState.PointerResource,
            clientState.SeatVersion,
            GetTimestamp(),
            button,
            WlPointer.ButtonStateEnum.Released));
    }

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        var clientState = _toplevel.XdgSurface.Surface.ClientState;
        if (clientState.PointerResource == null)
            return;

        var time = GetTimestamp();
        if (Math.Abs(e.Delta.Y) > double.Epsilon)
        {
            _compositor.PostCommand(CompositorCommand.PointerAxis(
                clientState.PointerResource,
                clientState.SeatVersion,
                time,
                WlPointer.AxisEnum.VerticalScroll,
                -e.Delta.Y * 15.0));
        }

        if (Math.Abs(e.Delta.X) > double.Epsilon)
        {
            _compositor.PostCommand(CompositorCommand.PointerAxis(
                clientState.PointerResource,
                clientState.SeatVersion,
                time,
                WlPointer.AxisEnum.HorizontalScroll,
                -e.Delta.X * 15.0));
        }
    }

    private void OnGotFocus(object? sender, FocusChangedEventArgs e)
    {
        var clientState = _toplevel.XdgSurface.Surface.ClientState;
        if (clientState.KeyboardResource == null || _keyboardFocused)
            return;

        _keyboardFocused = true;
        _compositor.PostCommand(CompositorCommand.KeyboardEnter(
            clientState.KeyboardResource,
            _toplevel.XdgSurface.Surface.Resource,
            clientState));
        _compositor.PostCommand(CompositorCommand.KeyboardModifiers(
            clientState.KeyboardResource,
            0, 0, 0, 0));

        if (clientState.TextInput != null)
            _compositor.PostCommand(CompositorCommand.TextInputEnter(clientState.TextInput, _toplevel.XdgSurface.Surface.Resource));
    }

    private void OnLostFocus(object? sender, FocusChangedEventArgs e)
    {
        var clientState = _toplevel.XdgSurface.Surface.ClientState;
        if (clientState.KeyboardResource == null || !_keyboardFocused)
            return;

        _keyboardFocused = false;
        _compositor.PostCommand(CompositorCommand.KeyboardLeave(
            clientState.KeyboardResource,
            _toplevel.XdgSurface.Surface.Resource));

        if (clientState.TextInput != null)
            _compositor.PostCommand(CompositorCommand.TextInputLeave(clientState.TextInput, _toplevel.XdgSurface.Surface.Resource));
    }

    private void OnTextInput(object? sender, TextInputEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text))
            return;

        var clientState = _toplevel.XdgSurface.Surface.ClientState;
        if (clientState.TextInput is { IsEnabled: true } textInput)
        {
            _compositor.PostCommand(CompositorCommand.TextInputCommit(textInput, e.Text));
            e.Handled = true;
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        var clientState = _toplevel.XdgSurface.Surface.ClientState;
        if (clientState.KeyboardResource == null)
            return;

        var keycode = AvaloniaKeyToLinux(e.Key);
        if (keycode == 0)
            return;

        var mods = ToXkbModifiers(e.KeyModifiers);
        _compositor.PostCommand(CompositorCommand.KeyboardModifiers(clientState.KeyboardResource, mods, 0, 0, 0));
        _compositor.PostCommand(CompositorCommand.KeyboardKey(clientState.KeyboardResource, GetTimestamp(), keycode, WlKeyboard.KeyStateEnum.Pressed));
        e.Handled = true;
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        var clientState = _toplevel.XdgSurface.Surface.ClientState;
        if (clientState.KeyboardResource == null)
            return;

        var keycode = AvaloniaKeyToLinux(e.Key);
        if (keycode == 0)
            return;

        var mods = ToXkbModifiers(e.KeyModifiers);
        _compositor.PostCommand(CompositorCommand.KeyboardKey(clientState.KeyboardResource, GetTimestamp(), keycode, WlKeyboard.KeyStateEnum.Released));
        _compositor.PostCommand(CompositorCommand.KeyboardModifiers(clientState.KeyboardResource, mods, 0, 0, 0));
        e.Handled = true;
    }

    private static uint ToXkbModifiers(KeyModifiers mods)
    {
        uint result = 0;
        if (mods.HasFlag(KeyModifiers.Shift)) result |= 1;
        if (mods.HasFlag(KeyModifiers.Control)) result |= 4;
        if (mods.HasFlag(KeyModifiers.Alt)) result |= 8;
        if (mods.HasFlag(KeyModifiers.Meta)) result |= 64;
        return result;
    }

    private static (uint Keycode, bool Shift) CharToLinuxKey(char ch) => ch switch
    {
        ' ' => (57, false),
        '\n' => (28, false),
        '\t' => (15, false),
        'a' => (30, false), 'A' => (30, true),
        'b' => (48, false), 'B' => (48, true),
        'c' => (46, false), 'C' => (46, true),
        'd' => (32, false), 'D' => (32, true),
        'e' => (18, false), 'E' => (18, true),
        'f' => (33, false), 'F' => (33, true),
        'g' => (34, false), 'G' => (34, true),
        'h' => (35, false), 'H' => (35, true),
        'i' => (23, false), 'I' => (23, true),
        'j' => (36, false), 'J' => (36, true),
        'k' => (37, false), 'K' => (37, true),
        'l' => (38, false), 'L' => (38, true),
        'm' => (50, false), 'M' => (50, true),
        'n' => (49, false), 'N' => (49, true),
        'o' => (24, false), 'O' => (24, true),
        'p' => (25, false), 'P' => (25, true),
        'q' => (16, false), 'Q' => (16, true),
        'r' => (19, false), 'R' => (19, true),
        's' => (31, false), 'S' => (31, true),
        't' => (20, false), 'T' => (20, true),
        'u' => (22, false), 'U' => (22, true),
        'v' => (47, false), 'V' => (47, true),
        'w' => (17, false), 'W' => (17, true),
        'x' => (45, false), 'X' => (45, true),
        'y' => (21, false), 'Y' => (21, true),
        'z' => (44, false), 'Z' => (44, true),
        '1' => (2, false), '!' => (2, true),
        '2' => (3, false), '@' => (3, true),
        '3' => (4, false), '#' => (4, true),
        '4' => (5, false), '$' => (5, true),
        '5' => (6, false), '%' => (6, true),
        '6' => (7, false), '^' => (7, true),
        '7' => (8, false), '&' => (8, true),
        '8' => (9, false), '*' => (9, true),
        '9' => (10, false), '(' => (10, true),
        '0' => (11, false), ')' => (11, true),
        '-' => (12, false), '_' => (12, true),
        '=' => (13, false), '+' => (13, true),
        '[' => (26, false), '{' => (26, true),
        ']' => (27, false), '}' => (27, true),
        ';' => (39, false), ':' => (39, true),
        '\'' => (40, false), '"' => (40, true),
        ',' => (51, false), '<' => (51, true),
        '.' => (52, false), '>' => (52, true),
        '/' => (53, false), '?' => (53, true),
        '\\' => (43, false), '|' => (43, true),
        _ => (0, false)
    };

    private static uint AvaloniaKeyToLinux(Key key) => key switch
    {
        Key.Escape => 1,
        Key.D1 => 2, Key.D2 => 3, Key.D3 => 4, Key.D4 => 5,
        Key.D5 => 6, Key.D6 => 7, Key.D7 => 8, Key.D8 => 9,
        Key.D9 => 10, Key.D0 => 11,
        Key.OemMinus => 12, Key.OemPlus => 13,
        Key.Back => 14,
        Key.Tab => 15,
        Key.Q => 16, Key.W => 17, Key.E => 18, Key.R => 19,
        Key.T => 20, Key.Y => 21, Key.U => 22, Key.I => 23,
        Key.O => 24, Key.P => 25,
        Key.OemOpenBrackets => 26, Key.OemCloseBrackets => 27,
        Key.Return => 28,
        Key.LeftCtrl => 29,
        Key.A => 30, Key.S => 31, Key.D => 32, Key.F => 33,
        Key.G => 34, Key.H => 35, Key.J => 36, Key.K => 37,
        Key.L => 38,
        Key.OemSemicolon => 39, Key.OemQuotes => 40,
        Key.OemTilde => 41,
        Key.LeftShift => 42,
        Key.OemBackslash => 43,
        Key.Z => 44, Key.X => 45, Key.C => 46, Key.V => 47,
        Key.B => 48, Key.N => 49, Key.M => 50,
        Key.OemComma => 51, Key.OemPeriod => 52,
        Key.Oem2 => 53,
        Key.RightShift => 54,
        Key.Multiply => 55,
        Key.LeftAlt => 56,
        Key.Space => 57,
        Key.CapsLock => 58,
        Key.F1 => 59, Key.F2 => 60, Key.F3 => 61, Key.F4 => 62,
        Key.F5 => 63, Key.F6 => 64, Key.F7 => 65, Key.F8 => 66,
        Key.F9 => 67, Key.F10 => 68,
        Key.NumLock => 69, Key.Scroll => 70,
        Key.NumPad7 => 71, Key.NumPad8 => 72, Key.NumPad9 => 73,
        Key.Subtract => 74,
        Key.NumPad4 => 75, Key.NumPad5 => 76, Key.NumPad6 => 77,
        Key.Add => 78,
        Key.NumPad1 => 79, Key.NumPad2 => 80, Key.NumPad3 => 81,
        Key.NumPad0 => 82, Key.Decimal => 83,
        Key.F11 => 87, Key.F12 => 88,
        Key.RightCtrl => 97,
        Key.RightAlt => 100,
        Key.Home => 102, Key.Up => 103, Key.PageUp => 104,
        Key.Left => 105, Key.Right => 106,
        Key.End => 107, Key.Down => 108, Key.PageDown => 109,
        Key.Insert => 110, Key.Delete => 111,
        Key.LWin => 125, Key.RWin => 126,
        _ => 0
    };

    private sealed class ShmSurfaceCanvas : Control
    {
        private readonly WaylandSurfaceView _owner;

        public ShmSurfaceCanvas(WaylandSurfaceView owner) => _owner = owner;

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            _owner.RenderShm(context);
        }
    }
}
