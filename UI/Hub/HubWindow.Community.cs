using ZerkSense5.Community;

namespace ZerkSense5.UI.Hub;

sealed partial class HubWindow
{
    const string SentText = "Sent for each session of 5 minutes or more: the game (Steam app id, GOG id or PCGamingWiki page, title and version), CPU and GPU models, cores and threads, video memory, laptop or desktop, memory size and speed, Windows build, graphics driver, the game's resolution, your screen's refresh rate, the graphics API and settings from the game's config file, and the frame rate and load summary.";
    const string NeverText = "Never sent: your name, accounts, PC name, serial numbers, file paths or the games you own. Your IP address is not stored. Sessions are sent when a game closes, or wait in My PC for your review if you turn off sending without asking, and you can delete everything you shared at any time.";

    CommunityShare Share => _vm.Desktop.Community;

    void WireCommunity()
    {
        _vm.CommunityAsked += () => AskCommunity();
        _vm.CommunityTurnedOff += () => ShowSheet("Sharing is off", "Sessions that were waiting are cleared. What you already sent stays on the community server until you delete it.", add =>
        {
            add("", "Delete everything I shared", ConfirmDeleteShared);
            add("", "Keep what I sent", () => { });
        });
    }

    public void AskCommunity()
    {
        ShowSheet("Share your game performance with the community?", $"{CommunityWindow.Purpose}\n\n{SentText}\n\n{NeverText}", add =>
        {
            add("", "Accept and share", () =>
            {
                _vm.Desktop.SetCommunity(CommunityChoice.Accepted);
                _vm.CommunityChanged();
                ShowToast(_vm.AutoSubmit ? "Sharing is on. Sessions are sent when a game closes" : "Sharing is on. Sessions wait in My PC for your review");
            });
            add("", "Decline, don't ask again", () =>
            {
                _vm.Desktop.SetCommunity(CommunityChoice.Declined);
                _vm.CommunityChanged();
                ShowToast("Sharing is off. You can turn it on in My PC");
            });
            add("", "Remind me next time", () => _vm.CommunityChanged());
            add("", "Show an example of the exact data", async () =>
            {
                var preview = await Share.PreviewAsync();
                ShowData("What a shared session looks like", preview.Heading, preview.Json, back => back("", "Back", AskCommunity));
            });
        });
    }

    public void ShowData(string title, string meta, string json, Action<Action<string, string, Action>> fill)
    {
        DataTitle.Text = title;
        DataMeta.Text = meta;
        DataText.Text = json;
        DataItems.Children.Clear();
        fill((icon, label, run) =>
        {
            var row = new HubLink { Label = label, ShowChevron = false };
            row.Content = Row(icon, label);
            row.Click += (_, _) =>
            {
                CloseSheet();
                run();
            };
            DataItems.Children.Add(row);
        });
        DataScroll.ScrollToTop();
        OpenSheet(DataSheet);
    }

    public async void ShowShareExample()
    {
        var preview = await Share.PreviewAsync();
        ShowData("What gets sent", preview.Heading, preview.Json, add => add("", "Close", () => { }));
    }

    public async void ShowShareQueue()
    {
        var items = await Task.Run(() => Share.Items("queued", "failed"));
        _vm.Desktop.RefreshCommunity();
        if (items.Count == 0)
        {
            ShowToast("Nothing is waiting. Sessions of 5 minutes or more show up here when a game closes");
            return;
        }
        ShowSheet("Waiting for review", "Pick a session to see exactly what would be sent, then send or discard it.", add =>
        {
            foreach (var item in items) add("", item.Line, () => ShowShareItem(item));
            add("", "Send all", async () =>
            {
                string last = "";
                foreach (var item in items)
                {
                    last = await Share.SendAsync(item.SessionId);
                    if (!last.EndsWith(" sent", StringComparison.Ordinal)) break;
                }
                ShowToast(last);
                _vm.Desktop.RefreshCommunity();
            });
        });
    }

    void ShowShareItem(ShareItem item)
    {
        string lookup = CommunityShare.Describe(item.Lookup);
        string meta = (item.Error is { } error ? error + " " : "") + $"The game is identified from: {lookup}. Scroll with the bumpers.";
        ShowData($"{item.Game} · {item.Played:d MMM}", meta, item.Payload, add =>
        {
            add("", "Send", async () =>
            {
                ShowToast(await Share.SendAsync(item.SessionId));
                _vm.Desktop.RefreshCommunity();
            });
            add("", "Discard", () =>
            {
                Share.Discard(item.SessionId);
                ShowToast($"{item.Game} session discarded");
                _vm.Desktop.RefreshCommunity();
            });
            add("", "Back", ShowShareQueue);
        });
    }

    public async void ShowShareHistory()
    {
        if (!Share.HasShared)
        {
            ShowToast("You have not shared anything");
            return;
        }
        List<RemoteShare> list;
        try
        {
            list = await Share.HistoryAsync();
        }
        catch (CommunityException e)
        {
            ShowToast(e.Message);
            return;
        }
        if (list.Count == 0)
        {
            ShowToast("Nothing of yours is on the community server");
            return;
        }
        ShowSheet("What you shared", $"{list.Count} session{(list.Count == 1 ? "" : "s")} on the community server. Pick one to delete it.", add =>
        {
            foreach (var share in list)
                add("", share.Line, () => ShowSheet(share.Title, $"{share.Line}. {share.StatusText}.", confirm =>
                {
                    confirm("", "Delete this session", async () =>
                    {
                        try
                        {
                            await Share.DeleteAsync(share.Id);
                            ShowToast($"{share.Title} session deleted");
                        }
                        catch (CommunityException e)
                        {
                            ShowToast(e.Message);
                        }
                    });
                    confirm("", "Back", ShowShareHistory);
                }));
        });
    }

    public void ConfirmDeleteShared() => ShowSheet("Delete everything you shared?",
        "Every session you shared is deleted from the community server, along with the token that links them. This cannot be undone. Sharing is also turned off.", add =>
        {
            add("", "Delete everything", async () =>
            {
                try
                {
                    await Share.DeleteEverythingAsync();
                    _vm.Desktop.SetCommunity(CommunityChoice.Declined);
                    _vm.CommunityChanged();
                    ShowToast("Everything you shared was deleted and sharing is off");
                }
                catch (CommunityException e)
                {
                    ShowToast(e.Message);
                }
            });
            add("", "Cancel", () => { });
        });
}
