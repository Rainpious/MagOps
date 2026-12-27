using MagOps.Reporting;

namespace MagOps.Desktop;

internal sealed partial class BasicReportDialog
{
    private void BindReferences(TextBox editor)
    {
        var menu = new ContextMenuStrip();
        var insert = new ToolStripMenuItem("插入自动图号") { ShortcutKeyDisplayString = "Ctrl+Shift+G" };
        menu.Items.Add(insert);
        var fields = new ToolStripMenuItem("插入字典值（含单位）") { ShortcutKeyDisplayString = "Ctrl+Shift+F" };
        menu.Items.Add(fields);
        var attachments = new ToolStripMenuItem("插入附件号");
        menu.Items.Add(attachments);
        foreach (var group in BasicValueReference.All.GroupBy(f => f.Group))
        {
            var section = new ToolStripMenuItem(group.Key);
            fields.DropDownItems.Add(section);
            foreach (var field in group)
                section.DropDownItems.Add(field.Label, null, (_, _) =>
                {
                    editor.SelectedText = field.Mark;
                    editor.Focus();
                });
        }
        menu.Items.Add(new ToolStripSeparator());
        var undo = menu.Items.Add("撤销", null, (_, _) => editor.Undo());
        var cut = menu.Items.Add("剪切", null, (_, _) => editor.Cut());
        var copy = menu.Items.Add("复制", null, (_, _) => editor.Copy());
        menu.Items.Add("粘贴", null, (_, _) => editor.Paste());
        menu.Items.Add("全选", null, (_, _) => editor.SelectAll());
        menu.Opening += (_, _) =>
        {
            foreach (var item in attachments.DropDownItems.Cast<ToolStripItem>().ToArray()) item.Dispose();
            attachments.DropDownItems.Clear();
            foreach (DataGridViewRow row in _tables[Attachments].Rows)
            {
                if (row.Cells["Name"].Value is not string name || name.Length == 0) continue;
                attachments.DropDownItems.Add(name.Replace("&", "&&"), null, (_, _) =>
                {
                    editor.SelectedText = ReportAttachment.Mark(name);
                    editor.Focus();
                });
            }
            attachments.Enabled = attachments.DropDownItems.Count > 0;
            undo.Enabled = editor.CanUndo;
            copy.Enabled = cut.Enabled = editor.SelectionLength > 0;
            var entries = new List<(string Role, string Block)>();
            foreach (DataGridViewRow row in _tables[Figures].Rows)
                if (!row.IsNewRow && row.Cells["Role"].Value is string role && ReportPlate.Roles.Contains(role))
                    entries.Add((role, Convert.ToString(row.Cells["Block"].Value)?.Trim() ?? ""));
            // Include standard roles before their plots arrive. An unresolved mark is reported at preview.
            var old = insert.DropDownItems.Cast<ToolStripItem>().ToList();
            insert.DropDownItems.Clear();
            foreach (var item in old) item.Dispose();
            foreach (var role in ReportPlate.Roles)
            {
                var targets = entries.Where(p => p.Role == role).Select(p => p.Block).Distinct().ToList();
                if (targets.Count == 0) targets.Add("");
                foreach (string block in targets)
                {
                    string caption = role + (block.Length == 0 ? "" : "　" + block);
                    insert.DropDownItems.Add(caption.Replace("&", "&&"), null, (_, _) =>
                    {
                        editor.SelectedText = BasicFigureReference.Mark(role, block);
                        editor.Focus();
                    });
                }
            }
        };
        editor.ContextMenuStrip = menu;
        editor.Disposed += (_, _) => menu.Dispose();
        editor.KeyDown += (_, e) =>
        {
            if (!e.Control || !e.Shift || e.KeyCode is not (Keys.G or Keys.F)) return;
            e.SuppressKeyPress = true;
            var point = editor.GetPositionFromCharIndex(editor.SelectionStart);
            menu.Show(editor, point.X, point.Y + editor.Font.Height);
            (e.KeyCode == Keys.G ? insert : fields).ShowDropDown();
        };
    }
}
