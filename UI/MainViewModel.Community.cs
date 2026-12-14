using System.Windows;
using System.Windows.Input;
using ZerkSense5.Community;
using ZerkSense5.Hardware;

namespace ZerkSense5.UI;

partial class MainViewModel
{
    IReadOnlyList<ShareItem> _shareQueue = [];
    IReadOnlyList<RemoteShare> _shareHistory = [];
    string _communityStatus = "";
    bool _historyLoaded;

    public CommunityShare Community { get; private set; } = null!;

    void InitCommunity()
    {
        Community = new CommunityShare(_cfg, _games, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZerkSense5"));
        Community.Changed += () => Application.Current?.Dispatcher.BeginInvoke(RefreshCommunity);
        Predictions = new CommunityPredictions(_cfg, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZerkSense5"));
        Predictions.Changed += () => Application.Current?.Dispatcher.BeginInvoke(NotifyPredictions);
    }

    public CommunityPredictions Predictions { get; private set; } = null!;

    public bool CommunityPredictionsOn
    {
        get => _cfg.CommunityPredictions;
        set
        {
            _cfg.CommunityPredictions = value;
            Saved();
            _ = Predictions.RefreshAsync(true);
        }
    }

    public string PredictionsStatus => _cfg.CommunityPredictions ? Predictions.Status : "Predictions are off. Nothing is requested from the community server.";

    Prediction? SelectedPrediction
    {
        get
        {
            if (_selected == null || !Predictions.Loaded) return null;
            var library = _games.Library.FirstOrDefault(g => g.Key == _selected.Key);
            return Predictions.For(_selected.SteamAppId ?? library?.SteamAppId, _selectedPcgw, CommunityShare.PortId(library, _selectedPcgw));
        }
    }

    SpecEstimate? EstimateValue { get; set; }
    string? EstimateKey { get; set; }

    partial void LoadEstimate(GameListItem item);

    SpecEstimate? SelectedEstimate => SelectedPrediction == null && EstimateKey == _selected?.Key ? EstimateValue : null;

    public bool HasSelectedPrediction => _selected != null && _games.Library.FirstOrDefault(g => g.Key == _selected.Key)?.Rom == null
        && (Predictions.Loaded || SelectedEstimate != null);

    public string SelectedPredictionTitle => SelectedEstimate != null ? "Estimated on your PC" : $"Expected on your PC · {Predictions.Resolution}";

    public string SelectedPredictionRange => SelectedPrediction?.Range ?? SelectedEstimate?.Label ?? "No reliable prediction";

    public string SelectedPredictionText => SelectedPrediction is { } p ? $"{p.Detail}. From sessions players shared, not measured on this PC."
        : SelectedEstimate is { } s ? $"{s.Detail}. {SpecEstimate.Note}"
        : CommunityPredictions.None;

    void NotifyPredictions()
    {
        foreach (var name in new[] { nameof(PredictionsStatus), nameof(HasSelectedPrediction), nameof(SelectedPredictionTitle), nameof(SelectedPredictionRange), nameof(SelectedPredictionText) })
            Notify(name);
    }

    public bool CommunityOn
    {
        get => _cfg.CommunitySharing == CommunityChoice.Accepted;
        set => SetCommunity(value ? CommunityChoice.Accepted : CommunityChoice.Declined);
    }

    public void SetCommunity(CommunityChoice choice)
    {
        if (_cfg.CommunitySharing == choice) return;
        _cfg.CommunitySharing = choice;
        if (choice != CommunityChoice.Accepted)
        {
            Community.ClearQueue();
            CommunityStatus = Community.HasShared ? "Sharing is off. Sessions you already sent stay on the server until you delete them below." : "Sharing is off. Nothing leaves this PC.";
        }
        else CommunityStatus = _cfg.CommunityAutoSend ? "Sharing is on. Sessions of 5 minutes or more are sent when the game closes." : "Sharing is on. New sessions of 5 minutes or more wait here for you to review them.";
        Log.Info(choice == CommunityChoice.Accepted ? "Community sharing turned on" : "Community sharing turned off");
        Saved(nameof(CommunityOn));
        Notify(nameof(CommunityStateText));
        RefreshCommunity();
    }

    public bool CommunityAutoSend
    {
        get => _cfg.CommunityAutoSend;
        set { _cfg.CommunityAutoSend = value; Saved(); }
    }

    public bool CommunityIncludeSettings
    {
        get => _cfg.CommunityIncludeSettings;
        set { _cfg.CommunityIncludeSettings = value; Saved(); }
    }

    public string CommunityStateText => _cfg.CommunitySharing switch
    {
        CommunityChoice.Accepted => _cfg.CommunityAutoSend ? "On · sessions are sent when they end" : "On · sessions wait for your review before they are sent",
        CommunityChoice.Declined => "Off · nothing leaves this PC",
        _ => "Not decided yet · nothing leaves this PC",
    };

    public string CommunityStatus
    {
        get => _communityStatus;
        set { _communityStatus = value; Notify(); Notify(nameof(HasCommunityStatus)); }
    }

    public bool HasCommunityStatus => _communityStatus.Length > 0;

    public IReadOnlyList<ShareItem> ShareQueue => _shareQueue;
    public bool HasShareQueue => _shareQueue.Count > 0;
    public string ShareQueueText => _shareQueue.Count switch
    {
        0 => CommunityOn ? "Nothing waiting. Sessions of 5 minutes or more show up here when a game closes." : "Nothing waiting.",
        1 => "1 session waiting for review",
        var n => $"{n} sessions waiting for review",
    };

    public IReadOnlyList<RemoteShare> ShareHistory => _shareHistory;
    public bool HasShareHistory => _shareHistory.Count > 0;
    public string ShareHistoryText => !_historyLoaded ? (Community.HasShared ? "Load the list to see what you shared." : "You have not shared anything.")
        : _shareHistory.Count == 0 ? "Nothing of yours is on the server." : $"{_shareHistory.Count} session{(_shareHistory.Count == 1 ? "" : "s")} on the server";
    public bool CanDeleteShared => Community.HasShared;

    public void RefreshCommunity()
    {
        Task.Run(() => Community.Items("queued", "failed")).ContinueWith(t =>
        {
            _shareQueue = t.Result;
            Notify(nameof(ShareQueue));
            Notify(nameof(HasShareQueue));
            Notify(nameof(ShareQueueText));
            Notify(nameof(CanDeleteShared));
            Notify(nameof(ShareHistoryText));
            Notify(nameof(CommunityStateText));
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    async Task LoadShareHistoryAsync()
    {
        try
        {
            CommunityStatus = "Loading what you shared…";
            _shareHistory = await Community.HistoryAsync();
            _historyLoaded = true;
            CommunityStatus = "";
        }
        catch (CommunityException e)
        {
            CommunityStatus = e.Message;
        }
        Notify(nameof(ShareHistory));
        Notify(nameof(HasShareHistory));
        Notify(nameof(ShareHistoryText));
    }

    ICommand? _sendShare, _discardShare, _viewShare, _sendAllShares, _loadShareHistory, _deleteShare, _deleteAllShares, _shareExample, _askCommunity;

    public ICommand SendShare => _sendShare ??= new Relay(async p =>
    {
        if (p is not ShareItem item) return;
        CommunityStatus = "Sending…";
        CommunityStatus = await Community.SendAsync(item.SessionId);
        if (_historyLoaded) await LoadShareHistoryAsync();
    });

    public ICommand SendAllShares => _sendAllShares ??= new Relay(async _ =>
    {
        int sent = 0;
        string last = "";
        foreach (var item in _shareQueue.ToList())
        {
            CommunityStatus = $"Sending {item.Game}…";
            last = await Community.SendAsync(item.SessionId);
            if (last.EndsWith(" sent", StringComparison.Ordinal)) sent++;
            else break;
        }
        CommunityStatus = sent > 0 && last.EndsWith(" sent", StringComparison.Ordinal) ? $"{sent} session{(sent == 1 ? "" : "s")} sent" : last;
        if (_historyLoaded) await LoadShareHistoryAsync();
    });

    public ICommand DiscardShare => _discardShare ??= new Relay(p =>
    {
        if (p is not ShareItem item) return;
        Community.Discard(item.SessionId);
        CommunityStatus = $"{item.Game} session discarded. It will not be sent.";
    });

    public ICommand ViewShare => _viewShare ??= new Relay(p =>
    {
        if (p is not ShareItem item) return;
        string lookup = CommunityShare.Describe(item.Lookup);
        string note = item.Payload.Contains("\"id\": \"\"", StringComparison.Ordinal)
            ? $"The game's community id is looked up when you send it, from: {lookup}."
            : $"The game was identified from: {lookup}.";
        CommunityWindow.ShowData(Application.Current.MainWindow, $"{item.Game} · {item.Played:d MMM yyyy}", note, item.Payload);
    });

    public ICommand ShareExample => _shareExample ??= new Relay(async _ =>
    {
        var preview = await Community.PreviewAsync();
        CommunityWindow.ShowData(Application.Current.MainWindow, "What a shared session looks like", preview.Heading, preview.Json);
    });

    public ICommand LoadShareHistory => _loadShareHistory ??= new Relay(async _ => await LoadShareHistoryAsync());

    public ICommand DeleteShare => _deleteShare ??= new Relay(async p =>
    {
        if (p is not RemoteShare share) return;
        try
        {
            await Community.DeleteAsync(share.Id);
            CommunityStatus = $"{share.Title} session deleted from the server";
        }
        catch (CommunityException e)
        {
            CommunityStatus = e.Message;
        }
        await LoadShareHistoryAsync();
    });

    public ICommand DeleteAllShares => _deleteAllShares ??= new Relay(async _ =>
    {
        var answer = MessageBox.Show(Application.Current.MainWindow,
            "This deletes every session you shared from the community server and removes the token that links them. It cannot be undone. Sharing is also turned off.",
            "Delete everything you shared?", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        try
        {
            await Community.DeleteEverythingAsync();
            SetCommunity(CommunityChoice.Declined);
            _shareHistory = [];
            _historyLoaded = true;
            CommunityStatus = "Everything you shared was deleted and sharing is off.";
        }
        catch (CommunityException e)
        {
            CommunityStatus = e.Message;
        }
        Notify(nameof(ShareHistory));
        Notify(nameof(HasShareHistory));
        Notify(nameof(ShareHistoryText));
        Notify(nameof(CanDeleteShared));
    });

    public ICommand AskCommunity => _askCommunity ??= new Relay(_ =>
    {
        var choice = CommunityWindow.Ask(Application.Current.MainWindow, Community.PreviewAsync);
        if (choice != CommunityChoice.Undecided) SetCommunity(choice);
    });
}
