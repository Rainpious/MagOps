using System.Diagnostics;
using MagOps.Reporting;

namespace MagOps.Desktop;

internal sealed partial class BasicReportDialog
{
    private async Task History()
    {
        var current = Read();
        var batches = await Background("正在读取本工区的装配记录…", _store.History);
        if (batches.Count == 0)
        {
            Status("尚无装配记录。保存审阅稿或生成签审候选稿后，可在此查看各次采用值。");
            return;
        }
        using var dialog = new BasicReportHistoryDialog(_store, current, batches);
        if (dialog.ShowDialog(this) == DialogResult.OK && dialog.Selected is { } batch)
        {
            var restored = await Background("正在核实采用快照…", () => _store.ReadBatch(batch));
            if (Confirm($"{batch.When}　{batch.Kind}\n{restored["Title"]}　{restored["Area"]}\n\n" +
                "将以本批采用值替换编辑器中的字典内容，可撤销本次引用。硬盘上的字典、Word 和批次文件保持不变。\n\n读回本批采用值吗？"))
                Adopt(restored, "已读回 " + batch.When + " 的采用值。重新装配前请核实来源和人工修改。", BasicFields.Front);
        }
    }
}

internal sealed class BasicReportHistoryDialog : Form
{
    private readonly BasicReportStore _store;
    private readonly BasicReportData _current;
    private readonly DataGridView _rows = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        RowHeadersVisible = false,
        MultiSelect = false,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders
    };
    private readonly TextBox _info = new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Fill,
        BorderStyle = BorderStyle.FixedSingle,
        AccessibleName = "装配记录和核对结果",
        WordWrap = true
    };
    private readonly Button _verify, _sources, _directory, _use, _bundle;
    private CancellationTokenSource? _cancel;
    private BasicReportBatch? _displayed;
    public BasicReportBatch? Selected => _rows.CurrentRow?.Tag as BasicReportBatch;

    public BasicReportHistoryDialog(BasicReportStore store, BasicReportData current, IReadOnlyList<BasicReportBatch> batches)
    {
        _store = store;
        _current = current;
        Text = "历次装配　·　基础成果报告";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = UiTheme.BodyFont;
        MinimumSize = new Size(710, 460);
        Size = new Size(1020, 710);
        StartPosition = FormStartPosition.CenterParent;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = UiTheme.PagePadding, RowCount = 4, ColumnCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 35));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 65));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(UiComponents.PageHeader("历次装配", "选择批次核对文件及采用值。对照来源时才读取当前图件与数据文件。"), 0, 0);
        foreach (var (label, weight) in new[] { ("装配时间", 41), ("稿件", 23), ("待核项", 18), ("插图", 18) })
            _rows.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = label,
                FillWeight = weight,
                MinimumWidth = 80,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
        foreach (var batch in batches)
        {
            int index = _rows.Rows.Add(batch.When, batch.Kind, batch.Readable ? batch.Pending.ToString() : "—",
                batch.Readable ? batch.Figures.ToString() : "—");
            var row = _rows.Rows[index];
            row.Tag = batch;
            row.Cells[0].ToolTipText = batch.Name;
            if (!batch.Readable) row.DefaultCellStyle.BackColor = UiTheme.WarningSoft;
        }
        layout.Controls.Add(_rows, 0, 1);
        layout.Controls.Add(_info, 0, 2);
        _verify = UiComponents.Button("核对文件和采用值", async (_, _) => await Inspect(false), UiButtonRole.Primary);
        _sources = UiComponents.Button("同时对照当前来源", async (_, _) => await Inspect(true));
        _directory = UiComponents.Button("打开批次目录", (_, _) => OpenBatch());
        _use = UiComponents.Button("读回采用值…", (_, _) => DialogResult = DialogResult.OK);
        _bundle = UiComponents.ActionMenu("独立包 ▾", ("导出该批 ZIP…", () => Bundle(true)), ("核对已导出的 ZIP…", () => Bundle(false)));
        var close = UiComponents.Button("关闭", (_, _) => Close(), UiButtonRole.Subtle);
        CancelButton = close;
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        actions.Controls.AddRange([_verify, _sources, _use, _directory, _bundle, close]);
        layout.Controls.Add(actions, 0, 3);
        Controls.Add(layout);
        UiTheme.Apply(this);
        _rows.CurrentCellChanged += (_, _) =>
        {
            if (!ReferenceEquals(_displayed, Selected)) RefreshDetails();
        };
        Shown += (_, _) => RefreshDetails();
        FormClosing += (_, e) =>
        {
            if (_cancel == null) return;
            _cancel.Cancel();
            _info.Text = "正在结束本次核对…";
            e.Cancel = true;
        };
    }

    private void RefreshDetails()
    {
        var row = _displayed = Selected;
        _verify.Enabled = _sources.Enabled = _directory.Enabled = _bundle.Enabled = _cancel == null && row?.Readable == true;
        _use.Enabled = false;
        _info.Text = (row?.Summary ?? "").ReplaceLineEndings();
    }

    private void OpenBatch()
    {
        if (Selected is not { } batch) return;
        try { Process.Start(new ProcessStartInfo(_store.HistoryDirectory(batch)) { UseShellExecute = true }); }
        catch (Exception ex) { _info.Text = ex.Message; }
    }

    private async void Bundle(bool export)
    {
        if (Selected is not { Readable: true } batch || _cancel != null) return;
        using var signal = new CancellationTokenSource();
        _cancel = signal;
        _rows.Enabled = _verify.Enabled = _sources.Enabled = _directory.Enabled = _bundle.Enabled = _use.Enabled = false;
        try
        {
            var entries = await Task.Run(() => _store.BundleFiles(batch));
            signal.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(Selected, batch)) return;
            string label = batch.Kind == "签审候选" ? "签审候选，仍需人工签审" : $"内部审阅，{batch.Pending} 项待核";
            string summary = $"{batch.When}　{label}\n\n" + string.Join("\n", entries.Select(item => item.Name));
            _info.Text = summary.ReplaceLineEndings();
            using FileDialog dialog = export
                ? new SaveFileDialog { Title = "本地另存独立包", FileName = "基础成果报告_" + batch.Name + ".zip",
                    DefaultExt = "zip", AddExtension = true, OverwritePrompt = false }
                : new OpenFileDialog { Title = "选择独立包，与当前选中的历史批次核对" };
            dialog.Filter = "报告独立包|*.zip";
            if (export && MessageBox.Show(this, summary + "\n\n仅导出列出的本批文件。请核对稿别、资料和接收范围。继续在本机另存吗？",
                "导出独立包", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            string file = dialog.FileName;
            _info.Text = export ? "正在按装配记录组包并重新核对…" : "正在核对独立包内的每个文件…";
            var result = await Task.Run(() => export ? _store.ExportBundle(batch, file, signal.Token) :
                _store.VerifyBundle(batch, file, signal.Token));
            _info.Text = ($"{label}　{(export ? "导出并复核" : "核对")}通过　{result.Entries} 个文件\n" +
                result.Path + "\nSHA-256　" + result.Sha256 + "\n\n" + result.Details).ReplaceLineEndings();
            _info.SelectionStart = 0;
            _info.ScrollToCaret();
        }
        catch (OperationCanceledException) { _info.Text = "本次操作已取消。"; }
        catch (Exception ex) { _info.Text = ex.Message; }
        finally
        {
            _cancel = null;
            _rows.Enabled = true;
            _verify.Enabled = _sources.Enabled = _directory.Enabled = _bundle.Enabled = Selected?.Readable == true;
            if (signal.IsCancellationRequested) Close();
        }
    }

    private async Task Inspect(bool sources)
    {
        if (Selected is not { } batch || _cancel != null) return;
        using var signal = new CancellationTokenSource();
        _cancel = signal;
        _rows.Enabled = _verify.Enabled = _sources.Enabled = _directory.Enabled = _bundle.Enabled = _use.Enabled = false;
        _info.Text = sources ? "正在核对批次文件、快照和当前来源…" : "正在核对批次文件及采用值…";
        try
        {
            var check = await Task.Run(() => _store.InspectBatch(batch, _current, sources, signal.Token));
            signal.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(batch, Selected)) return;
            _info.Text = (check.Details + "\n\n" + batch.Summary).ReplaceLineEndings();
            _info.SelectionStart = 0;
            _info.ScrollToCaret();
            _use.Enabled = check.SnapshotMatches;
        }
        catch (OperationCanceledException) { _info.Text = "已停止核对。"; }
        catch (Exception ex) { _info.Text = ex.Message; }
        finally
        {
            _cancel = null;
            _rows.Enabled = true;
            _verify.Enabled = _sources.Enabled = _directory.Enabled = _bundle.Enabled = Selected?.Readable == true;
            if (signal.IsCancellationRequested) Close();
        }
    }
}
