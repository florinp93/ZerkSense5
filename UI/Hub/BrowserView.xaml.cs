using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace ZerkSense5.UI.Hub;

sealed partial class BrowserView : HubScreenView
{
    const string FieldScript = """
        (() => {
          const skip = ['button','checkbox','color','file','hidden','image','radio','range','reset','submit','password','date','datetime-local','month','time','week'];
          const editable = e => e && !e.readOnly && !e.disabled && (e.tagName === 'TEXTAREA' || e.isContentEditable || (e.tagName === 'INPUT' && !skip.includes((e.type || 'text').toLowerCase())));
          let lastCopy = 0;
          const send = e => chrome.webview.postMessage({ kind: 'text', value: e.isContentEditable ? e.innerText : (e.value || ''), label: e.placeholder || e.getAttribute('aria-label') || '' });
          const report = e => setTimeout(() => { if (Date.now() - lastCopy > 600 && document.activeElement === e && e.isConnected) send(e); }, 200);
          document.addEventListener('focusin', ev => { if (editable(ev.target)) report(ev.target); }, true);
          document.addEventListener('click', ev => { if (editable(ev.target) && document.activeElement === ev.target) report(ev.target); }, true);
          const copied = v => { lastCopy = Date.now(); if (typeof v === 'string' && v.trim()) chrome.webview.postMessage({ kind: 'copied', value: v.trim().slice(0, 500) }); };
          document.addEventListener('copy', () => { lastCopy = Date.now(); }, true);
          if (navigator.clipboard && navigator.clipboard.writeText) {
            const write = navigator.clipboard.writeText.bind(navigator.clipboard);
            navigator.clipboard.writeText = t => { copied(t); return write(t).catch(() => {}); };
          }
          const setData = DataTransfer.prototype.setData;
          DataTransfer.prototype.setData = function (type, value) { if (/text/i.test(type)) copied(value); return setData.call(this, type, value); };
          const exec = document.execCommand.bind(document);
          document.execCommand = (command, ...rest) => { if (String(command).toLowerCase() === 'copy') copied(String(document.getSelection() || '')); return exec(command, ...rest); };
          window.__zs5Field = () => { const e = document.activeElement; if (editable(e)) send(e); else chrome.webview.postMessage({ kind: 'none' }); };
          window.__zs5Set = (v) => {
            const e = document.activeElement;
            if (!editable(e)) return;
            if (e.isContentEditable) e.innerText = v;
            else {
              const d = Object.getOwnPropertyDescriptor(Object.getPrototypeOf(e), 'value');
              if (d && d.set) d.set.call(e, v); else e.value = v;
            }
            e.dispatchEvent(new Event('input', { bubbles: true }));
            e.dispatchEvent(new Event('change', { bubbles: true }));
            const form = e.form;
            const fields = form ? [...form.elements].filter(editable) : [];
            if (form && (e.type === 'search' || fields.length === 1)) { if (form.requestSubmit) form.requestSubmit(); else form.submit(); }
            e.blur();
          };
        })();
        """;

    Task<bool>? _init;
    string _url = "";

    public BrowserView()
    {
        InitializeComponent();
    }

    public event Action<string, string>? TextFieldFocused;
    public event Action? NoTextField;
    public event Action<string>? Copied;

    public Func<string, bool>? Intercept { get; set; }

    public static bool Available
    {
        get
        {
            try
            {
                return CoreWebView2Environment.GetAvailableBrowserVersionString() != null;
            }
            catch (Exception e) when (e is WebView2RuntimeNotFoundException or DllNotFoundException or BadImageFormatException)
            {
                return false;
            }
        }
    }

    public bool WebFocused => Web.IsKeyboardFocusWithin;

    public string Url => Web.CoreWebView2?.Source ?? _url;

    public async void Open(string url)
    {
        _url = url;
        PageTitle.Text = "";
        PageHost.Text = HostOf(url);
        if (!await (_init ??= InitAsync())) return;
        Web.CoreWebView2.Navigate(url);
    }

    static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;

