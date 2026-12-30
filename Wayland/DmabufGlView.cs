using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Controls;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;

namespace AvaloniaHelloWorld.Wayland;

/// <summary>
/// Zero-copy GPU renderer for Wayland zwp_linux_dmabuf_v1 buffers using EGLImage + OpenGL ES.
/// Falls back gracefully if EGL_EXT_image_dma_buf_import is unavailable in the host context.
/// </summary>
public sealed unsafe class DmabufGlView : OpenGlControlBase
{
    private const int GL_TEXTURE_2D = 0x0DE1;
    private const int GL_TEXTURE0 = 0x84C0;
    private const int GL_TEXTURE_MIN_FILTER = 0x2801;
    private const int GL_TEXTURE_MAG_FILTER = 0x2800;
    private const int GL_TEXTURE_WRAP_S = 0x2802;
    private const int GL_TEXTURE_WRAP_T = 0x2803;
    private const int GL_LINEAR = 0x2601;
    private const int GL_CLAMP_TO_EDGE = 0x812F;
    private const int GL_ARRAY_BUFFER = 0x8892;
    private const int GL_STATIC_DRAW = 0x88E4;
    private const int GL_FLOAT = 0x1406;
    private const int GL_TRIANGLE_STRIP = 0x0005;
    private const int GL_VERTEX_SHADER = 0x8B31;
    private const int GL_FRAGMENT_SHADER = 0x8B30;
    private const int GL_COLOR_BUFFER_BIT = 0x00004000;
    private const int GL_BLEND = 0x0BE2;
    private const int GL_SRC_ALPHA = 0x0302;
    private const int GL_ONE_MINUS_SRC_ALPHA = 0x0303;

    // EGL_EXT_image_dma_buf_import constants
    private const int EGL_LINUX_DMA_BUF_EXT = 0x3270;
    private const int EGL_WIDTH = 0x3057;
    private const int EGL_HEIGHT = 0x3056;
    private const int EGL_LINUX_DRM_FOURCC_EXT = 0x3271;
    private const int EGL_NONE = 0x3038;

    private static readonly int[] PlaneFdAttrs = [0x3272, 0x3275, 0x3278, 0x3440];
    private static readonly int[] PlaneOffsetAttrs = [0x3273, 0x3276, 0x3279, 0x3441];
    private static readonly int[] PlanePitchAttrs = [0x3274, 0x3277, 0x327A, 0x3442];
    private static readonly int[] PlaneModLoAttrs = [0x3443, 0x3445, 0x3447, 0x3449];
    private static readonly int[] PlaneModHiAttrs = [0x3444, 0x3446, 0x3448, 0x344A];

    private const string VertexShaderSrc = """
        attribute vec2 aPos;
        attribute vec2 aTex;
        varying vec2 vTex;
        void main() {
            vTex = aTex;
            gl_Position = vec4(aPos, 0.0, 1.0);
        }
        """;

    private const string FragmentShaderSrc = """
        precision mediump float;
        uniform sampler2D uTex;
        varying vec2 vTex;
        void main() {
            gl_FragColor = texture2D(uTex, vTex);
        }
        """;

    private readonly WaylandCompositor _compositor;
    private readonly object _frameLock = new();
    private bool _hasPendingFrame;
    private DmabufFrame _pendingFrame;

    private bool _glReady;
    private bool _eglSupported;
    private IntPtr _eglDisplay;
    private IntPtr _currentEglImage;
    private uint _texture;
    private uint _vbo;
    private uint _program;
    private int _posLoc;
    private int _texLoc;
    private int _texUniformLoc;
    private bool _hasTextureContent;

    // EGL function pointers
    private delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, IntPtr, int*, IntPtr> _eglCreateImageKHR;
    private delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int> _eglDestroyImageKHR;

