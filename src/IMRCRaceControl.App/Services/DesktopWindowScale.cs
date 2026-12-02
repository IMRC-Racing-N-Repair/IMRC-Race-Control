using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using IMRCRaceControl.Core;

namespace IMRCRaceControl.Services;

// Per-monitor aware WPF windows normally multiply content by Windows DPI.
// These two timing displays instead use a 96-DPI physical-pixel baseline.
internal static class DesktopWindowScale
{
    public static void Attach(Window window, FrameworkElement root, Action<bool>? compactChanged = null)
    {
        var minimumWidth = window.MinWidth;
        var minimumHeight = window.MinHeight;
        var designWidth = window.Width;
        var designHeight = window.Height;
        var hwnd = IntPtr.Zero;
        var lastLayout = default(DesktopDisplayLayout?);
        var fitted = false;

        void UpdateContent(DpiScale? newDpi = null)
        {
            var dpi = newDpi ?? VisualTreeHelper.GetDpi(window);
            var width = window.ActualWidth * dpi.DpiScaleX;
            var height = window.ActualHeight * dpi.DpiScaleY;
            if (hwnd != IntPtr.Zero && GetClientRect(hwnd, out var client))
            {
                width = client.Right - client.Left;
                height = client.Bottom - client.Top;
            }
            var layout = DesktopDisplayLayout.Resolve(dpi.DpiScaleX, dpi.DpiScaleY, width, height);
            if (lastLayout == layout) return;
            var previous = lastLayout;
            lastLayout = layout;
            root.LayoutTransform = new ScaleTransform(layout.ScaleX, layout.ScaleY);
            if (previous?.Compact != layout.Compact) compactChanged?.Invoke(layout.Compact);
        }

        void UpdateWindowBounds(DpiScale dpi, bool initial)
        {
            if (!TryWorkArea(hwnd, out var work)) return;
            var width = work.Right - work.Left;
            var height = work.Bottom - work.Top;
            // Restore the design minima in physical pixels after a monitor/DPI change.
            window.MinWidth = DesktopDisplayLayout.WindowDips(minimumWidth, width, dpi.DpiScaleX);
            window.MinHeight = DesktopDisplayLayout.WindowDips(minimumHeight, height, dpi.DpiScaleY);
            if (initial && window.WindowState == WindowState.Normal)
            {
                window.Width = DesktopDisplayLayout.WindowDips(designWidth, width, dpi.DpiScaleX);
                window.Height = DesktopDisplayLayout.WindowDips(designHeight, height, dpi.DpiScaleY);
            }
        }

        void FitToWorkArea(bool center)
        {
            if (window.WindowState != WindowState.Normal || hwnd == IntPtr.Zero ||
                !TryWorkArea(hwnd, out var work) || !GetWindowRect(hwnd, out var current)) return;
            var width = Math.Min(current.Right - current.Left, work.Right - work.Left);
            var height = Math.Min(current.Bottom - current.Top, work.Bottom - work.Top);
            var x = center ? work.Left + (work.Right - work.Left - width) / 2 :
                Math.Clamp(current.Left, work.Left, work.Right - width);
            var y = center ? work.Top + (work.Bottom - work.Top - height) / 2 :
                Math.Clamp(current.Top, work.Top, work.Bottom - height);
            if (x != current.Left || y != current.Top || width != current.Right-current.Left || height != current.Bottom-current.Top)
                SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height, 0x0010 | 0x0004);
            UpdateContent();
        }

        window.SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(window).Handle;
            var dpi = VisualTreeHelper.GetDpi(window);
            UpdateWindowBounds(dpi, true);
            UpdateContent(dpi);
        };
        window.ContentRendered += (_, _) =>
        {
            if (fitted) return;
            fitted = true;
            FitToWorkArea(true);
        };
        window.SizeChanged += (_, _) => UpdateContent();
        window.DpiChanged += (_, e) =>
        {
            UpdateWindowBounds(e.NewDpi, false);
            UpdateContent(e.NewDpi);
            window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => FitToWorkArea(false)));
        };
    }

    private static bool TryWorkArea(IntPtr window, out NativeRect work)
    {
        var monitor = MonitorFromWindow(window, 2); // nearest monitor, including secondary displays
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
        {
            work = info.Work;
            return true;
        }
        work = default;
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public int Flags; }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
}
