using MagOps.Reporting;

namespace MagOps.Desktop;

internal sealed partial class BasicReportDialog
{
    private sealed record SurveySelection(string Block, string[] Indicators, bool Whole);

    // A report block is a choice made by the author. Neither the filename nor a line
    // name can identify it reliably. Do not preselect a named block on their behalf.
    private SurveySelection? SelectSurveyScope(BasicReportData d, ReportSnapshot snapshot)
    {
        var existing = BasicReportAdoption.ExistingSurveyBlocks(d);
        var names = existing.Concat(d.Corners.Select(c => c.Block.Trim())).Concat(d.MapRecords.Select(r => r.Block.Trim()))
            .Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        bool named = existing.Any(n => n.Length > 0);
        using var form = new Form
        {
            Name = "report.surveyScope", Text = "核对正式测线的采用范围", Font = UiTheme.BodyFont,
            AutoScaleMode = AutoScaleMode.Dpi, AutoScaleDimensions = new SizeF(96, 96),
            StartPosition = FormStartPosition.CenterParent, MinimumSize = new Size(630, 470),
            ClientSize = new Size(785, 563), ShowInTaskbar = false
        };
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 260));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
        body.Controls.Add(viewport, 0, 0);
        var panel = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, RowCount = 7, Margin = Padding.Empty };
        viewport.Controls.Add(panel);
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 7; i++) panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var heading = UiComponents.PageHeader("采用正式测线", Path.GetFileName(snapshot.Inputs.ProductionCsv));
        panel.Controls.Add(heading, 0, 0);
        var choose = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        var target = new ComboBox
        {
            Name = "survey.block", AccessibleName = "更新的报告区块", Width = 255, DropDownWidth = 350,
            DropDownStyle = ComboBoxStyle.DropDown, Anchor = AnchorStyles.Left
        };
        target.Items.AddRange(names);
        var unnamed = new CheckBox
        {
            Name = "survey.unnamed", AutoSize = true, Anchor = AnchorStyles.Left,
            Text = named ? "仅更新未分区的测线" : "单区报告，沿用空区块",
            Enabled = !named || d.Lines.Any(l => l.Block.Trim().Length == 0),
            Checked = !named && names.Length <= 1
        };
        choose.Controls.AddRange([new Label { Text = "目标区块", AutoSize = true, Anchor = AnchorStyles.Left }, target, unnamed]);
        panel.Controls.Add(choose, 0, 1);
        Label Info(string id, int row)
        {
            var label = new Label
            {
                Name = "survey." + id, UseMnemonic = false, AutoSize = true,
                Margin = new Padding(6, 6, 6, 8), Anchor = AnchorStyles.Left
            };
            panel.Controls.Add(label, 0, row);
            return label;
        }
        var status = Info("counts", 2);
        var choices = Enumerable.Range(0, 3).Select(i =>
        {
            var choice = new CheckBox { Name = "survey.metric" + i, AutoSize = true, UseMnemonic = false,
                Anchor = AnchorStyles.Left, Margin = new Padding(8, 5, 5, 5) };
            panel.Controls.Add(choice, 0, 3 + i);
            return choice;
        }).ToArray();
        var hint = Info("hint", 6);
        var note = new TextBox
        {
            Name = "survey.notes", Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill, MinimumSize = new Size(0, 75), AccessibleName = "测线与试验来源及警告"
        };
        string Fact(string key) => snapshot.Facts.FirstOrDefault(f => f.Id == key && f.Status == "AVAILABLE")?.Value ?? "未提供";
        string source = string.Join(Environment.NewLine,
            $"UTC    {Fact("utc_date_column")} + {Fact("utc_time_column")}    {Fact("utc_range")}",
            $"原始总磁场    {Fact("raw_magnetic_column")}    有数值 {Fact("raw_magnetic_valid_points")} / {Fact("retained_points")} 点（全表，nT，未按母线筛选）") + Environment.NewLine;
        string Boundary(string id) => snapshot.Facts.FirstOrDefault(f => f.Id == id && f.Status == "REFERENCE_ONLY")?.Value ?? "未知";
        if (snapshot.Facts.Any(f => f.Id == "source_boundary_breaks"))
            source += $"无逐点追溯，按原行序保守分段。换段 {Boundary("source_leg_changes")} 处，跳号 {Boundary("source_record_skips")} 处，" +
                $"逆序 {Boundary("source_record_reversals")} 处。正式母线额外断开 {Boundary("source_boundary_breaks")} 处。" + Environment.NewLine;
        string context = string.Join(Environment.NewLine, new[] { snapshot.Inputs.ProductionCsv,
            $"另按类型更新独立静态试验 {snapshot.StaticTrials.Count} 项。保留人工正文、其他区块的图件和统计。" }.Concat(snapshot.Warnings));
        body.Controls.Add(note, 0, 1);
        var bar = Actions();
        var back = UiComponents.Button("返回", (_, _) => form.DialogResult = DialogResult.Cancel, UiButtonRole.Subtle);
        var apply = UiComponents.Button("引用所选范围", (_, _) => form.DialogResult = DialogResult.OK, UiButtonRole.Primary);
        apply.Name = "survey.apply";
        form.CancelButton = back;
        bar.Controls.AddRange([apply, back]);
        UiComponents.SetDialogContent(form, body, bar, UiTheme.PagePadding);
        UiTheme.Apply(form);
        bool fitting = false;
        void Fit()
        {
            if (fitting || !form.IsHandleCreated || body.Height < 100) return;
            fitting = true;
            try
            {
                int available = body.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 21;
                var max = new Size(Math.Max(200, available), 0);
                bool compact = body.ClientSize.Height < form.LogicalToDeviceUnits(385);
                heading.Visible = hint.Visible = !compact;
                status.MaximumSize = hint.MaximumSize = max;
                target.Width = Math.Clamp(available - unnamed.PreferredSize.Width - form.LogicalToDeviceUnits(85),
                    form.LogicalToDeviceUnits(96), form.LogicalToDeviceUnits(255));
                foreach (var choice in choices) choice.MaximumSize = max;
                string details = source + (compact ? hint.Text + Environment.NewLine : "") + context;
                if (note.Text != details) note.Text = details;
                panel.PerformLayout();
                int reserve = Math.Max(note.MinimumSize.Height, note.Font.Height * 3 + note.Margin.Vertical + 6);
                body.RowStyles[0].Height = Math.Max(50, Math.Min(panel.Height + 2, body.ClientSize.Height - reserve));
            }
            finally { fitting = false; }
        }
        body.ClientSizeChanged += (_, _) => Fit();
        panel.SizeChanged += (_, _) => Fit();
        hint.TextChanged += (_, _) => Fit();
        form.Shown += (_, _) =>
        {
            var room = Screen.FromControl(form).WorkingArea;
            int width = Math.Min(room.Width - 12, form.LogicalToDeviceUnits(785));
            int height = Math.Min(room.Height - 12, form.LogicalToDeviceUnits(585));
            form.Bounds = new Rectangle(room.Left + (room.Width - width) / 2, room.Top + (room.Height - height) / 2, width, height);
            Fit();
        };
        string Block() => unnamed.Checked ? "" : target.Text.Trim();
        void RefreshScope()
        {
            target.Enabled = !unnamed.Checked;
            apply.Enabled = false;
            status.ForeColor = UiTheme.Warning;
            foreach (var choice in choices) { choice.Checked = choice.Enabled = false; choice.Text = "待选择区块"; }
            hint.Text = "请按已核实的测线来源选择区块，也可输入新区块名。";
            if (!unnamed.Checked && Block().Length == 0)
            {
                status.Text = "请选择本次更新的区块。不会按文件名或线号推断。";
                return;
            }
            try
            {
                var scope = BasicReportAdoption.InspectSurveyScope(d, snapshot, Block());
                bool mismatch = d["Main"].Length > 0 && d["Main"] != scope.Total.ToString();
                status.Text = $"{scope.Label} 由 {scope.Previous} 条更新为 {scope.Incoming} 条，新增 {scope.Added}、撤下 {scope.Removed}。" +
                    $" 其余保留 {scope.Others} 条，合计 {scope.Total} 条。" +
                    (mismatch ? $" 工作量仍填 {d["Main"]} 条，请核对。" : "");
                status.ForeColor = mismatch ? UiTheme.Warning : UiTheme.Accent;
                for (int i = 0; i < choices.Length; i++)
                {
                    var item = scope.Indicators[i];
                    var box = choices[i];
                    box.Tag = item.Metric;
                    box.Enabled = item.Available > 0;
                    box.Checked = box.Enabled && item.Existing == 0 && !item.Changed;
                    string prior = item.Confirmed ? "已核定" : item.Changed ? "曾修改" : "原有";
                    box.Text = $"{item.Metric}    本次 {item.Available} 条有值，{prior} {item.Existing} 条" +
                        (!box.Enabled ? "    无新值，保留原列" : item.Existing > 0 ? "    勾选才替换" : "");
                }
                hint.Text = "选中指标按整列替换，缺测留空，重新核定。未选指标按完整线号和母线身份保留。" +
                    "若保留的旧值找不到对应测线，整次引用将停止。" +
                    (Block().Length > 0 || named ? " 分区引用不重算全报告的设计里程和重复线。" : "");
                apply.Enabled = scope.Incoming > 0;
            }
            catch (InvalidDataException ex) { status.Text = ex.Message; }
        }
        unnamed.CheckedChanged += (_, _) => RefreshScope();
        target.TextChanged += (_, _) => RefreshScope();
        RefreshScope();
        if (form.ShowDialog(this) != DialogResult.OK || !apply.Enabled) return null;
        return new(Block(), choices.Where(c => c.Enabled && c.Checked).Select(c => (string)c.Tag!).ToArray(),
            unnamed.Checked && !named);
    }
}
