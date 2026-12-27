using MagOps.Core.Routes;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed partial class TieLineDesigner
{

    private void EditMotherCuts()
    {
        int index = list.SelectedIndex;
        if (index < 0 || lines[index].Design is not { } design || design.Version != context.Version)
            throw new InvalidOperationException("请先选择当前设计版本的切割母线。");
        var a = design.Approach.Start; var b = design.Departure.End;
        double dx = b.X - a.X, dy = b.Y - a.Y, length = Math.Sqrt(dx * dx + dy * dy);
        double along = (((double)east.Value - a.X) * dx + ((double)north.Value - a.Y) * dy) / length;
        if (length < 2) throw new InvalidOperationException("母线长度不足以切成两个有效执行段。");
        var detail = CreateDetails(lines[index].Name + " · 母线切点", out var back);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, Padding = new(8) };
        layout.RowStyles.Add(new(SizeType.AutoSize)); layout.RowStyles.Add(new(SizeType.Percent, 100)); layout.RowStyles.Add(new(SizeType.AutoSize));
        var input = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        input.Controls.Add(new Label { Text = "自起端外延端点量起 m", AutoSize = true });
        var distance = Number(0, (decimal)length, (decimal)Math.Clamp(along, 0, length));
        distance.AccessibleName = "自起端外延端点量起的切点距离，米";
        var summary = new Label { AutoSize = true };
        var add = new Button { Text = "添加切点", AutoSize = true }; input.Controls.Add(distance); input.Controls.Add(add);
        var listCuts = new ListBox { Dock = DockStyle.Fill };
        var fractions = new SortedSet<double>(design.CutFractions);
        void RefreshCuts() { listCuts.Items.Clear(); foreach (var f in fractions) listCuts.Items.Add($"{f * length:F2} m"); }
        add.Click += (_, _) =>
        {
            double f = (double)distance.Value / length;
            if (fractions.Append(0).Append(1).Any(c => Math.Abs(c - f) * length < RouteExecutionSegmentPlanner.MinimumSegmentLengthM))
            { summary.Text = "切点距端点及相邻切点至少 1 m。"; return; }
            summary.Text = "";
            fractions.Add(f);
            SetDetailsChanged(!fractions.SequenceEqual(design.CutFractions));
            RefreshCuts();
        };
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        var remove = new Button { Text = "移除选中切点", AutoSize = true };
        remove.Click += (_, _) =>
        {
            if (listCuts.SelectedIndex < 0) return;
            fractions.Remove(fractions.ElementAt(listCuts.SelectedIndex));
            SetDetailsChanged(!fractions.SequenceEqual(design.CutFractions));
            RefreshCuts();
        };
        var accept = UiComponents.Button("采用切点", (_, _) =>
        {
            try
            {
                if (!fractions.SequenceEqual(design.CutFractions))
                {
                    var next = lines[index] with { Design = design with { CutFractions = fractions.ToArray() } };
                    TieFlightPlanner.Build(lines.Select((l, i) => i == index ? next : l), context.Version, context.MaxSortieM, context.Bearing);
                    lines[index] = next; Changed = true; RefreshLists(); list.SelectedIndex = index;
                }
                CloseDetails();
            }
            catch (InvalidDataException ex) { summary.Text = ex.Message; }
        }, UiButtonRole.Primary);
        actions.Controls.AddRange([remove, accept, back, summary]);
        layout.Controls.Add(input, 0, 0); layout.Controls.Add(listCuts, 0, 1); layout.Controls.Add(actions, 0, 2);
        detail.Controls.Add(layout, 0, 1);
        RefreshCuts();
        ShowDetails(detail, distance);
    }

    private void FlightDetails()
    {
        var active = lines.Where(l => l.Design?.Version == context.Version).ToList();
        if (active.Count == 0) throw new InvalidOperationException("请先绘制切割线。");
        var detail = CreateDetails("架次与续航", out var back);
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new(8) };
        panel.RowStyles.Add(new(SizeType.AutoSize)); panel.RowStyles.Add(new(SizeType.AutoSize));
        panel.RowStyles.Add(new(SizeType.Percent, 100)); panel.RowStyles.Add(new(SizeType.AutoSize));
        var inputs = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        panel.Controls.Add(inputs, 0, 0);
        void Input(string label, Control field) => AddField(inputs, label, field);
        var prior = active.LastOrDefault()?.Design;
        var budget = prior?.FlightBudget ?? new();
        var pair = list.SelectedIndex >= 0 ? context.PairMembers(lines, lines[list.SelectedIndex]) : [];
        var lead = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
        var direction = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
        var order = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120, AccessibleName = "本组执行顺序" };
        direction.AccessibleName = "开口方向";
        bool pairingEdited = false;
        string?[] orderKeys = [null, "east", "west", "custom"];
        string[]? custom = null;
        HashSet<string> flips = [];
        if (pair.Length == 2)
        {
            var stored = pair[0].Design!.Layout!;
            foreach (var l in pair) lead.Items.Add(l.Name);
            lead.SelectedIndex = stored.FirstMotherId == pair[1].Id ? 1 : 0;
            var axis = pair[0].Design!;
            bool ns = Math.Abs(axis.Departure.End.Y - axis.Approach.Start.Y) >= Math.Abs(axis.Departure.End.X - axis.Approach.Start.X);
            if (ns) orderKeys = [null, "north", "south", "custom"];
            order.Items.AddRange(["原分段顺序", ns ? "由北向南" : "由东向西", ns ? "由南向北" : "由西向东", "自定义"]);
            order.SelectedIndex = Math.Max(0, Array.IndexOf(orderKeys, stored.ExecutionOrder));
            custom = stored.CustomOrder;
            flips = new(stored.FlippedTasks ?? []);
            void SetDirections()
            {
                var line = pair[lead.SelectedIndex].Design!;
                var a = line.Approach.Start; var b = line.Departure.End;
                bool increasing = ns ? b.Y >= a.Y : b.X >= a.X;
                string end = ns ? (increasing ? "北" : "南") : (increasing ? "东" : "西");
                string start = ns ? (increasing ? "南" : "北") : (increasing ? "西" : "东");
                direction.Items.Clear();
                direction.Items.AddRange(["自动（各段同向）", start + "侧起降", end + "侧起降", "切点优先（旧）"]);
            }
            SetDirections();
            direction.SelectedIndex = stored.FirstLegReverse switch { true => 2, false => 1, null => stored.KeepDirection ? 0 : 3 };
            Input("本组先飞", lead); Input("开口方向", direction); Input("执行顺序", order);
            lead.SelectedIndexChanged += (_, _) =>
            {
                var choice = direction.Text;
                SetDirections();
                direction.SelectedIndex = Math.Max(0, direction.Items.IndexOf(choice));
                order.SelectedIndex = 0;
                custom = null;
            };
        }
        var speed = Number(.01m, 1000, (decimal)budget.SpeedMps);
        var minutes = Number(0, 10000, (decimal)budget.AvailableMinutes);
        var access = Number(0, 10000000, (decimal)budget.AccessAllowanceM);
        Input("估算航速 m/s", speed); Input("可用航时 min（0 仅按航程）", minutes); Input("额外往返预留 m", access);
        var summary = new Label { AutoSize = true, Dock = DockStyle.Fill, Padding = new(0, 4, 0, 4) };
        var table = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.AllCells
        };
        foreach (string col in new[] { "架次", "母线 / 执行段", "飞行方向", "含预留航程 m", "上限 m", "估算 min", "配对状态", "建议起降点", "接入 m", "线间连接 m", "直返回程 m" }) table.Columns.Add(col, col);
        table.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        table.MultiSelect = false;
        foreach (DataGridViewColumn col in table.Columns) col.SortMode = DataGridViewColumnSortMode.NotSortable;
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        var calculate = new Button { Text = "计算预览", AutoSize = true };
        var accept = new Button { Text = "应用编排", AutoSize = true };
        actions.Controls.AddRange([calculate, accept, back]); panel.Controls.Add(summary, 0, 1);
        panel.Controls.Add(table, 0, 2); panel.Controls.Add(actions, 0, 3);
        detail.Controls.Add(panel, 0, 1);
        List<RouteCheckLine>? candidate = null;
        bool budgetEdited = false;
        void InvalidateResult()
        {
            candidate = null; accept.Enabled = false; table.Rows.Clear();
            summary.Text = $"工程单架次上限 {context.MaxSortieM / 1000:0.###} km。修改参数后点击“计算预览”。";
        }
        void Calculate()
        {
            InvalidateResult();
            try
            {
                var requestedBudget = new TieFlightBudget((double)speed.Value, (double)minutes.Value, (double)access.Value);
                var next = lines.ToList();
                if (budgetEdited)
                {
                    next = next.Select(l => l.Design?.Version == context.Version ? l with { Design = l.Design with { FlightBudget = requestedBudget } } : l).ToList();
                }
                if (pairingEdited)
                {
                    foreach (var l in pair)
                    {
                        int ix = next.FindIndex(item => item.Id == l.Id);
                        var old = next[ix]; var design = old.Design!;
                        next[ix] = old with { Design = design with { Layout = design.Layout! with
                        {
                            FirstMotherId = pair[lead.SelectedIndex].Id,
                            FirstLegReverse = direction.SelectedIndex switch { 1 => false, 2 => true, _ => null },
                            KeepDirection = direction.SelectedIndex != 3,
                            ExecutionOrder = orderKeys[order.SelectedIndex],
                            CustomOrder = order.SelectedIndex == 3 ? custom : null,
                            FlippedTasks = flips.Count == 0 ? null : flips.ToArray()
                        } } };
                    }
                }
                var flights = TieFlightPlanner.Build(next, context.Version, context.MaxSortieM, context.Bearing);
                var coverage = TieLineDesign.Coverage(context.Mains, next, context.Version);
                foreach (var flight in flights)
                {
                    int row = table.Rows.Add(flight.Name, string.Join("、", flight.Legs.Select(l => l.Pieces == 1 ? l.MotherName : $"{l.MotherName}.S{l.Sequence}/{l.Pieces}")),
                        string.Join(" / ", flight.Legs.Select(l => "向" + TieLineWorkspace.FlightDirection(l.Start, l.End))),
                        flight.TotalM.ToString("F1"), flight.LimitM.ToString("F1"), flight.Minutes.ToString("F1"),
                        flight.Pairing, TieLineWorkspace.FlightDirection(flight.Legs[0].End, flight.Legs[0].Start) + "侧 · " + flight.LaunchBasis,
                        flight.OutboundM.ToString("F1"), flight.ConnectionM.ToString("F1"), flight.ReturnM.ToString("F1"));
                    if (pair.Any(m => m.Id == flight.Legs[0].MotherId)) table.Rows[row].Tag = flight.Legs[0].SegmentId;
                }
                summary.Text = $"工程上限 {context.MaxSortieM / 1000:0.###} km · {flights.Count} 架次 · 主测线交会不足 {coverage.Values.Count(v => v < 2)}/{coverage.Count} 条" +
                    " · 含起降接入和返航" + (pair.Length != 2 ? " · 先选中一组成对切割线可调整开口与顺序" :
                    flips.Count > 0 ? " · 已单独反转部分架次，请核对拼接方向" : " · 选中本组行可调整顺序或单独反转开口");
                var firstRow = table.Rows.Cast<DataGridViewRow>().FirstOrDefault(row => row.Tag != null);
                if (firstRow != null) table.CurrentCell = firstRow.Cells[0];
                candidate = next; accept.Enabled = budgetEdited || pairingEdited;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException or InvalidOperationException)
            { summary.Text = ex.Message; }
        }
        foreach (var field in new[] { speed, minutes, access })
        {
            field.ValueChanged += (_, _) =>
            {
                budgetEdited = true;
                SetDetailsChanged(true);
                InvalidateResult();
            };
        }
        void PreviewPair()
        {
            pairingEdited = true;
            SetDetailsChanged(true);
            Calculate();
        }
        direction.SelectedIndexChanged += (_, _) =>
        {
            if (direction.SelectedIndex < 0) return;
            flips.Clear();
            PreviewPair();
        };
        order.SelectedIndexChanged += (_, _) =>
        {
            if (order.SelectedIndex == 3 && custom == null && table.Rows.Count > 0)
                custom = table.Rows.Cast<DataGridViewRow>().Select(r => r.Tag).OfType<string>().ToArray();
            PreviewPair();
        };
        if (pair.Length == 2)
        {
            void ChangeTask(int delta)
            {
                if (table.CurrentRow?.Tag is not string key)
                {
                    summary.Text = "请先计算预览并选中本组架次。";
                    return;
                }
                var keys = table.Rows.Cast<DataGridViewRow>().Select(r => r.Tag).OfType<string>().ToArray();
                int i = Array.IndexOf(keys, key);
                if (delta == 0)
                {
                    if (direction.SelectedIndex == 3) { summary.Text = "请先选择同向或指定起降侧。"; return; }
                    if (!flips.Add(key)) flips.Remove(key);
                }
                else
                {
                    int j = i + delta;
                    if (j < 0 || j >= keys.Length) return;
                    (keys[i], keys[j]) = (keys[j], keys[i]);
                    custom = keys;
                    if (order.SelectedIndex != 3) order.SelectedIndex = 3;
                    else PreviewPair();
                }
                if (delta == 0) PreviewPair();
                foreach (DataGridViewRow row in table.Rows)
                    if (Equals(row.Tag, key)) table.CurrentCell = row.Cells[0];
            }
            foreach (var (caption, delta) in new[] { ("上移", -1), ("下移", 1), ("反转选中开口", 0) })
            {
                var button = new Button { Text = caption, AutoSize = true };
                button.Click += (_, _) => ChangeTask(delta);
                actions.Controls.Add(button);
            }
        }
        calculate.Click += (_, _) => Calculate();
        accept.Click += (_, _) =>
        {
            if (candidate == null) return;
            int selected = list.SelectedIndex;
            lines.Clear(); lines.AddRange(candidate); Changed = true; RefreshLists();
            if (selected >= 0 && selected < lines.Count) list.SelectedIndex = selected;
            CloseDetails();
        };
        Calculate();
        ShowDetails(detail, speed);
    }
}