    // GL function pointers
    private delegate* unmanaged[Cdecl]<int, uint*, void> _glGenTextures;
    private delegate* unmanaged[Cdecl]<int, uint*, void> _glDeleteTextures;
    private delegate* unmanaged[Cdecl]<int, uint, void> _glBindTexture;
    private delegate* unmanaged[Cdecl]<int, int, int, void> _glTexParameteri;
    private delegate* unmanaged[Cdecl]<int, void> _glActiveTexture;
    private delegate* unmanaged[Cdecl]<int, IntPtr, void> _glEGLImageTargetTexture2DOES;
    private delegate* unmanaged[Cdecl]<int, uint> _glCreateShader;
    private delegate* unmanaged[Cdecl]<uint, int, byte**, int*, void> _glShaderSource;
    private delegate* unmanaged[Cdecl]<uint, void> _glCompileShader;
    private delegate* unmanaged[Cdecl]<uint, void> _glDeleteShader;
    private delegate* unmanaged[Cdecl]<uint> _glCreateProgram;
    private delegate* unmanaged[Cdecl]<uint, uint, void> _glAttachShader;
    private delegate* unmanaged[Cdecl]<uint, void> _glLinkProgram;
    private delegate* unmanaged[Cdecl]<uint, void> _glUseProgram;
    private delegate* unmanaged[Cdecl]<uint, void> _glDeleteProgram;
    private delegate* unmanaged[Cdecl]<uint, byte*, int> _glGetUniformLocation;
    private delegate* unmanaged[Cdecl]<int, int, void> _glUniform1i;
    private delegate* unmanaged[Cdecl]<uint, byte*, int> _glGetAttribLocation;
    private delegate* unmanaged[Cdecl]<int, uint*, void> _glGenBuffers;
    private delegate* unmanaged[Cdecl]<int, uint*, void> _glDeleteBuffers;
    private delegate* unmanaged[Cdecl]<int, uint, void> _glBindBuffer;
    private delegate* unmanaged[Cdecl]<int, nint, void*, int, void> _glBufferData;
    private delegate* unmanaged[Cdecl]<uint, void> _glEnableVertexAttribArray;
    private delegate* unmanaged[Cdecl]<uint, void> _glDisableVertexAttribArray;
    private delegate* unmanaged[Cdecl]<uint, int, int, byte, int, void*, void> _glVertexAttribPointer;
    private delegate* unmanaged[Cdecl]<int, int, int, int, void> _glViewport;
    private delegate* unmanaged[Cdecl]<float, float, float, float, void> _glClearColor;
    private delegate* unmanaged[Cdecl]<int, void> _glClear;
    private delegate* unmanaged[Cdecl]<int, int, int, void> _glDrawArrays;
    private delegate* unmanaged[Cdecl]<int, void> _glEnable;
    private delegate* unmanaged[Cdecl]<int, int, void> _glBlendFunc;

    public DmabufGlView(WaylandCompositor compositor)
    {
        _compositor = compositor;
        IsHitTestVisible = false;
    }

    public void UpdateFrame(in DmabufFrame frame)
    {
        bool hadDropped = false;
        DmabufFrame dropped = default;
        lock (_frameLock)
        {
            if (_hasPendingFrame)
            {
                hadDropped = true;
                dropped = _pendingFrame;
            }
            _pendingFrame = frame;
            _hasPendingFrame = true;
        }

        if (hadDropped)
        {
            _compositor.PostCommand(CompositorCommand.DmabufReleaseAndConsume(dropped.Buffer!, dropped.Surface!));
            dropped.ClosePlanes();
        }

        RequestNextFrameRendering();
    }

    public void ClearFrames()
    {
        bool hadPending;
        DmabufFrame pending;
        lock (_frameLock)
        {
            hadPending = _hasPendingFrame;
            pending = _pendingFrame;
            _hasPendingFrame = false;
            _pendingFrame = default;
        }

        if (hadPending)
        {
            _compositor.PostCommand(CompositorCommand.DmabufReleaseAndConsume(pending.Buffer, pending.Surface));
            pending.ClosePlanes();
        }

        _hasTextureContent = false;
    }

