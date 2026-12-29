using System.Runtime.InteropServices;

namespace AssemblyDesk;

internal static unsafe partial class Native
{
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct MSG { public nint Hwnd; public uint Message; public nint W, L; public uint Time; public POINT Pt; public uint Private; }
    [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int Dx, Dy; public uint Data, Flags, Time; public nuint Extra; }
    // The native union's largest member is MOUSEINPUT, so this layout is exact.
    [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint Type; public MOUSEINPUT Mouse; }
    [StructLayout(LayoutKind.Sequential)] public struct MSLLHOOKSTRUCT { public POINT Pt; public uint Data, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] public struct KBDLLHOOKSTRUCT { public uint Vk, Scan, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint Size; public int Width, Height; public ushort Planes, BitCount;
        public uint Compression, SizeImage; public int XPels, YPels; public uint ClrUsed, ClrImportant;
    }

    [LibraryImport("user32")] public static partial nint GetForegroundWindow();
    [LibraryImport("user32")] public static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetClientRect(nint hwnd, out RECT rect);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool ClientToScreen(nint hwnd, ref POINT point);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsIconic(nint hwnd);
    [LibraryImport("user32")] public static partial nint WindowFromPoint(POINT point);
    [LibraryImport("user32")] public static partial nint GetAncestor(nint hwnd, uint flags);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetCursorPos(out POINT point);
    [LibraryImport("user32")] public static partial int GetSystemMetrics(int index);
    [LibraryImport("user32", SetLastError = true)] public static partial uint SendInput(uint count, INPUT* inputs, int size);
    [LibraryImport("user32")] public static partial nint GetDC(nint hwnd);
    [LibraryImport("user32")] public static partial int ReleaseDC(nint hwnd, nint dc);
    [LibraryImport("gdi32")] public static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32")] public static partial nint CreateDIBSection(nint dc, BITMAPINFOHEADER* info, uint usage, out nint bits, nint section, uint offset);
    [LibraryImport("gdi32")] public static partial nint SelectObject(nint dc, nint obj);
    [LibraryImport("gdi32")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DeleteObject(nint obj);
    [LibraryImport("gdi32")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DeleteDC(nint dc);
    [LibraryImport("gdi32")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GdiFlush();
    [LibraryImport("gdi32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool BitBlt(nint dst, int x, int y, int w, int h, nint src, int sx, int sy, uint op);
    [LibraryImport("user32", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    public static partial nint SetWindowsHookEx(int id, delegate* unmanaged[Stdcall]<int, nint, nint, nint> proc, nint module, uint thread);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool UnhookWindowsHookEx(nint hook);
    [LibraryImport("user32")] public static partial nint CallNextHookEx(nint hook, int code, nint w, nint l);
    [LibraryImport("user32", EntryPoint = "GetMessageW")] public static partial int GetMessage(out MSG msg, nint hwnd, uint min, uint max);
    [LibraryImport("user32", EntryPoint = "PeekMessageW")] public static partial int PeekMessage(out MSG msg, nint hwnd, uint min, uint max, uint remove);
    [LibraryImport("user32", EntryPoint = "PostThreadMessageW")] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool PostThreadMessage(uint thread, uint msg, nint w, nint l);
    [LibraryImport("kernel32")] public static partial uint GetCurrentThreadId();
    [LibraryImport("kernel32")] public static partial uint SetThreadExecutionState(uint flags);
    [LibraryImport("kernel32", EntryPoint = "GetModuleHandleW")] public static partial nint GetModuleHandle(nint name);
    [LibraryImport("winmm")] public static partial uint timeBeginPeriod(uint ms);
    [LibraryImport("winmm")] public static partial uint timeEndPeriod(uint ms);
    [LibraryImport("user32", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int MessageBox(nint hwnd, string text, string title, uint type);
}

/// <summary>Counts key presses, clicks and wheel turns made by the person at the
/// computer while a run is active. Records no key names, and ignores input sent
/// by programs, including this one.</summary>
internal sealed unsafe class UserInput : IDisposable
{
    private static int keys, mouse;
    private readonly Thread thread;
    private uint threadId;
    private bool installed;

    public int Keys => Volatile.Read(ref keys);
    public int Mouse => Volatile.Read(ref mouse);

    public UserInput()
    {
        using var ready = new ManualResetEventSlim();
        thread = new Thread(() =>
        {
            threadId = Native.GetCurrentThreadId();
            Native.PeekMessage(out _, 0, 0, 0, 0); // creates the queue used by Dispose
            var module = Native.GetModuleHandle(0);
            var k = Native.SetWindowsHookEx(13, &OnKey, module, 0);
            var m = Native.SetWindowsHookEx(14, &OnMouse, module, 0);
            installed = k != 0 && m != 0;
            ready.Set();
            while (installed && Native.GetMessage(out _, 0, 0, 0) > 0) { }
            if (k != 0) Native.UnhookWindowsHookEx(k);
            if (m != 0) Native.UnhookWindowsHookEx(m);
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "User input" };
        thread.Start();
        ready.Wait();
        if (!installed) throw new Halt("Couldn’t watch for the Esc key, so nothing was started. Restart the app and try again.");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static nint OnKey(int code, nint w, nint l)
    {
        if (code >= 0 && w is 0x100 or 0x104 && (((Native.KBDLLHOOKSTRUCT*)l)->Flags & 0x10) == 0) Interlocked.Increment(ref keys);
        return Native.CallNextHookEx(0, code, w, l);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static nint OnMouse(int code, nint w, nint l)
    {
        // Left, right, middle and side buttons, plus both wheels.
        if (code >= 0 && w is 0x201 or 0x204 or 0x207 or 0x20B or 0x20A or 0x20E && (((Native.MSLLHOOKSTRUCT*)l)->Flags & 1) == 0)
            Interlocked.Increment(ref mouse);
        return Native.CallNextHookEx(0, code, w, l);
    }

    public void Dispose()
    {
        if (installed) Native.PostThreadMessage(threadId, 0x12, 0, 0);
        thread.Join(1000);
    }
}
