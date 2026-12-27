using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.Sqlite;

namespace EdgeNotificationHub;

internal sealed partial class BoardViewModel : ObservableObject
{
    private readonly LayoutStore store;
    private readonly Dictionary<string, HubCard> cards;
    private bool narrow;
    internal LayoutDocument Document { get; }
    public NotificationCenter Notifications { get; }
    public GitHubViewModel GitHub { get; }
    public UpdateViewModel Updates { get; }
    public SystemMonitorViewModel Monitor { get; } = new();
    public TaskbarViewModel Taskbar { get; } = new();
    public IReadOnlyList<BuiltInCardChoice> BuiltInChoices { get; }
    public ExtensionBoard Extensions { get; }
    public TodoBoard Todo { get; }
    public UsageViewModel Usage { get; }

    public ObservableCollection<SectionViewModel> Sections { get; }
    public string[] LayoutLabels { get; } = ["自动", "横排", "竖排"];

    [ObservableProperty] private int layoutIndex;
    [ObservableProperty] private bool compactCards;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(DeleteSectionCommand))]
    private bool cardsLocked;
    [ObservableProperty] private bool horizontal;
    [ObservableProperty] private bool isBar;
    [ObservableProperty] private string dockStatus = "浮动";
    [ObservableProperty] private bool isDocked;
    [ObservableProperty] private string hotkeyText = "";
    [ObservableProperty] private string hotkeyStatus = "";
    public string[] ShortcutKeys => Document.Hotkey.EditorText.Split('+');
    public string ShortcutAction => Document.HotkeyTrigger == HotkeyTrigger.Release ? "松开呼出" : "按下呼出";

    internal void ShowSavedShortcut()
    {
        HotkeyStatus = "";
        OnPropertyChanged(nameof(ShortcutKeys));
        OnPropertyChanged(nameof(ShortcutAction));
    }

    [ObservableProperty] private bool hotkeyOnRelease;
    [ObservableProperty] private string storageError = "";
    [ObservableProperty] private bool settingsOpen;

    internal BoardViewModel(LayoutDocument document, LayoutStore store, IEnumerable<HubCard> cards,
        IToastReader? reader = null, TimeProvider? clock = null,
        Func<BoardViewModel, TodoBoard>? createTodo = null, IUsageSource? usageSource = null)
    {
        this.store = store;
        if (store.Temporary) StorageError = "临时布局，退出后不保存更改。";
        Usage = new(usageSource ?? new CodexUsageSource(), clock ?? TimeProvider.System);
        Extensions = new(this);
        Todo = createTodo?.Invoke(this) ?? new(this);
        this.cards = cards.ToDictionary(card => card.Id, StringComparer.Ordinal);
        // Live values bind independently of the stable drag item.
        this.cards["system"] = new("system", CardKind.System, "系统", "系统状态", "", []);
        this.cards["quota"] = new("quota", CardKind.Usage, "额度", "Codex 额度", "", []);
        this.cards["github"] = new("github", CardKind.GitHub, "协作", "GitHub", "", []);
        Document = document;
        BuiltInChoices = this.cards.Values.Where(card => LayoutDocument.IsBuiltInCard(card.Id))
            .Select(card => new BuiltInCardChoice(this, card.Id, card.Title)).ToArray();
        Updates = new(document.Updates, clock ?? TimeProvider.System, () => Save());
        layoutIndex = (int)document.Mode;
        compactCards = document.CompactCards;
        cardsLocked = document.CardsLocked;
        horizontal = document.Mode != LayoutMode.Vertical;
        hotkeyText = document.Hotkey.EditorText;
        hotkeyOnRelease = document.HotkeyTrigger == HotkeyTrigger.Release;
        Sections = new(document.Sections.Select(section => new SectionViewModel(section, this)));
        Sections.CollectionChanged += (_, _) =>
        {
            previousExpansion = null;
            RefreshSectionMoves();
        };
        Notifications = new NotificationCenter(this, reader, clock);
        GitHub = new GitHubViewModel(new GitHubSource(), Notifications, clock ?? TimeProvider.System);
        RefreshSections();
    }

    // Keep one session-local undo. A new section list or an individual change
    // invalidates the snapshot rather than overriding a newer user choice.
    private bool[]? previousExpansion;
    internal bool CanUndoExpansion => previousExpansion is not null;

    internal void ToggleSection(SectionViewModel section)
    {
        if (!Sections.Contains(section)) return;
        previousExpansion = null;
        section.SetExpanded(!section.IsExpanded);
        Save();
    }

    internal void SetSectionsExpanded(Func<SectionViewModel, bool> expand)
    {
        var before = Sections.Select(s => s.IsExpanded).ToArray();
        foreach (var section in Sections)
            section.SetExpanded(expand(section));
        if (before.SequenceEqual(Sections.Select(s => s.IsExpanded))) return;
        previousExpansion = before;
        Save();
    }

    internal void UndoExpansion()
    {
        if (previousExpansion is not { } prior) return;
        previousExpansion = null;
        for (int i = 0; i < Sections.Count; i++) Sections[i].SetExpanded(prior[i]);
        Save();
    }

    [RelayCommand]
    private void AddSection()
    {
        var section = new SectionLayout();
        Document.Sections.Add(section);
        Sections.Add(new SectionViewModel(section, this));
        Save();
    }

    private void RefreshSectionMoves()
    {
        foreach (var section in Sections) section.RefreshMoveOptions();
    }

    internal bool MoveSection(SectionViewModel section, int delta)
    {
        if (CardsLocked || delta is not (-1 or 1)) return false;
        int from = Sections.IndexOf(section), to = from + delta;
        if (from < 0 || to < 0 || to >= Sections.Count ||
            Document.Sections.Count != Sections.Count || Document.Sections[from] != section.Model) return false;

        // The same section owns both orders, including slots for currently hidden cards.
        Document.Sections.RemoveAt(from);
        Document.Sections.Insert(to, section.Model);
        Sections.Move(from, to);
        Save();
        return true;
    }

    // Deletion transfers both saved orders, including slots hidden by mute rules.
    private bool CanDeleteSection(SectionViewModel? section) =>
        section is not null && Sections.Contains(section) &&
        (!CardsLocked || (section.Model.Horizontal.Count == 0 && section.Model.Vertical.Count == 0));

    [RelayCommand(CanExecute = nameof(CanDeleteSection))]
    private void DeleteSection(SectionViewModel? section)
    {
        if (section is null || !CanDeleteSection(section))
            return;
        Document.RemoveSection(section.Model);
        Sections.Remove(section);
        if (Sections.Count == 0)
            Sections.Add(new SectionViewModel(Document.Sections[0], this));
        RefreshSections();
        Save();
    }

    internal void MoveCard(SectionViewModel source, SectionViewModel target, HubCard card, int index)
    {
        if (CardsLocked) return;
        // Empty or muted sources retain their slots but have no visible ListBox item.
        var order = target.Model.Order(Horizontal);
        int slot = index < target.Cards.Count ? order.IndexOf(target.Cards[index].Id) : order.Count;
        Document.MoveCard(source.Model, target.Model, card.Id, slot, Horizontal);
        source.Refresh(cards, Horizontal);
        if (source != target)
            target.Refresh(cards, Horizontal);
        Save();
    }

    internal bool ReorderVisible(SectionViewModel section, bool horizontal, HubCard[] snapshot, int from, int to)
    {
        if (CardsLocked || Horizontal != horizontal || !Sections.Contains(section) || !section.IsExpanded ||
            (uint)from >= snapshot.Length || (uint)to >= snapshot.Length || from == to ||
            !section.Cards.SequenceEqual(snapshot, ReferenceEqualityComparer.Instance)) return false;

        // Rotate only visible slots. The notification insertion point and temporarily
        // absent sources must keep their exact positions when they return.
        var order = section.Model.Order(horizontal);
        var slots = new int[snapshot.Length];
        int next = 0;
        for (int i = 0; i < order.Count && next < snapshot.Length; i++)
            if (order[i] == snapshot[next].Id) slots[next++] = i;
        if (next != snapshot.Length) return false;
        int step = Math.Sign(to - from);
        for (int i = from; i != to; i += step)
            order[slots[i]] = snapshot[i + step].Id;
        order[slots[to]] = snapshot[from].Id;
        section.Refresh(cards, horizontal);
        Save();
        return true;
    }

    internal SectionViewModel? SourceOf(HubCard card) => Sections.FirstOrDefault(section => section.Cards.Contains(card));

    // Settings and navigation can still open a loaded card hidden on the board.
    internal HubCard? FindCard(string? id) => id is null ? null : cards.GetValueOrDefault(id);

    internal int GitHubUnreadCount { get; private set; }

    internal void ReplaceNotifications(IEnumerable<HubCard> snapshot, int gitHubUnreadCount)
    {
        // Count the same unique threads that were excluded from the Windows cards.
        GitHubUnreadCount = gitHubUnreadCount;
        var previous = cards.Values.Where(c => c.Kind == CardKind.Notifications)
            .ToDictionary(c => c.Id, StringComparer.Ordinal);
        foreach (var id in previous.Keys)
            cards.Remove(id);

        // Existing live sources already have a slot. Build an index only when
        // an incoming source could be new or returning from a hidden state.
        HashSet<string>? slots = null;
        List<string> added = [];
        foreach (var card in snapshot)
        {
            // Replacing a ListBox item can detach its active resize grip. Each snapshot
            // allocates new detail lines, so compare their contents before reusing a card.
            bool unchanged = previous.TryGetValue(card.Id, out var prior) &&
                prior.Lines.SequenceEqual(card.Lines) && (prior with { Lines = card.Lines }) == card;
            cards.Add(card.Id, unchanged ? prior! : card);
            if (prior is not null) continue;
            slots ??= Document.Sections.SelectMany(s => s.Horizontal).ToHashSet(StringComparer.Ordinal);
            if (slots.Add(card.Id)) added.Add(card.Id);
        }
        if (added.Count > 0)
        {
            var home = Document.Sections.FirstOrDefault(s => s.Horizontal.Contains("notifications")) ?? Document.Sections[0];
            foreach (var order in new[] { home.Horizontal, home.Vertical })
            {
                int anchor = order.IndexOf("notifications");
                order.InsertRange(anchor < 0 ? order.Count : anchor, added);
            }
        }
        RefreshSourceCards(added.Count > 0);
    }

    internal void ReplaceExtensionCards(IEnumerable<HubCard> snapshot)
    {
        var previous = cards.Values.Where(card => card.Kind == CardKind.Extension).Select(card => card.Id).ToArray();
        foreach (var id in previous) cards.Remove(id);
        List<HubCard> choices = [];
        bool added = false;
        foreach (var card in snapshot)
        {
            if (card.Kind != CardKind.Extension || !card.Id.StartsWith("ext:", StringComparison.Ordinal)) continue;
            cards.Add(card.Id, card);
            choices.Add(card);
            if (Document.Sections.Any(section => section.Horizontal.Contains(card.Id))) continue;
            Document.Sections[0].Horizontal.Add(card.Id);
            Document.Sections[0].Vertical.Add(card.Id);
            added = true;
        }
        Extensions.UpdateChoices(choices);
        RefreshSourceCards(added);
    }

    internal void SetBuiltInVisible(string id, bool visible)
    {
        if (!LayoutDocument.IsBuiltInCard(id)) return;
        var hidden = Document.HiddenBuiltInCards;
        if (!(visible ? hidden.Remove(id) : hidden.Add(id))) return;
        RefreshSections();
        Save();
    }

    internal void SetExtensionVisible(HubCard card, bool visible)
    {
        if (card.Kind != CardKind.Extension || !ReferenceEquals(cards.GetValueOrDefault(card.Id), card)) return;
        var hidden = Document.HiddenExtensionCards;
        if (!(visible ? hidden.Remove(card.Id) : hidden.Add(card.Id))) return;
        RefreshSections();
        Save();
    }

    private void RefreshSourceCards(bool added)
    {
        RefreshSections(sourceUpdate: true);
        if (!added) return;
        // A new source can occupy an empty section while Settings is open.
        if (CardsLocked) DeleteSectionCommand.NotifyCanExecuteChanged();
        Save();
    }

    internal void UpdatePlacement(bool compactFloating)
    {
        var placement = Document.Placement;
        IsBar = DockGeometry.IsBar(placement.Edge);
        narrow = DockGeometry.IsSide(placement.Edge) || (placement.Edge == DockEdge.None && compactFloating);
        IsDocked = placement.Edge != DockEdge.None;
        DockStatus = placement.Edge switch
        {
            DockEdge.Left => "左侧贴边",
            DockEdge.Top => "顶部贴边",
            DockEdge.Right => "右侧贴边",
            DockEdge.Bottom => "底部贴边",
            _ => "浮动"
        };
        if (IsDocked && placement.Pinned)
            DockStatus += " · 已固定";
        ApplyOrientation();
    }

    partial void OnCardsLockedChanged(bool value)
    {
        Document.CardsLocked = value;
        RefreshSectionMoves();
        Save();
    }

    partial void OnCompactCardsChanged(bool value)
    {
        Document.CompactCards = value;
        Save();
    }

    partial void OnLayoutIndexChanged(int value)
    {
        if (value is < 0 or > 2)
            return;
        Document.Mode = (LayoutMode)value;
        ApplyOrientation();
        Save();
    }

    internal void RetryPendingSave()
    {
        if (!store.Temporary && (StorageError.Length != 0 || store.Pending != PrivacyChange.None)) Save();
    }

    internal bool Save(PrivacyChange change = PrivacyChange.None)
    {
        if (store.Temporary) return false;
        try
        {
            store.Save(Document);
            StorageError = "";
            return true;
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            var pending = change | store.Pending;
            if (pending == PrivacyChange.None)
                StorageError = $"布局未保存，将重试。{error.Message}";
            else
            {
                string action = (pending.HasFlag(PrivacyChange.StopListener) ? "停止监听 " : "") +
                    (pending.HasFlag(PrivacyChange.DisableReadRemoval) ? "关闭已读移除 " : "") +
                    (pending.HasFlag(PrivacyChange.HideToastPreviews) ? "隐藏通知卡片正文 " : "") +
                    (pending.HasFlag(PrivacyChange.ClearTodo) ? "清除待办缓存 " : "");
                try
                {
                    store.RecordPending(pending);
                    StorageError = $"{action}已记录，等待重试写入数据库。";
                }
                catch (Exception markerError) when (markerError is IOException or UnauthorizedAccessException)
                {
                    StorageError = $"{action}未能全部确认保存，重启可能失效。请检查磁盘权限，将自动重试。";
                }
            }
            return false;
        }
    }

    private void ApplyOrientation()
    {
        bool next = Document.Mode == LayoutMode.Horizontal || (Document.Mode == LayoutMode.Auto && !narrow);
        if (Horizontal == next)
            return;
        Horizontal = next;
        RefreshSections();
    }

    private void RefreshSections(bool sourceUpdate = false)
    {
        foreach (var section in Sections)
            section.Refresh(cards, Horizontal, sourceUpdate);
    }
}

