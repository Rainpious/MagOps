namespace MagOps.Desktop.WpfRouting;

internal partial class RouteSortieRail : System.Windows.Controls.UserControl
{
    private bool _syncing;
    internal event Action<int>? SortieSelected;

    public RouteSortieRail()
    {
        InitializeComponent();
        PreviewAppearance.Apply(this);
        Sorties.SelectionChanged += (_, _) =>
        {
            if (!_syncing && Sorties.SelectedItem is RouteSortieViewRow row)
                SortieSelected?.Invoke(row.Index - 1);
        };
        Sorties.SizeChanged += (_, e) =>
        {
            if (e.HeightChanged && Sorties.SelectedItem is { } selected)
                Sorties.ScrollIntoView(selected);
        };
    }

    internal void SetRows(IReadOnlyList<RouteSortieViewRow> rows, int index)
    {
        _syncing = true;
        try { Sorties.ItemsSource = rows; }
        finally { _syncing = false; }
        Select(index);

        LimitSummary.Visibility = rows.Count > 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        if (rows.Count == 0) return;
        int overLimit = rows.Count(row => row.IsOverLimit);
        LimitText.Text = $"上限 {rows[0].LimitKm:0.##} km";
        LimitCountText.Text = overLimit == 0 ? $"{rows.Count} 架次均限内" : $"超限 {overLimit} / {rows.Count} 架次";
        LimitCountText.SetResourceReference(ForegroundProperty, overLimit == 0 ? "TieText" : "RouteLimitText");
    }

    internal void Select(int index)
    {
        _syncing = true;
        try
        {
            Sorties.SelectedIndex = index < Sorties.Items.Count ? index : -1;
            if (Sorties.SelectedItem is { } selected) Sorties.ScrollIntoView(selected);
        }
        finally { _syncing = false; }
    }
}
