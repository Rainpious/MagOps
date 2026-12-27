using MagOps.Reporting;

namespace MagOps.Desktop;

internal sealed partial class BasicReportDialog
{
    private async Task ImportMaps()
    {
        var d = Read();
        using var open = new OpenFileDialog { Title = "选择本工区 Oasis 成图目录的 result.json", Filter = "Oasis 结果清单|result.json|JSON 文件|*.json" };
        if (open.ShowDialog(this) != DialogResult.OK) return;
        var result = new BasicOasisBatch(open.FileName);
        var names = d.Corners.Select(c => c.Block.Trim()).Distinct().ToArray();
        using var form = new Form
        {
            Text = "选择成图批次及高度",
            Font = UiTheme.BodyFont,
            StartPosition = FormStartPosition.CenterParent,
            MinimumSize = new Size(625, 435),
            Size = new Size(760, 515)
        };
        var panel = new TableLayoutPanel { ColumnCount = 2, RowCount = 5, Dock = DockStyle.Fill, AutoScroll = true };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var title = UiComponents.PageHeader(string.IsNullOrWhiteSpace(result.Area) ? "Oasis 航磁成图" : result.Area, result.Batch);
        panel.Controls.Add(title, 0, 0);
        panel.SetColumnSpan(title, 2);
        var block = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDown,
            AccessibleName = "对应报告区块",
            Dock = DockStyle.Fill,
            Margin = new Padding(5, 10, 5, 5)
        };
        block.Items.AddRange(names.Cast<object>().ToArray());
        if (names.Length == 1) block.SelectedIndex = 0;
        var option = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            DisplayMember = nameof(BasicOasisOption.Title),
            DataSource = result.Options.ToArray(),
            Dock = DockStyle.Fill,
            AccessibleName = "垂导高度及母场",
            Margin = new Padding(5)
        };
        var second = new CheckBox { Text = "一并采用同一母场、同一高度的二阶垂向导数图", Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(5, 8, 5, 10) };
        panel.Controls.Add(new Label { Text = "报告区块", AutoSize = true, Margin = new Padding(5, 14, 5, 4) }, 0, 1);
        panel.Controls.Add(block, 1, 1);
        panel.Controls.Add(new Label { Text = "导数图", AutoSize = true, Margin = new Padding(5, 9, 5, 4) }, 0, 2);
        panel.Controls.Add(option, 1, 2);
        panel.Controls.Add(second, 1, 3);
        var note = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            Dock = DockStyle.Fill,
            ScrollBars = ScrollBars.Vertical,
            Text = "清单状态　" + result.Status + "\r\n" +
                (result.HasFingerprints ? "将复算并核对所选印刷图的指纹。" : "旧版清单未记录图片指纹，将登记现有文件指纹，需另行核对原批次。") +
                "\r\n\r\n将替换所选区块的原场、化极或化赤及垂导图，保留实际材料、其他区块与人工正文。" +
                "图片初始标记为参考，核实项目、范围、处理记录和图面后再于“图件”中取消相应标记。"
        };
        panel.Controls.Add(note, 0, 4);
        panel.SetColumnSpan(note, 2);
        var bar = Actions();
        var cancel = UiComponents.Button("返回", (_, _) => form.DialogResult = DialogResult.Cancel, UiButtonRole.Subtle);
        var ok = UiComponents.Button("核对清单及图件…", (_, _) =>
        {
            if (names.Length > 0 && !names.Contains(block.Text.Trim()))
            {
                MessageBox.Show(form, "请选择拐点表中对应的区块名称。");
                return;
            }
            form.DialogResult = DialogResult.OK;
        }, UiButtonRole.Primary);
        form.CancelButton = cancel;
        bar.Controls.AddRange([ok, cancel]);
        UiComponents.SetDialogContent(form, panel, bar, UiTheme.PagePadding);
        UiTheme.Apply(form);
        if (form.ShowDialog(this) != DialogResult.OK || option.SelectedItem is not BasicOasisOption selected) return;
        string chosen = block.Text.Trim();
        bool include = second.Checked;
        await Background("正在逐张核对成图文件…", () => { result.ApplyTo(d, selected.Key, chosen, include); return true; });
        var record = d.MapRecords.Single(m => m.Block == chosen);
        if (Confirm(record.Description + "\n\n" + record.Mapping + "\n\n将引用 " + (include ? "4" : "3") + " 张图。请确认当前工区与所选批次相符。"))
            Adopt(d, "已引用本批图件与处理记录。请逐张核对图面，并复核原正文和批次是否一致。", Figures);
    }

    private Task RemoveMaps()
    {
        var data = Read();
        int i = _tables[Maps].CurrentRow?.Index ?? -1;
        if (i < 0 || i >= data.MapRecords.Count) throw new InvalidDataException("请选择要移除的成图批次。");
        var record = data.MapRecords[i];
        if (Confirm("确认移除选中批次的图件引用和处理记录吗？原始文件和手写内容保留。\n" + record.Batch))
        {
            BasicOasisBatch.Remove(data, record.Block);
            Adopt(data, "已移除选中批次。", Maps);
        }
        return Task.CompletedTask;
    }

    private Task ViewPlate()
    {
        var d = Read();
        int i = _tables[Figures].CurrentRow?.Index ?? -1;
        if (i < 0 || i >= d.Plates.Count) throw new InvalidDataException("请先选中一张图。");
        var plate = d.Plates[i];
        string path = plate.Path;
        if (!File.Exists(path)) throw new FileNotFoundException("找不到所选图件。", path);
        if (new FileInfo(path).Length > 100_000_000) throw new InvalidDataException("单幅图超过 100 MB，请调整分辨率。");
        using var input = File.OpenRead(path);
        using var image = Image.FromStream(input, false, true);
        var size = new Size(image.Width, image.Height);
        using var form = new Form
        {
            Text = plate.Role + "　" + Path.GetFileName(path),
            StartPosition = FormStartPosition.CenterParent,
            Size = new Size(1060, 790),
            MinimumSize = new Size(650, 450),
            Font = UiTheme.BodyFont
        };
        var panel = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = UiTheme.Surface };
        var view = new PictureBox { Image = image, Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom };
        panel.Controls.Add(view);
        var bar = Actions();
        var zoom = UiComponents.Button("实际像素", (_, _) => { });
        zoom.Click += (_, _) =>
        {
            bool fit = view.Dock == DockStyle.None;
            view.Dock = fit ? DockStyle.Fill : DockStyle.None;
            view.SizeMode = fit ? PictureBoxSizeMode.Zoom : PictureBoxSizeMode.Normal;
            if (!fit) view.Size = size;
            zoom.Text = fit ? "实际像素" : "适应窗口";
        };
        bar.Controls.Add(new Label
        {
            AutoSize = true,
            Margin = new Padding(4, 9, 10, 3),
            Text = $"{size.Width} × {size.Height}　{plate.Block}　{plate.Batch}",
            UseMnemonic = false
        });
        bar.Controls.Add(zoom);
        var close = UiComponents.Button("关闭", (_, _) => form.Close());
        form.CancelButton = close;
        bar.Controls.Add(close);
        UiComponents.SetDialogContent(form, panel, bar, UiTheme.PagePadding);
        UiTheme.Apply(form);
        form.ShowDialog(this);
        return Task.CompletedTask;
    }
}
