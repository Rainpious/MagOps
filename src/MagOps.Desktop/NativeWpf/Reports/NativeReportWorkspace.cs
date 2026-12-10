using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using MagOps.Reporting;
using Microsoft.VisualBasic.FileIO;
using Wpf = System.Windows;
using Wc = System.Windows.Controls;
using Wd = System.Windows.Data;
using Wa = System.Windows.Automation;

namespace MagOps.Desktop.NativeWpf.Reports;

internal sealed record ReportCommands(Action Save, Action Check, Action Draft, Action Delivery, Action Rediscover,
    Action OpenDirectory, Action ExportTemplate, Action ImportDesign, Action SharedSources, Action QualityCheck,
    Action<string> Workfile);

internal sealed class NativeReportWorkspace : Wc.UserControl, IReportWorkspaceState
{
    private readonly Dictionary<string, Wc.TextBox> fields = new(StringComparer.Ordinal);
    private readonly ObservableCollection<ReportSurveyTask> surveyTasks = [];
    private readonly ObservableCollection<ReportRepeatPair> repeatPairs = [];
    private readonly ObservableCollection<ReportSupplement> supplements = [];
    private readonly ObservableCollection<ReportStaticTrial> staticTrials = [];
    private readonly List<Wc.DataGrid> editGrids = [];
    private readonly Wc.TextBlock context = NativeOwnedUi.Text("", subdued: true);
    private readonly Wc.TextBlock freshness = NativeOwnedUi.Text("", subdued: true);
    private readonly Wc.TextBox checks = new()
    {
        IsReadOnly = true, TextWrapping = Wpf.TextWrapping.Wrap,
        VerticalScrollBarVisibility = Wc.ScrollBarVisibility.Auto
    };
    private readonly Wc.TabControl tabs = new();
    private readonly Wc.TabItem results;
    private bool loading;
    private ReportInputs loaded = new();

    public bool HasChanges { get; private set; }
    public event EventHandler? Changed;

