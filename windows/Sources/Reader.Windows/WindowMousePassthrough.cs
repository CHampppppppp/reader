using System.Runtime.InteropServices;

namespace Qingdu.Windows;

internal static class WindowMousePassthrough
{
    private const int ExtendedStyle = -20;
    private const int Transparent = 0x20;
    private const int Layered = 0x80000;

    internal static bool TrySet(nint window, bool enabled)
    {
        nint style = GetWindowLongPtr(window, ExtendedStyle);
        if ((style & Layered) == 0) return false;
        nint next = enabled ? style | Transparent : style & ~Transparent;
        if (next == style) return true;
        return SetWindowLongPtr(window, ExtendedStyle, next) != 0 || Marshal.GetLastPInvokeError() == 0;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);
}
