namespace MagOps.Desktop;

internal sealed class OasisResultViewer : Form
{
    private readonly ListBox _files = new() { Dock = DockStyle.Fill };
    private readonly PictureBox _image = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = UiTheme.Surface };
    private readonly Label _detail = UiComponents.HelpLabel("");
    private readonly Button _open;

    private sealed record ResultFile(string Path, string Type)
    {
        public override string ToString() => $"{Type} · {System.IO.Path.GetFileName(Path)}";
    }

    internal OasisResultViewer(string mapsDirectory)
    {
        Text = "Oasis 图件";
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        Size = new Size(1170, 760);
        MinimumSize = new Size(660, 420);
        BackColor = UiTheme.Workspace;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 2, Padding = new Padding(8) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var canvas = new Panel { Dock = DockStyle.Fill };
        var empty = new Label { Text = "请选择图件。", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
        canvas.Controls.Add(_image);
        canvas.Controls.Add(empty);
        layout.Controls.Add(new PreviewMapFrame("图件查看", canvas), 0, 0);
        _files.AccessibleName = "单图、合并图与 KMZ";
        _files.HorizontalScrollbar = true;
        layout.Controls.Add(new PreviewMapFrame("本次成果", _files), 1, 0);

        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        _open = UiComponents.Button("打开文件", (_, _) =>
        {
            if (_files.SelectedItem is ResultFile file) Open(file.Path);
        }, UiButtonRole.Primary);
        footer.Controls.Add(_open);
        footer.Controls.Add(UiComponents.Button("打开图件目录", (_, _) => Open(mapsDirectory), UiButtonRole.Neutral));
        footer.Controls.Add(UiComponents.Button("返回", (_, _) => Close(), UiButtonRole.Subtle));
        footer.Controls.Add(_detail);
        layout.Controls.Add(footer, 0, 1);
        layout.SetColumnSpan(footer, 2);
        Controls.Add(layout);

        var files = Directory.EnumerateFiles(mapsDirectory).Select(Classify)
            .OfType<ResultFile>().OrderBy(f => f.Type == "合并图" ? 0 : f.Type == "单图" ? 1 : 2)
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        _files.Items.AddRange(files);
        UiTheme.FitListWidth(_files);
        _files.SelectedIndexChanged += (_, _) =>
        {
            var file = _files.SelectedItem as ResultFile;
            _open.Enabled = file is not null;
            _open.Text = file?.Type == "KMZ" ? "打开 KMZ" : "打开原图";
            _detail.Text = file is not null ? Path.GetFileName(file.Path) : "";
            var old = _image.Image;
            _image.Image = null;
            old?.Dispose();
            empty.Text = file?.Type == "KMZ" ? "使用「打开 KMZ」在本机地图软件中查看。" : "请选择图件。";
            if (file is null) return;
            try
            {
                using var stream = file.Type == "KMZ" ? new MemoryStream(OasisMapImage.PreviewOverlay(file.Path)) : null;
                using var source = stream == null ? Image.FromFile(file.Path) : Image.FromStream(stream);
                double ratio = Math.Min(1d, 2600d / Math.Max(source.Width, source.Height));
                _image.Image = new Bitmap(source, Math.Max(1, (int)(source.Width * ratio)), Math.Max(1, (int)(source.Height * ratio)));
                _image.BringToFront();
                if (file.Type == "KMZ") _detail.Text += " · 瓦片预览";
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidDataException)
            {
                empty.Text = "图件读取失败。可打开成果目录检查文件。";
                empty.BringToFront();
            }
            finally { if (_image.Image is null) empty.BringToFront(); }
        };
        _files.DoubleClick += (_, _) => _open.PerformClick();
        _open.Enabled = files.Length != 0;
        if (files.Length != 0) _files.SelectedIndex = 0;
        Load += (_, _) => UiLayout.FitFormToWorkingArea(this, Owner);
    }

    private static ResultFile? Classify(string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        string name = Path.GetFileNameWithoutExtension(path);
        return extension switch
        {
            ".kmz" => new(path, "KMZ"),
            ".png" or ".jpg" or ".jpeg" => new(path,
                name.Contains("comparison", StringComparison.OrdinalIgnoreCase) ? "合并图" : "单图"),
            _ => null
        };
    }

    private void Open(string path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, "本机没有可用的打开方式。文件可在图件目录中找到。", "打开 Oasis 成果",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _image.Image?.Dispose();
        base.Dispose(disposing);
    }
}