internal sealed partial class SectionViewModel(SectionLayout model, BoardViewModel board) : ObservableObject
{
    internal SectionLayout Model { get; } = model;
    public BoardViewModel Board { get; } = board;
    public ObservableCollection<HubCard> Cards { get; } = [];
    public bool HasMeters => Cards.Any(card => card.Kind is CardKind.Usage or CardKind.System);
    [ObservableProperty] private int unreadCount;
    public bool IsExpanded => Model.IsExpanded;
    public bool CanMoveUp => !Board.CardsLocked && Board.Sections.FirstOrDefault() != this;
    public bool CanMoveDown => !Board.CardsLocked && Board.Sections.LastOrDefault() != this;

    internal void RefreshMoveOptions()
    {
        OnPropertyChanged(nameof(CanMoveUp));
        OnPropertyChanged(nameof(CanMoveDown));
    }

    [RelayCommand]
    private void ToggleExpanded() => Board.ToggleSection(this);

    internal void SetExpanded(bool value)
    {
        if (value == Model.IsExpanded) return;
        Model.IsExpanded = value;
        OnPropertyChanged(nameof(IsExpanded));
    }

    public string Name
    {
        get => Model.Name;
        set
        {
            string name = string.IsNullOrWhiteSpace(value) ? "未命名分区" : value.Trim();
            if (SetProperty(Model.Name, name, next => Model.Name = next))
                Board.Save();
        }
    }