    async Task<bool> InitAsync()
    {
        Status.Text = "Loading…";
        try
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZerkSense5", "webview");
            var env = await CoreWebView2Environment.CreateAsync(null, folder);
            await Web.EnsureCoreWebView2Async(env);
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or COMException or InvalidOperationException or UnauthorizedAccessException or IOException)
        {
            Log.Warn($"Couch Mode browser could not start: {e.Message}");
            Status.Text = "The browser could not start. Use Open in browser instead.";
            _init = null;
            return false;
        }
        var core = Web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            core.Navigate(e.Uri);
        };
        core.DocumentTitleChanged += (_, _) => PageTitle.Text = core.DocumentTitle;
        core.SourceChanged += (_, _) => PageHost.Text = HostOf(core.Source);
        core.HistoryChanged += (_, _) =>
        {
            BackButton.IsEnabled = core.CanGoBack;
            ForwardButton.IsEnabled = core.CanGoForward;
        };
        core.NavigationStarting += (_, e) =>
        {
            Status.Text = "";
            if (Intercept?.Invoke(e.Uri) == true) e.Cancel = true;
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled) Status.Text = "The page could not be loaded. Check your connection and press Reload.";
        };
        core.WebMessageReceived += OnMessage;
        await core.AddScriptToExecuteOnDocumentCreatedAsync(FieldScript);
        Status.Text = "";
        return true;
    }

    void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            string kind = root.TryGetProperty("kind", out var k) ? k.GetString() ?? "" : "";
            if (kind == "text")
            {
                string value = root.TryGetProperty("value", out var v) ? v.GetString() ?? "" : "";
                string label = root.TryGetProperty("label", out var l) ? l.GetString() ?? "" : "";
                TextFieldFocused?.Invoke(value.Length > 2000 ? value[..2000] : value, label);
            }
            else if (kind == "none") NoTextField?.Invoke();
            else if (kind == "copied" && root.TryGetProperty("value", out var c) && c.GetString() is { Length: > 0 } text) Copied?.Invoke(text);
        }
        catch (JsonException)
        {
        }
    }

    public void LeaveField() => _ = Web.CoreWebView2?.ExecuteScriptAsync("document.activeElement && document.activeElement.blur && document.activeElement.blur()");

    public void AskForField() => _ = Web.CoreWebView2?.ExecuteScriptAsync("window.__zs5Field && window.__zs5Field()");

    public void SetFieldText(string text) => _ = Web.CoreWebView2?.ExecuteScriptAsync($"window.__zs5Set && window.__zs5Set({JsonSerializer.Serialize(text)})");

    public void ScrollPage(double fraction) =>
        _ = Web.CoreWebView2?.ExecuteScriptAsync($"window.scrollBy({{ top: window.innerHeight * {fraction.ToString(System.Globalization.CultureInfo.InvariantCulture)}, behavior: 'smooth' }})");

    public (int Left, int Top, int Right, int Bottom)? ScreenBounds()
    {
        if (Web.Visibility != Visibility.Visible || !IsVisible || Web.ActualWidth < 1 || PresentationSource.FromVisual(Web) == null) return null;
        var a = Web.PointToScreen(new Point(0, 0));
        var b = Web.PointToScreen(new Point(Web.ActualWidth, Web.ActualHeight));
        return ((int)Math.Round(a.X), (int)Math.Round(a.Y), (int)Math.Round(b.X), (int)Math.Round(b.Y));
    }

    public void OpenExternal()
    {
        string url = Url;
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn($"Page could not be opened in the browser: {e.Message}");
        }
    }

    int _freeze;

    public async void Freeze()
    {
        int token = ++_freeze;
        if (Web.CoreWebView2 == null || !Web.IsVisible) return;
        try
        {
            using var stream = new MemoryStream();
            await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            if (token != _freeze) return;
            stream.Position = 0;
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit();
            image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            Still.Source = image;
            Still.Visibility = Visibility.Visible;
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or NotSupportedException)
        {
            if (token != _freeze) return;
        }
        Web.Visibility = Visibility.Hidden;
    }

    public void Thaw()
    {
        _freeze++;
        Web.Visibility = Visibility.Visible;
        Still.Visibility = Visibility.Collapsed;
        Still.Source = null;
    }

    public override bool Back()
    {
        if (Web.CoreWebView2?.CanGoBack != true) return false;
        Web.CoreWebView2.GoBack();
        return true;
    }

    public override FrameworkElement? DefaultFocus() => ExternalButton;

    public override bool Command(Nav nav, FrameworkElement? current)
    {
        switch (nav)
        {
            case Nav.Menu:
                OpenExternal();
                return true;
            case Nav.Tertiary:
                AskForField();
                return true;
        }
        return false;
    }

    public override IEnumerable<HubPrompt> Prompts(FrameworkElement? current)
    {
        yield return new HubPrompt(Nav.Accept, "Click");
        yield return new HubPrompt(Nav.Secondary, "Right click");
        yield return new HubPrompt(Nav.Tertiary, "Keyboard");
        yield return new HubPrompt(Nav.Menu, "Open in browser");
        yield return new HubPrompt(Nav.Back, "Back");
    }

    void OnBack(object sender, RoutedEventArgs e) => Web.CoreWebView2?.GoBack();

    void OnForward(object sender, RoutedEventArgs e) => Web.CoreWebView2?.GoForward();

    void OnReload(object sender, RoutedEventArgs e)
    {
        if (Web.CoreWebView2 == null) Open(_url);
        else Web.CoreWebView2.Reload();
    }

    void OnExternal(object sender, RoutedEventArgs e) => OpenExternal();
}
