using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using ZerkSense5.Games;

namespace ZerkSense5.UI;

sealed partial class GogSignInWindow : Window
{
    public static string DataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZerkSense5", "webview-gog");

    public GogSignInWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => MainWindow.DarkTitleBar(this);
        Loaded += async (_, _) => await StartAsync();
    }

    public string? Code { get; private set; }
    public string Problem { get; private set; } = "";

    async Task StartAsync()
    {
        Status.Text = "Loading GOG's sign-in page…";
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, DataFolder);
            await Web.EnsureCoreWebView2Async(env);
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or COMException or InvalidOperationException or UnauthorizedAccessException or IOException)
        {
            Log.Warn($"GOG sign-in page could not start: {e.Message}");
            Problem = "The sign-in page needs the Microsoft Edge WebView2 Runtime. Install it from Microsoft and try again.";
            Status.Text = Problem;
            Web.Visibility = Visibility.Collapsed;
            return;
        }
        var core = Web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            core.Navigate(e.Uri);
        };
        core.NavigationStarting += (_, e) =>
        {
            if (!GogAuth.IsRedirect(e.Uri)) return;
            e.Cancel = true;
            Code = GogAuth.CodeFrom(e.Uri);
            if (Code == null) Problem = "GOG didn't finish the sign-in. Try again.";
            Close();
        };
        core.NavigationCompleted += (_, e) =>
        {
            Status.Text = e.IsSuccess || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled ? "" : "GOG's sign-in page could not be loaded. Check your connection and try again.";
        };
        core.Navigate(GogAuth.LoginUrl);
    }
}
