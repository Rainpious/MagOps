using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed record SeamPairSource(string File, OasisProjectionMode Projection, string Hash, ProcessingHistory Entry);

/// <summary>Select a sealed import from the same work area. Reading a second table never opens it
/// as the main workspace input, creates a processing run or replaces an adopted product.</summary>
internal sealed class ProcessingCrossSourceDialog : Form
{
    private readonly TextBox file = new() { Name = "processing.crossCsv", AccessibleName = "第二表原始 CSV",
        Anchor = AnchorStyles.Left | AnchorStyles.Right, PlaceholderText = "选择另一份已在本工区运行过的原始测点表" };
    private readonly ComboBox mode = new() { Name = "processing.crossProjection", AccessibleName = "第二表运行时的投影选项",
        DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left };
    private readonly ListBox history = new() { Name = "processing.crossHistory", AccessibleName = "第二表已有批次",
        HorizontalScrollbar = true, Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly Label status = new() { Name = "processing.crossStatus", AutoSize = true, UseMnemonic = false,
        ForeColor = UiTheme.TextSecondary, Anchor = AnchorStyles.Left };
    private readonly Button select;
    private readonly ProcessingSession session;
    private CancellationTokenSource? pending;
    internal SeamPairSource? Selection { get; private set; }

    private sealed record Entry(SeamPairSource Source)
    {
        public override string ToString() => $"{Source.Entry.Created:yyyy-MM-dd HH:mm:ss}    {Source.Entry.Name}    {Source.Entry.Status}    {Path.GetFileName(Source.Entry.Path)}";
    }

    public ProcessingCrossSourceDialog(ProcessingSession first, OasisProjectionMode request)
    {
        session = first;
        Text = "复核另一张原始总场测点表";
        Font = UiTheme.BodyFont;
        Name = "processing.crossDialog";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96,96);
        BackColor = UiTheme.Workspace;
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(595,386);
        ClientSize = new Size(795,462);
        ShowInTaskbar = false;
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), RowCount = 6, ColumnCount = 2 };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        page.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int i = 0; i < 6; i++)
            page.RowStyles.Add(i == 4 ? new RowStyle(SizeType.Percent,100) : new RowStyle(SizeType.AutoSize));
        void Full(int row, Control c)
        {
            page.Controls.Add(c,0,row);
            page.SetColumnSpan(c,2);
        }
        var instructions = new Label { Text = "两表均需在当前工区选定原始磁场列和「原始总场」，并运行至「输入测点」。这里只读取所选历史批次的输入步骤，核对后请再指定两段。", AutoSize = true,
            UseMnemonic = false, ForeColor = UiTheme.TextPrimary, Margin = new Padding(4,5,4,10) };
        Full(0,instructions);
        page.Controls.Add(file,0,1);
        var browse = UiComponents.Button("选择第二表…", (_,_) => Browse(), UiButtonRole.Subtle);
        page.Controls.Add(browse,1,1);
        foreach (var projection in new[] { request, OasisProjectionMode.Auto, session.Source.Projection.Mode }.Distinct())
            mode.Items.Add(new ProjectionChoice(projection));
        mode.SelectedIndex = 0;
        var find = UiComponents.Button("查找已有批次", async (_,_) => await FindAsync());
        find.Name = "processing.crossFind";
        var lookup = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Margin = Padding.Empty };
        lookup.Controls.AddRange([new Label { Text = "运行时投影选项", AutoSize = true, Anchor = AnchorStyles.Left },mode,find]);
        Full(2,lookup);
        Full(3,status);
        Full(4,history);
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft };
        var back = UiComponents.Button("取消", (_,_) => Close(), UiButtonRole.Subtle);
        select = UiComponents.Button("核对两份输入", (_,_) =>
        {
            if (history.SelectedItem is not Entry entry || pending != null) return;
            Selection = entry.Source;
            DialogResult = DialogResult.OK;
        }, UiButtonRole.Primary);
        select.Name = "processing.crossChoose";
        select.Enabled = false;
        buttons.Controls.AddRange([back,select]);
        CancelButton = back;
        Full(5,buttons);
        Controls.Add(page);
        page.Resize += (_,_) =>
        {
            int width = Math.Max(240,page.ClientSize.Width-page.Padding.Horizontal-24);
            instructions.MaximumSize = status.MaximumSize = new Size(width,0);
        };
        file.TextChanged += (_,_) => ResetResults();
        mode.SelectedIndexChanged += (_,_) => ResetResults();
        history.SelectedIndexChanged += (_,_) => select.Enabled = pending == null && history.SelectedItem != null;
        Shown += (_,_) =>
        {
            mode.Width = LogicalToDeviceUnits(238);
            var room = Screen.FromControl(this).WorkingArea;
            int w = Math.Min(room.Width-12, LogicalToDeviceUnits(788)), h = Math.Min(room.Height-12,LogicalToDeviceUnits(480));
            Bounds = new Rectangle(room.Left+(room.Width-w)/2,room.Top+(room.Height-h)/2,w,h);
            ResetResults();
        };
        FormClosing += (_,_) => pending?.Cancel();
        Disposed += (_,_) => pending?.Cancel();
    }

    private sealed record ProjectionChoice(OasisProjectionMode Mode)
    {
        public override string ToString() => Mode switch
        {
            OasisProjectionMode.Auto => "自动识别",
            OasisProjectionMode.Wgs84Utm => "WGS 84 / UTM",
            OasisProjectionMode.GaussKruger => "高斯–克吕格",
            OasisProjectionMode.Gdm2000Rso => "GDM2000 半岛 RSO",
            OasisProjectionMode.Wgs84PeninsulaRso => "自定义半岛 RSO（WGS84）",
            OasisProjectionMode.KertauRsoMalaya => "Kertau 半岛 RSO",
            _ => Mode.ToString()
        };
    }

    private void Browse()
    {
        using var open = new OpenFileDialog { Filter = "航磁测点表|*.csv;*.csv.gz", Title = "核对第二份原始测点表",
            InitialDirectory = Path.GetDirectoryName(session.Source.Csv) };
        if (open.ShowDialog(this) == DialogResult.OK) file.Text = open.FileName;
    }

    private void ResetResults()
    {
        pending?.Cancel();
        select.Enabled = false;
        history.Items.Clear();
        status.Text = "第一表    " + Path.GetFileName(session.Source.Csv) + "    ·    " + session.Source.Projection.ShortLabel;
    }

    private async Task FindAsync()
    {
        ResetResults();
        using var cts = new CancellationTokenSource();
        pending = cts;
        try
        {
            string path = file.Text.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(path) || !OasisSurveyInput.IsSurveyFile(path) || !File.Exists(path))
                throw new InvalidDataException("请选择已有 CSV 或 CSV.GZ 文件。");
            var projection = ((ProjectionChoice)mode.SelectedItem!).Mode;
            status.Text = "正在核验第二表并查找当前工区的历史…";
            var listing = await Task.Run(() =>
            {
                var other = new ProcessingSession(session.OutputRoot);
                var input = other.Open(path,projection,cts.Token);
                if (input.Sha256 == session.Source.Sha256) throw new InvalidDataException("选择的表和第一表相同，请直接在同表中选段。");
                if (input.Projection.Parameters != session.Source.Projection.Parameters)
                    throw new InvalidDataException("两表投影参数不同，不能直接比较。");
                var items = other.ListRuns().Select(r => new Entry(new(input.Csv,projection,input.Sha256,r))).ToArray();
                return (input,items);
            },cts.Token);
            if (cts.IsCancellationRequested || IsDisposed) return;
            history.Items.AddRange(listing.items);
            history.SelectedIndex = -1;
            status.Text = listing.items.Length == 0
                ? "该投影选项下没有同源批次。请核对运行时的投影选项，或先返回工作台运行第二表的原始总场输入。"
                : $"{listing.input.Projection.Summary}。从下列批次选择已运行的原始总场输入。";
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested && !IsDisposed) status.Text = ex.Message;
        }
        finally
        {
            if (pending == cts)
            {
                pending = null;
                if (!IsDisposed) select.Enabled = history.SelectedItem != null;
            }
        }
    }
}