    protected override void OnOpenGlInit(GlInterface gl)
    {
        base.OnOpenGlInit(gl);

        try
        {
            _glGenTextures = (delegate* unmanaged[Cdecl]<int, uint*, void>)gl.GetProcAddress("glGenTextures");
            _glDeleteTextures = (delegate* unmanaged[Cdecl]<int, uint*, void>)gl.GetProcAddress("glDeleteTextures");
            _glBindTexture = (delegate* unmanaged[Cdecl]<int, uint, void>)gl.GetProcAddress("glBindTexture");
            _glTexParameteri = (delegate* unmanaged[Cdecl]<int, int, int, void>)gl.GetProcAddress("glTexParameteri");
            _glActiveTexture = (delegate* unmanaged[Cdecl]<int, void>)gl.GetProcAddress("glActiveTexture");
            _glEGLImageTargetTexture2DOES = (delegate* unmanaged[Cdecl]<int, IntPtr, void>)gl.GetProcAddress("glEGLImageTargetTexture2DOES");
            _glCreateShader = (delegate* unmanaged[Cdecl]<int, uint>)gl.GetProcAddress("glCreateShader");
            _glShaderSource = (delegate* unmanaged[Cdecl]<uint, int, byte**, int*, void>)gl.GetProcAddress("glShaderSource");
            _glCompileShader = (delegate* unmanaged[Cdecl]<uint, void>)gl.GetProcAddress("glCompileShader");
            _glDeleteShader = (delegate* unmanaged[Cdecl]<uint, void>)gl.GetProcAddress("glDeleteShader");
            _glCreateProgram = (delegate* unmanaged[Cdecl]<uint>)gl.GetProcAddress("glCreateProgram");
            _glAttachShader = (delegate* unmanaged[Cdecl]<uint, uint, void>)gl.GetProcAddress("glAttachShader");
            _glLinkProgram = (delegate* unmanaged[Cdecl]<uint, void>)gl.GetProcAddress("glLinkProgram");
            _glUseProgram = (delegate* unmanaged[Cdecl]<uint, void>)gl.GetProcAddress("glUseProgram");
            _glDeleteProgram = (delegate* unmanaged[Cdecl]<uint, void>)gl.GetProcAddress("glDeleteProgram");
            _glGetUniformLocation = (delegate* unmanaged[Cdecl]<uint, byte*, int>)gl.GetProcAddress("glGetUniformLocation");
            _glUniform1i = (delegate* unmanaged[Cdecl]<int, int, void>)gl.GetProcAddress("glUniform1i");
            _glGetAttribLocation = (delegate* unmanaged[Cdecl]<uint, byte*, int>)gl.GetProcAddress("glGetAttribLocation");
            _glGenBuffers = (delegate* unmanaged[Cdecl]<int, uint*, void>)gl.GetProcAddress("glGenBuffers");
            _glDeleteBuffers = (delegate* unmanaged[Cdecl]<int, uint*, void>)gl.GetProcAddress("glDeleteBuffers");
            _glBindBuffer = (delegate* unmanaged[Cdecl]<int, uint, void>)gl.GetProcAddress("glBindBuffer");
            _glBufferData = (delegate* unmanaged[Cdecl]<int, nint, void*, int, void>)gl.GetProcAddress("glBufferData");
            _glEnableVertexAttribArray = (delegate* unmanaged[Cdecl]<uint, void>)gl.GetProcAddress("glEnableVertexAttribArray");
            _glDisableVertexAttribArray = (delegate* unmanaged[Cdecl]<uint, void>)gl.GetProcAddress("glDisableVertexAttribArray");
            _glVertexAttribPointer = (delegate* unmanaged[Cdecl]<uint, int, int, byte, int, void*, void>)gl.GetProcAddress("glVertexAttribPointer");
            _glViewport = (delegate* unmanaged[Cdecl]<int, int, int, int, void>)gl.GetProcAddress("glViewport");
            _glClearColor = (delegate* unmanaged[Cdecl]<float, float, float, float, void>)gl.GetProcAddress("glClearColor");
            _glClear = (delegate* unmanaged[Cdecl]<int, void>)gl.GetProcAddress("glClear");
            _glDrawArrays = (delegate* unmanaged[Cdecl]<int, int, int, void>)gl.GetProcAddress("glDrawArrays");
            _glEnable = (delegate* unmanaged[Cdecl]<int, void>)gl.GetProcAddress("glEnable");
            _glBlendFunc = (delegate* unmanaged[Cdecl]<int, int, void>)gl.GetProcAddress("glBlendFunc");

            _eglDisplay = EglGetCurrentDisplay();
            var createPtr = EglGetProcAddress("eglCreateImageKHR");
            var destroyPtr = EglGetProcAddress("eglDestroyImageKHR");
            _eglCreateImageKHR = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, IntPtr, int*, IntPtr>)createPtr;
            _eglDestroyImageKHR = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int>)destroyPtr;

            _eglSupported = _eglDisplay != IntPtr.Zero &&
                            _eglCreateImageKHR != null &&
                            _eglDestroyImageKHR != null &&
                            _glEGLImageTargetTexture2DOES != null;