    internal NativeReportWorkspace(ReportCommands commands)
    {
        Wa.AutomationProperties.SetName(checks, "报告检查结果与统计");
        var root = new Wc.DockPanel { Margin = new Wpf.Thickness(14) };
        var heading = new Wc.StackPanel { Margin = new Wpf.Thickness(0, 0, 0, 7) };
        heading.Children.Add(NativeOwnedUi.Text("报告编写", 24));
        heading.Children.Add(context);
        heading.Children.Add(freshness);
        Wc.DockPanel.SetDock(heading, Wc.Dock.Top);
        root.Children.Add(heading);

        var actions = new Wc.WrapPanel { Margin = new Wpf.Thickness(0, 0, 0, 5) };
        void ActionButton(string label, Action action, bool primary = false) =>
            actions.Children.Add(NativeOwnedUi.Button(label, action, primary));

        ActionButton("保存资料", commands.Save);
        ActionButton("检查与统计", commands.Check);
        ActionButton("生成 Word 草稿", commands.Draft, true);
        ActionButton("生成小结审阅与交付文件", commands.Delivery);
        ActionButton("重新识别已有成果", commands.Rediscover);
        ActionButton("引用共用资料", commands.SharedSources);
        ActionButton("引用当前设计身份", commands.ImportDesign);
        ActionButton("独立质量验算", commands.QualityCheck);
        ActionButton("打开报告目录", commands.OpenDirectory);
        ActionButton("另存内置模板", commands.ExportTemplate);
        ActionButton("字段字典", () => NativeReportDialogs.ShowFieldDictionary(this));
        Wc.DockPanel.SetDock(actions, Wc.Dock.Top);
        root.Children.Add(actions);

        var workfiles = new Wc.WrapPanel { Margin = new Wpf.Thickness(0, 0, 0, 5) };
        var template = new Wc.ComboBox
        {
            ItemsSource = new[] { "平泉", "塔尔曼" }, SelectedIndex = 0, MinWidth = 95,
            Margin = new Wpf.Thickness(0, 0, 7, 4), ToolTip = "工作稿模板"
        };
        Wa.AutomationProperties.SetName(template, "工作稿模板");
        workfiles.Children.Add(template);
        string Format() => (string?)template.SelectedItem ?? "平泉";
        foreach (var verb in new[] { "新建", "打开", "更新", "导出" })
        {
            string Caption() => verb + Format() + (verb == "导出" ? "交付稿" : "工作稿");
            var button = NativeOwnedUi.Button(Caption(), () => commands.Workfile(Caption()));
            template.SelectionChanged += (_, _) => button.Content = Caption();
            workfiles.Children.Add(button);
        }
        var tarman = new Wc.ComboBox
        {
            ItemsSource = new[] { "更新塔尔曼表 4-3 探头参数", "更新塔尔曼日变基站", "更新塔尔曼日变站选址及基值",
                "更新塔尔曼图 5-1 偏航距", "塔尔曼第二轮装配" },
            Margin = new Wpf.Thickness(0, 0, 5, 4), MinWidth = 205
        };
        Wa.AutomationProperties.SetName(tarman, "塔尔曼专项操作");
        var tarmanRun = NativeOwnedUi.Button("执行专项", () =>
        {
            if (tarman.SelectedItem is string label) commands.Workfile(label);
        });
        tarmanRun.IsEnabled = false;
        tarman.SelectionChanged += (_, _) => tarmanRun.IsEnabled = tarman.SelectedIndex >= 0;
        void ShowTarman()
        {
            var visibility = Format() == "塔尔曼" ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            tarman.Visibility = visibility;
            tarmanRun.Visibility = visibility;
        }
        template.SelectionChanged += (_, _) => ShowTarman();
        ShowTarman();
        workfiles.Children.Add(tarman);
        workfiles.Children.Add(tarmanRun);
        Wc.DockPanel.SetDock(workfiles, Wc.Dock.Top);
        root.Children.Add(workfiles);

        AddPage("资料与来源", BuildInputForm());
        var tasksHeader = new Wc.StackPanel();
        tasksHeader.Children.Add(NativeOwnedUi.Text("填写稳定 ID、用途和依据并确认。确认的首条 KML 定义母线正向，反向子线自动倒序。", subdued: true));
        tasksHeader.Children.Add(NativeOwnedUi.Button("载入 CSV 任务待确认", LoadCsvTasks));
        AddGridPage("母测线资料", surveyTasks, tasksHeader, nameof(ReportSurveyTask.KmlPath), "测线 KML|*.kml",
            (row, path) => row.KmlPath = path);
        AddGridPage("重复线配对", repeatPairs, NativeOwnedUi.Text("指定原测、检查任务与 Pass。排除整条检查线时填写理由。", subdued: true));
        AddGridPage("报告补录", supplements,
            NativeOwnedUi.Text("项目概况、任务依据、人员、设备、基站、作业与处理记录等按类别入报告。填写来源并确认；实际面积由自动统计取得。", subdued: true));
        AddGridPage("独立静态试验", staticTrials, NativeOwnedUi.Text(
            "选择 AIR、GROUND 或 GPS 类型并填写 UTC 时段与试验条件。CSV 需 DateUtc、TimeUtc、RawMagNt，GPS 另需经纬度和高程。", subdued: true),
            nameof(ReportStaticTrial.CsvPath), "独立试验 CSV|*.csv", (row, path) => row.CsvPath = path);

        var figures = new Wc.DockPanel { Margin = new Wpf.Thickness(8) };
        var figureHeader = new Wc.StackPanel();
        figureHeader.Children.Add(NativeOwnedUi.Text("每行一个 PNG 完整路径，按列表顺序插图，文件名用作图注。", subdued: true));
        var figureBox = Field(nameof(ReportInputs.FigurePaths), "报告成果图 PNG 路径", true);
        figureHeader.Children.Add(NativeOwnedUi.Button("添加成果 PNG…", () =>
        {
            var picker = NativeOwnedUi.OpenFile("添加成果 PNG", "成果 PNG|*.png");
            picker.Multiselect = true;
            if (NativeOwnedUi.ShowFile(this, picker))
                figureBox.Text = string.Join(Environment.NewLine, figureBox.Text.Split(['\r', '\n'],
                    StringSplitOptions.RemoveEmptyEntries).Concat(picker.FileNames).Distinct(StringComparer.OrdinalIgnoreCase));
        }));
        Wc.DockPanel.SetDock(figureHeader, Wc.Dock.Top);
        figures.Children.Add(figureHeader);
        figures.Children.Add(figureBox);
        AddPage("成果图件", figures);

        foreach (var (key, label) in new[] { (nameof(ReportInputs.Objectives), "任务目的"),
                     (nameof(ReportInputs.Methods), "方法与设备"), (nameof(ReportInputs.ProcessingDescription), "处理说明"),
                     (nameof(ReportInputs.Interpretation), "成果解释"), (nameof(ReportInputs.Conclusions), "结论建议") })
            AddPage(label, Field(key, label, true));
        results = AddPage("检查结果", checks);
        root.Children.Add(tabs);
        Content = root;
        LoadInputs(new(), "请先选择项目和工区。");
    }

