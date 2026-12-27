using CommunityToolkit.Mvvm.ComponentModel;

namespace EdgeNotificationHub;

internal sealed partial class NotificationCenter
{
    [ObservableProperty] private string filterText = "";
    [ObservableProperty] private int filterMode;
    [ObservableProperty] private bool filtering;
    [ObservableProperty] private IReadOnlyList<AppRow> listedRows = [];
    [ObservableProperty] private string filterSummary = "";

    internal const int PageSize = 32;
    private int pageIndex;
    internal int ReturnPage => Filtering ? 0 : pageIndex;
    internal void RestorePage(int page) => ShowPage(page);
    private bool clearing;
    [ObservableProperty] private IReadOnlyList<AppRow> pageRows = [];
    [ObservableProperty] private bool hasPages;
    [ObservableProperty] private bool canPageBack;
    [ObservableProperty] private bool canPageForward;
    [ObservableProperty] private string pageLabel = "";

    // A hidden source still occupies one slot so the restore action is reachable.
    private static int Slots(AppRow row) => Math.Max(1, row.Messages.Count);

    internal void ShowSourcePage(string key)
    {
        int offset = 0;
        foreach (var row in ListedRows)
        {
            if (row.Key == key) { ShowPage(offset / PageSize); return; }
            offset += Slots(row);
        }
    }

    internal void TurnPage(int direction)
    {
        if (!Open || !InList || direction is not (-1 or 1)) return;
        ShowPage(pageIndex + direction);
    }

    private void ShowPage(int requested)
    {
        int pages = Math.Max(1, (ListedRows.Sum(Slots) + PageSize - 1) / PageSize);
        pageIndex = Math.Clamp(requested, 0, pages - 1);
        HasPages = pages > 1;
        CanPageBack = pageIndex > 0;
        CanPageForward = pageIndex + 1 < pages;
        PageLabel = $"{pageIndex + 1} / {pages}";
        if (!HasPages) { PageRows = ListedRows; return; }

        int skip = pageIndex * PageSize, left = PageSize;
        List<AppRow> page = [];
        foreach (var row in ListedRows)
        {
            int size = Slots(row);
            if (skip >= size) { skip -= size; continue; }
            int take = Math.Min(left, size - skip);
            page.Add(take == size ? row : row with
            {
                PageSlice = row.Messages.Skip(skip).Take(take).ToArray(),
                Status = $"{skip + 1}–{skip + take}/{size} · {row.Status}"
            });
            skip = 0;
            left -= take;
            if (left == 0) break;
        }
        PageRows = page;
    }

    partial void OnRowsChanged(IReadOnlyList<AppRow> value) => ApplyFilter();
    partial void OnFilterTextChanged(string value) { if (!clearing) ApplyFilter(resetPage: true); }
    partial void OnFilterModeChanged(int value) { if (!clearing) ApplyFilter(resetPage: true); }
    partial void OnOpenChanged(bool value)
    {
        if (!value) ClearFilter();
    }

    internal void ClearFilter()
    {
        clearing = true;
        try { FilterText = ""; FilterMode = 0; }
        finally { clearing = false; }
        ApplyFilter(resetPage: true);
    }

    internal bool IsListed(ToastRow row) =>
        Open && InList && PageRows.Any(group => group.PageMessages.Contains(row));

    private void ApplyFilter(bool resetPage = false)
    {
        var terms = FilterText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        Filtering = terms.Length != 0 || FilterMode > 0;
        if (!Filtering)
        {
            ListedRows = Rows;
            ShowPage(resetPage ? 0 : pageIndex);
            FilterSummary = "";
            return;
        }

        // Project the rendered groups, never the raw Windows snapshot. This keeps
        // dismissed, muted and GitHub-deduplicated messages out of search.
        List<AppRow> matches = [];
        int count = 0;
        foreach (var row in Rows)
        {
            var remaining = terms.Where(t => !row.Name.Contains(t, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (!row.Visible)
            {
                if (FilterMode != 1 && remaining.Length == 0) matches.Add(row);
                continue;
            }
            if (FilterMode == 2) continue;
            // Keep the term loop allocation-free per message. The predicate is
            // shared by this group, rather than capturing every message anew.
            bool Matches(ToastRow message)
            {
                if (FilterMode == 1 && !message.Unread) return false;
                foreach (var term in remaining)
                    if (!message.Value.Contains(term, StringComparison.OrdinalIgnoreCase)) return false;
                return true;
            }
            var messages = row.Messages.Where(Matches).ToArray();
            if (messages.Length == 0) continue;
            count += messages.Length;
            matches.Add(row with
            {
                Messages = messages, Status = $"{messages.Length} 条匹配",
                HasUnread = messages.Any(m => m.Unread), ShowSourceActions = false
            });
        }
        ListedRows = matches;
        ShowPage(resetPage ? 0 : pageIndex);
        FilterSummary = matches.Count == 0 ? "没有匹配的通知或来源" :
            FilterMode == 2 ? $"{matches.Count} 个已隐藏来源" : $"{matches.Count} 个来源 · {count} 条消息";
    }
}
