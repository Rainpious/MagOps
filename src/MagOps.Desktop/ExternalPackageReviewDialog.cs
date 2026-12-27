using System.Text;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed class ExternalPackageReviewDialog : Form
{
    private readonly string _root, _workarea;
    private IReadOnlyList<ExternalPackageInspection> _items;
    private readonly ComboBox _scope = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "汇总范围", Width = 158, Anchor = AnchorStyles.Left
    };
    private readonly Label _count = new() { AutoSize = true, Anchor = AnchorStyles.Left, UseMnemonic = false };
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, RowHeadersVisible = false, MultiSelect = false,
        AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders, AccessibleName = "已登记文件族"
    };
    private readonly TextBox _summary = Detail("核对要点"), _files = Detail("成员与来源"), _history = Detail("复核记录");
    private readonly Button _verify, _retire, _reopen;
    private bool _needsRefresh;
    private ExternalPackageInspection? Current => _grid.CurrentRow?.Tag as ExternalPackageInspection;

    public ExternalPackageReviewDialog(string root, string workarea, IReadOnlyList<ExternalPackageInspection> items,
        string focusPackageId)
    {
        _root = root;
        _workarea = workarea;
        _items = items;
        Text = "外部成果　·　复核与汇总";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = UiTheme.BodyFont;
        MinimumSize = new Size(740, 545);
        Size = new Size(1060, 735);
        StartPosition = FormStartPosition.CenterParent;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = UiTheme.PagePadding, RowCount = 5, ColumnCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(UiComponents.PageHeader("外部成果复核", "按整包复核。内部引用未验证，复核不授予生产资格。"), 0, 0);
        var filter = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        _scope.Items.AddRange(["本项目全部", "当前工区", "仅项目汇总包"]);
        if (_workarea.Length == 0) _scope.Items[1] = "尚未选择工区";
        var focus = items.FirstOrDefault(x => x.PackageId == focusPackageId);
        _scope.SelectedIndex = _workarea.Length > 0 && (focus?.WorkareaId == _workarea ||
            focus == null && items.Any(x => x.WorkareaId == _workarea)) ? 1 : 0;
        filter.Controls.AddRange([_scope, UiComponents.Button("重新检查", (_, _) => Reload()), _count]);
        layout.Controls.Add(filter, 0, 1);
        foreach (var (text, weight, width) in new[] { ("文件族", 24, 134), ("范围", 11, 92), ("工区", 15, 112),
            ("作业日", 16, 144), ("件数", 8, 70), ("状态", 11, 92), ("复核人", 15, 128) })
            _grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = text, FillWeight = weight, MinimumWidth = width, SortMode = DataGridViewColumnSortMode.NotSortable
            });
        layout.Controls.Add(_grid, 0, 2);
        var tabs = new TabControl { Dock = DockStyle.Fill };
        foreach (var detail in new[] { _summary, _files, _history })
        {
            var tab = new TabPage(detail.AccessibleName) { Padding = new Padding(4) };
            tab.Controls.Add(detail);
            tabs.TabPages.Add(tab);
        }
        layout.Controls.Add(tabs, 0, 3);
        _verify = UiComponents.Button("确认复核…", (_, _) => Decide("VERIFIED"), UiButtonRole.Primary);
        _reopen = UiComponents.Button("退回待核…", (_, _) => Decide("REVIEW_REQUIRED"));
        _retire = UiComponents.Button("停用此包…", (_, _) => Decide("RETIRED"), UiButtonRole.Danger);
        var close = UiComponents.Button("关闭", (_, _) => Close(), UiButtonRole.Subtle);
        CancelButton = close;
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        actions.Controls.AddRange([_verify, _reopen, _retire, close]);
        layout.Controls.Add(actions, 0, 4);
        Controls.Add(layout);
        UiTheme.Apply(this);
        _grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        _grid.SizeChanged += (_, _) => FitGrid();
        _grid.DpiChangedAfterParent += (_, _) => FitGrid();
        _scope.SelectedIndexChanged += (_, _) => Populate();
        _grid.CurrentCellChanged += (_, _) => DisplayCurrent();
        tabs.SelectedIndexChanged += (_, _) =>
        {
            if (tabs.SelectedTab?.Controls[0] is TextBox text) text.Select(0, 0);
        };
        Populate(focusPackageId);
        Shown += (_, _) => { FitGrid(); Populate(focusPackageId); };
    }

    private void FitGrid()
    {
        string[] samples = ["文件族名称", "工区包", "当前工区", "0000-00-00", "件数", "待复核", "最近复核人员"];
        int minimum = SystemInformation.VerticalScrollBarWidth + 6;
        for (int n = 0; n < samples.Length; n++)
        {
            int sample = TextRenderer.MeasureText(samples[n], UiTheme.BodyBoldFont).Width;
            int width = sample + _grid.DefaultCellStyle.Padding.Horizontal + 8;
            _grid.Columns[n].MinimumWidth = width;
            minimum += width;
        }
        _grid.Columns[6].Visible = _grid.ClientSize.Width >= minimum;
        _grid.Columns[4].Visible = _grid.ClientSize.Width >= minimum - _grid.Columns[6].MinimumWidth;
        _grid.Columns[3].Visible = _grid.ClientSize.Width >= minimum - _grid.Columns[6].MinimumWidth - _grid.Columns[4].MinimumWidth;
    }

    private static TextBox Detail(string name) => new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
        BorderStyle = BorderStyle.FixedSingle, AccessibleName = name, WordWrap = true, MaxLength = 0
    };

    private static string LabelFor(string code) => code switch
    {
        "day" => "日包", "workarea" => "工区包", "project" => "项目包",
        "REVIEW_REQUIRED" => "待复核", "VERIFIED" => "已复核", "STALE" => "已过期", "RETIRED" => "已停用",
        "MISSING" => "有缺失", "INTACT" => "与登记一致", "INVALIDATED" => "原结论失效",
        _ => "待核实"
    };

    private static string Family(ExternalPackageInspection item) =>
        Path.GetFileName(Path.GetDirectoryName(item.ManifestPath)) is { Length: > 0 } name ? name : item.PackageId;

    private void Populate(string? select = null)
    {
        _grid.Rows.Clear();
        var visible = _items.Where(i => _scope.SelectedIndex switch
        {
            1 => _workarea.Length > 0 && i.WorkareaId == _workarea,
            2 => i.Declaration?.Scope == "project" || i.Declaration == null && i.WorkareaId.Length == 0,
            _ => true
        }).ToArray();
        _count.Text = $"{visible.Length} 包　" + string.Join("　", visible.GroupBy(i => i.Status).Select(g => $"{LabelFor(g.Key)} {g.Count()}"));
        foreach (var i in visible)
        {
            var last = i.History.LastOrDefault(h => h.Decision != "INVALIDATED");
            int index = _grid.Rows.Add(Family(i), LabelFor(i.Declaration?.Scope ?? ""), i.WorkareaName.Length > 0 ? i.WorkareaName : "—",
                i.Declaration?.Scope == "day" ? i.Declaration.WorkDate : "—", i.FileCount, LabelFor(i.Status), last?.Reviewer ?? "—");
            var row = _grid.Rows[index];
            row.Tag = i;
            row.Cells[0].ToolTipText = i.ManifestPath;
            row.Cells[5].ToolTipText = i.Issues.FirstOrDefault();
            if (!SystemInformation.HighContrast && i.Status is "STALE" or "MISSING") row.DefaultCellStyle.BackColor = UiTheme.WarningSoft;
        }
        int match = Array.FindIndex(visible, x => x.PackageId == select);
        if (visible.Length > 0) _grid.CurrentCell = _grid.Rows[Math.Max(0, match)].Cells[0];
        DisplayCurrent();
    }

    private void DisplayCurrent()
    {
        var i = Current;
        _verify.Enabled = !_needsRefresh && i?.CanVerify == true;
        _reopen.Enabled = !_needsRefresh && i?.CanReopen == true;
        _retire.Enabled = !_needsRefresh && i?.CanRetire == true;
        _reopen.Text = i?.ReviewStatus == "RETIRED" ? "恢复为待核…" : "退回待核…";
        if (i == null)
        {
            _summary.Text = _items.Count == 0 ? "项目中还没有登记外部成果包。请先在上页选择文件族并预览，确认登记后再复核。" :
                "当前范围没有外部包。选择“本项目全部”可查看其他工区和项目汇总包。";
            _files.Clear();
            _history.Clear();
            return;
        }
        var d = i.Declaration;
        string date = d?.Scope == "day" ? $"　·　{d.WorkDate}" : "";
        var summary = new StringBuilder().AppendLine($"{Family(i)}　·　{LabelFor(i.Status)}　·　{i.FileCount} 件{date}")
            .AppendLine($"文件与来源　{LabelFor(i.FileStatus)}　　　人工状态　{LabelFor(i.ReviewStatus)}");
        foreach (string issue in i.Issues) summary.AppendLine(issue);
        if (d != null)
        {
            summary.AppendLine().AppendLine($"登记人　{d.CreatedBy}　　　阶段　{UiText.Display(d.ProcessingStage)}")
                .AppendLine($"工具　{d.Tool} {d.ToolVersion}　　　项目时区　{i.Manifest?.ProjectTimeZone}")
                .AppendLine($"坐标基准　{d.Crs}　　　高程基准　{d.HeightDatum}").AppendLine($"方法依据　{d.MethodEvidence}");
            if (!string.IsNullOrWhiteSpace(d.ReviewEvidence)) summary.AppendLine("登记附注　" + d.ReviewEvidence);
        }
        summary.AppendLine("登记清单　" + i.ManifestPath).AppendLine("成果包 ID　" + i.PackageId)
            .Append("登记 SHA-256　" + i.ManifestSha256);
        _summary.Text = summary.ToString();
        var files = new StringBuilder().AppendLine($"登记成员 {i.FileCount} 件");
        if (i.Manifest is { } manifest)
        {
            foreach (var f in manifest.Files)
                files.AppendLine($"{f.RelativePath}　{f.Length:N0} B").AppendLine(f.Sha256);
            files.AppendLine().AppendLine($"直接来源 {i.SourceCount} 件");
            foreach (var s in manifest.Sources) files.AppendLine(s.RelativePath).AppendLine(s.ArtifactId).AppendLine(s.Sha256);
            if (i.SourceReviews.Count > 0) files.AppendLine().AppendLine("上游外部包");
            foreach (var key in i.SourceReviews.Keys)
            {
                var source = _items.FirstOrDefault(x => x.PackageId == key);
                if (source != null) files.AppendLine($"{LabelFor(source.Status)}　{source.ManifestPath}");
            }
        }
        else files.AppendLine("清单无法确认，暂不按清单内容显示明细。");
        _files.Text = files.ToString();
        var history = new StringBuilder();
        foreach (var h in i.History.Reverse())
        {
            var reviewer = h.Decision == "INVALIDATED" ? "自动检查" : h.Reviewer;
            history.AppendLine($"{h.ReviewedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}　{LabelFor(h.Decision)}　{reviewer}")
                .AppendLine(h.Evidence).AppendLine("记录 ID　" + h.ReviewId);
            foreach (var s in h.SourceReviews) history.AppendLine($"上游　{s.Key}　{s.Value}");
            history.AppendLine();
        }
        _history.Text = history.Length > 0 ? history.ToString() : "还没有人工复核记录。登记时填写的说明不代替复核。";
    }

    private void Reload()
    {
        string? selected = Current?.PackageId;
        try
        {
            _items = BusyOperationDialog.RunCancellable(this, "复核与汇总", "核对登记清单、成员和上游来源…",
                (_, token) => ExternalPackageService.RefreshReviews(_root, token));
            _needsRefresh = false;
            Populate(selected);
        }
        catch (Exception ex)
        {
            _needsRefresh = true;
            _verify.Enabled = _retire.Enabled = _reopen.Enabled = false;
            _count.Text = "未完成检查，请重新检查后再操作";
            if (ex is not OperationCanceledException) MessageBox.Show(this, ex.Message, "未能刷新", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void Decide(string decision)
    {
        if (_needsRefresh || Current is not { } i) return;
        string caption = decision switch
        {
            "VERIFIED" => "确认整包复核",
            "RETIRED" => "停用此包",
            _ => i.ReviewStatus == "RETIRED" ? "恢复为待复核" : "退回待复核"
        };
        string note = decision switch
        {
            "VERIFIED" => "请填写实际核对的文件、内容及依据。内部引用未验证，不自动选用该包。",
            "RETIRED" => "保留包内文件和复核记录。依赖此包的已复核成果会失效。",
            _ => "回到待复核状态。关联成果须重新核实，不自动恢复先前的复核结论。"
        };
        var input = PromptDialog.Show(this, $"{caption}　·　{Family(i)}",
            [new("reviewer", "复核人", Required: true),
             new("evidence", decision == "VERIFIED" ? "核对内容与依据" : "操作原因", Multiline: true, Required: true)],
            width: 680, note: $"{i.ManifestPath}\n{note}");
        if (input == null) return;
        try
        {
            _items = BusyOperationDialog.RunCancellable(this, caption, "再次核对文件、来源与复核记录，保存整包状态…",
                (_, token) => ExternalPackageService.Review(_root, i, decision, input["reviewer"], input["evidence"], token));
            Populate(i.PackageId);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "未能提交，重新核对文件", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Reload();
        }
    }
}
