// A web page as a browser shows it, and its code: one button goes from one to the other. The page is drawn by WebView2,
// the browser engine that comes with Windows; without it, Dilim lays the text of the page out itself.

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Dilim.Core.Localization;
using Microsoft.Web.WebView2.Core;

namespace Dilim.App.Views.Preview;

internal sealed class HtmlPane : PreviewPane
{
    /// <summary>Tests have no real window for the browser engine.</summary>
    internal static bool NoWeb { get; set; }

    private readonly string _path;
    private readonly ILocalizer _loc;
    private readonly StackPanel _codeTools = new() { Orientation = Orientation.Horizontal, Spacing = 2, IsVisible = false };
    private readonly Button _switch, _online;
    private readonly CancellationTokenSource _closed = new();
    private PreviewPane _page;
    private PreviewPane? _code;
    private bool _busy;

    private HtmlPane(string path, PreviewPane page, ILocalizer loc)
    {
        (_path, _page, _loc) = (path, page, loc);
        Wanted = new Size(1180, 860);
        _switch = LabelButton("Code", loc["preview.code"], loc["preview.code_tip"], () => _ = SwitchAsync());
        _online = LabelButton("Globe", loc["preview.web"], loc["preview.load_web"], () => _ = GoOnlineAsync());
        _online.IsVisible = false;
        Tools = [_online, _codeTools, _switch];
        Adopt(page);
    }

    public override IReadOnlyList<Control> Tools { get; }

    internal bool ShowsCode => _code?.IsVisible == true;

    internal override Task Settled => ShowsCode ? _code!.Settled : _page.Settled;

