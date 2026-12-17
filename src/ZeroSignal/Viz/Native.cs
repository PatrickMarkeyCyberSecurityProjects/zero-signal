using System.Runtime.InteropServices;

namespace ZeroSignal.Viz;

/// <summary>P/Invoke bindings for the libprojectM 4 C API (projectM-4.dll, LGPL-2.1, dynamically linked).</summary>
internal static unsafe class PM
{
    private const string Lib = "projectM-4";

    [DllImport(Lib)] public static extern IntPtr projectm_create();
    [DllImport(Lib)] public static extern void projectm_destroy(IntPtr h);
    [DllImport(Lib)] public static extern void projectm_load_preset_data(IntPtr h, byte* data, [MarshalAs(UnmanagedType.U1)] bool smooth);
    [DllImport(Lib)] public static extern void projectm_get_version_components(out int major, out int minor, out int patch);

    [DllImport(Lib)] public static extern void projectm_set_window_size(IntPtr h, nuint width, nuint height);
    [DllImport(Lib)] public static extern void projectm_set_fps(IntPtr h, int fps);
    [DllImport(Lib)] public static extern void projectm_set_mesh_size(IntPtr h, nuint width, nuint height);
    [DllImport(Lib)] public static extern void projectm_set_aspect_correction(IntPtr h, [MarshalAs(UnmanagedType.U1)] bool enabled);
    [DllImport(Lib)] public static extern void projectm_set_preset_duration(IntPtr h, double seconds);
    [DllImport(Lib)] public static extern void projectm_set_soft_cut_duration(IntPtr h, double seconds);
    [DllImport(Lib)] public static extern void projectm_set_hard_cut_enabled(IntPtr h, [MarshalAs(UnmanagedType.U1)] bool enabled);
    [DllImport(Lib)] public static extern void projectm_set_hard_cut_duration(IntPtr h, double seconds);
    [DllImport(Lib)] public static extern void projectm_set_hard_cut_sensitivity(IntPtr h, float sensitivity);
    [DllImport(Lib)] public static extern void projectm_set_beat_sensitivity(IntPtr h, float sensitivity);
    [DllImport(Lib)] public static extern void projectm_set_preset_locked(IntPtr h, [MarshalAs(UnmanagedType.U1)] bool locked);
    [DllImport(Lib)] public static extern void projectm_set_texture_search_paths(IntPtr h, byte** paths, nuint count);

    [DllImport(Lib)] public static extern uint projectm_pcm_get_max_samples();
    [DllImport(Lib)] public static extern void projectm_pcm_add_float(IntPtr h, float* samples, uint count, int channels);

    [DllImport(Lib)] public static extern void projectm_opengl_render_frame(IntPtr h);

    [DllImport(Lib)] public static extern void projectm_set_preset_switch_requested_event_callback(IntPtr h, delegate* unmanaged[Cdecl]<byte, void*, void> cb, void* user);
    [DllImport(Lib)] public static extern void projectm_set_preset_switch_failed_event_callback(IntPtr h, delegate* unmanaged[Cdecl]<byte*, byte*, void*, void> cb, void* user);
}

internal static unsafe class Gl
{
    [StructLayout(LayoutKind.Sequential)]
    public struct PIXELFORMATDESCRIPTOR
    {
        public ushort nSize, nVersion; public uint dwFlags;
        public byte iPixelType, cColorBits, cRedBits, cRedShift, cGreenBits, cGreenShift, cBlueBits, cBlueShift,
            cAlphaBits, cAlphaShift, cAccumBits, cAccumRedBits, cAccumGreenBits, cAccumBlueBits, cAccumAlphaBits,
            cDepthBits, cStencilBits, cAuxBuffers, iLayerType, bReserved;
        public uint dwLayerMask, dwVisibleMask, dwDamageMask;
    }

    [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll", SetLastError = true)] public static extern int ChoosePixelFormat(IntPtr hdc, ref PIXELFORMATDESCRIPTOR pfd);
    [DllImport("gdi32.dll", SetLastError = true)] public static extern bool SetPixelFormat(IntPtr hdc, int format, ref PIXELFORMATDESCRIPTOR pfd);
    [DllImport("gdi32.dll")] public static extern bool SwapBuffers(IntPtr hdc);
    [DllImport("opengl32.dll", SetLastError = true)] public static extern IntPtr wglCreateContext(IntPtr hdc);
    [DllImport("opengl32.dll")] public static extern bool wglDeleteContext(IntPtr hglrc);
    [DllImport("opengl32.dll", SetLastError = true)] public static extern bool wglMakeCurrent(IntPtr hdc, IntPtr hglrc);
    [DllImport("opengl32.dll", CharSet = CharSet.Ansi)] public static extern IntPtr wglGetProcAddress(string name);
    [DllImport("opengl32.dll")] public static extern IntPtr glGetString(uint name);
    [DllImport("opengl32.dll")] public static extern void glViewport(int x, int y, int w, int h);
    [DllImport("opengl32.dll")] public static extern void glClearColor(float r, float g, float b, float a);
    [DllImport("opengl32.dll")] public static extern void glClear(uint mask);

    // projectM 4.1 uses GLEW for its OpenGL entry points and expects the host to initialise it
    // (same glew32.dll instance) once a context is current.
    [DllImport("glew32.dll")] public static extern uint glewInit();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandleW(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] public static extern IntPtr GetProcAddress(IntPtr module, string name);

    [DllImport("kernel32.dll")] public static extern IntPtr CreateWaitableTimerExW(IntPtr attrs, IntPtr name, uint flags, uint access);
    [DllImport("kernel32.dll")] public static extern bool SetWaitableTimer(IntPtr timer, ref long dueTime, int period, IntPtr routine, IntPtr arg, bool resume);
    [DllImport("kernel32.dll")] public static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);
}