            if (!_eglSupported || _glCreateProgram == null || _glGenTextures == null || _glGenBuffers == null)
                return;

            uint vs = CompileShader(GL_VERTEX_SHADER, VertexShaderSrc);
            uint fs = CompileShader(GL_FRAGMENT_SHADER, FragmentShaderSrc);
            _program = _glCreateProgram();
            _glAttachShader(_program, vs);
            _glAttachShader(_program, fs);
            _glLinkProgram(_program);
            _glDeleteShader(vs);
            _glDeleteShader(fs);

            _posLoc = GetAttribLocation(_program, "aPos");
            _texLoc = GetAttribLocation(_program, "aTex");
            _texUniformLoc = GetUniformLocation(_program, "uTex");

            uint tex = 0;
            _glGenTextures(1, &tex);
            _texture = tex;
            _glBindTexture(GL_TEXTURE_2D, _texture);
            _glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
            _glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
            _glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
            _glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);

            // Interleaved pos(x,y) + tex(u,v) fullscreen quad
            float[] quad =
            [
                -1f, -1f, 0f, 1f,
                 1f, -1f, 1f, 1f,
                -1f,  1f, 0f, 0f,
                 1f,  1f, 1f, 0f
            ];

            uint vbo = 0;
            _glGenBuffers(1, &vbo);
            _vbo = vbo;
            _glBindBuffer(GL_ARRAY_BUFFER, _vbo);
            fixed (float* q = quad)
                _glBufferData(GL_ARRAY_BUFFER, quad.Length * sizeof(float), q, GL_STATIC_DRAW);

            _glReady = true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _eglSupported = false;
            _glReady = false;
        }
    }

    protected override void OnOpenGlRender(GlInterface gl, int fb)
    {
        if (!_glReady)
            return;

        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        var pixelW = Math.Max(1, (int)(Bounds.Width * scaling));
        var pixelH = Math.Max(1, (int)(Bounds.Height * scaling));

        _glViewport(0, 0, pixelW, pixelH);
        _glClearColor(0f, 0f, 0f, 0f);
        _glClear(GL_COLOR_BUFFER_BIT);

        bool hasFrame;
        DmabufFrame frame;
        lock (_frameLock)
        {
            hasFrame = _hasPendingFrame;
            frame = _pendingFrame;
            _hasPendingFrame = false;
            _pendingFrame = default;
        }

        if (hasFrame)
        {
            try
            {
                if (_eglSupported)
                    ImportDmabufFrame(in frame);
            }
            finally
            {
                _compositor.PostCommand(CompositorCommand.DmabufReleaseAndConsume(frame.Buffer, frame.Surface));
                frame.ClosePlanes();
            }
        }

        if (!_hasTextureContent || _program == 0 || _texture == 0 || _vbo == 0)
            return;

        _glEnable(GL_BLEND);
        _glBlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);

        _glUseProgram(_program);
        _glActiveTexture(GL_TEXTURE0);
        _glBindTexture(GL_TEXTURE_2D, _texture);
        if (_texUniformLoc >= 0)
            _glUniform1i(_texUniformLoc, 0);

        _glBindBuffer(GL_ARRAY_BUFFER, _vbo);
        const int stride = 4 * sizeof(float);
        if (_posLoc >= 0)
        {
            _glEnableVertexAttribArray((uint)_posLoc);
            _glVertexAttribPointer((uint)_posLoc, 2, GL_FLOAT, 0, stride, (void*)0);
        }
        if (_texLoc >= 0)
        {
            _glEnableVertexAttribArray((uint)_texLoc);
            _glVertexAttribPointer((uint)_texLoc, 2, GL_FLOAT, 0, stride, (void*)(2 * sizeof(float)));
        }

        _glDrawArrays(GL_TRIANGLE_STRIP, 0, 4);

        if (_posLoc >= 0)
            _glDisableVertexAttribArray((uint)_posLoc);
        if (_texLoc >= 0)
            _glDisableVertexAttribArray((uint)_texLoc);
    }

    private void ImportDmabufFrame(in DmabufFrame frame)
    {
        Span<int> attribs = stackalloc int[64];
        int n = 0;

        attribs[n++] = EGL_WIDTH;
        attribs[n++] = frame.Width;
        attribs[n++] = EGL_HEIGHT;
        attribs[n++] = frame.Height;
        attribs[n++] = EGL_LINUX_DRM_FOURCC_EXT;
        attribs[n++] = unchecked((int)frame.DrmFormat);

        for (int i = 0; i < frame.PlaneCount; i++)
        {
            var plane = frame.Planes[i];
            if (plane.PlaneIdx >= 4)
                continue;

            int idx = (int)plane.PlaneIdx;
            attribs[n++] = PlaneFdAttrs[idx];
            attribs[n++] = plane.Fd;
            attribs[n++] = PlaneOffsetAttrs[idx];
            attribs[n++] = unchecked((int)plane.Offset);
            attribs[n++] = PlanePitchAttrs[idx];
            attribs[n++] = unchecked((int)plane.Stride);

            ulong mod = ((ulong)plane.ModifierHi << 32) | plane.ModifierLo;
            if (mod != DmabufFormats.DrmFormatModInvalid)
            {
                attribs[n++] = PlaneModLoAttrs[idx];
                attribs[n++] = unchecked((int)plane.ModifierLo);
                attribs[n++] = PlaneModHiAttrs[idx];
                attribs[n++] = unchecked((int)plane.ModifierHi);
            }
        }

        attribs[n++] = EGL_NONE;

        IntPtr newImage;
        fixed (int* pAttribs = attribs)
            newImage = _eglCreateImageKHR(_eglDisplay, IntPtr.Zero, EGL_LINUX_DMA_BUF_EXT, IntPtr.Zero, pAttribs);

        if (newImage == IntPtr.Zero)
        {
            Console.Error.WriteLine(
                $"[DmabufGlView] eglCreateImageKHR failed (err=0x{EglGetError():X}, {frame.Width}x{frame.Height}, fmt=0x{frame.DrmFormat:X}, planes={frame.PlaneCount})");
            return;
        }

        _glBindTexture(GL_TEXTURE_2D, _texture);
        _glEGLImageTargetTexture2DOES(GL_TEXTURE_2D, newImage);

        if (_currentEglImage != IntPtr.Zero)
            _eglDestroyImageKHR(_eglDisplay, _currentEglImage);

        _currentEglImage = newImage;
        _hasTextureContent = true;
    }

    protected override void OnOpenGlDeinit(GlInterface gl)
    {
        ClearFrames();

        if (_currentEglImage != IntPtr.Zero && _eglDestroyImageKHR != null && _eglDisplay != IntPtr.Zero)
        {
            _eglDestroyImageKHR(_eglDisplay, _currentEglImage);
            _currentEglImage = IntPtr.Zero;
        }

        if (_texture != 0 && _glDeleteTextures != null)
        {
            uint tex = _texture;
            _glDeleteTextures(1, &tex);
            _texture = 0;
        }

        if (_vbo != 0 && _glDeleteBuffers != null)
        {
            uint vbo = _vbo;
            _glDeleteBuffers(1, &vbo);
            _vbo = 0;
        }

        if (_program != 0 && _glDeleteProgram != null)
        {
            _glDeleteProgram(_program);
            _program = 0;
        }

        _glReady = false;
        _hasTextureContent = false;
        base.OnOpenGlDeinit(gl);
    }

    private uint CompileShader(int type, string source)
    {
        uint shader = _glCreateShader(type);
        var bytes = Encoding.UTF8.GetBytes(source + "\0");
        fixed (byte* p = bytes)
        {
            byte* pp = p;
            _glShaderSource(shader, 1, &pp, null);
        }
        _glCompileShader(shader);
        return shader;
    }

    private int GetAttribLocation(uint program, string name)
    {
        var bytes = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* p = bytes)
            return _glGetAttribLocation(program, p);
    }

    private int GetUniformLocation(uint program, string name)
    {
        var bytes = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* p = bytes)
            return _glGetUniformLocation(program, p);
    }

    [DllImport("libEGL.so.1", EntryPoint = "eglGetCurrentDisplay")]
    private static extern IntPtr EglGetCurrentDisplay();

    [DllImport("libEGL.so.1", EntryPoint = "eglGetError")]
    private static extern int EglGetError();

    [DllImport("libEGL.so.1", EntryPoint = "eglGetProcAddress")]
    private static extern IntPtr EglGetProcAddress([MarshalAs(UnmanagedType.LPUTF8Str)] string procname);
}
