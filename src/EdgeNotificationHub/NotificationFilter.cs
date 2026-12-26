using CommunityToolkit.Mvvm.ComponentModel;

namespace EdgeNotificationHub;

internal sealed partial class NotificationCenter
{
    [ObservableProperty] private string filterText = "";
    [ObservableProperty] private int filterMode;
    [ObservableProperty] private bool filtering;
    [ObservableProperty] private IReadOnlyList<AppRow> listedRows = [];
    [ObservableProperty] private string filterSummary = "";

    partial void OnRowsChanged(IReadOnlyList<AppRow> value) => ApplyFilter();
    partial void OnFilterTextChanged(string value) => ApplyFilter();
    partial void OnFilterModeChanged(int value) => ApplyFilter();
    partial void OnOpenChanged(bool value)
    {
        if (!value) ClearFilter();
    }

    internal void ClearFilter()
    {
        FilterText = "";
        FilterMode = 0;
    }

    internal bool IsListed(ToastRow row) =>
        Open && InList && ListedRows.Any(group => group.Messages.Contains(row));

    private void ApplyFilter()
    {
        var terms = FilterText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        Filtering = terms.Length != 0 || FilterMode > 0;
        if (!Filtering)
        {
            ListedRows = Rows;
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
            var messages = row.Messages.Where(m => (FilterMode != 1 || m.Unread) &&
                remaining.All(t => m.Value.Contains(t, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (messages.Length == 0) continue;
            count += messages.Length;
            matches.Add(row with
            {
                Messages = messages, Status = $"{messages.Length} 条匹配",
                HasUnread = messages.Any(m => m.Unread), ShowSourceActions = false
            });
        }
        ListedRows = matches;
        FilterSummary = matches.Count == 0 ? "没有匹配的通知或来源" :
            FilterMode == 2 ? $"{matches.Count} 个已隐藏来源" : $"{matches.Count} 个来源 · {count} 条消息";
    }
}
