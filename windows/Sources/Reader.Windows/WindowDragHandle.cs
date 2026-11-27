using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using ScreenPoint = System.Drawing.Point;

namespace Qingdu.Windows;

internal sealed class WindowDragHandle : Border
{
    private nint windowHandle;
    private ScreenPoint dragOffset;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Window.GetWindow(this) is not Window window) return;
        nint handle = new WindowInteropHelper(window).Handle;
        if (!GetCursorPos(out var cursor) || !GetWindowRect(handle, out var frame) || !CaptureMouse()) return;

        windowHandle = handle;
        dragOffset = new ScreenPoint(cursor.X - frame.Left, cursor.Y - frame.Top);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (windowHandle == 0) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            ReleaseMouseCapture();
            return;
        }

        if (GetCursorPos(out var cursor))
            MoveWindow(windowHandle, cursor.X - dragOffset.X, cursor.Y - dragOffset.Y);
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (windowHandle == 0) return;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        windowHandle = 0;
        base.OnLostMouseCapture(e);
    }

    internal static bool MoveWindow(nint handle, int left, int top)
    {
        const uint noSize = 0x0001, noZOrder = 0x0004, noActivate = 0x0010;
        return SetWindowPos(handle, 0, left, top, 0, 0, noSize | noZOrder | noActivate);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out ScreenPoint point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint handle, out WindowRect frame);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint handle, nint insertAfter, int x, int y, int width, int height, uint flags);
}
