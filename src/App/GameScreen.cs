using System.Diagnostics;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace AssemblyDesk;

/// <summary>One instance per run, used from one worker thread. Points are fractions
/// of the Roblox client area, measured from its upper left corner.</summary>
internal sealed unsafe class GameScreen : IMenuDriver, IDisposable
{
    private readonly record struct Client(int X, int Y, int W, int H);

    private readonly Reader reader;
    private readonly Func<bool> cancelled;
    private readonly UserInput input = new();
    /// <summary>The last look. Its picture lives until the next one.</summary>
    private Menu? shown;
    private nint window;
    private Client client;
    private int startKeys, frameMouse;

    public GameScreen(Reader reader, Func<bool> cancelled)
    {
        this.reader = reader;
        this.cancelled = cancelled;
        Native.timeBeginPeriod(1);
    }

    public void Dispose()
    {
        Native.timeEndPeriod(1);
        shown?.Panel?.Dispose();
        input.Dispose();
    }

    private static string ForegroundName(nint hwnd)
    {
        if (hwnd == 0) return "";
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return ""; }
    }

    public static bool RobloxInFront => ForegroundName(Native.GetForegroundWindow()).StartsWith("RobloxPlayer", StringComparison.OrdinalIgnoreCase);

    private static Client? Measure(nint hwnd)
    {
        var origin = new Native.POINT();
        if (Native.IsIconic(hwnd) || !Native.GetClientRect(hwnd, out var r) || !Native.ClientToScreen(hwnd, ref origin)) return null;
        return new Client(origin.X, origin.Y, r.Right, r.Bottom);
    }

    // The bounds of all monitors together.
    private static Client Desktop() => new(Native.GetSystemMetrics(76), Native.GetSystemMetrics(77),
                                           Native.GetSystemMetrics(78), Native.GetSystemMetrics(79));

    /// <summary>For the countdown, before any window is pinned.</summary>
    public void Pause(double seconds)
    {
        var end = Stopwatch.GetTimestamp() + (long)(seconds * Stopwatch.Frequency);
        while (Stopwatch.GetTimestamp() < end)
        {
            if (cancelled()) throw new Halt("Countdown stopped.", Cause.User);
            Thread.Sleep(30);
        }
    }

    /// <summary>Wait for the switch to finish, then pin the window for the whole run.</summary>
    public void WaitForRoblox()
    {
        Client? previous = null;
        nint previousWindow = 0;
        var stable = 0;
        var front = "";
        for (var i = 0; i < 32; i++)
        {
            if (cancelled()) throw new Halt("Stopped before the first screen check.", Cause.User);
            var hwnd = Native.GetForegroundWindow();
            front = ForegroundName(hwnd);
            var now = RobloxInFront ? Measure(hwnd) : null;
            stable = now != null && now == previous && hwnd == previousWindow ? stable + 1 : 0;
            if (stable >= 3 && now is { } c)
            {
                var d = Desktop();
                if (c.W < 500 || c.H < 360) throw new Halt("The Roblox window is too small. Make it larger and retry.", Cause.Window);
                if (c.X < d.X || c.Y < d.Y || c.X + c.W > d.X + d.W || c.Y + c.H > d.Y + d.H)
                    throw new Halt("Part of the Roblox window is off the screen. Move it fully into view and retry.", Cause.Window);
                (window, client, startKeys, frameMouse) = (hwnd, c, input.Keys, input.Mouse);
                return;
            }
            (previous, previousWindow) = (now, hwnd);
            Thread.Sleep(100);
        }
        throw new Halt(front.StartsWith("RobloxPlayer", StringComparison.OrdinalIgnoreCase)
            ? "Roblox is active but its window keeps changing. Let it settle and retry."
            : $"Roblox wasn’t in front{(front == "" ? "" : $" ({front} was)")}. Switch to Roblox during the countdown and keep the factory menu open.", Cause.Focus);
    }

    private void Check()
    {
        if (cancelled()) throw new Halt("Stopped by user.", Cause.User);
        if (input.Keys != startKeys) throw new Halt("Stopped by keyboard input.", Cause.Input);
        if (!Native.GetCursorPos(out var c)) throw new Halt("Couldn’t read the pointer position. Unlock the screen and retry.", Cause.Capture);
        if (c.X is >= 0 and < 14 && c.Y is >= 0 and < 14) throw new Halt("Stopped by moving the pointer to the corner.", Cause.User);
        if (Native.GetForegroundWindow() != window) throw new Halt("Roblox lost focus. Bring it to the front before continuing.", Cause.Focus);
        if (Measure(window) != client) throw new Halt("Roblox moved or resized. Keep the game window still and retry.", Cause.Window);
    }

    private void VerifyMouse()
    {
        if (input.Mouse != frameMouse) throw new Halt("The mouse or scroll wheel was used. Check the menu before continuing.", Cause.Input);
    }

    private Native.POINT Place(Pt p)
    {
        if (p.X is < 0 or >= 1 || p.Y is < 0 or >= 1) throw new Halt("No verified on-screen target.", Cause.Button);
        return new Native.POINT { X = client.X + (int)(p.X * client.W), Y = client.Y + (int)(p.Y * client.H) };
    }

    private void VerifyTarget(Native.POINT p)
    {
        var hit = Native.GetAncestor(Native.WindowFromPoint(p), 2);
        if (hit == window) return;
        var name = ForegroundName(hit);
        throw new Halt($"{(name == "" ? "Another window" : name)} would receive the click. Move it away from the game and retry.", Cause.Covered);
    }

    public void VerifyRecipient(Pt point)
    {
        Check();
        VerifyTarget(Place(point));
    }

    public void Wait(double seconds)
    {
        var end = Stopwatch.GetTimestamp() + (long)(seconds * Stopwatch.Frequency);
        while (true)
        {
            Check();
            var left = (end - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency;
            if (left <= 0) return;
            Thread.Sleep((int)Math.Clamp(Math.Ceiling(left), 1, 30));
        }
    }

    public double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// <summary>A failed capture or an unreadable picture doesn't end the run. The caller keeps its
    /// own count until the menu is back. Anything the user does still stops it.</summary>
    public Menu? Inspect()
    {
        Check();
        frameMouse = input.Mouse;
        SKBitmap? frame = null;
        Menu menu;
        try
        {
            frame = Capture(client);
            menu = Menu.Locate(frame, reader, shown?.Factory == null ? null : shown.Area);
            frame.Dispose();
        }
        catch (Halt e)
        {
            // Without a picture there was nothing to look at. With one, no menu was found in it.
            menu = frame == null ? Menu.Missing(null, e.Message) : Menu.Missing(frame, lost: Menu.Disconnected(reader.Labels(frame)));
        }
        try
        {
            Check();
            VerifyMouse();
        }
        catch
        {
            menu.Panel?.Dispose();
            throw;
        }
        shown?.Panel?.Dispose();
        return shown = menu;
    }

    public Storage? Reread(Menu menu, Func<Storage, bool> accept) => menu.Panel == null ? null : reader.Reread(menu.Panel, menu.Labels, accept);
    public bool Agree(Menu menu, Storage storage) => menu.Panel != null && reader.Agree(menu.Panel, menu.Labels, storage);

    public BuildPlace? Place(Menu menu)
    {
        Check();
        if (menu.Factory == null) return null;
        int left = (int)Math.Round(menu.Area.X * client.W), top = (int)Math.Round(menu.Area.Y * client.H);
        var part = new Client(client.X + left, client.Y + top, Math.Min(client.W - left, (int)Math.Round(menu.Area.W * client.W)), Math.Min(client.H - top, (int)Math.Round(menu.Area.H * client.H)));
        try
        {
            using var frame = Capture(part);
            using var panel = Menu.Scaled(frame, SKRectI.Create(part.W, part.H), (int)Math.Round((double)Menu.Width * part.H / part.W));
            return FactoryReader.Place(panel, menu.Area);
        }
        catch (Halt halt) when (halt.Cause == Cause.Capture) { return null; }
    }

    // Only the Roblox client area or a part of it is copied, and the picture never leaves memory.
    private static SKBitmap Capture(Client client)
    {
        var screen = Native.GetDC(0);
        nint memory = 0, dib = 0, old = 0;
        try
        {
            memory = Native.CreateCompatibleDC(screen);
            var info = new Native.BITMAPINFOHEADER
            {
                Size = (uint)sizeof(Native.BITMAPINFOHEADER), Width = client.W, Height = -client.H, Planes = 1, BitCount = 32,
            };
            dib = Native.CreateDIBSection(memory, &info, 0, out var bits, 0, 0);
            if (dib == 0 || bits == 0) throw new Halt("Couldn’t prepare a screen picture.", Cause.Capture);
            old = Native.SelectObject(memory, dib);
            if (!Native.BitBlt(memory, 0, 0, client.W, client.H, screen, client.X, client.Y, 0x00CC0020))
                throw new Halt("Couldn’t read the screen. Unlock it and retry.", Cause.Capture);
            Native.GdiFlush();
            var bitmap = new SKBitmap(new SKImageInfo(client.W, client.H, SKColorType.Bgra8888, SKAlphaType.Opaque));
            for (var y = 0; y < client.H; y++)
                Buffer.MemoryCopy((byte*)bits + (long)y * client.W * 4, (byte*)bitmap.GetPixels() + (long)y * bitmap.RowBytes, bitmap.RowBytes, client.W * 4);
            return bitmap;
        }
        finally
        {
            if (old != 0) Native.SelectObject(memory, old);
            if (dib != 0) Native.DeleteObject(dib);
            if (memory != 0) Native.DeleteDC(memory);
            if (screen != 0) Native.ReleaseDC(0, screen);
        }
    }

    private static void Send(uint flags, int dx = 0, int dy = 0, int data = 0)
    {
        var e = new Native.INPUT { Type = 0, Mouse = new Native.MOUSEINPUT { Dx = dx, Dy = dy, Data = unchecked((uint)data), Flags = flags } };
        if (Native.SendInput(1, &e, sizeof(Native.INPUT)) != 1)
            throw new Halt("Windows blocked the mouse input. If Roblox runs as administrator, start it normally.", Cause.Input);
    }

    private static void Move(Native.POINT p)
    {
        // Absolute coordinates cover the whole virtual desktop as 0...65535.
        // Aim at the middle of the pixel so rounding cannot land beside it.
        var d = Desktop();
        Send(0x0001 | 0x8000 | 0x4000, (int)(((p.X - d.X) * 2L + 1) * 65536 / (2L * d.W)), (int)(((p.Y - d.Y) * 2L + 1) * 65536 / (2L * d.H)));
    }

    private static bool Near(Native.POINT p) =>
        Native.GetCursorPos(out var c) && Math.Abs(c.X - p.X) <= 4 && Math.Abs(c.Y - p.Y) <= 4;

    private Native.POINT Aim(Pt point)
    {
        var here = Place(point);
        Check();
        VerifyMouse();
        VerifyTarget(here);
        // Two movements, so the game notices the pointer even if it was already there.
        Move(new Native.POINT { X = here.X - 3, Y = here.Y });
        Wait(0.02);
        Move(here);
        Wait(0.06);
        VerifyTarget(here);
        if (!Near(here)) throw new Halt("The pointer moved away from the target.", Cause.Input);
        return here;
    }

    public void Click(Pt point) => Burst(point, 1, 0.045, () => { });

    /// <summary>Every click repeats the window, focus, stop and pointer checks.</summary>
    public void Burst(Pt point, int count, double gap, Action sent)
    {
        var here = Aim(point);
        // Hold for at least one 60 Hz game frame, longer after skipped clicks.
        var hold = (int)(Math.Clamp(gap, 0.018, 0.045) * 1000);
        for (var n = 0; n < count; n++)
        {
            Check();
            VerifyMouse();
            VerifyTarget(here);
            if (!Near(here)) throw new Halt("The pointer moved away from the target.", Cause.Input);
            Send(0x0002);
            try { Thread.Sleep(hold); }
            finally
            {
                // If the release fails, the press may still have counted.
                try { Send(0x0004); }
                finally { sent(); }
            }
            if (n + 1 < count) Wait(gap);
        }
    }

    public void Scroll(int lines, Pt point)
    {
        Aim(point);
        VerifyMouse();
        // One wheel notch at a time, as a physical wheel would send them.
        for (var i = 0; i < Math.Abs(lines); i++)
        {
            Send(0x0800, data: Math.Sign(lines) * 120);
            if (i + 1 < Math.Abs(lines)) Wait(0.012);
        }
    }
}
