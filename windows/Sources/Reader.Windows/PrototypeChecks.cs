using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Qingdu.Windows;

internal static class PrototypeChecks
{
    internal static void VerifyHiddenStartup(ReadingWindow window)
    {
        Check(ReaderKeys.VisibilityKey == 0x26 && ReaderKeys.VisibilityModifiers == 0x4002,
            "Ctrl + Up Arrow global binding with repeat suppression");
        Check(ReaderKeys.HidesReader(Key.Up, ModifierKeys.None, true), "focused Up hides");
        Check(!ReaderKeys.HidesReader(Key.Up, ModifierKeys.None, false), "inactive Up does not hide");
        Check(!ReaderKeys.HidesReader(Key.Up, ModifierKeys.Control, true), "Ctrl Up remains global");
        Check(!ReaderKeys.HidesReader(Key.Left, ModifierKeys.None, true), "Left remains page input");
        Check(ReaderKeys.ReturnsToBooks(Key.Down, ModifierKeys.None, true), "plain Down returns while active");
        foreach (var key in new[] { Key.Left, Key.Right, Key.Up, Key.Escape })
            Check(!ReaderKeys.ReturnsToBooks(key, ModifierKeys.None, true), "other keys pass to webpage");
        foreach (var modifier in new[] { ModifierKeys.Alt, ModifierKeys.Control, ModifierKeys.Shift, ModifierKeys.Windows })
            Check(!ReaderKeys.ReturnsToBooks(Key.Down, modifier, true), "modified Down is not intercepted");
        Check(!ReaderKeys.ReturnsToBooks(Key.Down, ModifierKeys.None, false), "inactive window does not return");
        var wheel = new WheelPagingState();
        Check(wheel.Consume(-60, 1, true) is null && wheel.Consume(-60, 1.1, true) == 1, "wheel accumulation and next");
        wheel.ClearMotion();
        Check(wheel.Consume(-120, 1.2, true) is null, "wheel throttle");
        Check(wheel.Consume(120, 2, true) == -1, "wheel previous");
        Check(wheel.Consume(-120, 3, false) is null, "unfocused wheel ignored");
        IntPtr handle = new WindowInteropHelper(window).Handle;
        Check(handle != IntPtr.Zero && !window.IsVisible && !IsWindowVisible(handle) && !window.IsActive,
            "hidden startup before explicit restore");
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(System.Drawing.Point point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    internal static async Task RunAsync(ReadingWindow window, WebView2CompositionControl browser, string script)
    {
        VerifyPreferences();
        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var core = browser.CoreWebView2;
        core.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
        core.Navigate(ReadingWindow.FixtureUrl);
        Check(await loaded.Task.WaitAsync(TimeSpan.FromSeconds(20)), "fixture navigation");
        await core.ExecuteScriptAsync(script);
        string result = await core.ExecuteScriptAsync("""
            (() => {
              const text = document.querySelector('#text'), style = getComputedStyle(text);
              document.dispatchEvent(new KeyboardEvent('keydown', {key:'ArrowRight'}));
              return style.color === 'rgb(212, 175, 55)' &&
                style.fontFamily.includes('Microsoft YaHei') &&
                style.textShadow === 'none' &&
                window.firstLayout.font === style.fontFamily &&
                window.firstLayout.height === style.lineHeight &&
                window.firstLayout.margin === style.marginBottom &&
                parseFloat(style.lineHeight) === 22 * 1.55 &&
                getComputedStyle(document.querySelector('.renderTarget_pager_button')).display === 'none' &&
                getComputedStyle(document.querySelector('.readerTopBar')).visibility === 'hidden' &&
                getComputedStyle(document.querySelector('#outside')).color === 'rgb(20, 40, 60)' &&
                document.querySelectorAll('#qingdu-appearance').length === 1 &&
                document.querySelectorAll('#qingdu-text-filters').length === 1 && window.turns === 1;
            })()
            """);
        Check(result == "true", "DOM appearance and first measurement");
        await VerifyWindowMoveAsync(window, core);
        await VerifyWheelRoutingAsync(window, browser);
        var closeButton = ((Grid)window.Content).Children.OfType<Button>().Single();
        Check(closeButton.IsVisible, "mouse hide button is visible by default");
        closeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!window.IsVisible, "mouse hide button hides the window");
        window.Restore();
        Check(await core.ExecuteScriptAsync("rangeReviewUsesTheme()") == "true",
            "range review popup uses its dark and light theme colors");
        await VerifyMousePassthroughAsync(window, closeButton);
        using var pixels = new MemoryStream();
        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, pixels);
        pixels.Position = 0;
        using var bitmap = new Bitmap(pixels);
        string widthJson = await core.ExecuteScriptAsync("innerWidth");
        double scale = bitmap.Width / double.Parse(widthJson, System.Globalization.CultureInfo.InvariantCulture);
        string glyphJson = await core.ExecuteScriptAsync("""
            ['glyphCanvas', 'glyphReference'].flatMap(id => {
              const r = document.getElementById(id).getBoundingClientRect();
              return [r.left, r.top];
            })
            """);
        var glyphPositions = JsonSerializer.Deserialize<double[]>(glyphJson);
        Check(glyphPositions is { Length: 4 }, "glyph fixture coordinates");
        var gold = bitmap.GetPixel((int)(60 * scale), (int)(370 * scale));
        var reference = bitmap.GetPixel((int)(185 * scale), (int)(370 * scale));
        Check(Math.Abs(gold.R - reference.R) < 6 && Math.Abs(gold.G - reference.G) < 6 &&
            Math.Abs(gold.B - reference.B) < 6 && gold.A > 240, "canvas gold pixels");
        Check(bitmap.GetPixel(bitmap.Width - 5, bitmap.Height - 5).A == 0, "WebView transparent pixels");
        VerifyGlyphAlpha(bitmap, scale, glyphPositions!);

        foreach (var color in ReadingColor.Choices)
        {
            await window.ChangeTextColorAsync(color);
            string colorResult = await core.ExecuteScriptAsync("""
                (() => {
                  document.querySelector('#reference').style.backgroundColor = 'COLOR';
                  const style = getComputedStyle(document.querySelector('#text'));
                  return style.color === getComputedStyle(document.querySelector('#reference')).backgroundColor &&
                    window.firstLayout.height === style.lineHeight && window.firstLayout.margin === style.marginBottom &&
                    getComputedStyle(document.querySelector('#outside')).color === 'rgb(20, 40, 60)' &&
                    getComputedStyle(document.querySelector('#illustration')).filter === 'none' &&
                    document.querySelectorAll('#qingdu-text-filters').length === 1;
                })()
                """.Replace("COLOR", color.Hex));
            Check(colorResult == "true", "changed DOM color and stable layout: " + color.Label);
            Check(await core.ExecuteScriptAsync("rangeReviewUsesTheme()") == "true",
                "range review popup retains theme colors after changing the reading color");
            await Task.Delay(100);
            using var changedPixels = new MemoryStream();
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, changedPixels);
            changedPixels.Position = 0;
            using var changed = new Bitmap(changedPixels);
            VerifyGlyphAlpha(changed, scale, glyphPositions!);
            var textPixel = changed.GetPixel((int)(60 * scale), (int)(370 * scale));
            var swatch = changed.GetPixel((int)(185 * scale), (int)(370 * scale));
            Check(Math.Abs(textPixel.R - swatch.R) < 6 && Math.Abs(textPixel.G - swatch.G) < 6 &&
                Math.Abs(textPixel.B - swatch.B) < 6 && textPixel.A > 240, "changed canvas pixels: " + color.Label);
            var illustration = changed.GetPixel((int)(225 * scale), (int)(370 * scale));
            var pictureReference = changed.GetPixel((int)(255 * scale), (int)(370 * scale));
            Check(Math.Abs(illustration.R - pictureReference.R) < 6 && Math.Abs(illustration.G - pictureReference.G) < 6 &&
                Math.Abs(illustration.B - pictureReference.B) < 6 && illustration.A > 240, "illustration retains original pixels");
        }
        var reloaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        core.NavigationCompleted += (_, e) => reloaded.TrySetResult(e.IsSuccess);
        core.Reload();
        Check(await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(10)), "reload with selected color");
        Check(await core.ExecuteScriptAsync("window.firstLayout.color === 'rgb(130, 177, 255)'") == "true",
            "selected color installed before page script on next navigation");
        await core.ExecuteScriptAsync(script.Replace("\"textColor\":\"#D4AF37\"", "\"textColor\":\"invalid\""));
        Check(await core.ExecuteScriptAsync("getComputedStyle(document.querySelector('#text')).color === 'rgb(212, 175, 55)'") == "true",
            "invalid script color falls back to gold");

        var busy = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var idle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        core.WebMessageReceived += (_, e) =>
        {
            if (e.Source != ReadingWindow.FixtureUrl) return;
            string message = e.TryGetWebMessageAsString();
            if (message == "busy") busy.TrySetResult(true);
            if (message == "idle") idle.TrySetResult(true);
        };
        Task execution = core.ExecuteScriptAsync("setTimeout(window.startBusy, 0)");
        await busy.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);
        Check(!idle.Task.IsCompleted, "page is busy before hide");
        var timer = Stopwatch.StartNew();
        window.ToggleVisibility();
        timer.Stop();
        Check(!window.IsVisible && timer.ElapsedMilliseconds < 500 && !idle.Task.IsCompleted, "native hide while busy");
        Console.WriteLine($"Native hide: {timer.Elapsed.TotalMilliseconds:F2} ms (not end-to-end keyboard latency)");
        window.Restore();
        Check(window.IsVisible, "restore");
        await execution.WaitAsync(TimeSpan.FromSeconds(5));
        await idle.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Console.WriteLine("PASS: offline prototype checks; desktop composition and input still require manual verification.");
    }

    private static async Task VerifyWindowMoveAsync(ReadingWindow window, CoreWebView2 core)
    {
        const string geometry = "JSON.stringify([innerWidth, innerHeight, window.turns])";
        string initialGeometry = await core.ExecuteScriptAsync(geometry);
        nint handle = new WindowInteropHelper(window).Handle;
        var origin = window.PointToScreen(new System.Windows.Point());
        double width = window.ActualWidth, height = window.ActualHeight;
        int left = (int)origin.X, top = (int)origin.Y;
        var target = new System.Windows.Point(left + 24, top + 16);
        try
        {
            Check(WindowDragHandle.MoveWindow(handle, (int)target.X, (int)target.Y), "move reader window");
            Check(window.PointToScreen(new System.Windows.Point()) == target, "window position follows drag");
            Check(window.ActualWidth == width && window.ActualHeight == height &&
                await core.ExecuteScriptAsync(geometry) == initialGeometry,
                "move preserves window size and live WebView2 viewport");
        }
        finally { WindowDragHandle.MoveWindow(handle, left, top); }
    }

    private static async Task VerifyMousePassthroughAsync(ReadingWindow reader, Button closeButton)
    {
        // Use an isolated target behind the reader. No global mouse input is sent.
        var target = new Window
        {
            Left = reader.Left,
            Top = reader.Top,
            Width = reader.ActualWidth,
            Height = reader.ActualHeight,
            WindowStyle = WindowStyle.None,
            Topmost = true,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        target.Show();
        try
        {
            var buttonPoint = closeButton.PointToScreen(new System.Windows.Point(closeButton.ActualWidth / 2, closeButton.ActualHeight / 2));
            var clearPoint = reader.PointToScreen(new System.Windows.Point(reader.ActualWidth * 0.75, reader.ActualHeight * 0.75));
            nint readerHandle = new WindowInteropHelper(reader).Handle;
            nint targetHandle = new WindowInteropHelper(target).Handle;
            const uint noSizeMoveOrActivate = 0x0001 | 0x0002 | 0x0010;
            Check(SetWindowPos(targetHandle, readerHandle, 0, 0, 0, 0, noSizeMoveOrActivate),
                "place the test target directly behind the reader");
            nint Hit(System.Windows.Point point) => GetAncestor(
                WindowFromPoint(new System.Drawing.Point((int)point.X, (int)point.Y)), 2); // GA_ROOT

            // Wait one frame for the WebView2-composed layered window to reach the desktop.
            await Task.Delay(250);
            Check(Hit(buttonPoint) == readerHandle && Hit(clearPoint) == readerHandle,
                "desktop hit-testing selects the reader over both controls and transparent areas");
            Check(reader.SetMousePassthrough(true), "enable native mouse passthrough");
            await Task.Delay(100);
            Check(Hit(buttonPoint) == targetHandle && Hit(clearPoint) == targetHandle && reader.IsVisible,
                "desktop hit-testing selects the window behind the visible reader");
            reader.ToggleVisibility();
            reader.Restore();
            await Task.Delay(100);
            Check(reader.IsVisible && Hit(buttonPoint) == targetHandle,
                "mouse passthrough survives hiding and restoring the reader");
            Check(reader.SetMousePassthrough(false), "disable native mouse passthrough");
            await Task.Delay(100);
            Check(Hit(buttonPoint) == readerHandle && Hit(clearPoint) == readerHandle,
                "desktop hit-testing returns to the reader after disabling passthrough");
        }
        finally { target.Close(); }
    }

    private static async Task VerifyWheelRoutingAsync(ReadingWindow window, WebView2CompositionControl browser)
    {
        var core = browser.CoreWebView2;
        var wheelTurn = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (e.Source == ReadingWindow.FixtureUrl && e.TryGetWebMessageAsString() == "wheelTurn")
                wheelTurn.TrySetResult(true);
        }

        core.WebMessageReceived += OnMessage;
        var cursor = System.Windows.Forms.Cursor.Position;
        try
        {
            await core.ExecuteScriptAsync("""
                document.addEventListener('keyup', event => {
                  if (event.key === 'ArrowRight') window.chrome.webview.postMessage('wheelTurn');
                }, {once: true})
                """);
            if (!window.IsActive || Keyboard.Modifiers != ModifierKeys.None)
            {
                Console.WriteLine("SKIP: default wheel routing requires focus and no keyboard modifiers");
                return;
            }
            await core.ExecuteScriptAsync("""
                const popup = document.querySelector('#rangeReviewFixture').content.firstElementChild.cloneNode(true);
                document.body.append(popup);
                const comments = popup.querySelector('.reviews_panel');
                comments.style.cssText = 'left:20px;top:20px;width:120px;height:80px;overflow-y:auto';
                const filler = document.createElement('div');
                filler.style.height = '400px';
                comments.append(filler);
                """);
            var point = browser.PointToScreen(new System.Windows.Point(40, 40));
            System.Windows.Forms.Cursor.Position = new System.Drawing.Point((int)point.X, (int)point.Y);
            void RaiseWheel()
            {
                var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
                {
                    RoutedEvent = UIElement.PreviewMouseWheelEvent
                };
                browser.RaiseEvent(wheel);
                Check(!wheel.Handled, "focused wheel can reach the WebView");
            }

            RaiseWheel();
            Check(await core.ExecuteScriptAsync("window.turns === 1") == "true", "comment wheel does not page");

            await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                """{"type":"mouseWheel","x":40,"y":40,"deltaX":0,"deltaY":150}""");
            for (int attempt = 0; attempt < 10; attempt++)
            {
                if (await core.ExecuteScriptAsync("document.querySelector('.reviews_panel').scrollTop > 0") == "true") break;
                await Task.Delay(30);
            }
            Check(await core.ExecuteScriptAsync("document.querySelector('.reviews_panel').scrollTop > 0") == "true",
                "comment wheel can scroll the list");
            await core.ExecuteScriptAsync("document.querySelector('.reviews_panel').scrollTop = 10000");
            RaiseWheel();
            Check(await core.ExecuteScriptAsync("window.turns === 1") == "true", "comment wheel at the bottom does not page");
            await core.ExecuteScriptAsync("document.querySelector('.reader_float_review_with_range_panel_wrapper').remove()");

            RaiseWheel();
            Check(await wheelTurn.Task.WaitAsync(TimeSpan.FromSeconds(3)) &&
                await core.ExecuteScriptAsync("window.turns === 2") == "true",
                "body wheel sends a page key to the fixture");
        }
        finally
        {
            System.Windows.Forms.Cursor.Position = cursor;
            core.WebMessageReceived -= OnMessage;
        }
    }

    private static void VerifyGlyphAlpha(Bitmap bitmap, double scale, double[] positions)
    {
        int glyphX = (int)Math.Round(positions[0] * scale), glyphY = (int)Math.Round(positions[1] * scale);
        int originalX = (int)Math.Round(positions[2] * scale), originalY = (int)Math.Round(positions[3] * scale);
        int width = (int)(120 * scale), height = (int)(60 * scale);
        Check(glyphX >= 0 && glyphY >= 0 && originalX >= 0 && originalY >= 0 &&
            glyphX + width <= bitmap.Width && originalX + width <= bitmap.Width &&
            glyphY + height <= bitmap.Height && originalY + height <= bitmap.Height, "glyph fixture not clipped");
        int inkPixels = 0, edgePixels = 0;
        for (int dy = 0; dy < height; dy++)
        {
            for (int dx = 0; dx < width; dx++)
            {
                var actual = bitmap.GetPixel(glyphX + dx, glyphY + dy);
                var original = bitmap.GetPixel(originalX + dx, originalY + dy);
                if (Math.Abs(actual.A - original.A) > 5)
                    throw new InvalidOperationException("Canvas coloring thickened glyphs or changed edge alpha");
                if (original.A > 2) inkPixels++;
                if (original.A > 2 && original.A < 253) edgePixels++;
            }
        }
        Check(inkPixels > 100 && edgePixels > 20, "canvas glyph and antialias alpha unchanged");
    }

    private static void VerifyPreferences()
    {
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Qingdu", "PrototypeSettings", Guid.NewGuid().ToString("N"));
        var preferences = new ReaderPreferences(directory);
        Check(preferences.TextColor == ReadingColor.Choices[0], "default color is gold");
        Check(!preferences.MousePassthrough, "mouse passthrough defaults off");
        foreach (var color in ReadingColor.Choices)
        {
            preferences.SaveTextColor(color);
            Check(new ReaderPreferences(directory).TextColor == color, "saved color survives restart");
        }
        File.WriteAllText(Path.Combine(directory, "text-color.txt"), "invalid");
        Check(new ReaderPreferences(directory).TextColor == ReadingColor.Choices[0], "invalid saved color falls back to gold");
        preferences.SaveMousePassthrough(true);
        Check(new ReaderPreferences(directory).MousePassthrough, "enabled mouse passthrough survives restart");
        preferences.SaveMousePassthrough(false);
        Check(!new ReaderPreferences(directory).MousePassthrough, "disabled mouse passthrough survives restart");
        File.WriteAllText(Path.Combine(directory, "mouse-passthrough.txt"), "invalid");
        Check(!new ReaderPreferences(directory).MousePassthrough, "invalid mouse passthrough defaults off");
    }

    private static void Check(bool passed, string name)
    {
        Console.WriteLine((passed ? "PASS: " : "FAIL: ") + name);
        if (!passed) throw new InvalidOperationException("Prototype check failed");
    }
}
