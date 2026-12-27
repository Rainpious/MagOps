using System.ComponentModel;
using System.Globalization;
using MagOps.Reporting;

namespace MagOps.Desktop;

internal sealed partial class BasicReportDialog
{
    private static int GridWidth(string key) => key switch
    {
        "Path" or "Description" or "MotherId" or "Columns" or "Mapping" or "Sha256" or "Version" or "InputHash" or "DesignId" or "Id" or "Basis" or "Method" or "InitialHash" or "ReviewedHash" => 336,
        "Caption" or "Batch" or "Model" or "Note" or "Longitude" or "Latitude" or "Scope" or "Status" => 168,
        "Block" or "Kind" or "Role" or "Ring" or "Design" => 128,
        "Sex" or "Age" => 74,
        _ => 112
    };

    private void AddTable<T>(string name, string help, Func<BasicReportData, List<T>> rows) where T : class, new()
    {
        var properties = TypeDescriptor.GetProperties(typeof(T)).Cast<PropertyDescriptor>()
            .Where(p => p.IsBrowsable && !p.IsReadOnly).ToList();
        var numeric = properties.Where(p => Nullable.GetUnderlyingType(p.PropertyType) == typeof(double))
            .Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var grid = new DataGridView
        {
            AccessibleName = name,
            Name = "basic.grid." + typeof(T).Name,
            Dock = DockStyle.Fill,
            AllowUserToOrderColumns = false,
            AutoGenerateColumns = false,
            AllowUserToAddRows = name is not (Evidence or Designs or Maps or Metrics or Trials or Attachments),
            AllowUserToDeleteRows = name is not (Designs or Maps or Metrics or Trials or Attachments),
            RowHeadersWidth = 38,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders,
            EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2,
            ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText
        };
        grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
        foreach (var p in properties)
        {
            DataGridViewColumn column = name == Figures && p.Name == "Role" ? new DataGridViewComboBoxColumn
            { DataSource = ReportPlate.Roles, FlatStyle = FlatStyle.Flat, DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton }
                : p.PropertyType == typeof(bool) ? new DataGridViewCheckBoxColumn() : new DataGridViewTextBoxColumn();
            column.Name = p.Name;
            column.HeaderText = p.DisplayName;
            column.Width = GridWidth(p.Name);
            column.MinimumWidth = 55;
            column.SortMode = DataGridViewColumnSortMode.NotSortable;
            column.ReadOnly = name is Designs or Maps or Metrics or Trials or Attachments || name == Figures && p.Name == "Path" || p.Name is "Sha256" or "MotherId" || name == Evidence && p.Name != "Role";
            if (p.Name is "DerivedFrom" or "SourceId") { column.ReadOnly = true; column.Visible = false; }
            if (name is Metrics or Trials && p.Name is "InitialHash" or "ReviewedHash" or "Sha256" or "InputHash" or "Columns")
                column.Visible = false;
            if (p.Name is "Method" or "Basis" or "Mapping" or "Columns") column.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
            if (p.Name == "Description" && name != Maps)
            {
                column.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
                column.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                column.MinimumWidth = 300;
            }
            if (p.PropertyType != typeof(string) && p.PropertyType != typeof(bool))
                column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            if (name == Attachments)
            {
                if (p.Name == "Sha256") column.Visible = false;
                column.Width = p.Name == "Kind" ? 205 : 330;
            }
            grid.Columns.Add(column);
        }
        if (name is Maps or Metrics or Trials or Designs or Attachments)
        {
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.MultiSelect = false;
        }
        // Only the painted text is shortened. Editing, copying and reading a row
        // use the original round-trip representation, including all decimal places.
        grid.CellPainting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || !numeric.Contains(grid.Columns[e.ColumnIndex].Name) ||
                e.Value is not string raw || raw.Length == 0 || e.CellStyle?.Font == null || e.Graphics == null ||
                !double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value)) return;
            int available = e.CellBounds.Width - 12;
            if (TextRenderer.MeasureText(e.Graphics, raw, e.CellStyle.Font).Width <= available) return;
            string display = raw;
            for (int digits = 9; digits >= 3; digits--)
            {
                display = value.ToString("G" + digits, CultureInfo.InvariantCulture);
                if (TextRenderer.MeasureText(e.Graphics, display, e.CellStyle.Font).Width <= available) break;
            }
            e.Paint(e.ClipBounds, e.PaintParts & ~DataGridViewPaintParts.ContentForeground);
            var color = (e.State & DataGridViewElementStates.Selected) != 0 ? e.CellStyle.SelectionForeColor : e.CellStyle.ForeColor;
            TextRenderer.DrawText(e.Graphics, display, e.CellStyle.Font, Rectangle.Inflate(e.CellBounds, -5, 0), color,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            e.Handled = true;
        };
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || e.Value is not string raw || raw.Length == 0) return;
            string column = grid.Columns[e.ColumnIndex].Name;
            if (numeric.Contains(column)) grid[e.ColumnIndex, e.RowIndex].ToolTipText = raw;
            if (column != "Path") return;
            grid[e.ColumnIndex, e.RowIndex].ToolTipText = raw;
            e.Value = Path.GetFileName(raw);
            e.FormattingApplied = true;
        };
        grid.DefaultValuesNeeded += (_, e) =>
        {
            if (name == Range) e.Row.Cells["Ring"].Value = "1";
            if (name == Figures) e.Row.Cells["Role"].Value = ReportPlate.Material;
        };
        grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Rows[e.RowIndex].IsNewRow) return;
            if (name == Figures && grid.Columns[e.ColumnIndex].Name == "Path") Run(ViewPlate);
            else if (name == Devices && grid.Columns[e.ColumnIndex].Name == "Description")
                EditLongText(grid, grid[e.ColumnIndex, e.RowIndex]);
        };
        grid.KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.V && name is not (Evidence or Designs or Maps or Metrics or Trials or Attachments))
            {
                e.SuppressKeyPress = true;
                try { Paste(grid); }
                catch (Exception ex) { Error(ex); }
            }
        };
        var bar = Actions();
        if (name == Attachments) AttachmentActions(bar);
        if (name == Figures)
        {
            bar.Controls.Add(UiComponents.Button("添加图件…", (_, _) => Run(AddPlates)));
            bar.Controls.Add(UiComponents.Button("查看图片", (_, _) => Run(ViewPlate)));
            bar.Controls.Add(UiComponents.Button("更换图片…", (_, _) => Run(ChangePlate)));
        }
        if (name == Lines) bar.Controls.Add(UiComponents.Button("导入逐线表…", (_, _) => Run(ImportLines)));
        if (name is Lines or Metrics) bar.Controls.Add(UiComponents.Button("引用验算结果…", (_, _) => Run(ImportQuality)));
        if (name == Metrics)
        {
            bar.Controls.Add(UiComponents.Button("核定本项…", (_, _) => Run(() => ReviewMetric(false)), UiButtonRole.Primary));
            bar.Controls.Add(UiComponents.Button("撤销核定", (_, _) => Run(() => ReviewMetric(true)), UiButtonRole.Subtle));
        }
        if (name == Trials)
        {
            bar.Controls.Add(UiComponents.Button("引用静态试验…", (_, _) => Run(() => Survey(true))));
            bar.Controls.Add(UiComponents.Button("核定试验…", (_, _) => Run(() => ReviewTrial(false)), UiButtonRole.Primary));
            bar.Controls.Add(UiComponents.Button("撤销核定", (_, _) => Run(() => ReviewTrial(true)), UiButtonRole.Subtle));
        }
        if (name == Repeats)
        {
            bar.Controls.Add(UiComponents.Button("导入点对…", (_, _) => Run(ImportPairs)));
            bar.Controls.Add(UiComponents.Button("核对汇总…", (_, _) => Run(CheckPairs), UiButtonRole.Primary));
            bar.Controls.Add(UiComponents.Button("撤下点对", (_, _) => Run(DetachPairs), UiButtonRole.Subtle));
        }
        if (name == Evidence)
        {
            bar.Controls.Add(UiComponents.Button("登记文件…", (_, _) => Run(AddEvidence)));
            bar.Controls.Add(UiComponents.Button("核对选中来源…", (_, _) => Run(ReviewFile)));
        }
        if (name == Range) bar.Controls.Add(UiComponents.Button("引用设计边界…", (_, _) => Run(Boundary)));
        if (name is Personnel or Devices) bar.Controls.Add(UiComponents.Button("选择共用资料…", (_, _) => Run(Shared)));
        if (name is Figures or Maps) bar.Controls.Add(UiComponents.Button("引用成图批次…", (_, _) => Run(ImportMaps)));
        if (name == Designs) bar.Controls.Add(UiComponents.Button("引用切割线设计…", (_, _) => Run(ImportDesign)));
        if (name is not (Evidence or Designs or Maps or Metrics or Trials or Attachments))
            bar.Controls.Add(UiComponents.Button("粘贴表格", (_, _) => { try { Paste(grid); } catch (Exception ex) { Error(ex); } }, UiButtonRole.Subtle));
        if (name is Range or Personnel or Figures or Devices or Repeats or Attachments)
        {
            bar.Controls.Add(UiComponents.Button("上移", (_, _) => MoveRow(grid, -1), UiButtonRole.Subtle));
            bar.Controls.Add(UiComponents.Button("下移", (_, _) => MoveRow(grid, 1), UiButtonRole.Subtle));
        }
        bar.Controls.Add(UiComponents.Button(name == Designs ? "移除选中类别" : name is Maps or Metrics or Trials ? "移除选中批次" : "移除行", (_, _) =>
        {
            if (!grid.EndEdit()) return;
            if (name == Designs) { Run(RemoveDesign); return; }
            if (name == Maps) { Run(RemoveMaps); return; }
            if (name == Metrics) { Run(RemoveMetric); return; }
            if (name == Trials) { Run(RemoveTrial); return; }
            var targets = grid.SelectedCells.Cast<DataGridViewCell>().Select(c => c.RowIndex).Distinct()
                .Where(i => i >= 0 && !grid.Rows[i].IsNewRow).OrderDescending().ToArray();
            if (targets.Length > 0 && Confirm($"从{name}移除所选 {targets.Length} 行？源文件保留。"))
                foreach (int index in targets) grid.Rows.RemoveAt(index);
        }, UiButtonRole.Subtle));
        _tables.Add(name, grid);
        Page(name, help, name is Metrics or Trials or Maps or Evidence or Designs or Attachments ? WithDetails(grid) : grid, bar);
        _writers.Add(data =>
        {
            grid.Rows.Clear();
            grid.SuspendLayout();
            try
            {
                foreach (var item in rows(data))
                {
                    var values = properties.Select(p => p.GetValue(item) switch
                    {
                        bool b => (object)b,
                        double d => d.ToString("R", CultureInfo.InvariantCulture),
                        null => "",
                        var value => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
                    }).ToArray();
                    grid.Rows.Add(values);
                }
            }
            finally { grid.ResumeLayout(); }
            if (name is Metrics or Trials or Maps or Evidence or Designs or Attachments && grid.Rows.Count > 0)
                grid.CurrentCell = grid.Rows[0].Cells.Cast<DataGridViewCell>().First(c => c.OwningColumn!.Visible);
        });
        _readers.Add(data =>
        {
            if (!grid.EndEdit()) throw new InvalidDataException("请先完成单元格编辑。");
            foreach (DataGridViewRow row in grid.Rows)
            {
                if (row.IsNewRow) continue;
                var item = new T();
                foreach (var property in properties)
                {
                    var cell = row.Cells[property.Name];
                    try
                    {
                        property.SetValue(item, ConvertCell(property.PropertyType, cell.Value));
                    }
                    catch (Exception ex) when (ex is InvalidDataException or FormatException or OverflowException or ArgumentException)
                    {
                        _navigation.SelectedItem = name;
                        grid.CurrentCell = cell;
                        grid.Focus();
                        throw new InvalidDataException($"{name}第 {row.Index + 1} 行的“{property.DisplayName}”格式有误，请核实数值和单位。", ex);
                    }
                }
                rows(data).Add(item);
            }
        });
    }

    private static Control WithDetails(DataGridView grid)
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var details = new TextBox
        {
            Name = grid.Name + ".details",
            AccessibleName = "选中记录详情",
            ReadOnly = true,
            Multiline = true,
            Dock = DockStyle.Fill,
            ScrollBars = ScrollBars.Vertical,
            BackColor = UiTheme.Surface,
            Font = UiTheme.CaptionFont,
            Margin = new Padding(0, 4, 0, 0)
        };
        void RefreshRecord()
        {
            var row = grid.CurrentRow ?? (grid.Rows.Count > 0 ? grid.Rows[0] : null);
            if (row == null || row.IsNewRow)
            {
                details.Text = "选中一行查看完整记录和来源。";
                return;
            }
            string[] keys = ["Name", "Kind", "Method", "Basis", "Conditions", "Start", "End", "Noise", "Plane", "Vertical", "Description", "Mapping", "Columns", "Path", "Role", "Batch", "Id", "Version", "Sha256", "InputHash"];
            var fields = keys.Where(k => grid.Columns.Contains(k) && !string.IsNullOrWhiteSpace(Convert.ToString(row.Cells[k].Value)))
                .Select(k => grid.Columns[k]!.HeaderText + "　" + Convert.ToString(row.Cells[k].Value));
            details.Text = string.Join(Environment.NewLine, fields).ReplaceLineEndings();
            details.SelectionStart = 0;
            details.SelectionLength = 0;
        }
        panel.Controls.Add(grid, 0, 0);
        panel.Controls.Add(details, 0, 1);
        grid.CurrentCellChanged += (_, _) => RefreshRecord();
        grid.VisibleChanged += (_, _) => { if (grid.Visible) RefreshRecord(); };
        grid.RowsAdded += (_, _) => { if (grid.Rows.Count == 1) RefreshRecord(); };
        grid.RowsRemoved += (_, _) => { if (grid.Rows.Count == 0) RefreshRecord(); };
        grid.CellValueChanged += (_, e) => { if (e.RowIndex >= 0 && e.RowIndex == grid.CurrentRow?.Index) RefreshRecord(); };
        return panel;
    }

    private static object? ConvertCell(Type type, object? value)
    {
        string text = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() ?? "";
        if (type == typeof(string)) return text.ReplaceLineEndings("\n");
        if (type == typeof(bool))
            return text.ToLowerInvariant() switch
            {
                "true" or "是" or "1" or "√" => true,
                "false" or "否" or "0" or "" => false,
                _ => throw new InvalidDataException("请填是或否。")
            };
        if (Nullable.GetUnderlyingType(type) is { } numeric)
        {
            if (text.Length == 0) return null;
            type = numeric;
        }
        if (type == typeof(int)) return int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
        if (type == typeof(double) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d)) return d;
        throw new InvalidDataException("请填写有效数字。");
    }

    private static void MoveRow(DataGridView grid, int delta)
    {
        if (!grid.EndEdit() || grid.CurrentRow is not { IsNewRow: false } row) return;
        int index = row.Index, other = index + delta;
        if (other < 0 || other >= grid.RowCount || grid.Rows[other].IsNewRow) return;
        int column = grid.CurrentCell?.ColumnIndex ?? 0;
        var adjacent = grid.Rows[other];
        foreach (DataGridViewCell cell in row.Cells)
        {
            var c = adjacent.Cells[cell.ColumnIndex];
            (cell.Value, c.Value) = (c.Value, cell.Value);
        }
        grid.CurrentCell = grid[column, other];
    }

    private void Paste(DataGridView grid)
    {
        if (!grid.EndEdit()) return;
        var field = grid.CurrentCell;
        int first = field?.RowIndex ?? 0, left = field?.ColumnIndex ?? 0;
        string text = Clipboard.GetText().ReplaceLineEndings("\n").TrimEnd('\n');
        if (text.Length == 0) return;
        var lines = text.Split('\n').Select(v => v.Split('\t')).ToArray();
        if (lines.Any(l => left + l.Length > grid.Columns.Count))
            throw new InvalidDataException("列数超出当前表格，请从对应列开始粘贴，不含表头。");
        foreach (var line in lines)
            for (int i = 0; i < line.Length; i++)
            {
                var c = grid.Columns[left + i];
                if (c.ReadOnly && !(grid == _tables[Figures] && c.Name == "Path"))
                    throw new InvalidDataException("请勿粘贴只读列。");
                if (c is DataGridViewComboBoxColumn && !ReportPlate.Roles.Contains(line[i].Trim()))
                    throw new InvalidDataException("无法识别的图件用途：" + line[i]);
                if (c is DataGridViewCheckBoxColumn) _ = ConvertCell(typeof(bool), line[i]);
            }
        if (first < grid.RowCount - 1 && !Confirm($"从第 {first + 1} 行覆盖 {lines.Length} 行，是否继续？")) return;
        for (int row = 0; row < lines.Length; row++)
        {
            int target = first + row;
            if (target >= grid.RowCount - 1)
            {
                var created = grid.Rows[grid.Rows.Add()];
                if (grid.Columns.Contains("Ring")) created.Cells["Ring"].Value = "1";
                if (grid.Columns.Contains("Role")) created.Cells["Role"].Value = ReportPlate.Material;
            }
            for (int i = 0; i < lines[row].Length; i++)
            {
                var cell = grid[left + i, target];
                if (grid == _tables[Figures] && cell.OwningColumn!.Name == "Path" &&
                    !string.Equals(cell.Value?.ToString(), lines[row][i].Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    var cells = grid.Rows[target].Cells;
                    cells["SourceId"].Value = cells["DerivedFrom"].Value = cells["Sha256"].Value = "";
                    cells["ReferenceOnly"].Value = true;
                }
                cell.Value = cell is DataGridViewCheckBoxCell ? ConvertCell(typeof(bool), lines[row][i]) : lines[row][i].Trim();
            }
        }
        Status($"{grid.AccessibleName}已粘贴 {lines.Length} 行，请核对列顺序和单位。");
    }

    private void EditLongText(DataGridView grid, DataGridViewCell cell)
    {
        grid.EndEdit();
        using var editor = new Form { Text = "设备性能与使用条件", Size = new Size(680, 430), StartPosition = FormStartPosition.CenterParent };
        var box = new TextBox
        {
            Multiline = true,
            Dock = DockStyle.Fill,
            AcceptsReturn = true,
            ScrollBars = ScrollBars.Vertical,
            MaxLength = 0,
            Text = cell.Value?.ToString()?.ReplaceLineEndings() ?? ""
        };
        var actions = Actions();
        actions.Controls.Add(UiComponents.Button("采用", (_, _) => editor.DialogResult = DialogResult.OK, UiButtonRole.Primary));
        actions.Controls.Add(UiComponents.Button("取消", (_, _) => editor.DialogResult = DialogResult.Cancel));
        UiComponents.SetDialogContent(editor, box, actions, UiTheme.PagePadding);
        UiTheme.Apply(editor);
        if (editor.ShowDialog(this) == DialogResult.OK) cell.Value = box.Text;
    }
}
