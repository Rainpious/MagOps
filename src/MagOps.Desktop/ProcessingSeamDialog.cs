using MagOps.Core.Processing;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed partial class ProcessingSeamDialog : Form
{
    private readonly ProcessingSession session;
    private readonly ProcessingRun current;
    private readonly ProcessingArtifact point;
    private readonly ComboBox basis = Choice("seamBasis", "对照版本", 324);
    private readonly ComboBox first = Choice("seamFirst", "第一段", 348);
    private readonly ComboBox second = Choice("seamSecond", "第二段", 348);
    private readonly ComboBox mode = Choice("seamMode", "比较方式", 163);
    private readonly NumericUpDown bearing = new()
    {
        Name = "processing.seamBearing", AccessibleName = "沿线方位角，网格北顺时针",
        Minimum = 0, Maximum = 360, DecimalPlaces = 3, Width = 99, Anchor = AnchorStyles.Left
    };
    private readonly Button evaluate, swap;
    private readonly CheckBox increases = new() { Name = "processing.seamIncreases", Text = "仅看绝对差增大",
        AutoSize = true, Anchor = AnchorStyles.Left, Enabled = false };
    private readonly Label status = Caption("");
    private readonly TextBox memo = new() { Name = "processing.seamDetails", Multiline = true, ReadOnly = true,
        ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, AccessibleName = "对照范围和注意事项" };
    private readonly DataGridView table = new()
    {
        Name = "processing.seamRows", AccessibleName = "按同一支撑测点比较的差值",
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        RowHeadersVisible = false, VirtualMode = true, AutoGenerateColumns = false,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
        ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect
    };
    private ProcessingSeamReview? review, other;
    private bool Cross => basis.SelectedItem is SeamReference { Pair: not null };
    private SeamResult? result;
    private IReadOnlyList<SeamComparison> shown = [];
    private CancellationTokenSource? pending;

    private static ComboBox Choice(string name, string label, int width) => new()
    {
        Name = "processing." + name, AccessibleName = label, Width = width, DropDownWidth = 664,
        Anchor = AnchorStyles.Left, DropDownStyle = ComboBoxStyle.DropDownList
    };
    private static Label Caption(string text) => new()
    {
        Text = text, AutoSize = true, UseMnemonic = false, ForeColor = UiTheme.TextSecondary,
        Anchor = AnchorStyles.Left, Margin = new Padding(4,5,4,5)
    };

    public ProcessingSeamDialog(ProcessingSession ownerSession, ProcessingRun run, ProcessingArtifact selected,
        IReadOnlyList<SeamReference> options, double azimuth)
    {
        session = ownerSession;
        current = run;
        point = selected;
        Text = $"接缝复核    ·    {current.Plan.Name}    /    {point.Label}";
        Name = "processing.seamDialog";
        Font = UiTheme.BodyFont;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96,96);
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(750,515);
        ClientSize = new Size(1150,675);
        BackColor = UiTheme.Workspace;
        ShowInTaskbar = false;
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), RowCount = 7, ColumnCount = 1 };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for (int i = 0; i < 7; i++) page.RowStyles.Add(i is 4 or 5
            ? new RowStyle(SizeType.Percent, i == 4 ? 35 : 65) : new RowStyle(SizeType.AutoSize));
        void Bar(int row, params Control[] items)
        {
            var flow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Margin = Padding.Empty };
            flow.Controls.AddRange(items);
            page.Controls.Add(flow,0,row);
        }
        var title = Caption("接缝复核");
        title.Font = UiTheme.SectionFont;
        title.ForeColor = UiTheme.Accent;
        foreach (var choice in options) basis.Items.Add(choice);
        var refresh = UiComponents.Button("重读批次", async (_,_) => await OpenAsync(), UiButtonRole.Subtle);
        refresh.Name = "processing.seamRefresh";
        var pair = UiComponents.Button("跨表…", (_,_) => ChooseSecondTable(), UiButtonRole.Subtle);
        pair.Name = "processing.seamPair";
        pair.Visible = point.Tool == "import" && point.Channel == "TmiRawNt";
        Bar(0, title, Caption("对照"), basis, refresh, pair, Caption("只读    ·    差值均取第一段减第二段"));
        swap = UiComponents.Button("互换", (_,_) => (first.SelectedIndex,second.SelectedIndex) =
            (second.SelectedIndex,first.SelectedIndex), UiButtonRole.Subtle);
        swap.Name = "processing.seamSwap";
        Bar(1, Caption("第一段"), first, Caption("第二段"), second, swap);
        mode.Items.AddRange(["同轨续接（三窗）", "平行邻线（10 m 箱）"]);
        bearing.Value = double.IsFinite(azimuth) ? (decimal)((azimuth % 180 + 180) % 180) : 0;
        evaluate = UiComponents.Button("计算差值", async (_,_) => await CompareAsync(), UiButtonRole.Primary);
        evaluate.Name = "processing.seamEvaluate";
        Bar(2, Caption("方式"), mode, Caption("沿线方位角"), bearing, Caption("°  格网北顺时针"), evaluate, increases);
        status.Font = UiTheme.BodyBoldFont;
        status.ForeColor = UiTheme.Accent;
        status.Name = "processing.seamStatus";
        page.Controls.Add(status,0,3);
        page.Controls.Add(memo,0,4);
        page.Controls.Add(table,0,5);
        var close = UiComponents.Button("关闭", (_,_) => Close(), UiButtonRole.Subtle);
        close.Name = "processing.seamClose";
        CancelButton = close;
        Bar(6, close, Caption("选中行按 Ctrl+C 复制明细。缺少支撑留空，沿线差异不能直接用作改正量。"));
        Controls.Add(page);
        page.Resize += (_,_) => status.MaximumSize = new Size(Math.Max(280,page.ClientSize.Width-page.Padding.Horizontal-25),0);
        table.CellValueNeeded += ShowValue;
        increases.CheckedChanged += (_,_) => FilterResults();
        first.SelectedIndexChanged += (_,_) => ClearResult();
        second.SelectedIndexChanged += (_,_) => ClearResult();
        mode.SelectedIndexChanged += (_,_) => ClearResult();
        bearing.ValueChanged += (_,_) => ClearResult();
        basis.SelectedIndexChanged += async (_,_) => await OpenAsync();
        FormClosing += (_,_) => pending?.Cancel();
        Disposed += (_,_) => pending?.Cancel();
        Shown += (_,_) =>
        {
            var room = Screen.FromControl(this).WorkingArea;
            int w = Math.Min(room.Width - 12, LogicalToDeviceUnits(1160));
            int h = Math.Min(room.Height - 12, LogicalToDeviceUnits(690));
            Bounds = new Rectangle(room.Left + (room.Width-w)/2, room.Top + (room.Height-h)/2, w, h);
            first.Width = second.Width = LogicalToDeviceUnits(280);
            basis.Width = LogicalToDeviceUnits(288);
            bearing.Width = LogicalToDeviceUnits(93);
            mode.Width = LogicalToDeviceUnits(178);
            foreach (var box in new[]{first,second,basis}) box.DropDownWidth = LogicalToDeviceUnits(564);
            AddColumns();
            basis.SelectedIndex = 0;
        };
    }

    private sealed record LineItem(ProcessingSeamSegment Leg)
    {
        public override string ToString() => $"#{Leg.SegmentId}   {Leg.Line}   {Leg.Day ?? "测日未知"}   起行 {Leg.FirstRow}";
    }

    private void EnableSelection()
    {
        bool canChoose = pending == null && review != null;
        first.Enabled = second.Enabled = mode.Enabled = bearing.Enabled = canChoose;
        bool selected = canChoose && first.SelectedIndex >= 0 && second.SelectedIndex >= 0;
        swap.Enabled = !Cross && selected;
        evaluate.Enabled = selected && (Cross ? other != null : first.SelectedIndex != second.SelectedIndex)
            && mode.SelectedIndex >= 0;
    }

    private void ClearResult()
    {
        result = null;
        increases.Enabled = increases.Checked = false;
        FilterResults();
        EnableSelection();
        status.Text = review == null ? "正在核验来源与测点批次…" : swap.Enabled && first.SelectedIndex == second.SelectedIndex
            ? "请选择不同的原始测段。" : "请选两段与比较方式，核对方位角后计算。";
        memo.Text = review == null ? "" : DescribeSource();
    }

    private async Task OpenAsync()
    {
        if (basis.SelectedItem is not SeamReference reference) return;
        pending?.Cancel();
        using var cts = new CancellationTokenSource();
        pending = cts;
        try
        {
            int i = first.SelectedIndex;
            int j = (other ?? review)?.SourceHash == (reference.Pair?.Hash ?? session.Source.Sha256)
                ? second.SelectedIndex : -1;
            review = other = null;
            first.Items.Clear();
            second.Items.Clear();
            ClearResult();
            var views = await Task.Run(() => ReadSources(reference,cts.Token),cts.Token);
            if (cts.IsCancellationRequested || IsDisposed) return;
            (review,other) = views;
            first.Items.AddRange(review.Segments.Select(s => new LineItem(s)).ToArray());
            second.Items.AddRange((other ?? review).Segments.Select(s => new LineItem(s)).ToArray());
            if (i < first.Items.Count) first.SelectedIndex = i;
            if (j < second.Items.Count) second.SelectedIndex = j;
            ClearResult();
        }
        catch (Exception ex) { Fail(cts, ex); }
        finally
        {
            if (pending == cts) { pending = null; if (!IsDisposed) EnableSelection(); }
        }
    }

    private void ChooseSecondTable()
    {
        using var dialog = new ProcessingCrossSourceDialog(session,current.Options.ProjectionMode);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Selection is not { } selected) return;
        var option = new SeamReference($"跨表  ·  {Path.GetFileName(selected.File)}    {selected.Entry.Created:MM-dd HH:mm:ss}", null, null)
            { Pair = selected };
        int index = basis.Items.IndexOf(option);
        if (index >= 0 && index == basis.SelectedIndex) _ = OpenAsync();
        else basis.SelectedIndex = index < 0 ? basis.Items.Add(option) : index;
    }

    private (ProcessingSeamReview First, ProcessingSeamReview? Second) ReadSources(SeamReference reference, CancellationToken token)
    {
        if (reference.Pair is not { } pair)
            return (session.OpenSeamReview(current,point.StepId,reference.Run,reference.Id,token),null);
        var primary = session.OpenCrossSeamReview(current,point.StepId,token);
        var separate = new ProcessingSession(session.OutputRoot);
        var input = separate.Open(pair.File,pair.Projection,token);
        if (input.Sha256 != pair.Hash || input.Projection.Parameters != session.Source.Projection.Parameters)
            throw new InvalidDataException("第二表内容或坐标依据已变化，请重新选择。");
        var batch = separate.LoadRun(pair.Entry.Path,token);
        var id = batch.Plan.Steps.FirstOrDefault()?.Id;
        if (id == null || !batch.Artifacts.ContainsKey(id))
            throw new InvalidDataException("第二批次缺少输入测点。请先明确原始总场列并执行至输入步骤。");
        return (primary,separate.OpenCrossSeamReview(batch,id,token));
    }

    private async Task CompareAsync()
    {
        if (pending != null || review is not { } data || first.SelectedItem is not LineItem a ||
            second.SelectedItem is not LineItem b || mode.SelectedIndex < 0) return;
        using var cts = new CancellationTokenSource();
        pending = cts;
        try
        {
            var method = mode.SelectedIndex == 0 ? SeamMode.Continuation : SeamMode.Parallel;
            double direction = (double)bearing.Value;
            ClearResult();
            status.Text = "正在复核共同测点、计算差值并检查来源…";
            var right = other;
            var values = await Task.Run(() => right == null
                ? data.Evaluate(a.Leg.SegmentId,b.Leg.SegmentId,method,direction,cts.Token)
                : data.EvaluateCross(right,a.Leg.SegmentId,b.Leg.SegmentId,method,direction,cts.Token),cts.Token);
            if (cts.IsCancellationRequested || IsDisposed) return;
            result = values;
            Present();
        }
        catch (Exception ex) { Fail(cts,ex); }
        finally
        {
            if (pending == cts) { pending = null; if (!IsDisposed) EnableSelection(); }
        }
    }

    private void Fail(CancellationTokenSource request, Exception error)
    {
        if (request.IsCancellationRequested || IsDisposed) return;
        if (error is IOException or InvalidDataException) review = null;
        ClearResult();
        status.Text = "未能复核。请检查所选测段、方位角或重读批次。";
        memo.Text = error.Message;
    }
}
