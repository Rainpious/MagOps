using System.Diagnostics;
using System.Drawing.Imaging;
using MagOps.Core.Processing;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed partial class ProcessingWorkspace
{
    private static void OpenDirectory(string path)
    {
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException("无法找到此批次，请重新执行或核验历史记录。");
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void ViewMaps(string folder)
    {
        try
        {
            using var viewer = new OasisResultViewer(Path.Combine(folder, "maps"));
            viewer.ShowDialog(this);
        }
        catch (Exception ex) { Say(ex.Message, true); }
    }

    private ContextMenuStrip MenuFor(string key)
    {
        var menu = new ContextMenuStrip { Name = "processing." + key, Font = UiTheme.BodyFont, ShowImageMargin = false };
        menu.Closed += (_, _) => AutomaticSegmentationReviewDialog.DisposeMenuAfterClose(menu, this);
        return menu;
    }

    private void MenuItem(ContextMenuStrip menu, string label, Action action, bool enabled = true)
    {
        var item = menu.Items.Add(label);
        item.Enabled = enabled;
        item.Click += (_, _) =>
        {
            try { action(); }
            catch (Exception ex) { Say(ex.Message, true); }
        };
    }

    private void ExportMenu()
    {
        var button = _buttons["export"];
        BuildExportMenu().Show(button, new Point(button.Width, button.Height), ToolStripDropDownDirection.BelowLeft);
    }

    private ContextMenuStrip BuildExportMenu()
    {
        var menu = MenuFor("outputMenu");
        bool TrialGrid(ProcessingNode target)
        {
            if (!target.IsGrid) return false;
            if (Current.Results.TryGetValue(target.StepId, out var result)) return result.ReviewOnly;
            if (_nodes[0].Channel != "GridSampledRmiNt") return false;
            for (int depth = 0; depth < _nodes.Length; depth++)
            {
                var step = Plan.Steps[IndexOf(target.StepId)];
                if (step.Tool == "grid") return string.IsNullOrWhiteSpace(step.Parameters.GetValueOrDefault("sourceGrd"));
                int index = IndexOf(target.SourceId);
                if (index < 0) break;
                target = _nodes[index];
            }
            return true;
        }
        var grids = _nodes.Where(n => n.IsGrid && Plan.Steps[IndexOf(n.StepId)].Enabled).ToArray();
        bool enabled = _projectionConfirmed && _nodes.All(n => n.Error.Length == 0) && grids.Length > 0 && !grids.Any(TrialGrid);
        MenuItem(menu, "生成全方案图件和 KMZ…", () => _ = Execute(ProcessingRunMode.Export), enabled);
        MenuItem(menu, "导出至选中网格…", () => _ = Execute(ProcessingRunMode.Export, targetOnly: true),
            _projectionConfirmed && Node.IsGrid && Selected.Enabled && Node.Error.Length == 0 && !TrialGrid(Node));
        if (Current.Batch is { } run)
        {
            if (run.MapsDirectory is { } maps)
            {
                MenuItem(menu, "复核本批次图件…", () => ViewMaps(maps));
                string branches = Path.Combine(maps, "branches");
                if (Directory.Exists(branches))
                    foreach (var folder in Directory.GetDirectories(branches).Order())
                        if (Directory.Exists(Path.Combine(folder, "maps")))
                            MenuItem(menu, "复核分支 " + Path.GetFileName(folder) + "…", () => ViewMaps(folder));
                MenuItem(menu, "采用本批次图件…", () => _ = Adopt(run), _projectionConfirmed);
            }
            MenuItem(menu, "打开批次目录", () => _reveal(run.Directory));
        }
        menu.Items.Add(new ToolStripSeparator());
        if (Result is { } displayed)
        {
            bool matches = _projectionConfirmed && Current.Batch is { } batch &&
                batch.Artifacts.TryGetValue(Selected.Id, out var saved) && saved.Key == displayed.Key;
            bool usable = displayed.IsGrid || File.Exists(Path.Combine(displayed.Directory, "current.csv"));
            string action = displayed.ReviewOnly ? "仅供试算，不能采用本步" :
                displayed.IsGrid ? "采用本步网格…" : usable ? "采用本步测点…" : "采用本步测点（缺少有效表，请重算）";
            MenuItem(menu, action, () => _ = AdoptStep(), matches && usable && !displayed.ReviewOnly);
        }
        MenuItem(menu, "指定仪器 十点周期对照…", () => _ = ReviewPeriod(), _session != null && !Busy);
        MenuItem(menu, "查看已采用测点…", () => _ = OpenVersion(isGrid: false));
        MenuItem(menu, "查看已采用网格…", () => _ = OpenVersion(isGrid: true));
        menu.Items.Add(new ToolStripSeparator());
        if (Result is { } artifact)
        {
            void Copy(string label, string? path)
            {
                if (path is not null && File.Exists(path)) MenuItem(menu, label, () => _ = CopyResult(artifact, path));
            }
            if (!artifact.IsGrid)
            {
                Copy("另存有效测点 CSV…", Path.Combine(artifact.Directory, "current.csv"));
                Copy("另存全行审计 CSV…", artifact.CsvPath);
                Copy("另存改正明细 CSV…", Path.Combine(artifact.Directory, "changes.csv"));
            }
            Copy("另存本步 GRD…", artifact.GridPath);
            Copy("另存本步 XYZ…", artifact.XyzPath);
            Copy("另存测点回采残差 CSV…", Path.Combine(artifact.Directory, "grid-samples.csv"));
            Copy("另存整线留出核验 CSV…", Path.Combine(artifact.Directory, "holdout.csv"));
            Copy("另存保护点评价 CSV…", Path.Combine(artifact.Directory, "protected-points.csv"));
            Copy("另存保护段评价 CSV…", Path.Combine(artifact.Directory, "protected-segments.csv"));
        }
        MenuItem(menu, "另存审阅图 PNG…", SavePreview, _canvas.HasImage && _tab != 4);
        MenuItem(menu, "查看工作目录", () => _reveal(_output));
        return menu;
    }

    private async Task AdoptStep()
    {
        if (Busy || _pending || !_projectionConfirmed || Result is not { ReviewOnly: false } artifact ||
            Current.Batch is not { } run || !run.Artifacts.TryGetValue(Selected.Id, out var row) ||
            row.Key != artifact.Key) return;
        string type = artifact.IsGrid ? "网格" : "测点";
        string stepId = Selected.Id;
        using var dialog = Popup("采用本步" + type, U(550), U(345));
        dialog.Name = "processing.adoptVersion";
        var body = new TableLayoutPanel { RowCount = 4, ColumnCount = 1, AutoScroll = true };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++) body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var header = DialogNote($"{run.Plan.Name}    /    {StepLabel(Current.Index)}");
        header.ForeColor = UiTheme.Accent;
        header.Font = UiTheme.SectionFont;
        string treatment = Trace(Current, artifact).Summary;
        var details = DialogNote($"{Path.GetFileName(run.Source.Csv)}    ·    {run.Created:yyyy-MM-dd HH:mm:ss}\n" +
            (treatment.Length == 0 ? "" : treatment + "\n") +
            $"{artifact.Channel}    {artifact.Unit}\n" +
            $"当前{type}版本将更新。保留原表和历史版本，工区图件不受影响。" +
            (artifact.Warnings.Length == 0 ? "" : $"\n本步有 {artifact.Warnings.Length} 条提示，请先复核质量统计。"));
        var why = DialogNote("采用理由（可选）");
        var reason = new TextBox { Name = "processing.adoptReason", AccessibleName = "采用理由",
            Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, MinimumSize = new Size(0, U(60)), MaxLength = 500 };
        body.Controls.Add(header, 0, 0);
        body.Controls.Add(details, 0, 1);
        body.Controls.Add(why, 0, 2);
        body.Controls.Add(reason, 0, 3);
        UiComponents.WrapDialogText(body, header, details, why);
        DialogActions(dialog, body, "确认采用" + type);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string note = reason.Text.Trim();
        await Work("正在复核并保存" + type + "版本…", async (_, token) =>
        {
            string folder = await Task.Run(() => Session.AdoptVersion(run, stepId, note, token), token);
            Say($"已采用「{artifact.Label}」的{type}版本。{folder}");
            try { _reveal(folder); }
            catch (Exception ex) { Say($"已采用{type}版本。打开目录失败。{ex.Message}\n{folder}", true); }
        });
    }

    private async Task OpenVersion(bool isGrid)
    {
        string type = isGrid ? "网格" : "测点";
        await Work("正在核对已采用的" + type + "版本…", async (_, token) =>
        {
            string? folder = await Task.Run(() => Session.LatestVersion(isGrid, token), token);
            if (folder is null) { Say($"当前输入尚无已采用的{type}版本。"); return; }
            _reveal(folder);
            Say($"已打开当前{type}版本。{folder}");
        });
    }

    private async Task Adopt(ProcessingRun run)
    {
        string title = run.Options.AreaTitle;
        string prompt = $"确认采用「{run.Plan.Name}」的图件？\n\n图名    {title}\n生成时间    {run.Created:yyyy-MM-dd HH:mm:ss}\n" +
            $"输入    {Path.GetFileName(run.Source.Csv)}\n目录    {run.MapsDirectory}\n\n" +
            (Directory.Exists(Path.Combine(run.MapsDirectory!, "branches")) ? "批次含多组网格。登记主目录的图件，其余分支仍保留。\n" : "") +
            "确认后将登记为当前成果。保留以往批次。";
        if (MessageBox.Show(this, prompt, "采用已复核的图件", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        await Work("正在复核源表、投影和成果文件…", async (_, token) =>
        {
            string path = await Task.Run(() => Session.Adopt(run, token,
                folder => Invoke(() => _onAdopted?.Invoke(folder))), token);
            Say($"已采用「{run.Plan.Name}」图件。{path}");
        });
    }

    private string? NewOutput(string extension, string stem)
    {
        extension = extension.TrimStart('.');
        string cleaned = string.Concat(stem.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        using var dialog = new SaveFileDialog
        {
            Title = "另存为新文件", DefaultExt = extension, AddExtension = true, Filter = $"{extension.ToUpperInvariant()}|*.{extension}",
            InitialDirectory = _output, RestoreDirectory = true, FileName = cleaned + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss")
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return null;
        string dest = Path.GetFullPath(dialog.FileName);
        string home = Path.Combine(_output, "Processing") + Path.DirectorySeparatorChar;
        if (File.Exists(dest) || dest.StartsWith(home, StringComparison.OrdinalIgnoreCase))
            throw new IOException("请使用新文件名，且勿保存到处理缓存或批次记录内。");
        return dest;
    }

    private async Task CopyResult(ProcessingArtifact artifact, string path)
    {
        try
        {
            string stem = (artifact.ReviewOnly ? "试算_" : "") + $"{Plan.Name}_{Current.Index + 1:00}_{artifact.Label}_{Path.GetFileNameWithoutExtension(path)}";
            if (NewOutput(Path.GetExtension(path), stem) is not { } dest) return;
            await Work("正在核对并复制成果…", async (progress, token) =>
            {
                await Task.Run(async () =>
                {
                    if (artifact.IsGrid) _ = Session.Preview(artifact, Current.Options, progress, token);
                    else _ = Session.ReadSamples(artifact, token);
                    string temp = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    await using var source = File.OpenRead(path);
                    try
                    {
                        await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            await source.CopyToAsync(file, token);
                        token.ThrowIfCancellationRequested();
                        File.Move(temp, dest);
                    }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                }, token);
                Say("已另存本步成果。 " + dest);
            });
        }
        catch (Exception ex) { Say(ex.Message, true); }
    }

    private void SavePreview()
    {
        if (NewOutput("png", Plan.Name + "_" + Tabs[_tab] + "_审阅") is not { } dest) return;
        using var bitmap = new Bitmap(_canvas.Width, _canvas.Height);
        _canvas.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
        using var stream = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        bitmap.Save(stream, ImageFormat.Png);
        Say("已保存当前视野和审阅色标。 " + dest);
    }

    private void ToggleBox()
    {
        _canvas.BoxMode = !_canvas.BoxMode;
        _canvas.Cursor = _canvas.BoxMode ? Cursors.Cross : Cursors.Default;
        Availability();
        Say(_canvas.BoxMode ? "点选单个测点或拖框选择一组测点。可查看原始顺序与回填作用范围。" : "已返回拖动平移。");
    }

    private static string CompactRows(int[] indices)
    {
        var parts = new List<string>();
        for (int i = 0; i < indices.Length; i++)
        {
            int start = indices[i] + 1;
            while (i + 1 < indices.Length && indices[i + 1] == indices[i] + 1) i++;
            int end = indices[i] + 1;
            parts.Add(start == end ? start.ToString() : $"{start}-{end}");
        }
        return string.Join(",", parts);
    }

    private void SampleMenu(CleaningPoint[] points, int[] selected, Point location)
    {
        if (Busy || _draft is null) return;
        if (selected.Length == 0) { Say("未选中有效测点。请在散点位置单击或拖框。"); return; }
        BuildSampleMenu(points, selected).Show(_canvas, location);
    }

    private ContextMenuStrip BuildSampleMenu(CleaningPoint[] points, int[] selected)
    {
        var menu = MenuFor("sampleMenu");
        var names = selected.Select(i => points[i].LineName).Where(s => !string.IsNullOrWhiteSpace(s)).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        bool validNames = names.Length > 0 && names.All(name => name.IndexOfAny([',', '，', ';', '；', '\n']) < 0) &&
            selected.All(i => !string.IsNullOrWhiteSpace(points[i].LineName));
        bool continuous = selected[^1] - selected[0] + 1 == selected.Length && selected.All(i => points[i].Line == points[selected[0]].Line);
        MenuItem(menu, $"查看 {selected.Length:N0} 个测点和剖面…", () => SampleTable(points, selected));
        if (_fields.ContainsKey("protectedRows"))
        {
            menu.Items.Add(new ToolStripSeparator());
            void Assign(string key, string value)
            {
                var field = _fields[key];
                field.Text = value;
                _editor.ScrollControlIntoView(field);
                if (_expanded) Expand();
                field.Focus();
                Say(key == "holdoutLines" ? "已填入整条测线的线号。请核对并应用参数。" :
                    "已回填选区。请核对范围并应用参数，数据行号从 1 开始。");
            }
            MenuItem(menu, "追加到保护行", () => Assign("protectedRows",
                string.Join(",", new[] { _fields["protectedRows"].Text.Trim(), CompactRows(selected) }.Where(s => s.Length > 0))));
            if (_fields.ContainsKey("holdoutLines") && !HasReferenceGrid)
                MenuItem(menu, $"设为整线留出（{names.Length} 线）", () => Assign("holdoutLines", string.Join(",", names)), validNames);
            if (!_fields.ContainsKey("lines") || !_fields.ContainsKey("from") || !_fields.ContainsKey("to")) return menu;
            MenuItem(menu, $"作用于选中测线的全部记录（{names.Length} 线）",
                () => Assign("lines", string.Join(",", names)), validNames);
            MenuItem(menu, continuous ? $"设为连续区段（{selected[0] + 1}–{selected[^1] + 1} 行）" : "连续区段需在同一测段且无间断",
                () =>
                {
                    Assign("lines", string.Join(",", names));
                    Assign("from", (selected[0] + 1).ToString());
                    Assign("to", (selected[^1] + 1).ToString());
                }, continuous && validNames);
        }
        else MenuItem(menu, "在清理或测线改正步骤可回填保护行", () => { }, false);
        return menu;
    }

    private void SampleTable(CleaningPoint[] points, int[] rows)
    {
        using var dialog = Popup("选中测点与剖面", U(1180), U(690));
        var body = new TableLayoutPanel { RowCount = 3, ColumnCount = 1 };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 37));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 63));
        var label = DialogNote($"共 {rows.Length:N0} 个有效点，按输入数据行排序。横轴为选中顺序，跨段和不连续行断开。");
        body.Controls.Add(label, 0, 0);
        UiComponents.WrapDialogText(body, label);
        var chart = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Surface };
        body.Controls.Add(chart, 0, 1);
        var table = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            RowHeadersVisible = false, VirtualMode = true, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect
        };
        string[] titles = ["数据行", "测线", "磁场 nT", "X (m)", "Y (m)", "海拔 (m)", "测日", "架次", "设备", "保护"];
        foreach (string title in titles)
            table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = title, Width = dialog.LogicalToDeviceUnits(108),
                SortMode = DataGridViewColumnSortMode.NotSortable });
        table.CellValueNeeded += (_, e) =>
        {
            if ((uint)e.RowIndex >= rows.Length) return;
            int i = rows[e.RowIndex];
            var p = points[i];
            e.Value = e.ColumnIndex switch
            {
                0 => i + 1, 1 => p.LineName, 2 => p.Field.ToString("G8"), 3 => p.X.ToString("0.##"), 4 => p.Y.ToString("0.##"),
                5 => p.AltitudeMasked || !double.IsFinite(p.Altitude) ? "—" : p.Altitude.ToString("0.##"),
                6 => p.Day, 7 => p.Flight, 8 => p.Device, 9 => p.Protected ? "是" : "否", _ => null
            };
        };
        table.RowCount = rows.Length;
        table.SelectionChanged += (_, _) => chart.Invalidate();
        body.Controls.Add(table, 0, 2);
        double lo = rows.Min(i => points[i].Field), hi = rows.Max(i => points[i].Field);
        chart.Paint += (_, e) =>
        {
            int pad = dialog.LogicalToDeviceUnits(14);
            int start = dialog.LogicalToDeviceUnits(96);
            if (chart.Height <= 2 * pad || chart.Width <= start + pad) return;
            var g = e.Graphics;
            using var line = new Pen(UiTheme.Accent, dialog.LogicalToDeviceUnits(2));
            using var rule = new Pen(UiTheme.Border);
            using var marker = new SolidBrush(UiTheme.Danger);
            int yBottom = chart.Height - pad;
            g.DrawLine(rule, start, pad, chart.Width - pad, pad);
            g.DrawLine(rule, start, yBottom, chart.Width - pad, yBottom);
            TextRenderer.DrawText(g, hi.ToString("G5"), dialog.Font, new Point(pad, pad / 2), UiTheme.TextSecondary);
            TextRenderer.DrawText(g, lo.ToString("G5"), dialog.Font, new Point(pad, yBottom - pad / 2), UiTheme.TextSecondary);
            PointF prior = default, focus = default;
            for (int i = 0; i < rows.Length; i++)
            {
                var p = points[rows[i]];
                var point = new PointF(start + (chart.Width - start - pad) * (rows.Length == 1 ? .5f : (float)i / (rows.Length - 1)),
                    pad + (chart.Height - 2 * pad) * (hi == lo ? .5f : (float)((hi - p.Field) / (hi - lo))));
                if (i > 0 && rows[i - 1] + 1 == rows[i] && points[rows[i - 1]].Line == p.Line) g.DrawLine(line, prior, point);
                else g.DrawEllipse(line, point.X - 1, point.Y - 1, 2, 2);
                if (i == (table.CurrentCell?.RowIndex ?? 0)) focus = point;
                prior = point;
            }
            g.FillEllipse(marker, focus.X - 5, focus.Y - 5, 10, 10);
        };
        chart.Resize += (_, _) => chart.Invalidate();
        chart.MouseClick += (_, e) =>
        {
            int start = dialog.LogicalToDeviceUnits(96);
            int span = Math.Max(1, chart.Width - start - dialog.LogicalToDeviceUnits(14));
            int i = Math.Clamp((int)Math.Round((e.X - start) * (rows.Length - 1d) / span), 0, rows.Length - 1);
            table.CurrentCell = table.Rows[i].Cells[0];
        };
        DialogActions(dialog, body, "返回", "");
        dialog.ShowDialog(this);
    }
}
