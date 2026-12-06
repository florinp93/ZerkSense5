using System.Windows;
using ZerkSense5.Community;

namespace ZerkSense5.UI;

partial class CommunityWindow : Window
{
    readonly Func<Task<SharePreview>>? _example;
    bool _exampleShown;

    CommunityWindow(string heading, string subheading, Func<Task<SharePreview>>? example)
    {
        _example = example;
        InitializeComponent();
        Heading.Text = heading;
        Subheading.Text = subheading;
        SourceInitialized += (_, _) => MainWindow.DarkTitleBar(this);
    }

    internal CommunityChoice Choice { get; private set; } = CommunityChoice.Undecided;

    public const string Purpose = "Zerk Sense 5 can predict how a game will run on your PC and recommend graphics settings from what players with similar PCs measured. That only works if players share their results. Nothing is shared unless you accept.";

    internal static CommunityWindow Create(Func<Task<SharePreview>> example) => new("Share your game performance with the community?", Purpose, example);

    internal void ShowExample() => Example_Click(this, new RoutedEventArgs());

    internal static CommunityChoice Ask(Window? owner, Func<Task<SharePreview>> example)
    {
        var window = Create(example);
        if (owner is { IsVisible: true }) window.Owner = owner;
        else window.Topmost = true;
        window.ShowDialog();
        return window.Choice;
    }

    public static void ShowData(Window? owner, string heading, string note, string json)
    {
        var window = new CommunityWindow(heading, "This is exactly what is sent to the community server, nothing more.", null);
        window.ConsentPanel.Visibility = Visibility.Collapsed;
        window.ConsentButtons.Visibility = Visibility.Collapsed;
        window.CloseButtons.Visibility = Visibility.Visible;
        window.DataPanel.Visibility = Visibility.Visible;
        window.DataHeading.Text = note;
        window.DataText.Text = json;
        if (owner is { IsVisible: true }) window.Owner = owner;
        window.ShowDialog();
    }

    async void Example_Click(object sender, RoutedEventArgs e)
    {
        if (_exampleShown)
        {
            _exampleShown = false;
            DataPanel.Visibility = Visibility.Collapsed;
            ExampleToggle.Content = "Show an example of the exact data";
            return;
        }
        if (_example == null) return;
        _exampleShown = true;
        ExampleToggle.Content = "Hide the example";
        DataHeading.Text = "Reading this PC…";
        DataText.Text = "";
        DataPanel.Visibility = Visibility.Visible;
        var preview = await _example();
        DataHeading.Text = preview.Heading;
        DataText.Text = preview.Json;
    }

    void Accept_Click(object sender, RoutedEventArgs e)
    {
        Choice = CommunityChoice.Accepted;
        Close();
    }

    void Decline_Click(object sender, RoutedEventArgs e)
    {
        Choice = CommunityChoice.Declined;
        Close();
    }

    void Later_Click(object sender, RoutedEventArgs e) => Close();

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