    private Wpf.FrameworkElement BuildInputForm()
    {
        var form = new Wc.Grid { Margin = new Wpf.Thickness(10), MaxWidth = 1000, HorizontalAlignment = Wpf.HorizontalAlignment.Stretch };
        form.ColumnDefinitions.Add(new Wc.ColumnDefinition { Width = new Wpf.GridLength(190) });
        form.ColumnDefinitions.Add(new Wc.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        form.ColumnDefinitions.Add(new Wc.ColumnDefinition { Width = Wpf.GridLength.Auto });
        void Add(string key, string label, string? filter = null)
        {
            int row = form.RowDefinitions.Count;
            form.RowDefinitions.Add(new Wc.RowDefinition { Height = Wpf.GridLength.Auto });
            var title = NativeOwnedUi.Text(label);
            title.VerticalAlignment = Wpf.VerticalAlignment.Center;
            title.Margin = new Wpf.Thickness(0, 0, 8, 5);
            var input = Field(key, label);
            input.Margin = new Wpf.Thickness(0, 0, 7, 5);
            Wc.Grid.SetRow(title, row);
            Wc.Grid.SetRow(input, row);
            Wc.Grid.SetColumn(input, 1);
            form.Children.Add(title);
            form.Children.Add(input);
            if (filter is null) return;
            var choose = NativeOwnedUi.Button("选择…", () =>
            {
                if (filter == "folder")
                {
                    var picker = new Microsoft.Win32.OpenFolderDialog { Title = "选择包含 manifest.json 的飞行评估批次" };
                    NativeOwnedUi.SetInitialDirectory(picker, input.Text);
                    if (NativeOwnedUi.ShowFile(this, picker)) input.Text = picker.FolderName;
                    return;
                }
                var file = NativeOwnedUi.OpenFile(label, filter);
                if (NativeOwnedUi.ShowFile(this, file)) input.Text = file.FileName;
            });
            Wc.Grid.SetColumn(choose, 2);
            Wc.Grid.SetRow(choose, row);
            form.Children.Add(choose);
        }

        Add(nameof(ReportInputs.ProjectName), "项目名称");
        Add(nameof(ReportInputs.WorkareaName), "工区名称");
        Add(nameof(ReportInputs.Organization), "编写单位");
        Add(nameof(ReportInputs.Author), "编写人");
        Add(nameof(ReportInputs.ReportDate), "报告日期");
        Add(nameof(ReportInputs.ProductionCsv), "正式测线 CSV", "正式测线 CSV|*.csv");
        Add(nameof(ReportInputs.QualityCheckResultPath), "质量验算结果（可选）", "质量验算结果|质量验算结果.json;result.json");
        Add(nameof(ReportInputs.AssessmentDirectory), "飞行评估（可选）", "folder");
        Add(nameof(ReportInputs.TemplatePath), "自选模板（可选）", "Word 报告模板|*.docx");
        Add(nameof(ReportInputs.MaximumTimeGapSeconds), "连续时间上限（s）");
        Add(nameof(ReportInputs.MaximumSpatialGapM), "连续距离上限（m）");
        Add(nameof(ReportInputs.KmlMatchToleranceM), "飞高匹配容差（m）");
        Add(nameof(ReportInputs.RepeatMatchToleranceM), "检查配对容差（m）");
        Add(nameof(ReportInputs.GradientLimitNtKm), "噪声梯度限（nT/km）");
        Add(nameof(ReportInputs.DesignBoundaryKml), "设计边界（可选）", "设计边界 KML|*.kml");
        Add(nameof(ReportInputs.BoundaryDatum), "边界投影椭球");
        Add(nameof(ReportInputs.BoundaryCentralMeridian), "边界中央经线（°）");
        Add(nameof(ReportInputs.BoundaryEvidence), "边界用途或版本依据");
        return new Wc.ScrollViewer { Content = form, VerticalScrollBarVisibility = Wc.ScrollBarVisibility.Auto };
    }

    private Wc.TabItem AddPage(string title, Wpf.UIElement view)
    {
        var item = new Wc.TabItem { Header = title, Content = view };
        tabs.Items.Add(item);
        return item;
    }

    private Wc.TextBox Field(string key, string name, bool multiline = false)
    {
        var box = new Wc.TextBox { MinHeight = 28, Padding = new Wpf.Thickness(5, 3, 5, 3),
            AcceptsReturn = multiline, TextWrapping = multiline ? Wpf.TextWrapping.Wrap : Wpf.TextWrapping.NoWrap,
            VerticalScrollBarVisibility = multiline ? Wc.ScrollBarVisibility.Auto : Wc.ScrollBarVisibility.Hidden };
        Wa.AutomationProperties.SetName(box, name);
        box.TextChanged += (_, _) => MarkChanged();
        fields.Add(key, box);
        return box;
    }

    private void AddGridPage<T>(string title, ObservableCollection<T> source, Wpf.FrameworkElement header,
        string? fileProperty = null, string? filter = null, Action<T, string>? setPath = null) where T : class, new()
    {
        var grid = new Wc.DataGrid
        {
            ItemsSource = source, CanUserAddRows = true, CanUserDeleteRows = true, AutoGenerateColumns = true,
            EnableRowVirtualization = true, EnableColumnVirtualization = true, SelectionMode = Wc.DataGridSelectionMode.Extended,
            Margin = new Wpf.Thickness(0, 8, 0, 0), HeadersVisibility = Wc.DataGridHeadersVisibility.Column
        };
        Wa.AutomationProperties.SetName(grid, title);
        grid.AutoGeneratingColumn += (_, e) =>
        {
            var property = TypeDescriptor.GetProperties(typeof(T))[e.PropertyName];
            if (property is null || !property.IsBrowsable) { e.Cancel = true; return; }
            e.Column.Header = property.DisplayName;
            e.Column.MinWidth = 92;
            if (e.Column is Wc.DataGridBoundColumn column && column.Binding is Wd.Binding binding)
                binding.ValidatesOnExceptions = true;
        };
        source.CollectionChanged += (_, _) => MarkChanged();
        grid.CellEditEnding += (_, e) => { if (e.EditAction == Wc.DataGridEditAction.Commit) MarkChanged(); };
        if (fileProperty is not null && filter is not null && setPath is not null)
        {
            grid.MouseDoubleClick += (_, _) =>
            {
                if (grid.CurrentItem is not T item || grid.CurrentColumn is not Wc.DataGridBoundColumn bound ||
                    bound.Binding is not Wd.Binding path || path.Path.Path != fileProperty) return;
                var picker = NativeOwnedUi.OpenFile("选择来源文件", filter);
                if (!NativeOwnedUi.ShowFile(this, picker)) return;
                grid.CancelEdit();
                setPath(item, picker.FileName);
                grid.Items.Refresh();
                MarkChanged();
            };
        }
        editGrids.Add(grid);
        var page = new Wc.DockPanel { Margin = new Wpf.Thickness(9) };
        Wc.DockPanel.SetDock(header, Wc.Dock.Top);
        page.Children.Add(header);
        page.Children.Add(grid);
        AddPage(title, page);
    }

    public ReportInputs ReadInputs()
    {
        foreach (var grid in editGrids)
        {
            if (!grid.CommitEdit(Wc.DataGridEditingUnit.Cell, true) || !grid.CommitEdit(Wc.DataGridEditingUnit.Row, true))
                throw new InvalidDataException("请先修正报告表格中无效的单元格。");
        }
        string String(string key) => fields[key].Text.Trim();
        double Numeric(string key) => double.TryParse(String(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            && double.IsFinite(value) && value > 0 ? value : throw new InvalidDataException("质量参数必须填写正的有限数值：" + key);
        return loaded with
        {
            ProjectName = String(nameof(ReportInputs.ProjectName)), WorkareaName = String(nameof(ReportInputs.WorkareaName)),
            Organization = String(nameof(ReportInputs.Organization)), Author = String(nameof(ReportInputs.Author)),
            ReportDate = String(nameof(ReportInputs.ReportDate)), ProductionCsv = String(nameof(ReportInputs.ProductionCsv)),
            AssessmentDirectory = String(nameof(ReportInputs.AssessmentDirectory)), TemplatePath = String(nameof(ReportInputs.TemplatePath)),
            FigurePaths = String(nameof(ReportInputs.FigurePaths)), QualityCheckResultPath = String(nameof(ReportInputs.QualityCheckResultPath)),
            Objectives = fields[nameof(ReportInputs.Objectives)].Text, Methods = fields[nameof(ReportInputs.Methods)].Text,
            ProcessingDescription = fields[nameof(ReportInputs.ProcessingDescription)].Text,
            Interpretation = fields[nameof(ReportInputs.Interpretation)].Text, Conclusions = fields[nameof(ReportInputs.Conclusions)].Text,
            SurveyTasks = surveyTasks.ToArray(), RepeatPairs = repeatPairs.ToArray(), Supplements = supplements.ToArray(), StaticTrials = staticTrials.ToArray(),
            DesignBoundaryKml = String(nameof(ReportInputs.DesignBoundaryKml)), BoundaryDatum = String(nameof(ReportInputs.BoundaryDatum)),
            BoundaryCentralMeridian = String(nameof(ReportInputs.BoundaryCentralMeridian)), BoundaryEvidence = String(nameof(ReportInputs.BoundaryEvidence)),
            MaximumTimeGapSeconds = Numeric(nameof(ReportInputs.MaximumTimeGapSeconds)), MaximumSpatialGapM = Numeric(nameof(ReportInputs.MaximumSpatialGapM)),
            KmlMatchToleranceM = Numeric(nameof(ReportInputs.KmlMatchToleranceM)), RepeatMatchToleranceM = Numeric(nameof(ReportInputs.RepeatMatchToleranceM)),
            GradientLimitNtKm = Numeric(nameof(ReportInputs.GradientLimitNtKm))
        };
    }

    public void LoadInputs(ReportInputs inputs, string description, bool changed = false)
    {
        var clone = JsonSerializer.Deserialize<ReportInputs>(JsonSerializer.Serialize(inputs))!;
        loading = true;
        try
        {
            foreach (var grid in editGrids)
            {
                grid.CancelEdit(Wc.DataGridEditingUnit.Cell);
                grid.CancelEdit(Wc.DataGridEditingUnit.Row);
            }
            loaded = clone;
            foreach (var property in typeof(ReportInputs).GetProperties())
                if (fields.TryGetValue(property.Name, out var box))
                    box.Text = Convert.ToString(property.GetValue(clone), CultureInfo.InvariantCulture) ?? "";
            Replace(surveyTasks, clone.SurveyTasks);
            Replace(repeatPairs, clone.RepeatPairs);
            Replace(supplements, clone.Supplements);
            Replace(staticTrials, clone.StaticTrials);
            context.Text = description;
            freshness.Text = changed ? "报告资料已修改，请重新检查已有报告。" : "尚未核对当前工区的已有报告。";
            checks.Text = changed ? "报告资料已修改，请重新执行检查与统计。" : "尚未检查当前报告资料。";
            HasChanges = changed;
        }
        finally { loading = false; }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> next)
    {
        target.Clear();
        foreach (var item in next) target.Add(item);
    }

    public void MarkSaved()
    {
        HasChanges = false;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void ShowChecks(string message) { checks.Text = message; tabs.SelectedItem = results; }
    public void ShowFreshness(string message) => freshness.Text = message;

    public void AddDesignTasks(IEnumerable<ReportSurveyTask> tasks)
    {
        foreach (var task in tasks)
        {
            var existing = surveyTasks.FirstOrDefault(row => row.TaskId == task.TaskId);
            if (existing is null) surveyTasks.Add(task);
            else if (!existing.Confirmed && string.IsNullOrWhiteSpace(existing.MotherId))
            {
                task.KmlPath = existing.KmlPath;
                task.Placemark = existing.Placemark;
                task.DesignAglM = existing.DesignAglM;
                task.HeightDatumConfirmed = existing.HeightDatumConfirmed;
                surveyTasks[surveyTasks.IndexOf(existing)] = task;
            }
        }
    }

    private void MarkChanged()
    {
        if (loading) return;
        HasChanges = true;
        freshness.Text = "报告资料已修改，请重新检查已有报告。";
        checks.Text = "报告资料已修改，请重新执行检查与统计。";
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void LoadCsvTasks()
    {
        try
        {
            using var reader = new TextFieldParser(fields[nameof(ReportInputs.ProductionCsv)].Text.Trim(),
                System.Text.Encoding.UTF8, true);
            reader.SetDelimiters(",");
            reader.HasFieldsEnclosedInQuotes = true;
            var header = reader.ReadFields() ?? [];
            int index = Array.FindIndex(header, value => value.Trim().Trim('\uFEFF') == "LineTaskId");
            if (index < 0) throw new InvalidDataException("CSV 缺少 LineTaskId。");
            var names = new SortedSet<string>(StringComparer.Ordinal);
            while (!reader.EndOfData)
            {
                var row = reader.ReadFields() ?? [];
                if (row.Length != header.Length) throw new InvalidDataException("CSV 列数无效。");
                if (!string.IsNullOrWhiteSpace(row[index])) names.Add(row[index]);
            }
            var known = surveyTasks.Select(row => row.TaskId).ToHashSet(StringComparer.Ordinal);
            foreach (string id in names)
                if (known.Add(id)) surveyTasks.Add(new ReportSurveyTask { TaskId = id });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { NativeOwnedUi.Alert(this, "载入待确认任务", ex.Message); }
    }
}