    public static async Task<PreviewPane> OpenAsync(string path, ILocalizer loc, CancellationToken ct)
    {
        PreviewPane? page = null;
        if (OperatingSystem.IsWindows() && !NoWeb)
            page = await WebPage.OpenAsync(path, online: false, ct);
        ct.ThrowIfCancellationRequested();
        if (page is null)
        {
            try
            {
                page = await PagePane.OpenDocumentAsync(path, "html", loc, ct);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException or UnauthorizedAccessException or FileNotFoundException or DirectoryNotFoundException))
            {
                // Nothing can lay it out: its code can always be read.
                return await TextPane.OpenAsync(path, loc, ct);
            }
        }
        return new HtmlPane(path, page, loc);
    }

    private void Adopt(PreviewPane page)
    {
        Children.Add(page);
        page.DetailsChanged += ShowDetails;
        page.KeyAsked += AskKey;
        if (page is WebPage web)
        {
            web.WantsInternet += () => _online.IsVisible = !web.Online && !ShowsCode;
            _online.IsVisible = web.AskedForInternet && !web.Online && !ShowsCode;
        }
        ShowDetails();
    }

    private void ShowDetails() => Details = ShowsCode ? _code!.Details : _page.Details;

    internal async Task SwitchAsync()
    {
        if (_busy)
            return;
        _busy = true;
        try
        {
            if (_code is null)
            {
                var code = await TextPane.OpenAsync(_path, _loc, _closed.Token);
                _code = code;
                code.IsVisible = false;
                code.DetailsChanged += ShowDetails;
                _codeTools.Children.AddRange(code.Tools);
                Children.Add(code);
            }
            var toCode = !_code.IsVisible;
            _code.IsVisible = toCode;
            _page.IsVisible = !toCode;
            _codeTools.IsVisible = toCode;
            _online.IsVisible = !toCode && _page is WebPage { AskedForInternet: true, Online: false };
            SetLabel(_switch, toCode ? "Eye" : "Code", _loc[toCode ? "preview.page_view" : "preview.code"], _loc[toCode ? "preview.page_view_tip" : "preview.code_tip"]);
            ShowDetails();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file went away meanwhile: the page stays as it is.
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>The same page again, now allowed to fetch what it links to.</summary>
    private async Task GoOnlineAsync()
    {
        if (_busy || !OperatingSystem.IsWindows())
            return;
        _busy = true;
        _online.IsEnabled = false;
        try
        {
            if (await WebPage.OpenAsync(_path, online: true, _closed.Token) is not { } page)
                return;
            var last = _page;
            _page = page;
            Children.Remove(last);
            last.Dispose();
            page.IsVisible = !ShowsCode;
            Adopt(page);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _busy = false;
            _online.IsEnabled = true;
        }
    }

    public override bool HandleKey(Key key, KeyModifiers modifiers) => (ShowsCode ? _code! : _page).HandleKey(key, modifiers);

    public override void Dispose()
    {
        _closed.Cancel();
        Children.Clear();
        _codeTools.Children.Clear();
        _page.Dispose();
        _code?.Dispose();
        base.Dispose();
    }
}

/// <summary>
/// One page in WebView2. A preview opens by merely passing over a file, so the page is kept to itself: nothing from the
/// internet or the local network until the user asks for it, no downloads, no other programs, no permissions, and links
/// open in the user's own browser.
/// </summary>
internal sealed class WebPage : PreviewPane
{
    /// <summary>
    /// A hidden window where a page waits before it is shown and after. It has to be a real one: the engine refuses to
    /// move from a message-only window to another.
    /// </summary>
    private static nint _parking;

    private static nint Parking()
    {
        if (_parking == 0)
            _parking = CreateWindowExW(0, "Static", "", 0x80000000 /* WS_POPUP */, 0, 0, 1, 1, 0, 0, 0, 0);
        return _parking;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string name, uint style, int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint parameter);

    /// <summary>A page whose scripts never finish loading is shown as far as it got.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2.5);

    /// <summary>Inside the page the keys go to the page: these come back to the preview, unless the user is typing.</summary>
    private const string Keys = """
        window.addEventListener('keydown', e => {
          if (!e.isTrusted || e.ctrlKey || e.altKey || e.metaKey) return;
          const t = e.composedPath()[0];
          const types = t && (t.isContentEditable || /^(INPUT|TEXTAREA|SELECT|BUTTON|VIDEO|AUDIO|SUMMARY)$/.test(t.tagName || ''));
          if (e.key === 'Escape' || e.key === 'F11' || (e.key === ' ' && !types)) {
            e.preventDefault(); e.stopImmediatePropagation();
            if (!e.repeat) window.chrome.webview.postMessage(e.key === ' ' ? 'Space' : e.key);
          }
        }, true);
        """;

    private static readonly Dictionary<bool, Task<CoreWebView2Environment>> Engines = [];

    private readonly CoreWebView2Controller _controller;
    private readonly Host _host;

    private WebPage(CoreWebView2Controller controller, bool online)
    {
        _controller = controller;
        Online = online;
        Wanted = new Size(1180, 860);
        _host = new Host(controller);
        // The engine paints in a window of its own, which knows nothing of the card's round corners.
        Children.Add(new Border { Child = _host, Margin = new Thickness(8, 0, 8, 8) });
    }

    /// <summary>The page may use the internet.</summary>
    public bool Online { get; }

    /// <summary>The page links to something on the internet that it didn't get.</summary>
    public bool AskedForInternet { get; private set; }

    public event Action? WantsInternet;

    /// <summary>The page, or null when this Windows has no WebView2.</summary>
    public static async Task<WebPage?> OpenAsync(string path, bool online, CancellationToken ct) =>
        // The engine's process can have ended since the last page; the second try starts a new one.
        await TryOpenAsync(path, online, ct) ?? await TryOpenAsync(path, online, ct);

    private static async Task<WebPage?> TryOpenAsync(string path, bool online, CancellationToken ct)
    {
        CoreWebView2Controller controller;
        try
        {
            if (!Engines.TryGetValue(online, out var starting) || starting.IsFaulted)
                Engines[online] = starting = StartAsync(online);
            var engine = await starting;
            ct.ThrowIfCancellationRequested();
            var options = engine.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled = true;
            controller = await engine.CreateCoreWebView2ControllerAsync(Parking(), options);
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or DllNotFoundException or System.Runtime.InteropServices.COMException or InvalidOperationException
                                       or UnauthorizedAccessException or ArgumentException or NotImplementedException)
        {
            Engines.Remove(online);
            return null;
        }
        var page = new WebPage(controller, online);
        try
        {
            await page.LoadAsync(path, ct);
            return page;
        }
        catch
        {
            page.Dispose();
            throw;
        }
    }

    private static Task<CoreWebView2Environment> StartAsync(bool online)
    {
        var options = new CoreWebView2EnvironmentOptions
        {
            // A proxy that isn't there stops every kind of connection, WebSockets included; WebRTC would go around it.
            AdditionalBrowserArguments = online ? "" : "--proxy-server=127.0.0.1:9 --proxy-bypass-list=<-loopback> --force-webrtc-ip-handling-policy=disable_non_proxied_udp",
        };
        var folder = Path.Combine(Path.GetTempPath(), online ? "dilim-web-online" : "dilim-web");
        return CoreWebView2Environment.CreateAsync(null, folder, options);
    }

    private async Task LoadAsync(string path, CancellationToken ct)
    {
        var web = _controller.CoreWebView2;
        var address = new Uri(Path.GetFullPath(path));
        var settings = web.Settings;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.AreDevToolsEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsStatusBarEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = false;

        web.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; e.Handled = true; };
        web.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        web.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        web.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (e.IsUserInitiated)
                OpenInBrowser(e.Uri);
        };
        web.NavigationStarting += (_, e) =>
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var to) || to.IsFile && to.LocalPath.Equals(address.LocalPath, StringComparison.OrdinalIgnoreCase))
                return;
            e.Cancel = true;
            if (e.IsUserInitiated)
                OpenInBrowser(e.Uri);
        };
        web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        web.WebResourceRequested += (_, e) =>
        {
            if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var wanted))
                return;
            // A file on another computer would sign in there with the user's name.
            if (wanted.IsFile && wanted.Host.Length > 0 && !wanted.Host.Equals(address.Host, StringComparison.OrdinalIgnoreCase))
                e.Response = web.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
            else if (!Online && wanted.Scheme is "http" or "https")
            {
                e.Response = web.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
                if (!AskedForInternet)
                {
                    AskedForInternet = true;
                    WantsInternet?.Invoke();
                }
            }
        };
        web.WebMessageReceived += (_, e) =>
        {
            // The page can send anything here: only these three words mean something.
            Key? key = e.WebMessageAsJson switch { "\"Space\"" => Key.Space, "\"Escape\"" => Key.Escape, "\"F11\"" => Key.F11, _ => null };
            if (key is { } pressed)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => AskKey(pressed));
        };
        await web.AddScriptToExecuteOnDocumentCreatedAsync(Keys);

        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        web.DOMContentLoaded += (_, _) => loaded.TrySetResult();
        web.NavigationCompleted += (_, _) => loaded.TrySetResult();
        web.Navigate(address.AbsoluteUri);
        await Task.WhenAny(loaded.Task, Task.Delay(Patience, ct));
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>Only web addresses: anything else could start a program.</summary>
    private static void OpenInBrowser(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return;
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
        }
    }

    public override bool HandleKey(Key key, KeyModifiers modifiers)
    {
        try
        {
            return Act(key, modifiers.HasFlag(KeyModifiers.Control) || modifiers.HasFlag(KeyModifiers.Meta));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return false; // the page's process has ended
        }
    }

    private bool Act(Key key, bool command)
    {
        switch (key)
        {
            case Key.Down: Run("scrollBy(0, 54)"); return true;
            case Key.Up: Run("scrollBy(0, -54)"); return true;
            case Key.PageDown: Run("scrollBy(0, innerHeight - 40)"); return true;
            case Key.PageUp: Run("scrollBy(0, 40 - innerHeight)"); return true;
            case Key.Home: Run("scrollTo(0, 0)"); return true;
            case Key.End: Run("scrollTo(0, document.documentElement.scrollHeight)"); return true;
            case Key.OemPlus or Key.Add when command: Zoom(1.1); return true;
            case Key.OemMinus or Key.Subtract when command: Zoom(1 / 1.1); return true;
            case Key.D0 or Key.NumPad0 when command: _controller.ZoomFactor = 1; return true;
            default: return false;
        }
        void Run(string script) => _ = _controller.CoreWebView2.ExecuteScriptAsync(script);
        void Zoom(double by) => _controller.ZoomFactor = Math.Clamp(_controller.ZoomFactor * by, 0.25, 5);
    }

    public override void Dispose()
    {
        Children.Clear();
        _controller.Close();
        base.Dispose();
    }

    /// <summary>The place in Dilim's window where the engine paints.</summary>
    private sealed class Host(CoreWebView2Controller controller) : NativeControlHost
    {
        private bool _attached;

        protected override Avalonia.Platform.IPlatformHandle CreateNativeControlCore(Avalonia.Platform.IPlatformHandle parent)
        {
            var handle = base.CreateNativeControlCore(parent);
            controller.ParentWindow = handle.Handle;
            _attached = true;
            Place();
            controller.IsVisible = IsEffectivelyVisible;
            return handle;
        }

        protected override void DestroyNativeControlCore(Avalonia.Platform.IPlatformHandle control)
        {
            _attached = false;
            try
            {
                controller.IsVisible = false;
                controller.ParentWindow = Parking();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                // Closed already.
            }
            base.DestroyNativeControlCore(control);
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (!_attached)
                return;
            if (change.Property == BoundsProperty)
                Place();
        }

        private void Place()
        {
            var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            controller.Bounds = new System.Drawing.Rectangle(0, 0, (int)Math.Round(Bounds.Width * scaling), (int)Math.Round(Bounds.Height * scaling));
        }
    }
}
