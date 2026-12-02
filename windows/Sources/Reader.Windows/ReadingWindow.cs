using System;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Forms = System.Windows.Forms;

namespace Qingdu.Windows;

internal sealed class ReadingWindow : Window
{
    internal const string FixtureUrl = "https://weread.qq.com/web/reader/qingdu-local-fixture";
    // A layered window needs a nonzero alpha to receive clicks on transparent areas.
    private static readonly Brush InteractiveBackground = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
    private readonly bool website;
    private readonly bool selfTest;
    private readonly WebView2CompositionControl browser = new();
    private readonly System.Drawing.Icon appIcon;
    private readonly Forms.NotifyIcon tray;
    private readonly Forms.ToolStripItem? homeMenuItem;
    private readonly Forms.ToolStripMenuItem colorMenu;
    private readonly ReaderPreferences preferences;
    private readonly Forms.ToolStripMenuItem mousePassthroughMenu = new("鼠标穿透");
    private readonly WheelPagingState wheelState = new();
    private bool pageTurnPending;
    private int wheelLookups;
    private int wheelGeneration;
    private string? appearanceTemplate;
    private string? appearanceScriptId;
    private GlobalHotKey? hotKey;
    private bool exiting;
    private bool closed;
    private bool initializationStarted;

    internal ReadingWindow(bool website, bool selfTest)
    {
        this.website = website;
        this.selfTest = selfTest;
        string settingsDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Qingdu");
        if (selfTest) settingsDirectory = Path.Combine(settingsDirectory, "PrototypeSettings", Guid.NewGuid().ToString("N"));
        preferences = new ReaderPreferences(settingsDirectory);
        appIcon = new System.Drawing.Icon(Path.Combine(AppContext.BaseDirectory, "Resources", "AppIcon.ico"));
        Title = "轻读 Windows 原型";
        Width = 760;
        Height = 620;
        MinWidth = 420;
        MinHeight = 320;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = InteractiveBackground;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        browser.DefaultBackgroundColor = System.Drawing.Color.Transparent;
        var surface = new Grid();
        surface.Children.Add(browser);
        var dragHandle = new WindowDragHandle
        {
            Width = 64,
            Height = 20,
            Margin = new Thickness(0, 12, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            // A fully transparent pixel can pass clicks through a layered window.
            Background = new SolidColorBrush(Color.FromArgb(5, 26, 26, 26)),
            Cursor = Cursors.SizeAll,
            ToolTip = "拖动窗口",
            Child = new Border
            {
                Width = 32,
                Height = 4,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.FromArgb(217, 128, 128, 128)),
                CornerRadius = new CornerRadius(2)
            }
        };
        surface.Children.Add(dragHandle);
        var mouseCloseButton = new Button();
        mouseCloseButton.Content = "×";
        mouseCloseButton.Width = mouseCloseButton.Height = 32;
        mouseCloseButton.FontSize = 20;
        mouseCloseButton.Margin = new Thickness(8);
        mouseCloseButton.HorizontalAlignment = HorizontalAlignment.Right;
        mouseCloseButton.VerticalAlignment = VerticalAlignment.Top;
        mouseCloseButton.ToolTip = "关闭阅读窗口（隐藏）";
        AutomationProperties.SetName(mouseCloseButton, "关闭阅读窗口（隐藏）");
        mouseCloseButton.Click += (_, _) => HideReader();
        surface.Children.Add(mouseCloseButton);
        Content = surface;
        browser.PreviewMouseWheel += OnMouseWheel;
        Deactivated += (_, _) => ResetWheelPaging();
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("显示 / 隐藏（Ctrl + ↑）", null, (_, _) => ToggleVisibility()).ToolTipText = "全局 Ctrl + ↑ 显示／隐藏；按住只切换一次。";
        if (website)
        {
            homeMenuItem = menu.Items.Add("返回选书页（↓）", null, (_, _) => ReturnToBooks());
            homeMenuItem.Enabled = false;
        }
        mousePassthroughMenu.ToolTipText = "开启后可点击书页后面的窗口，再次选择可恢复鼠标交互。";
        mousePassthroughMenu.Click += (_, _) => ToggleMousePassthrough();
        menu.Items.Add(mousePassthroughMenu);
        menu.Items.Add("切换深色底 / 透明底", null, (_, _) =>
            Background = UsesClearBackground ? new SolidColorBrush(Color.FromRgb(28, 28, 30)) : ClearBackground);
        colorMenu = new Forms.ToolStripMenuItem("字体颜色");
        foreach (var color in ReadingColor.Choices)
        {
            var choice = new Forms.ToolStripMenuItem(color.Label) { Tag = color };
            choice.Click += async (_, _) => await ChangeTextColorAsync(color);
            colorMenu.DropDownItems.Add(choice);
        }
        RefreshColorMenu();
        menu.Items.Add(colorMenu);
        menu.Items.Add("退出轻读", null, (_, _) => Exit(0));
        tray = new Forms.NotifyIcon
        {
            Icon = appIcon,
            Text = "轻读 Windows 原型",
            ContextMenuStrip = menu,
            Visible = !selfTest
        };
        tray.DoubleClick += (_, _) => Restore();
        if (preferences.ColorLoadFailed && !selfTest)
            tray.ShowBalloonTip(5000, Title, "字体颜色设置读取失败，暂用金色。", Forms.ToolTipIcon.Warning);
        SourceInitialized += (_, _) =>
        {
            if (preferences.MousePassthroughLoadFailed)
                tray.ShowBalloonTip(5000, Title, "鼠标穿透设置读取失败，当前已关闭穿透。", Forms.ToolTipIcon.Warning);
            if (preferences.MousePassthrough) SetMousePassthrough(true);
            if (selfTest) return; // Automated runs must not steal a user's shortcut.
            IntPtr handle = new WindowInteropHelper(this).Handle;
            // Ctrl + Up Arrow, with native repeat suppression.
            hotKey = new GlobalHotKey(handle, 0x5144, ReaderKeys.VisibilityModifiers, ReaderKeys.VisibilityKey, ToggleVisibility);
            if (!hotKey.IsRegistered)
            {
                tray.Text = "轻读：Ctrl + ↑ 已被占用，请用托盘显示";
                tray.ShowBalloonTip(5000, Title, "Ctrl + ↑ 已被占用，使用托盘菜单显示或隐藏。", Forms.ToolTipIcon.Warning);
            }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (ReaderKeys.HidesReader(e.Key, Keyboard.Modifiers, IsActive && IsEnabled))
            {
                e.Handled = true;
                if (!e.IsRepeat) HideReader();
                return;
            }
            if (!website || !ReaderKeys.ReturnsToBooks(e.Key, Keyboard.Modifiers, IsActive)) return;
            e.Handled = true;
            if (!e.IsRepeat)
            {
                // Leave WebView2's input callback before navigating. Do not reopen after a queued hide.
                Dispatcher.BeginInvoke(new Action(() => { if (!closed && IsActive) ReturnToBooks(); }));
            }
        };
        Loaded += async (_, _) =>
        {
            if (initializationStarted) return;
            initializationStarted = true;
            await InitializeAsync();
        };
    }