    internal void Refresh(IReadOnlyDictionary<string, HubCard> available, bool horizontal, bool sourceUpdate = false)
    {
        bool hadMeters = HasMeters;
        // A source snapshot changes membership, never the order of surviving slots.
        // Remove and insert in place so a sibling's resize grip stays attached.
        if (sourceUpdate)
            for (int i = Cards.Count - 1; i >= 0; i--)
                if (!available.ContainsKey(Cards[i].Id)) Cards.RemoveAt(i);

        int index = 0;
        foreach (string id in Model.Order(horizontal))
        {
            if (!available.TryGetValue(id, out var card) || Board.Document.HiddenBuiltInCards.Contains(id) ||
                (card.Kind == CardKind.Extension && Board.Document.HiddenExtensionCards.Contains(id)))
                continue;
            if (index == Cards.Count || (sourceUpdate && Cards[index].Id != id))
                Cards.Insert(index, card);
            else if (Cards[index] != card)
                Cards[index] = card;
            index++;
        }
        while (Cards.Count > index)
            Cards.RemoveAt(Cards.Count - 1);
        UnreadCount = Cards.Sum(card => card.Kind == CardKind.GitHub ? Board.GitHubUnreadCount : card.UnreadCount);
        if (HasMeters != hadMeters) OnPropertyChanged(nameof(HasMeters));
    }
}

internal sealed class BuiltInCardChoice(BoardViewModel board, string id, string title) : ObservableObject
{
    internal string Id => id;
    public string Title => title;
    public bool ShowOnBoard
    {
        get => !board.Document.HiddenBuiltInCards.Contains(id);
        set
        {
            if (value == ShowOnBoard) return;
            board.SetBuiltInVisible(id, value);
            OnPropertyChanged();
        }
    }
}
