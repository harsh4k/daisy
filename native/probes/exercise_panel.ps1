Add-Type -TypeDefinition @'
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

public static class ProbePanel {
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string name, string title);
    [DllImport("user32")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32")]
    private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32")]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr w, IntPtr l,
        uint flags, uint timeout, out IntPtr result);

    private static long Signal(IntPtr window, uint message, int location = 0) {
        var timer = Stopwatch.StartNew();
        IntPtr result;
        if (SendMessageTimeout(window, message, IntPtr.Zero, (IntPtr)location, 2, 1000, out result) == IntPtr.Zero)
            throw new InvalidOperationException("The Daisy panel did not respond.");
        return timer.ElapsedMilliseconds;
    }

    private static long Click(IntPtr window, int x, int y, uint dpi) {
        int row = (int)Math.Round(y * dpi / 96.0);
        int column = (int)Math.Round(x * dpi / 96.0);
        return Signal(window, 0x0202, (row << 16) | column);
    }

    public static long[] Run(int process, int seconds) {
        if (SetThreadDpiAwarenessContext((IntPtr)(-4)) == IntPtr.Zero)
            throw new InvalidOperationException("The test could not enable physical-pixel coordinates.");
        var waiting = Stopwatch.StartNew();
        IntPtr window = IntPtr.Zero;
        while (waiting.ElapsedMilliseconds < 2000) {
            IntPtr candidate = FindWindow("DaisyNativeIsland", "Daisy Native");
            uint owner;
            if (candidate != IntPtr.Zero && GetWindowThreadProcessId(candidate, out owner) != 0 &&
                owner == process && GetDpiForWindow(candidate) > 0) {
                window = candidate;
                break;
            }
            Thread.Sleep(40);
        }
        if (window == IntPtr.Zero) throw new InvalidOperationException("The audio probe did not display its pill.");
        Thread.Sleep(150);
        uint dpi = GetDpiForWindow(window);
        int cycles = 0;
        long worst = 0;
        waiting.Restart();
        while (waiting.ElapsedMilliseconds < (seconds - 2) * 1000 && cycles < 50) {
            worst = Math.Max(worst, Signal(window, 0x02A1));
            Rect panel;
            if (!GetClientRect(window, out panel) || panel.Bottom < 200 * dpi / 96)
                throw new InvalidOperationException("The Daisy panel failed to expand at " + dpi + " DPI (" + panel.Bottom + " px high).");
            int logicalWidth = (int)Math.Round(panel.Right * 96.0 / dpi);
            worst = Math.Max(worst, Click(window, logicalWidth - 86, 181, dpi));
            Thread.Sleep(300);
            worst = Math.Max(worst, Click(window, 45, 24, dpi));
            worst = Math.Max(worst, Click(window, 86, 181, dpi));
            Thread.Sleep(300);
            worst = Math.Max(worst, Signal(window, 0x02A3));
            if (!GetClientRect(window, out panel) || panel.Bottom > 50 * dpi / 96)
                throw new InvalidOperationException("The Daisy panel failed to collapse.");
            ++cycles;
        }
        return new[] { (long)cycles, worst };
    }
}
'@