    internal void Start()
    {
        // Create only the native handle for global hotkeys; never flash or focus the window.
        new WindowInteropHelper(this).EnsureHandle();
        if (!selfTest) return;
        try
        {
            PrototypeChecks.VerifyHiddenStartup(this);
            Restore();
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL: " + error.GetType().Name);
            Exit(1);
        }
    }

    private async Task InitializeAsync()
    {
        try
        {
            string profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Qingdu", website ? "WebView2" : "Prototype", website ? "Profile" : Guid.NewGuid().ToString("N"));
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profile);
            if (closed) return;
            await browser.EnsureCoreWebView2Async(environment);
            if (closed) return;
            var core = browser.CoreWebView2;
            if (homeMenuItem is not null) homeMenuItem.Enabled = true;
            core.Settings.IsWebMessageEnabled = !website;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.SourceChanged += (_, _) => ResetWheelPaging();
            core.NavigationStarting += (_, e) =>
            {
                ResetWheelPaging();
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                    uri.Host != "weread.qq.com" || uri.Port != 443 || uri.UserInfo.Length != 0 ||
                    (!website && e.Uri != FixtureUrl)) e.Cancel = true;
            };
            // Lock color changes while installing the initial document-created script.
            colorMenu.Enabled = false;
            appearanceTemplate = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Resources", "appearance.js"));
            if (closed) return;
            string script = BuildAppearanceScript(preferences.TextColor);
            appearanceScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
            if (closed) return;
            colorMenu.Enabled = true;
            browser.ZoomFactor = 1;
            if (!website)
            {
                string fixture = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Resources", "Fixture.html"));
                if (closed) return;
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += (_, e) =>
                {
                    bool isFixture = e.Request.Uri == FixtureUrl;
                    e.Response = environment.CreateWebResourceResponse(
                        new MemoryStream(Encoding.UTF8.GetBytes(isFixture ? fixture : "")),
                        isFixture ? 200 : 403, isFixture ? "OK" : "Blocked",
                        "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
                };
            }
            if (selfTest)
            {
                await PrototypeChecks.RunAsync(this, browser, script);
                Exit(0);
            }
            else core.Navigate(website ? "https://weread.qq.com/" : FixtureUrl);
        }
        catch (Exception error)
        {
            if (closed) return;
            if (selfTest)
            {
                // Only a type name is emitted: exception messages can contain profile paths or URLs.
                Console.Error.WriteLine("FAIL: " + error.GetType().Name);
                Exit(1);
            }
            else
            {
                MessageBox.Show(this, error is WebView2RuntimeNotFoundException
                    ? "未找到 WebView2 Runtime。请从微软官网安装 Evergreen Runtime 后重试。"
                    : "原型加载失败，请检查 WebView2 Runtime 与 Resources 文件。错误类型：" + error.GetType().Name, Title);
                Exit(1);
            }
        }
    }

    private string BuildAppearanceScript(ReadingColor color)
    {
        string settings = JsonSerializer.Serialize(new { transparent = true, opacity = 0, textColor = color.Hex });
        return "if (window.top === window) {" + appearanceTemplate!.Replace("__READER_SETTINGS__", settings) + "}";
    }

    internal async Task ChangeTextColorAsync(ReadingColor color)
    {
        if (closed || !colorMenu.Enabled) return;
        colorMenu.Enabled = false;
        bool saved = false;
        try
        {
            preferences.SaveTextColor(color);
            saved = true;
            RefreshColorMenu();
            if (appearanceTemplate is null || browser.CoreWebView2 is not { } core) return;
            string script = BuildAppearanceScript(preferences.TextColor);
            string replacement = await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
            if (closed) return;
            if (appearanceScriptId is not null) core.RemoveScriptToExecuteOnDocumentCreated(appearanceScriptId);
            appearanceScriptId = replacement;
            await core.ExecuteScriptAsync(script);
        }
        catch (Exception error)
        {
            if (closed) return;
            if (selfTest) throw;
            tray.ShowBalloonTip(5000, Title, saved
                ? "字体颜色已保存，但当前页面应用失败，请重新打开阅读页。"
                : "字体颜色保存失败，请检查本地配置目录权限。", Forms.ToolTipIcon.Warning);
            // Do not emit exception messages, which may contain user paths or page content.
            System.Diagnostics.Debug.WriteLine("Color update failed: " + error.GetType().Name);
        }
        finally
        {
            if (!closed) colorMenu.Enabled = true;
        }
    }

    private void RefreshColorMenu()
    {
        foreach (Forms.ToolStripMenuItem item in colorMenu.DropDownItems)
            item.Checked = item.Tag is ReadingColor color && color == preferences.TextColor;
    }

    private bool UsesClearBackground => Background == InteractiveBackground || Background == Brushes.Transparent;
    private Brush ClearBackground => mousePassthroughMenu.Checked ? Brushes.Transparent : InteractiveBackground;

    internal bool SetMousePassthrough(bool enabled)
    {
        if (!WindowMousePassthrough.TrySet(new WindowInteropHelper(this).Handle, enabled))
        {
            if (!selfTest) tray.ShowBalloonTip(5000, Title, "无法切换鼠标穿透，当前设置仍然有效。", Forms.ToolTipIcon.Warning);
            return false;
        }

        mousePassthroughMenu.Checked = enabled;
        if (UsesClearBackground) Background = ClearBackground;
        ResetWheelPaging();
        return true;
    }

    private void ToggleMousePassthrough()
    {
        bool enabled = !mousePassthroughMenu.Checked;
        if (!SetMousePassthrough(enabled)) return;
        try { preferences.SaveMousePassthrough(enabled); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            tray.ShowBalloonTip(5000, Title, "鼠标穿透已切换，但设置未能保存。", Forms.ToolTipIcon.Warning);
        }
    }

    private bool IsReaderPage => browser.CoreWebView2 is { } core &&
        Uri.TryCreate(core.Source, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.Host == "weread.qq.com" && uri.Port == 443 && uri.UserInfo.Length == 0 &&
        uri.AbsolutePath.StartsWith("/web/reader/", StringComparison.Ordinal);

    private bool CanPageWithWheel => !closed && IsActive && IsEnabled && IsVisible &&
        !mousePassthroughMenu.Checked && IsReaderPage;

    private void ResetWheelPaging()
    {
        wheelState.Reset();
        wheelGeneration++;
    }

    private void ClearWheelMotion()
    {
        wheelState.ClearMotion();
        wheelGeneration++;
    }

    private async void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (mousePassthroughMenu.Checked) { e.Handled = true; return; }
        if (!IsReaderPage) { ResetWheelPaging(); return; }
        if (Keyboard.Modifiers != ModifierKeys.None) { ClearWheelMotion(); return; }
        if (!CanPageWithWheel) { ResetWheelPaging(); e.Handled = true; return; }

        // Leave the original event unhandled so the browser can scroll the comment list.
        await TryPageWithWheelAsync(e.GetPosition(browser), e.Delta);
    }

    private async Task TryPageWithWheelAsync(Point position, int delta)
    {
        if (delta == 0 || browser.CoreWebView2 is not { } core) return;
        // Bound outstanding hit tests if the web process is too busy to keep up with input.
        if (wheelLookups >= 16) { ClearWheelMotion(); return; }

        long received = Environment.TickCount64;
        int generation = wheelGeneration;
        double x = position.X / browser.ZoomFactor;
        double y = position.Y / browser.ZoomFactor;
        string hitTest = FormattableString.Invariant($"window.qingduCanPageWithWheel?.({x}, {y}) === true");
        string canPage;
        wheelLookups++;
        try { canPage = await core.ExecuteScriptAsync(hitTest); }
        catch (InvalidOperationException) { return; } // WebView closed during the hit test.
        catch (System.Runtime.InteropServices.COMException) { return; }
        finally { wheelLookups--; }

        if (generation != wheelGeneration || !CanPageWithWheel) return;
        if (canPage != "true" || Environment.TickCount64 - received >= 300)
        {
            wheelState.ClearMotion();
            return;
        }

        int? direction = wheelState.Consume(delta, received / 1000.0, true);
        if (direction is null || pageTurnPending || !browser.Focus()) return;
        pageTurnPending = true;
        try
        {
            bool next = direction > 0;
            string key = next ? "ArrowRight" : "ArrowLeft";
            int code = next ? 39 : 37;
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new
            { type = "rawKeyDown", key, code = key, windowsVirtualKeyCode = code }));
            if (closed) return;
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new
            { type = "keyUp", key, code = key, windowsVirtualKeyCode = code }));
        }
        catch (Exception)
        {
            if (!closed) tray.ShowBalloonTip(3000, Title, "滚轮翻页失败，请使用左右方向键重试。", Forms.ToolTipIcon.Warning);
        }
        finally { pageTurnPending = false; }
    }

    private void HideReader()
    {
        Hide();
        ResetWheelPaging();
    }

    internal void ToggleVisibility()
    {
        if (IsVisible)
        {
            HideReader(); // Native removal first; never wait for JavaScript.
        }
        else Restore();
    }

    internal void Restore()
    {
        Show();
        Activate();
        browser.Focus();
    }

    internal void ReturnToBooks()
    {
        if (!website || browser.CoreWebView2 is not { } core) return;
        core.Navigate("https://weread.qq.com/");
        Restore();
    }

    internal void Exit(int code)
    {
        exiting = true;
        Application.Current.Shutdown(code);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!exiting) { e.Cancel = true; HideReader(); }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        hotKey?.Dispose();
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Dispose();
        appIcon.Dispose();
        browser.Dispose();
        base.OnClosed(e);
    }
}
