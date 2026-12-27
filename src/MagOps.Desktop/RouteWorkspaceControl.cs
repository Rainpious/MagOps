using MagOps.Core.Routes;
using MagOps.Core.SurveyPlanning;

namespace MagOps.Desktop;

internal enum RouteSourceChoice
{
    None = 0,
    Ply = 1,
    Kml = 2,
    Csv = 3
}

internal sealed record RouteWorkspaceActions(
    Action<string?> ChoosePly,
    Action RefreshKmlDirectory,
    Action<string> SelectKmlFromDirectory,
    Action<string?> ChooseKml,
    Action LoadWorkareaBoundary,
    Action<string> BindBoundary,
    Action<string?> ChooseCsv,
    Action<string?> RunConcaveRepair,
    Action RefreshSubdivisionPreview,
    Action SplitKml,
    Action ApplyCornerStart,
    Action ApplyAdvancedSettings,
    Action<PartitionRouteOverviewEdit> PartitionOverviewSettingsChanged,
    Action<string> OpenPartitionFromOverview,
    Action GenerateFromSelectedSource,
    Action SplitOverlongExecutionSegment,
    Action<string, PointF, PointF> CutLineDrawn,
    Action MoveLastTwoLines,
    Action MoveFirstTwoLines,
    Action EditCurrentSortie,
    Action ReverseCurrentSortie,
    Action Regenerate,
    Action ChooseOutput,
    Action<string?> ChooseTerrain,
    Action DownloadTerrain,
    Action ManageTerrainLibrary,
    Action MatchTerrainTiles,
    Action PackageTerrainTiles,
    Action ExportAllAndRegister,
    Func<string> DescribeExportScope,
    Action<string> RevealOutputDirectory,
    Action<bool, bool, bool> ExportSubset,
    Action<bool, bool, bool> ExportCurrentSubset,
    Action SaveProject,
    Action<string?> LoadProject,
    Action SortieSelectionChanged,
    Func<RouteSortie, string> ResolveSortieState,
    Action<RouteEndpoint> EndpointClicked,
    Action<double, double> MapPointClicked,
    Action ManageAccessPlanning,
    Action LockSortieSite,
    Action ExportAccessAssessment,
    Action<IReadOnlyList<SurveySubdivisionCutLine>, int> SubdivisionCutsChanged,
    Func<string, string> FormatPathForDisplay);

internal sealed partial class RouteWorkspaceControl : UserControl
{
    internal event Action? AlignBoundaryRequested;
    internal event Action? EstimateRequested;
    private TableLayoutPanel _routeLayoutRoot = null!;
    private readonly Label _routeSourceSummary = UiComponents.HelpLabel("");
    private string _identifiedWorkareaBoundary = "";
    private string _identifiedWorkarea = "";
    private Button _editRouteParameters = null!;
    private Button _routeSaveFromPreview = null!;
    private Button _useWorkareaBoundary = null!;
    private Button _routeOutputFromPreview = null!;
    private Button _routeBackFromOutput = null!;
    private Action? _refreshRouteExportSummary;
    private Control _routeReceipt = null!;
    private readonly Label _routeReceiptSummary = UiComponents.HelpLabel("");
    private string _routeReceiptDirectory = "";
    private Control? _routeReturnFocus;
    private RouteLayout _routeReturnLayout = RouteLayout.Map;
    private Button _exportRouteButton = null!;
    private Button _openRouteReceipt = null!;
    private Action? _refreshSortieCommands;
    private bool _routeCommandRunning;
    private Button? _lastRouteCommand;
    private long _lastRouteCommandFinished;
    private readonly Label _routeGenerateFeedback = UiComponents.HelpLabel("");
    private readonly Label _routeExportFeedback = UiComponents.HelpLabel("");

    internal event Action? CheckLinesRequested;
    internal void SetLineAzimuth(double value) => _routeLineAzimuth.Text = value.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture);
    private readonly RouteWorkspaceActions _actions;
    private readonly ToolTip _pathToolTip = new() { AutoPopDelay = 20000 };

    private readonly TextBox _routeCsv = new();
    private readonly TextBox _routePly = new();
    private readonly TextBox _routeKml = new();
    private readonly RadioButton _routeSourcePly = new();
    private readonly RadioButton _routeSourceKml = new();
    private readonly RadioButton _routeSourceCsv = new();
    private readonly NumericUpDown _routeKmlSplitCount = new();
    private readonly CheckBox _routeKmlOverlapEnabled = new();
    private readonly NumericUpDown _routeKmlOverlapLength = new();
    private readonly ComboBox _routeKmlSplitMode = new();
    private readonly ComboBox _routeKmlDirectorySelector = new();
    private readonly TextBox _routeLineSpacing = new();
    private readonly CheckBox _areaBuffer = new() { Text = "工区整体外扩", Name = "route.buffer", AutoSize = true };
    private readonly CheckBox _lineExtension = new() { Text = "测线两端延长", Name = "route.extension", AutoSize = true };
    private readonly NumericUpDown _bufferMetres = DistanceInput("工区外扩距离（米）");
    private readonly NumericUpDown _extensionMetres = DistanceInput("测线每端延长（米）");
    private static NumericUpDown DistanceInput(string label) => new()
    {
        AccessibleName = label, Minimum = 0.1m, Maximum = 10000, DecimalPlaces = 1,
        Value = 50, Width = 85, Enabled = false
    };
    internal double BufferM => _areaBuffer.Checked ? (double)_bufferMetres.Value : 0;
    internal double ExtensionM => _lineExtension.Checked ? (double)_extensionMetres.Value : 0;
    internal void RestoreMargins(RouteMargins? saved)
    {
        _bufferMetres.Value = saved is { BufferM: > 0 } ? (decimal)saved.BufferM : 50;
        _extensionMetres.Value = saved is { ExtensionM: > 0 } ? (decimal)saved.ExtensionM : 50;
        _areaBuffer.Checked = saved is { BufferM: > 0 };
        _lineExtension.Checked = saved is { ExtensionM: > 0 };
    }
    private readonly TextBox _routeLineAzimuth = new();
    private readonly TextBox _routeInitialLine = new();
    private readonly TextBox _routeLineIncrement = new();
    private readonly ComboBox _routeCoordMode = new();
    private readonly ComboBox _routeHeaderlessOrder = new();
    private readonly TextBox _routeCentralMeridian = new();
    private readonly TextBox _routeMaxSortieKm = new();
    private readonly ComboBox _routePartitionStartSide = new();
    private readonly ComboBox _routeStartDirection = new();
    private readonly ComboBox _routeStartPoint = new();
    private readonly TextBox _routeAgl = new();
    private readonly TextBox _routeSpeed = new();
    private readonly TextBox _routeTerrainDem = new();
    private readonly CheckBox _routeKmlUseTerrain = new();
    private readonly TextBox _routeOutput = new();
    private readonly TextBox _routeInfo = new();
    private readonly Label _accessSummary = new() { AutoSize = true, MaximumSize = new Size(650, 0), ForeColor = Color.DarkRed };
    internal void SetAccessSummary(string text) => _accessSummary.Text = text;
    private readonly Label _routeAdvancedSummary = new();
    private readonly DataGridView _routeSorties = GridFactory.Create();
    private readonly DataGridView _routePoints = GridFactory.Create();
    private readonly RoutePreviewPanel _routePreview = new();
    private readonly KmlSubdivisionPreviewPanel _routeSubdivisionPreview = new();
    private readonly PartitionRouteOverviewPanel _routePartitionOverview = new();
    private readonly TabControl _routePreviewTabs = new SectionTabs(underline: true) { AccessibleName = "航线预览视图" };
    private readonly TabPage _routeMapTab = new("航线预览") { Padding = Padding.Empty };
    private readonly TabPage _routePartitionTab = new("分区总览") { Padding = Padding.Empty };
    private readonly TabPage _subdivisionPreviewTab = new("KML 分区预览") { Padding = Padding.Empty };
    private readonly TabPage _routePointsTab = new("当前架次航点") { Padding = Padding.Empty };
    private TabPage _preferredMapTab;
    private TabPage _selectedPreviewTab;
    private IReadOnlyList<RouteSortieViewRow> _sortieRows = [];
    private int _selectedSortieIndex;
    private IReadOnlyList<RoutePointViewRow>? _pendingPointRows;

    private enum RouteLayout { Inputs, Map, Points, Output }

    private RouteLayout _routeLayout;
    private readonly ComboBox _routeView = new()
    {
        Name = "routeView", AccessibleName = "航线视图", DropDownStyle = ComboBoxStyle.DropDownList, Width = 130
    };
    private Button _generateRouteButton = null!;
    private TableLayoutPanel _routeWorkflowLayout = null!;
    private Control _routeOutputSection = null!;
    private Button _loadRouteButton = null!;
    private Button _checkLinesButton = null!;

    private readonly List<string> _routeKmlDirectoryPaths = [];
    private bool _routeKmlDirectorySelectorSyncing;
    private bool _suppressSortieSelectionChanged;
    private WpfRouting.RouteSortieRail? _routeRail;
    private PreviewMapFrame? _routeMapFrame;
    private readonly CheckBox _routeContours = new() { Text = "等高线", AutoSize = true, Anchor = AnchorStyles.Left };
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<RoutePlanResult, MagOps.Infrastructure.Services.TerrainContours?>? ReadDesignTerrain { get; set; }
    private RoutePlanResult? _previewBoundaryPlan;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<RoutePlanResult, IReadOnlyList<IReadOnlyList<IReadOnlyList<AccessPoint>>>>? ResolvePreviewBoundary { get; set; }
    private int _takeoffAnchorModeIndex;
    private int _flightDirectionIndex;
    private string _takeoffAnchorRef = "";
    private TableLayoutPanel? _routeSetupLayout;
    private int _routeSetupWidthProfile = -1;
    private SplitContainer? _routeMainSplit;
    private Panel? _routeContinuousHost;
    private Control? _routeEditSection;

    internal RouteWorkspaceControl(
        RouteWorkspaceActions actions)
    {
        _actions = actions;
        _preferredMapTab = _routeMapTab;
        _selectedPreviewTab = _routeMapTab;

        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        Padding = Padding.Empty;
        BackColor = UiTheme.Workspace;
        AutoScroll = true;

        Build();
        Disposed += (_, _) =>
        {
            _pathToolTip.Dispose();
            // The workspace owns these even if the user never opened their views.
            _routePreviewTabs.Dispose();
            _routeMapTab.Dispose();
            _routePartitionTab.Dispose();
            _subdivisionPreviewTab.Dispose();
            _routePointsTab.Dispose();
            _routeSorties.Dispose();
            _routePoints.Dispose();
            _routePreview.Dispose();
            _routeContours.Dispose();
            _routePartitionOverview.Dispose();
            _routeSubdivisionPreview.Dispose();
        };
        foreach (var pathBox in new[] { _routeCsv, _routePly, _routeKml, _routeOutput, _routeTerrainDem })
            pathBox.TextChanged += (_, _) => _pathToolTip.SetToolTip(pathBox, GetPathValue(pathBox));
        foreach (var pathBox in new[] { _routeCsv, _routePly, _routeKml })
            pathBox.MaximumSize = new Size(320, 0);
        foreach (var (control, label) in new (Control, string)[]
        {
            (_routeCsv, "坐标 CSV 来源"), (_routePly, "PLY 边界来源"), (_routeKml, "KML 航线来源"),
            (_routeKmlSplitCount, "工区切分数量"), (_routeKmlOverlapLength, "分区测线重叠总长度（米）"),
            (_routeKmlSplitMode, "KML 工区切分模式"), (_routeKmlDirectorySelector, "KML 来源目录"),
            (_routeLineSpacing, "测线间距（米）"), (_routeLineAzimuth, "测线方位角（度）"),
            (_routeInitialLine, "起始测线号"), (_routeLineIncrement, "测线号递增值"),
            (_routeCoordMode, "航线输入坐标模式"), (_routeHeaderlessOrder, "无表头坐标列顺序"),
            (_routeCentralMeridian, "航线中央经线（度）"), (_routeMaxSortieKm, "单架次最长航程（千米）"),
            (_routePartitionStartSide, "分区起始侧"), (_routeStartDirection, "起始飞行方向"),
            (_routeStartPoint, "起始点"), (_routeAgl, "设计离地高度（米）"), (_routeSpeed, "设计飞行速度"),
            (_routeTerrainDem, "地形 DEM 文件路径"), (_routeOutput, "航线输出目录"),
            (_routeInfo, "航线生成说明与结果"), (_routeSorties, "航线架次列表"), (_routePoints, "航线点列表")
        }) control.AccessibleName = label;
        Resize += (_, _) =>
            ApplySetupWidthProfile();
    }

    private void Build()
    {
        // route-tab: survey-drawing-and-v25-connection
        // v0.75 UI-only restructure: preserve all route business behavior while
        // presenting the existing workflow as Input -> Parameters -> Edit/Preview -> Output.
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = UiTheme.PagePadding,
            BackColor = UiTheme.Workspace
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(BuildRouteToolbar(), 0, 0);

        _generateRouteButton = UiComponents.Button("生成航线", (_, _) =>
            RunRouteCommand(_generateRouteButton, "正在生成…", _actions.GenerateFromSelectedSource),
            UiButtonRole.Primary, contrastingFocus: true);
        _generateRouteButton.Name = "generateRoute";
        _generateRouteButton.Anchor = AnchorStyles.Left;

        static Label TopLabel(string text) => new()
        {
            Text = text,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            ForeColor = UiTheme.TextSecondary,
            Margin = new Padding(4, 7, 6, 2)
        };
        static Button FixedButton(
            string text,
            int width,
            EventHandler click,
            UiButtonRole role = UiButtonRole.Neutral) =>
            UiComponents.Button(text, click, role, width, 34);

        var continuous = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(2) };
        _routeContinuousHost = continuous;
        var workflow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, RowCount = 3 };
        _routeWorkflowLayout = workflow;
        workflow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        workflow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        workflow.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        workflow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        continuous.Controls.Add(workflow);
        continuous.SizeChanged += (_, _) => NormalizeLayout();
        root.Controls.Add(continuous, 0, 1);

        // ----- Step 1 + Step 2: input and route parameters -----
        var setup = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 6),
            Padding = Padding.Empty,
            BackColor = UiTheme.Workspace
        };
        setup.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        setup.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        setup.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _routeSetupLayout = setup;

        var inputLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 4,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        inputLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        inputLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        inputLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        inputLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Source types remain selectable while the current source owns the path controls.
        inputLayout.RowCount = 7;
        inputLayout.RowStyles.Clear();
        for (int i = 0; i < inputLayout.RowCount; i++)
            inputLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var inputGroup = UiComponents.WorkspaceSection("边界与端点", inputLayout);
        inputGroup.Margin = new Padding(0, 0, 5, 6);
        var boundaryActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = Padding.Empty
        };
        _useWorkareaBoundary = UiComponents.Button("使用工区边界", (_, _) => _actions.LoadWorkareaBoundary());
        boundaryActions.Controls.Add(_useWorkareaBoundary);
        var otherSources = new CheckBox { Text = "其他边界或端点文件", AutoSize = true, Margin = new Padding(8, 9, 2, 2) };
        boundaryActions.Controls.Add(otherSources);
        inputLayout.Controls.Add(boundaryActions, 0, 0);
        _routeSourceSummary.AccessibleName = "当前航线输入";
        _routeSourceSummary.AutoEllipsis = true;
        _routeSourceSummary.AutoSize = false;
        _routeSourceSummary.Dock = DockStyle.Fill;
        _routeSourceSummary.Height = _routeSourceSummary.Font.Height + 8;
        inputLayout.Controls.Add(_routeSourceSummary, 0, 1);

        var sourceTypes = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = Padding.Empty,
            AccessibleName = "航线输入类型"
        };
        sourceTypes.Controls.AddRange([_routeSourceKml, _routeSourcePly, _routeSourceCsv]);
        inputLayout.Controls.Add(sourceTypes, 0, 2);
        FileDropSupport.EnableSingle(inputGroup, path =>
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".kml": _actions.ChooseKml(path); break;
                case ".ply": _actions.ChoosePly(path); break;
                default: _actions.ChooseCsv(path); break;
            }
        }, path => FileDropSupport.HasExtension(path, ".kml", ".ply", ".csv", ".txt", ".tsv"));
        _pathToolTip.SetToolTip(inputGroup, "可拖入 KML、PLY 或航线端点文件。");

        _routeSourcePly.Text = "PLY 边界";
        _routeSourcePly.AutoSize = true;
        _routeSourcePly.Margin = new Padding(4, 8, 8, 2);
        var plySourceRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Margin = Padding.Empty
        };
        _routePly.Width = 320;
        _routePly.Margin = new Padding(0, 3, 6, 3);
        _routePly.PlaceholderText = "拖入 PLY 边界";
        plySourceRow.Controls.Add(_routePly);
        var chooseRoutePly = FixedButton(
            "选择",
            78,
            (_, _) => _actions.ChoosePly(null),
            UiButtonRole.Subtle);
        FileDropSupport.EnableSingle(
            _routePly,
            path => _actions.ChoosePly(path),
            path => FileDropSupport.HasExtension(path, ".ply"));
        FileDropSupport.EnableSingle(
            chooseRoutePly,
            path => _actions.ChoosePly(path),
            path => FileDropSupport.HasExtension(path, ".ply"));
        plySourceRow.Controls.Add(chooseRoutePly);
        plySourceRow.Controls.Add(FixedButton("设为工区边界", 116, (_, _) => _actions.BindBoundary(GetPlyPath()), UiButtonRole.Subtle));
        inputLayout.Controls.Add(plySourceRow, 0, 3);

        _routeSourceKml.Text = "KML 边界";
        _routeSourceKml.AutoSize = true;
        _routeSourceKml.Margin = new Padding(4, 8, 8, 2);
        var kmlSourceRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0, 2, 0, 0)
        };
        _routeKml.Width = 320;
        _routeKml.Margin = new Padding(0, 3, 6, 3);
        _routeKml.PlaceholderText = "拖入 KML 边界";
        kmlSourceRow.Controls.Add(_routeKml);

        _routeKmlDirectorySelector.DropDownStyle = ComboBoxStyle.DropDownList;
        _routeKmlDirectorySelector.Width = 112;
        _routeKmlDirectorySelector.Margin = new Padding(0, 3, 6, 3);
        _routeKmlDirectorySelector.DropDown += (_, _) =>
            _actions.RefreshKmlDirectory();
        _routeKmlDirectorySelector.SelectedIndexChanged += (_, _) =>
            NotifyKmlDirectorySelectionChanged();
        kmlSourceRow.Controls.Add(_routeKmlDirectorySelector);

        var chooseRouteKml = FixedButton(
            "选择",
            78,
            (_, _) => _actions.ChooseKml(null),
            UiButtonRole.Subtle);
        FileDropSupport.EnableSingle(
            _routeKml,
            path => _actions.ChooseKml(path),
            path => FileDropSupport.HasExtension(path, ".kml"));
        FileDropSupport.EnableSingle(
            chooseRouteKml,
            path => _actions.ChooseKml(path),
            path => FileDropSupport.HasExtension(path, ".kml"));
        kmlSourceRow.Controls.Add(chooseRouteKml);
        kmlSourceRow.Controls.Add(FixedButton("设为工区边界", 116, (_, _) => _actions.BindBoundary(GetKmlPath()), UiButtonRole.Subtle));
        inputLayout.Controls.Add(kmlSourceRow, 0, 4);

        _routeSourceCsv.Text = "端点 CSV";
        _routeSourceCsv.AutoSize = true;
        _routeSourceCsv.Margin = new Padding(4, 8, 8, 2);
        var sourceRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0, 2, 0, 0)
        };
        _routeCsv.Width = 320;
        _routeCsv.Margin = new Padding(0, 3, 6, 3);
        _routeCsv.PlaceholderText = "拖入端点 CSV、TXT 或 TSV";
        sourceRow.Controls.Add(_routeCsv);
        var chooseRouteCsv = FixedButton(
            "选择",
            78,
            (_, _) => _actions.ChooseCsv(null),
            UiButtonRole.Subtle);
        FileDropSupport.EnableSingle(
            _routeCsv,
            path => _actions.ChooseCsv(path),
            path => FileDropSupport.HasExtension(path, ".csv", ".txt", ".tsv"));
        FileDropSupport.EnableSingle(
            chooseRouteCsv,
            path => _actions.ChooseCsv(path),
            path => FileDropSupport.HasExtension(path, ".csv", ".txt", ".tsv"));
        sourceRow.Controls.Add(chooseRouteCsv);
        var concaveRepair = FixedButton(
            "连接 / 分割…",
            126,
            (_, _) => _actions.RunConcaveRepair(null),
            UiButtonRole.Subtle);
        FileDropSupport.EnableSingle(
            concaveRepair,
            path => _actions.RunConcaveRepair(path),
            path => FileDropSupport.HasExtension(path, ".csv", ".txt", ".tsv"));
        sourceRow.Controls.Add(concaveRepair);
        inputLayout.Controls.Add(sourceRow, 0, 5);

        var splitKmlRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(4, 5, 0, 0),
            Padding = Padding.Empty
        };
        splitKmlRow.Controls.Add(TopLabel("KML 分区"));
        _routeKmlSplitMode.DropDownStyle = ComboBoxStyle.DropDownList;
        _routeKmlSplitMode.Items.Clear();
        _routeKmlSplitMode.Items.AddRange([
            "沿测线方向等分",
            "按 X/Easting（经度向）等分",
            "按 Y/Northing（纬度向）等分",
            "手绘切分线",
            "品字三分（上1下2）"
        ]);
        _routeKmlSplitMode.SelectedIndex = 0;
        _routeKmlSplitMode.Width = 180;
        _routeKmlSplitMode.SelectedIndexChanged += (_, _) =>
        {
            _routeKmlSplitCount.Enabled =
                _routeKmlSplitMode.SelectedIndex is not 3 and not 4;
            _actions.RefreshSubdivisionPreview();
        };
        splitKmlRow.Controls.Add(_routeKmlSplitMode);
        splitKmlRow.Controls.Add(TopLabel("目标子区"));
        _routeKmlSplitCount.Minimum = 2;
        _routeKmlSplitCount.Maximum = 50;
        _routeKmlSplitCount.Value = 2;
        _routeKmlSplitCount.Width = 68;
        _routeKmlSplitCount.ValueChanged += (_, _) =>
        {
            if (_routeKmlSplitMode.SelectedIndex is not 3 and not 4)
                _actions.RefreshSubdivisionPreview();
        };
        splitKmlRow.Controls.Add(_routeKmlSplitCount);
        _routeKmlOverlapEnabled.Text = "分区测线重叠";
        _routeKmlOverlapEnabled.AutoSize = true;
        _routeKmlOverlapLength.Minimum = 1;
        _routeKmlOverlapLength.Maximum = 10000;
        _routeKmlOverlapLength.DecimalPlaces = 1;
        _routeKmlOverlapLength.Value = 10;
        _routeKmlOverlapLength.Width = 88;
        _routeKmlOverlapLength.Enabled = false;
        _routeKmlOverlapEnabled.CheckedChanged += (_, _) =>
        {
            _routeKmlOverlapLength.Enabled = _routeKmlOverlapEnabled.Checked;
            _routeSubdivisionPreview.SetOverlapLength(GetKmlOverlapLengthM());
        };
        _routeKmlOverlapLength.ValueChanged += (_, _) =>
            _routeSubdivisionPreview.SetOverlapLength(GetKmlOverlapLengthM());
        splitKmlRow.Controls.Add(_routeKmlOverlapEnabled);
        splitKmlRow.Controls.Add(_routeKmlOverlapLength);
        splitKmlRow.Controls.Add(TopLabel("米（两侧合计，各延伸一半）"));
        splitKmlRow.Controls.Add(FixedButton(
            "预览切分",
            108,
            (_, _) => _actions.RefreshSubdivisionPreview(),
            UiButtonRole.Subtle));
        splitKmlRow.Controls.Add(FixedButton(
            "执行分区",
            108,
            (_, _) => _actions.SplitKml(),
            UiButtonRole.Subtle));
        splitKmlRow.Controls.Add(UiComponents.HelpLabel(
            "自动切分线可在预览中拖动微调；手绘模式左键拖线、右键删除。"));
        splitKmlRow.SizeChanged += (_, _) =>
        {
            int height = splitKmlRow.GetPreferredSize(new Size(Math.Max(1, splitKmlRow.ClientSize.Width), 0)).Height;
            if (splitKmlRow.MinimumSize.Height != height)
                splitKmlRow.MinimumSize = new Size(0, height);
        };

        var kmlSubdivisionGroup = new GroupBox
        {
            Text = "KML 分区",
            Visible = false,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(6, 14, 6, 4),
            Margin = new Padding(0, 3, 0, 0)
        };
        var kmlSubdivisionLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        kmlSubdivisionLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        kmlSubdivisionLayout.Controls.Add(splitKmlRow, 0, 0);
        kmlSubdivisionGroup.Controls.Add(kmlSubdivisionLayout);
        var showSubdivision = new CheckBox
        {
            Text = "展开 KML 分区", AutoSize = true, Margin = new Padding(6, 4, 0, 3)
        };
        showSubdivision.CheckedChanged += (_, _) =>
        {
            kmlSubdivisionGroup.Visible = showSubdivision.Checked && GetSourceChoice() is RouteSourceChoice.Kml or RouteSourceChoice.None;
            showSubdivision.Text = showSubdivision.Checked ? "收起 KML 分区" : "展开 KML 分区";
        };
        inputLayout.RowCount++;
        inputLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        inputLayout.Controls.Add(showSubdivision, 0, 6);
        inputLayout.Controls.Add(kmlSubdivisionGroup, 0, 7);

        var distances = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, WrapContents = true, Margin = Padding.Empty };
        void AddDistance(CheckBox toggle, NumericUpDown metres, string unit, string hint)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 8, 2) };
            toggle.Anchor = metres.Anchor = AnchorStyles.Left;
            row.Controls.AddRange([toggle, metres, TopLabel(unit)]);
            distances.Controls.Add(row);
            _pathToolTip.SetToolTip(toggle, hint);
            toggle.CheckedChanged += (_, _) => metres.Enabled = toggle.Checked;
        }
        AddDistance(_areaBuffer, _bufferMetres, "m", "按投影米制距离向外缓冲，再重新布线。原边界文件保留。");
        AddDistance(_lineExtension, _extensionMetres, "m / 端", "每条测线最外侧的起点和终点分别延长，不填补凹形断口。");
        void RefreshSourceRows()
        {
            var source = GetSourceChoice();
            inputLayout.SuspendLayout();
            distances.Enabled = source != RouteSourceChoice.Csv;
            bool manual = otherSources.Checked;
            sourceTypes.Visible = manual;
            plySourceRow.Visible = manual && source == RouteSourceChoice.Ply;
            sourceRow.Visible = manual && source == RouteSourceChoice.Csv;
            bool hasKml = source is RouteSourceChoice.Kml or RouteSourceChoice.None;
            kmlSourceRow.Visible = manual && hasKml;
            showSubdivision.Visible = source == RouteSourceChoice.Kml;
            kmlSubdivisionGroup.Visible = source == RouteSourceChoice.Kml && showSubdivision.Checked;
            inputLayout.ResumeLayout(true);
            RefreshRouteSourceSummary();
        }
        otherSources.CheckedChanged += (_, _) => RefreshSourceRows();
        foreach (var input in new[] { _routePly, _routeKml, _routeCsv })
            input.TextChanged += (_, _) => RefreshRouteSourceSummary();
        _routeSourcePly.CheckedChanged += (_, _) => RefreshSourceRows();
        _routeSourceKml.CheckedChanged += (_, _) => RefreshSourceRows();
        _routeSourceCsv.CheckedChanged += (_, _) => RefreshSourceRows();
        RefreshSourceRows();

        setup.Controls.Add(inputGroup, 0, 0);

        var parameterLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 5,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        for (int i = 0; i < 5; i++)
            parameterLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Common production parameters stay visible. Use four equal cells
        // rather than one long horizontal FlowLayout row so the card scales
        // cleanly from low-resolution screens to large monitors.
        var surveyParamGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 4,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        for (int i = 0; i < 4; i++)
            surveyParamGrid.ColumnStyles.Add(
                new ColumnStyle(SizeType.Percent, 25));
        surveyParamGrid.RowStyles.Add(
            new RowStyle(SizeType.AutoSize));

        _routeLineSpacing.Text = "100";
        _routeLineAzimuth.Text = "0";
        _routeMaxSortieKm.Text = "8";
        _routeAgl.Text = "100";

        surveyParamGrid.Controls.Add(
            BuildCompactParameterCell(
                "线距 m",
                _routeLineSpacing),
            0,
            0);
        surveyParamGrid.Controls.Add(
            BuildCompactParameterCell(
                "坐标北方位角 °",
                _routeLineAzimuth),
            1,
            0);
        surveyParamGrid.Controls.Add(
            BuildCompactParameterCell(
                "最大单架次 km",
                _routeMaxSortieKm),
            2,
            0);
        surveyParamGrid.Controls.Add(
            BuildCompactParameterCell(
                "离地高 m",
                _routeAgl),
            3,
            0);
        parameterLayout.Controls.Add(
            surveyParamGrid,
            0,
            0);

        _pathToolTip.SetToolTip(concaveRepair,
            "生成时自动检测边界造成的断线。可在连接 / 分割窗口逐线处理。");

        // Advanced controls retain the existing values and business semantics;
        // they are simply removed from the primary production surface.
        _routeInitialLine.Text = "1";
        _routeInitialLine.Width = 72;
        _routeLineIncrement.Text = "1";
        _routeLineIncrement.Width = 72;

        _routeCoordMode.DropDownStyle = ComboBoxStyle.DropDownList;
        _routeCoordMode.Items.AddRange(["自动判断", "平面坐标（高斯-克吕格）", "经纬度（WGS84）"]);
        _routeCoordMode.SelectedIndex = 0;

        _routeHeaderlessOrder.DropDownStyle = ComboBoxStyle.DropDownList;
        _routeHeaderlessOrder.Items.AddRange(["Point,Y,X", "Point,X,Y", "Y,X", "X,Y"]);
        _routeHeaderlessOrder.SelectedIndex = 0;

        _routeCentralMeridian.Text = "";

        _routePartitionStartSide.DropDownStyle = ComboBoxStyle.DropDownList;
        _routePartitionStartSide.Items.AddRange([
            "自动（共同切分边界）",
            "北侧",
            "南侧",
            "西侧",
            "东侧"
        ]);
        _routePartitionStartSide.SelectedIndex = 0;

        _routeStartDirection.DropDownStyle = ComboBoxStyle.DropDownList;
        _routeStartDirection.Items.AddRange(["西南", "西北", "东南", "东北"]);
        _routeStartDirection.SelectedIndex = 0;
        _routeStartDirection.SelectedIndexChanged += (_, _) =>
        {
            UpdateAdvancedSummary();
            _actions.ApplyCornerStart();
        };

        _routeStartPoint.DropDownStyle = ComboBoxStyle.DropDown;
        _routeStartPoint.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
        _routeStartPoint.AutoCompleteSource = AutoCompleteSource.ListItems;
        _routeStartPoint.TextChanged += (_, _) =>
            UpdateAdvancedSummary();

        var actionRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            Margin = new Padding(0, 5, 0, 0),
            Padding = Padding.Empty
        };
        actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _routeAdvancedSummary.AutoSize = false;
        _routeAdvancedSummary.AutoEllipsis = true;
        _routeAdvancedSummary.Dock = DockStyle.Fill;
        _routeAdvancedSummary.TextAlign =
            ContentAlignment.MiddleLeft;
        _routeAdvancedSummary.ForeColor =
            UiTheme.TextSecondary;
        _routeAdvancedSummary.Margin =
            new Padding(4, 7, 8, 0);
        actionRow.Controls.Add(
            _routeAdvancedSummary,
            0,
            0);

        actionRow.Controls.Add(
            FixedButton(
                "高级参数…",
                112,
                (_, _) => EditAdvancedSettings(),
                UiButtonRole.Subtle),
            1,
            0);

        parameterLayout.Controls.Add(distances, 0, 1);
        parameterLayout.Controls.Add(
            actionRow,
            0,
            2);

        parameterLayout.Controls.Add(_generateRouteButton, 0, 3);
        _routeGenerateFeedback.Visible = false;
        parameterLayout.Controls.Add(_routeGenerateFeedback, 0, 4);

        UpdateAdvancedSummary();
        var parameterGroup = UiComponents.WorkspaceSection("航线参数", parameterLayout);
        parameterGroup.Margin = new Padding(0, 0, 0, 6);
        setup.Controls.Add(parameterGroup, 1, 0);
        workflow.Controls.Add(setup, 0, 0);

        // ----- Step 4: output. KMZ remains intentionally frozen. -----
        var outputLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 5,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        outputLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outputLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outputLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outputLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outputLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 100));

        var outputRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Margin = Padding.Empty
        };
        _routeOutput.Dock = DockStyle.None;
        _routeOutput.Width = 320;
        _routeOutput.Margin = new Padding(0, 3, 6, 3);
        _routeOutput.PlaceholderText = "默认归入当前工区的 05_设计航线";
        outputRow.Controls.Add(TopLabel("输出目录"));
        outputRow.Controls.Add(_routeOutput);
        var chooseOutput = UiComponents.Button("选择目录…", (_, _) => _actions.ChooseOutput(), UiButtonRole.Neutral);
        outputRow.Controls.Add(chooseOutput);
        outputLayout.Controls.Add(outputRow, 0, 0);

        var terrainRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Margin = Padding.Empty
        };
        terrainRow.Controls.Add(TopLabel("工区地形 GeoTIFF"));
        _routeKmlUseTerrain.Text = "按地形写入 KML 高度";
        _routeKmlUseTerrain.Checked = true;
        _routeKmlUseTerrain.AutoSize = true;
        _routeKmlUseTerrain.Margin = new Padding(0, 8, 10, 3);
        terrainRow.Controls.Add(_routeKmlUseTerrain);
        _routeTerrainDem.Dock = DockStyle.None;
        _routeTerrainDem.Width = 260;
        _routeTerrainDem.Margin = new Padding(0, 3, 6, 3);
        _routeTerrainDem.PlaceholderText =
            "公共地形库瓦片集合，项目保存工区引用；可留空并取消“使用地形高程”导出无高程 KML";
        terrainRow.Controls.Add(_routeTerrainDem);
        var chooseRouteTerrain = FixedButton("导入 / 选择", 98,
            (_, _) => _actions.ChooseTerrain(null), UiButtonRole.Subtle);
        FileDropSupport.EnableSingle(
            _routeTerrainDem,
            path => _actions.ChooseTerrain(path),
            path => FileDropSupport.HasExtension(path, ".tif", ".tiff") || path.EndsWith(".terrain.json",StringComparison.OrdinalIgnoreCase));
        FileDropSupport.EnableSingle(
            chooseRouteTerrain,
            path => _actions.ChooseTerrain(path),
            path => FileDropSupport.HasExtension(path, ".tif", ".tiff") || path.EndsWith(".terrain.json",StringComparison.OrdinalIgnoreCase));
        terrainRow.Controls.Add(chooseRouteTerrain);
        terrainRow.Controls.Add(UiComponents.ActionMenu("地形库 ▾",
            ("地形下载设置", () => _actions.DownloadTerrain()),
            ("公共库设置", () => _actions.ManageTerrainLibrary()),
            ("按当前范围匹配本地瓦片", () => _actions.MatchTerrainTiles()),
            ("打包当前工区瓦片", () => _actions.PackageTerrainTiles())));
        outputLayout.Controls.Add(terrainRow, 0, 1);

        var actionFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoScroll = false,
            WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(0, 2, 0, 2),
            Margin = Padding.Empty
        };

        _exportRouteButton = UiComponents.Button("统一导出 KML + CSV", (_, _) =>
        {
            RunRouteCommand(_exportRouteButton, "正在导出…", () =>
            {
                ClearExportReceipt();
                _actions.ExportAllAndRegister();
                if (_routeReceipt.Visible && _exportRouteButton.Focused)
                {
                    _routeOutput.Select();
                    _routeContinuousHost?.ScrollControlIntoView(_routeReceipt);
                }
            });
        }, UiButtonRole.Primary, contrastingFocus: true);
        _exportRouteButton.Name = "exportAllRoutes";
        actionFlow.Controls.Add(_exportRouteButton);
        actionFlow.Controls.Add(UiComponents.ActionMenu("更多导出 ▾",
            ("导出全部架次 KML", () => _actions.ExportSubset(true, false, false)),
            ("导出当前架次 KML", () => _actions.ExportCurrentSubset(true, false, false)),
            ("导出全部架次 CSV", () => _actions.ExportSubset(false, true, false)),
            ("导出当前架次 CSV", () => _actions.ExportCurrentSubset(false, true, false))));
        actionFlow.Controls.Add(UiComponents.Button("保存航线工程", (_, _) => _actions.SaveProject()));
        var exportSection = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty
        };
        exportSection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        exportSection.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        exportSection.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        exportSection.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var exportSummary = UiComponents.HelpLabel("");
        exportSummary.Name = "routeExportScope";
        void UpdateExportSummary()
        {
            var row = _sortieRows.ElementAtOrDefault(_selectedSortieIndex);
            int count = _sortieRows.Count;
            string scope = count > 0
                ? $"整批输出 · 全部 {count} 个架次 · 每架次分别写入 KML 和 CSV"
                : _actions.DescribeExportScope();
            int over = _sortieRows.Count(item => item.IsOverLimit);
            if (over > 0) scope += $" · 其中 {over} 个超限";
            string altitude = !_routeKmlUseTerrain.Checked ? "KML 不写入高程"
                : $"离地高 {_routeAgl.Text} m · 导出时核对地形覆盖";
            string current = row is null ? "" : $" · 「更多导出」的当前架次为 {row.Name}";
            exportSummary.Text = $"{scope}\r\n{altitude}{current}";
        }
        void UpdateExportSettings(object? sender, EventArgs e)
        {
            ClearExportReceipt();
            UpdateExportSummary();
        }
        foreach (var field in new Control[] { _routeTerrainDem, _routeAgl, _routeOutput })
            field.TextChanged += UpdateExportSettings;
        _routeKmlUseTerrain.CheckedChanged += UpdateExportSettings;
        exportSection.Controls.Add(exportSummary, 0, 0);
        exportSection.Controls.Add(actionFlow, 0, 1);
        _routeExportFeedback.Visible = false;
        exportSection.Controls.Add(_routeExportFeedback, 0, 2);
        _refreshRouteExportSummary = UpdateExportSummary;
        outputLayout.Controls.Add(exportSection, 0, 2);
        UpdateExportSummary();

        var routeReceipt = new FlowLayoutPanel
        {
            Name = "routeExportReceipt", Dock = DockStyle.Fill, AutoSize = true, WrapContents = true,
            Padding = new Padding(6, 4, 6, 4), Margin = new Padding(0, 5, 0, 5), Visible = false,
            BackColor = SystemInformation.HighContrast ? SystemColors.Control : UiTheme.SuccessSoft
        };
        _routeReceiptSummary.AccessibleName = "航线导出结果";
        _routeReceiptSummary.Margin = new Padding(4, 9, 7, 3);
        _openRouteReceipt = UiComponents.Button("打开航线成果", (_, _) =>
        {
            if (Directory.Exists(_routeReceiptDirectory))
                _actions.RevealOutputDirectory(_routeReceiptDirectory);
            else
                _routeReceiptSummary.Text = "成果目录已移动或不可访问。";
        }, contrastingFocus: true);
        routeReceipt.Controls.AddRange([_routeReceiptSummary, _openRouteReceipt]);
        outputLayout.Controls.Add(routeReceipt, 0, 3);
        _routeReceipt = routeReceipt;
        outputLayout.SizeChanged += (_, _) =>
        {
            int width = Math.Max(1, outputLayout.ClientSize.Width - LogicalToDeviceUnits(20));
            exportSummary.MaximumSize = _routeExportFeedback.MaximumSize = _routeReceiptSummary.MaximumSize = new Size(width, 0);
        };
        parameterLayout.SizeChanged += (_, _) =>
        {
            _routeGenerateFeedback.MaximumSize =
                new Size(Math.Max(1, parameterLayout.ClientSize.Width - _routeGenerateFeedback.Margin.Horizontal), 0);
        };

        _routeInfo.Multiline = true;
        _routeInfo.ReadOnly = true;
        _routeInfo.ScrollBars = ScrollBars.Vertical;
        _routeInfo.WordWrap = true;
        _routeInfo.Dock = DockStyle.Fill;
        _routeInfo.Margin = new Padding(0, 2, 0, 0);
        outputLayout.Controls.Add(_routeInfo, 0, 4);
        var outputGroup = UiComponents.WorkspaceSection("航线输出", outputLayout);
        outputGroup.Margin = new Padding(0, 3, 0, 0);
        outputGroup.Visible = false;
        workflow.Controls.Add(outputGroup, 0, 2);
        _routeOutputSection = outputGroup;

        _routeSorties.CurrentCellChanged += (_, _) =>
        {
            if (!_suppressSortieSelectionChanged && _routeSorties.CurrentRow?.DataBoundItem is RouteSortieViewRow row)
                CommitSortieSelection(row.Index - 1);
        };
        _routePreview.SortieClicked += SelectSortie;
        _routePreview.Dock = DockStyle.Fill;
        _routePreview.Margin = Padding.Empty;
        _routePreview.Cursor = Cursors.Cross;
        _routePartitionOverview.Dock = DockStyle.Fill;
        _routePartitionOverview.Margin = Padding.Empty;
        _routePartitionOverview.SettingsChanged += _actions.PartitionOverviewSettingsChanged;
        _routePartitionOverview.OpenPartitionRequested += _actions.OpenPartitionFromOverview;
        _routeSubdivisionPreview.Dock = DockStyle.Fill;
        _routeSubdivisionPreview.Margin = Padding.Empty;
        _routeSubdivisionPreview.CutsChanged += cuts =>
            _actions.SubdivisionCutsChanged(cuts, _routeSubdivisionPreview.PreviewSubareaCount);
        _routePreview.SortieStateResolver =
            _actions.ResolveSortieState;
        _routePreview.EndpointClicked += endpoint =>
        {
            _routeStartPoint.Text =
                endpoint.DisplayLabel;
            _actions.EndpointClicked(
                endpoint);
        };
        if (LaunchSitePlanning.Enabled) _routePreview.MapPointClicked += (x, y) => _actions.MapPointClicked(x, y);
        _routePreview.CutLineDrawn += (start, end) =>
            _actions.CutLineDrawn(_routePreview.Tag as string ?? "", start, end);

        _routeLayoutRoot = root;
        Controls.Add(root);
    }

    private Control BuildRouteToolbar()
    {
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, RowCount = 2,
            Margin = new Padding(0, 0, 0, 6)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        header.Controls.Add(UiComponents.PageHeader("绘制航线"), 0, 0);
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = Padding.Empty,
            BackColor = SystemInformation.HighContrast ? SystemColors.Control : UiTheme.Surface,
            Padding = new Padding(4, 3, 4, 3)
        };
        var load = _loadRouteButton = UiComponents.Button("载入航线工程…", (_, _) => _actions.LoadProject(null), UiButtonRole.Subtle);
        load.Name = "loadRouteProject";
        FileDropSupport.EnableSingle(load, _actions.LoadProject, path => FileDropSupport.HasExtension(path, ".json"));
        var checks = _checkLinesButton = UiComponents.Button("检查线管理", (_, _) => CheckLinesRequested?.Invoke());
        checks.Name = "designCheckLines";
        _routeView.Items.AddRange(["输入与参数", "地图与架次", "当前架次航点", "输出设置"]);
        _routeView.SelectedIndex = 0;
        _routeView.Margin = new Padding(3, 7, 3, 0);
        _routeView.SelectedIndexChanged += (_, _) =>
        {
            if (_routeView.SelectedIndex >= 0 && _routeView.SelectedIndex != (int)_routeLayout)
                ShowLayout((RouteLayout)_routeView.SelectedIndex);
        };
        _routeSaveFromPreview = UiComponents.Button("保存航线工程", (_, _) => _actions.SaveProject());
        _routeBackFromOutput = UiComponents.Button("返回航线预览", (_, _) => ReturnToRoutePreview());
        _routeBackFromOutput.Visible = _routeSaveFromPreview.Visible = false;
        _editRouteParameters = UiComponents.Button("返回编辑参数", (_, _) => ShowLayout(RouteLayout.Inputs));
        _editRouteParameters.Name = "editRouteParameters";
        _editRouteParameters.Visible = false;
        actions.Controls.AddRange([_editRouteParameters, _routeSaveFromPreview, _routeBackFromOutput, checks, load,
            new Label { Text = "视图", AutoSize = true, Margin = new Padding(12, 10, 2, 0) }, _routeView]);
        header.Controls.Add(actions, 0, 1);
        actions.Layout += (_, _) =>
        {
            int height = actions.Controls.Cast<Control>().Where(control => control.Visible)
                .Select(control => control.Bottom + control.Margin.Bottom + actions.Padding.Bottom).DefaultIfEmpty(0).Max();
            if (height > 0 && header.RowStyles[1].Height != height)
                header.RowStyles[1].Height = height;
        };
        return header;
    }

    private Control BuildRouteEditSection(TabPage initialTab)
    {
        _routeMainSplit = new SplitContainer
        {
            Name = "FormalRoutePreviewSplit",
            AccessibleName = "航线地图和架次",
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            SplitterWidth = 8,
            Margin = Padding.Empty,
            BackColor = UiTheme.Workspace
        };

        var details = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Margin = Padding.Empty,
            Padding = new Padding(1),
            BackColor = UiTheme.Surface
        };
        details.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        details.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        details.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        var railHeader = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty
        };
        railHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        railHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        railHeader.Controls.Add(new Label
        {
            Text = "架次与航程",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = UiTheme.SectionFont,
            ForeColor = UiTheme.TextPrimary,
            Padding = new Padding(8, 0, 0, 0),
            Margin = Padding.Empty
        }, 0, 0);
        var routeTools = UiComponents.ActionMenu("工具 ▾",
            ("编辑当前架次航点", () => _actions.EditCurrentSortie()),
            ("末2条 → 下一架次", () => _actions.MoveLastTwoLines()),
            ("下一架次前2条 → 当前", () => _actions.MoveFirstTwoLines()),
            ("更换当前架次测线方向", () => _actions.ReverseCurrentSortie()),
            ("切分超长测线为执行段…", () => _actions.SplitOverlongExecutionSegment()),
            ("沿边定向", () => AlignBoundaryRequested?.Invoke()),
            ("设计工作量", () => EstimateRequested?.Invoke()),
            ("添加踏勘轨迹", () => _actions.ManageAccessPlanning()),
            ("重新生成", () => _actions.Regenerate()));
        routeTools.AccessibleName = "架次编辑与设计工具";
        routeTools.Anchor = AnchorStyles.Right;
        railHeader.Controls.Add(routeTools, 1, 0);
        details.Controls.Add(railHeader, 0, 0);
        if (_nativeRouteScreen is null)
        {
            _routeRail = new WpfRouting.RouteSortieRail();
            _routeRail.SortieSelected += SelectSortie;
            details.Controls.Add(new System.Windows.Forms.Integration.ElementHost
            {
                Name = "RouteSortieRail",
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
                Child = _routeRail
            }, 0, 1);
        }
        else
        {
            details.Controls.Add(_routeSorties, 0, 1);
        }

        var edit = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
            Padding = new Padding(4), Margin = Padding.Empty, BackColor = UiTheme.SurfaceMuted
        };
        edit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < edit.RowCount; i++)
            edit.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var selection = UiComponents.HelpLabel("");
        selection.Name = "selectedSortieSummary";
        selection.Margin = new Padding(4, 3, 4, 1);
        edit.Controls.Add(selection, 0, 0);
        var scope = UiComponents.HelpLabel("");
        scope.Name = "routePreviewExportScope";
        scope.Margin = new Padding(4, 1, 4, 3);
        edit.Controls.Add(scope, 0, 1);
        var primaryActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = Padding.Empty
        };
        var adjust = UiComponents.Button("调整架次…", (_, _) => _actions.EditCurrentSortie(),
            UiButtonRole.Primary, contrastingFocus: true);
        adjust.Name = "adjustCurrentSortie";
        adjust.AccessibleName = "调整当前架次";
        _routeOutputFromPreview = UiComponents.Button("前往导出", (_, _) =>
        {
            _routeReturnFocus = _routeOutputFromPreview;
            _routeReturnLayout = _routeLayout;
            ShowLayout(RouteLayout.Output);
            _routeOutput.Select();
        }, UiButtonRole.Primary, contrastingFocus: true);
        _routeOutputFromPreview.Name = "routeContinueToExport";
        primaryActions.Controls.AddRange([_routeOutputFromPreview, adjust]);
        edit.Controls.Add(primaryActions, 0, 2);
        details.Controls.Add(edit, 0, 2);
        void RefreshSortieCommands()
        {
            var row = _sortieRows.ElementAtOrDefault(_selectedSortieIndex);
            bool overLimit = row?.IsOverLimit == true;
            selection.Text = row is null ? "尚无已生成架次" :
                $"{row.Name} · {(row.TotalKm.HasValue ? "完整航程" : "航程")} {row.AssessedKm:0.00} km\r\n" +
                $"上限 {row.LimitKm:0.00} km · {(overLimit ? row.LimitDisplay.Replace("超限", "超出") : "限内")}";
            selection.ForeColor = SystemInformation.HighContrast ? SystemColors.ControlText :
                overLimit ? UiTheme.Danger : UiTheme.TextPrimary;
            scope.Text = _sortieRows.Count > 0 ? $"整批输出涉及全部 {_sortieRows.Count} 个架次" : _actions.DescribeExportScope();
            adjust.Visible = overLimit;
            UiComponents.SetButtonRole(_routeOutputFromPreview, overLimit ? UiButtonRole.Neutral : UiButtonRole.Primary);
            FitSortieActions();
        }
        _refreshSortieCommands = RefreshSortieCommands;
        void FitSortieActions()
        {
            int labelWidth = Math.Max(1,
                details.ClientSize.Width - details.Padding.Horizontal - edit.Padding.Horizontal - selection.Margin.Horizontal);
            selection.MaximumSize = scope.MaximumSize = new Size(labelWidth, 0);
            int actionWidth = labelWidth + selection.Margin.Horizontal;
            int actionHeight = primaryActions.GetPreferredSize(new Size(actionWidth, 0)).Height;
            int height = edit.Padding.Vertical + selection.GetPreferredSize(selection.MaximumSize).Height +
                selection.Margin.Vertical + scope.GetPreferredSize(scope.MaximumSize).Height + scope.Margin.Vertical + actionHeight;
            if (details.RowStyles[2].Height != height)
                details.RowStyles[2].Height = height;
        }
        details.SizeChanged += (_, _) => FitSortieActions();
        RefreshSortieCommands();
        var detailFrame = new WorkspaceSurface { Dock = DockStyle.Fill, Padding = new Padding(1) };
        detailFrame.Controls.Add(details);
        _routeMainSplit.Panel2.Controls.Add(detailFrame);
        void AlignPreviewHeaders()
        {
            bool sideBySide = _routeMainSplit.Orientation == Orientation.Vertical;
            bool roomToAlign = _routeMainSplit.ClientSize.Height >= LogicalToDeviceUnits(300);
            int top = sideBySide && roomToAlign ? Math.Max(0, _routePreviewTabs.DisplayRectangle.Top) : 0;
            int height = _routeMapFrame?.HeaderHeight ?? LogicalToDeviceUnits(UiTheme.ButtonHeight);
            var padding = new Padding(0, top, 0, 0);
            if (_routeMainSplit.Panel2.Padding != padding) _routeMainSplit.Panel2.Padding = padding;
            if (details.RowStyles[0].Height != height) details.RowStyles[0].Height = height;
        }

        _routePreviewTabs.Dock = DockStyle.Fill;
        _routePreviewTabs.Margin = Padding.Empty;
        _routePreviewTabs.TabPages.AddRange([_routeMapTab, _routePartitionTab, _routePointsTab]);
        SelectPreviewTab(initialTab);
        _routePreviewTabs.Selected += (_, e) =>
        {
            if (e.TabPage == _routePointsTab)
            {
                _selectedPreviewTab = _routePointsTab;
                EnsurePointTable();
                SetLayoutSelection(RouteLayout.Points);
            }
            else if (e.TabPage is { } mapTab)
            {
                EnsureMapContents(mapTab);
                _preferredMapTab = mapTab;
                _selectedPreviewTab = mapTab;
                if (_routeLayout is RouteLayout.Map or RouteLayout.Points)
                    SetLayoutSelection(RouteLayout.Map);
            }
        };
        _routeMainSplit.Panel1.Controls.Add(_routePreviewTabs);
        _routeMainSplit.SizeChanged += (_, _) => FitPreviewSplit();
        _routeMainSplit.Layout += (_, _) => AlignPreviewHeaders();
        _routePreviewTabs.Layout += (_, _) => AlignPreviewHeaders();
        return _routeMainSplit;
    }

    internal void BeginCutLineDrawing(string motherLine)
    {
        _routePreview.Tag = motherLine;
        _routePreview.BeginCutLineDrawing();
    }

    internal (double X, double Y)? WorldPoint(PointF point) =>
        _routePreview.WorldPoint(Point.Round(point));

    internal (double MinX, double MaxX, double MinY, double MaxY)? WorldBounds() =>
        _routePreview.WorldBounds();

    private void NotifyKmlDirectorySelectionChanged()
    {
        if (_routeKmlDirectorySelectorSyncing)
            return;

        int index =
            _routeKmlDirectorySelector.SelectedIndex;
        if (index < 0 ||
            index >= _routeKmlDirectoryPaths.Count)
        {
            return;
        }

        _actions.SelectKmlFromDirectory(
            _routeKmlDirectoryPaths[index]);
    }

    internal void SetKmlDirectoryPaths(
        IReadOnlyList<string> paths,
        string currentPath)
    {
        _routeKmlDirectorySelectorSyncing =
            true;
        try
        {
            string[] fullPaths = paths.Select(Path.GetFullPath).ToArray();
            if (!_routeKmlDirectoryPaths.SequenceEqual(fullPaths, StringComparer.Ordinal))
            {
                _routeKmlDirectorySelector.BeginUpdate();
                try
                {
                    _routeKmlDirectoryPaths.Clear();
                    _routeKmlDirectoryPaths.AddRange(fullPaths);
                    _routeKmlDirectorySelector.Items.Clear();
                    _routeKmlDirectorySelector.Items.AddRange(fullPaths.Select(path => Path.GetFileName(path)).ToArray());
                }
                finally
                {
                    _routeKmlDirectorySelector.EndUpdate();
                }
            }

            int selected = _routeKmlDirectoryPaths.FindIndex(
                path => path.Equals(currentPath, StringComparison.OrdinalIgnoreCase));
            if (_routeKmlDirectorySelector.SelectedIndex != selected)
                _routeKmlDirectorySelector.SelectedIndex = selected;
        }
        finally
        {
            _routeKmlDirectorySelectorSyncing =
                false;
        }
    }

    internal string GetCsvPath() =>
        GetPathValue(_routeCsv);

    internal void SetCsvPath(
        string value) =>
        SetPathValue(
            _routeCsv,
            value);

    internal string GetPlyPath() =>
        GetPathValue(_routePly);

    internal void SetPlyPath(
        string value) =>
        SetPathValue(
            _routePly,
            value);

    internal string GetKmlPath() =>
        GetPathValue(_routeKml);

    internal void SetKmlPath(
        string value) =>
        SetPathValue(
            _routeKml,
            value);

    internal void IdentifyWorkareaBoundary(string path, string area)
    {
        _identifiedWorkareaBoundary = path;
        _identifiedWorkarea = area;
        RefreshRouteSourceSummary();
    }

    internal void ShowMissingWorkareaBoundary()
    {
        _routeSourceSummary.Text = "当前工区没有可读取的边界。可拖入文件或展开“其他边界或端点文件”。";
        _pathToolTip.SetToolTip(_routeSourceSummary, _routeSourceSummary.Text);
    }

    private void RefreshRouteSourceSummary()
    {
        var (kind, path) = GetSourceChoice() switch
        {
            RouteSourceChoice.Ply => ("PLY 边界", GetPlyPath()),
            RouteSourceChoice.Kml => ("KML 边界", GetKmlPath()),
            RouteSourceChoice.Csv => ("航线端点", GetCsvPath()),
            _ => ("", "")
        };
        _routeSourceSummary.Text = string.IsNullOrWhiteSpace(path)
            ? "尚未选择输入，可读取工区边界或拖入 KML、PLY、端点 CSV。"
            : path.Equals(_identifiedWorkareaBoundary, StringComparison.OrdinalIgnoreCase)
                ? $"本次输入 · 工区 {_identifiedWorkarea} · {Path.GetFileName(path)}"
                : $"本次输入 · {kind} · {Path.GetFileName(path)}";
        _pathToolTip.SetToolTip(_routeSourceSummary, path);
        bool hasSource = path.Length > 0;
        _generateRouteButton.Enabled = hasSource;
        UiComponents.SetButtonRole(_useWorkareaBoundary, hasSource ? UiButtonRole.Neutral : UiButtonRole.Primary);
    }

    internal RouteSourceChoice GetSourceChoice()
    {
        if (_routeSourcePly.Checked)
            return RouteSourceChoice.Ply;
        if (_routeSourceKml.Checked)
            return RouteSourceChoice.Kml;
        if (_routeSourceCsv.Checked)
            return RouteSourceChoice.Csv;
        return RouteSourceChoice.None;
    }

    internal void SetSourceChoice(
        RouteSourceChoice choice)
    {
        _routeSourcePly.Checked =
            choice == RouteSourceChoice.Ply;
        _routeSourceKml.Checked =
            choice == RouteSourceChoice.Kml;
        _routeSourceCsv.Checked =
            choice == RouteSourceChoice.Csv;
    }

    internal int GetKmlSplitModeIndex() =>
        _routeKmlSplitMode.SelectedIndex;

    internal double GetKmlOverlapLengthM() =>
        _routeKmlOverlapEnabled.Checked ? Decimal.ToDouble(_routeKmlOverlapLength.Value) : 0;

    internal string GetKmlSubdivisionOutputDirectory(string baseDirectory) =>
        _routeKmlOverlapEnabled.Checked
            ? Path.TrimEndingDirectorySeparator(baseDirectory) + "_O"
            : baseDirectory;

    internal int GetKmlSplitCount() =>
        Decimal.ToInt32(
            _routeKmlSplitCount.Value);

    internal void SetKmlSplitCount(
        int value)
    {
        int min =
            Decimal.ToInt32(
                _routeKmlSplitCount.Minimum);
        int max =
            Decimal.ToInt32(
                _routeKmlSplitCount.Maximum);
        _routeKmlSplitCount.Value =
            Math.Clamp(
                value,
                min,
                max);
    }

    internal string GetLineSpacingText() =>
        _routeLineSpacing.Text;

    internal string GetLineAzimuthText() =>
        _routeLineAzimuth.Text;

    internal string GetInitialLineText() =>
        _routeInitialLine.Text;

    internal string GetLineIncrementText() =>
        _routeLineIncrement.Text;

    internal int GetCoordModeIndex() =>
        _routeCoordMode.SelectedIndex;

    internal string GetCoordModeText() =>
        _routeCoordMode.SelectedItem?.ToString()
        ?? "自动判断";

    internal void SetCoordModeIndex(
        int index)
    {
        _routeCoordMode.SelectedIndex =
            Math.Clamp(
                index,
                0,
                Math.Max(
                    0,
                    _routeCoordMode.Items.Count - 1));
        UpdateAdvancedSummary();
    }

    internal void SelectCoordModeText(
        string value)
    {
        SelectCombo(
            _routeCoordMode,
            value);
        UpdateAdvancedSummary();
    }

    internal string GetHeaderlessOrderText() =>
        _routeHeaderlessOrder.SelectedItem?.ToString()
        ?? "Point,Y,X";

    internal void SelectHeaderlessOrderText(
        string value)
    {
        SelectCombo(
            _routeHeaderlessOrder,
            value);
        UpdateAdvancedSummary();
    }

    internal string GetCentralMeridianText() =>
        _routeCentralMeridian.Text;

    internal void SetCentralMeridianText(
        string value)
    {
        _routeCentralMeridian.Text =
            value;
        UpdateAdvancedSummary();
    }

    internal string GetMaxSortieKmText() =>
        _routeMaxSortieKm.Text;

    internal void SetMaxSortieKmText(
        string value)
    {
        _routeMaxSortieKm.Text = value;
        AcceptFlightLimit();
    }

    internal int GetPartitionStartSideIndex() =>
        _routePartitionStartSide.SelectedIndex;

    internal string GetPartitionStartSideText() =>
        _routePartitionStartSide.SelectedItem?.ToString()
        ?? "自动（共同切分边界）";

    internal void SelectPartitionStartSideText(
        string value)
    {
        string normalized = value?.Trim() ?? "";
        normalized = normalized.ToLowerInvariant() switch
        {
            "" or "自动" or "automatic" => "自动（共同切分边界）",
            "north" => "北侧",
            "south" => "南侧",
            "west" => "西侧",
            "east" => "东侧",
            _ => normalized
        };
        SelectCombo(
            _routePartitionStartSide,
            normalized);
        UpdateAdvancedSummary();
    }

    internal int GetStartDirectionIndex() =>
        _routeStartDirection.SelectedIndex;

    internal string GetStartDirectionText() =>
        _routeStartDirection.SelectedItem?.ToString()
            ?? "西南";

    internal RouteTakeoffAnchorMode GetTakeoffAnchorMode() =>
        (RouteTakeoffAnchorMode)Math.Clamp(_takeoffAnchorModeIndex, 0, 3);
    internal RouteFlightDirection GetFlightDirection() =>
        (RouteFlightDirection)Math.Clamp(_flightDirectionIndex, 0, 4);
    internal string GetTakeoffAnchorRef() => _takeoffAnchorRef;
    internal void SetTakeoffAnchorSettings(RouteTakeoffAnchorMode mode, RouteFlightDirection direction, string reference)
    {
        _takeoffAnchorModeIndex = (int)mode;
        _flightDirectionIndex = (int)direction;
        _takeoffAnchorRef = reference ?? "";
    }

    internal void SelectStartDirectionText(
        string value)
    {
        SelectCombo(
            _routeStartDirection,
            value);
        UpdateAdvancedSummary();
    }

    internal string GetStartPointText() =>
        _routeStartPoint.Text.Trim();

    internal void SetStartPointText(
        string value)
    {
        _routeStartPoint.Text =
            value;
        UpdateAdvancedSummary();
    }

    internal void SetStartPointChoices(
        IReadOnlyList<string> values)
    {
        _routeStartPoint.Items.Clear();
        foreach (string value in values)
            _routeStartPoint.Items.Add(value);
    }

    internal string GetAglText() =>
        _routeAgl.Text;

    internal void SetAglText(
        string value)
    {
        _routeAgl.Text =
            value;
    }

    internal string GetSpeedText() =>
        _routeSpeed.Text;

    internal void SetSpeedText(
        string value)
    {
        _routeSpeed.Text =
            value;
    }

    internal string GetTerrainDemPath() =>
        GetPathValue(
            _routeTerrainDem);

    internal void SetTerrainDemPath(
        string value) =>
        SetPathValue(
            _routeTerrainDem,
            value);

    internal bool GetUseTerrain() =>
        _routeKmlUseTerrain.Checked;

    internal void SetUseTerrain(
        bool value)
    {
        _routeKmlUseTerrain.Checked =
            value;
    }

    internal string GetOutputPath() =>
        GetPathValue(
            _routeOutput);

    internal void SetOutputPath(
        string value) =>
        SetPathValue(
            _routeOutput,
            value);

    internal void SetInfoText(
        string value)
    {
        _routeInfo.Text =
            value;
    }

    internal int GetSelectedSortieIndex() => _selectedSortieIndex;

    private void SelectSortie(int routeIndex)
    {
        if (routeIndex < 0 || routeIndex >= _sortieRows.Count || routeIndex == _selectedSortieIndex)
            return;
        if (_routeRail is not null)
        {
            CommitSortieSelection(routeIndex);
            return;
        }
        var row = _routeSorties.Rows.Cast<DataGridViewRow>()
            .FirstOrDefault(item => item.DataBoundItem is RouteSortieViewRow model && model.Index == routeIndex + 1);
        if (row is not null)
            _routeSorties.CurrentCell = row.Cells[nameof(RouteSortieViewRow.Name)];
    }

    private void CommitSortieSelection(int routeIndex)
    {
        _selectedSortieIndex = routeIndex;
        _routeRail?.Select(routeIndex);
        _refreshRouteExportSummary?.Invoke();
        _refreshSortieCommands?.Invoke();
        _actions.SortieSelectionChanged();
    }

    internal void ShowSortieRows(IReadOnlyList<RouteSortieViewRow> rows, int selected)
    {
        _sortieRows = rows;
        _selectedSortieIndex = Math.Clamp(selected, 0, Math.Max(0, rows.Count - 1));
        if (_routeEditSection is not null) BindSortieRows(rows, _selectedSortieIndex);
        _refreshRouteExportSummary?.Invoke();
        _refreshSortieCommands?.Invoke();
    }

    private void BindSortieRows(IReadOnlyList<RouteSortieViewRow> rows, int selected)
    {
        if (_routeRail is not null)
        {
            _routeRail.SetRows(rows, selected);
            return;
        }

        _suppressSortieSelectionChanged = true;
        try
        {
            _routeSorties.DataSource =
                null;
            _routeSorties.DataSource =
                rows.ToList();
            _routeSorties.CellFormatting -= SortieCellFormatting;
            _routeSorties.CellFormatting += SortieCellFormatting;

            GridHeaders.Apply(
                _routeSorties,
                new Dictionary<string, string>
                {
                    [nameof(RouteSortieViewRow.Index)] =
                        "#",
                    [nameof(RouteSortieViewRow.Name)] =
                        "架次",
                    [nameof(RouteSortieViewRow.LineCount)] =
                        "测线数",
                    [nameof(RouteSortieViewRow.PointCount)] =
                        "航点数",
                    [nameof(RouteSortieViewRow.LengthKm)] =
                        "作业 km",
                    [nameof(RouteSortieViewRow.SiteName)] = "起降点",
                    [nameof(RouteSortieViewRow.OutboundKm)] = "去程 km",
                    [nameof(RouteSortieViewRow.ReturnKm)] = "返程 km",
                    [nameof(RouteSortieViewRow.TotalKm)] = "完整航程 km",
                    [nameof(RouteSortieViewRow.Status)] =
                        "长度状态",
                    [nameof(RouteSortieViewRow.EditState)] =
                        "修改状态"
                });

            if (_routeSorties.Columns[
                    nameof(
                        RouteSortieViewRow.LengthKm)] is
                DataGridViewColumn lengthColumn)
            {
                lengthColumn.DefaultCellStyle.Format = "F2";
                if (_routeSorties.Columns[nameof(RouteSortieViewRow.Name)] is { } sortieColumn)
                {
                    sortieColumn.DisplayIndex = 0;
                    lengthColumn.DisplayIndex = 1;
                }
            }
            foreach (var column in new[] { nameof(RouteSortieViewRow.OutboundKm), nameof(RouteSortieViewRow.ReturnKm), nameof(RouteSortieViewRow.TotalKm) })
                if (_routeSorties.Columns[column] is { } c) c.DefaultCellStyle.Format = "F3";

            if (!LaunchSitePlanning.Enabled)
                foreach (var name in new[] { nameof(RouteSortieViewRow.SiteName), nameof(RouteSortieViewRow.OutboundKm), nameof(RouteSortieViewRow.ReturnKm), nameof(RouteSortieViewRow.TotalKm) })
                    if (_routeSorties.Columns[name] is { } column) column.Visible = false;
            if (_routeSorties.Rows.Count > 0)
            {
                selected =
                    Math.Clamp(
                        selected,
                        0,
                        _routeSorties.Rows.Count - 1);
                _routeSorties.CurrentCell =
                    _routeSorties.Rows[selected]
                        .Cells[nameof(RouteSortieViewRow.Name)];
            }
        }
        finally
        {
            _suppressSortieSelectionChanged =
                false;
        }
    }

    private static void SortieCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (sender is not DataGridView grid || e.RowIndex < 0 || e.RowIndex >= grid.Rows.Count) return;
        if (grid.Rows[e.RowIndex].DataBoundItem is not RouteSortieViewRow row) return;
        if (grid.Columns[e.ColumnIndex].DataPropertyName == nameof(RouteSortieViewRow.Status))
        {
            e.Value = row.LimitDisplay;
            e.FormattingApplied = true;
        }
        if (row.IsOverLimit)
        {
            e.CellStyle.ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : UiTheme.Danger;
            e.CellStyle.SelectionForeColor = SystemInformation.HighContrast ? SystemColors.HighlightText : UiTheme.Danger;
            e.CellStyle.Font = UiTheme.BodyBoldFont;
        }
    }

    internal void ShowPointRows(
        IReadOnlyList<RoutePointViewRow> rows,
        RoutePlanResult plan,
        int selectedSortieIndex,
        string selectedSortieState)
    {
        if (_routePoints.Parent is null)
            _pendingPointRows = rows;
        else
            BindPointRows(rows);

        _routePreview.Plan = plan;
        _routePreview.SortieRows = _sortieRows;
        RefreshPreviewBoundary();
        _routePreview.SelectedSortieIndex = selectedSortieIndex;
        _routePreview.SelectedSortieState = selectedSortieState;
        _routePreview.Invalidate();
    }

    private void BindPointRows(IReadOnlyList<RoutePointViewRow> rows)
    {
        _routePoints.DataSource = null;
        _routePoints.DataSource = rows.ToList();
        GridHeaders.Apply(
            _routePoints,
            new Dictionary<string, string>
            {
                [nameof(RoutePointViewRow.Sequence)] =
                    "#",
                [nameof(RoutePointViewRow.PointId)] =
                    "Point ID",
                [nameof(RoutePointViewRow.Line)] =
                    "Line",
                [nameof(RoutePointViewRow.Side)] =
                    "Side",
                [nameof(RoutePointViewRow.X)] =
                    "X / Lon",
                [nameof(RoutePointViewRow.Y)] =
                    "Y / Lat",
                [nameof(RoutePointViewRow.SourceLabel)] =
                    "原始点名"
            });
    }

    internal void ShowExportReceipt(string directory, int fileCount, bool needsReview)
    {
        _routeReceiptDirectory = directory;
        _routeReceiptSummary.Text = $"已保存 {fileCount:N0} 个文件" + (needsReview ? " · 结果待复核" : "");
        _routeReceiptSummary.Text += $"\r\n{_actions.FormatPathForDisplay(directory)}";
        _routeReceipt.BackColor = SystemInformation.HighContrast ? SystemColors.Control :
            needsReview ? UiTheme.WarningSoft : UiTheme.SuccessSoft;
        _pathToolTip.SetToolTip(_routeReceiptSummary, directory);
        _routeReceipt.Visible = true;
        UiComponents.SetButtonRole(_exportRouteButton, UiButtonRole.Neutral);
        UiComponents.SetButtonRole(_openRouteReceipt, UiButtonRole.Primary);
        if (_routeReceipt.Visible) _routeContinuousHost?.ScrollControlIntoView(_routeReceipt);
    }

    internal void ClearExportReceipt()
    {
        if (_routeReceipt is null) return;
        _routeReceiptDirectory = "";
        _routeReceipt.Visible = false;
        UiComponents.SetButtonRole(_exportRouteButton, UiButtonRole.Primary);
    }

    private void RunRouteCommand(Button button, string progress, Action action)
    {
        if (_routeCommandRunning || button == _lastRouteCommand &&
            Environment.TickCount64 - _lastRouteCommandFinished < SystemInformation.DoubleClickTime)
            return;
        _routeCommandRunning = true;
        SetRouteCommandFeedback(button == _generateRouteButton, "");
        string caption = button.Text;
        Size minimum = button.MinimumSize;
        try
        {
            button.MinimumSize = button.Size;
            button.Text = progress;
            button.Refresh();
            action();
            if (button == _generateRouteButton && _routeLayout == RouteLayout.Map)
                _routeView.Select();
        }
        finally
        {
            button.Text = caption;
            button.MinimumSize = minimum;
            _routeCommandRunning = false;
            _lastRouteCommand = button;
            _lastRouteCommandFinished = Environment.TickCount64;
        }
    }

    internal void SetRouteCommandFeedback(bool generation, string message)
    {
        var label = generation ? _routeGenerateFeedback : _routeExportFeedback;
        label.Text = message;
        label.Visible = message.Length > 0;
    }

    private void ReturnToRoutePreview()
    {
        ShowLayout(_routeReturnLayout);
        _routeReturnFocus?.Select();
        _routeReturnFocus = null;
        _routeReturnLayout = RouteLayout.Map;
    }

    internal void ClearRoutePreview()
    {
        ClearExportReceipt();
        _previewBoundaryPlan = null;
        _routeContours.Checked = false;
        _routeMapFrame?.CloseLegend();
        ShowSortieRows([], 0);
        _routePreview.Plan = null;
        _routePreview.SortieRows = [];
        _routePreview.SetBoundary([]);
    }

    internal void ShowRoutePreviewTab() => RequestMapPreview(_routeMapTab);

    internal void InvalidateRoutePreview()
    {
        _routePreview.Invalidate();
    }

    internal void ClearSubdivisionPreview()
    {
        _routeSubdivisionPreview.ClearPreview();
        RemoveSubdivisionPreviewTab();
    }

    internal void SetSurveyTrackReferences(IEnumerable<ReferenceRoad> roads, double centralMeridian, string datum)
        => _routeSubdivisionPreview.SetSurveyTracks(roads, centralMeridian, datum);

    internal SurveyLinePlanResult? GetSubdivisionMotherPlan() =>
        _routeSubdivisionPreview.MotherPlan;

    internal SurveySubdivisionAxis GetSubdivisionAxis() =>
        _routeSubdivisionPreview.Axis;

    internal IReadOnlyList<SurveySubdivisionCutLine> GetSubdivisionCuts() =>
        _routeSubdivisionPreview.GetCuts();

    internal int GetSubdivisionPreviewSubareaCount() =>
        _routeSubdivisionPreview.PreviewSubareaCount;

    internal void SetSubdivisionPreview(
        SurveyLinePlanResult motherPlan,
        IReadOnlyList<SurveySubdivisionCutLine> cuts,
        SurveySubdivisionAxis axis,
        bool manualDrawingEnabled)
    {
        _routeSubdivisionPreview.SetOverlapLength(GetKmlOverlapLengthM());
        _routeSubdivisionPreview.SetPreview(
            motherPlan,
            cuts,
            axis,
            manualDrawingEnabled);
    }

    internal void SetSubdivisionOperationPreview(
        SurveyLinePlanResult motherPlan,
        SurveySubdivisionOperationPlan operationPlan)
    {
        _routeSubdivisionPreview.SetOverlapLength(GetKmlOverlapLengthM());
        _routeSubdivisionPreview.SetOperationPreview(motherPlan, operationPlan);
    }

    internal bool IsPartitionOverviewActive => _selectedPreviewTab == _routePartitionTab;
    internal string OverviewSelection => _routePartitionOverview.OverviewSelection;

    internal void ShowPartitionOverviewTab() => RequestMapPreview(_routePartitionTab);

    internal void SetPartitionOverviewEntries(
        IReadOnlyList<PartitionRouteOverviewEntry> entries,
        string selectedPartitionCode = "") =>
        _routePartitionOverview.SetEntries(
            entries,
            selectedPartitionCode);

    internal void UpdatePartitionOverviewEntry(
        PartitionRouteOverviewEntry entry) =>
        _routePartitionOverview.UpdateEntry(entry);

    internal void ClearPartitionOverview() =>
        _routePartitionOverview.ClearEntries();

    internal void ShowSubdivisionPreviewTab() => RequestMapPreview(_subdivisionPreviewTab);

    private void RequestMapPreview(TabPage tab)
    {
        _preferredMapTab = tab;
        _selectedPreviewTab = tab;
        if (_nativeRouteActive || IsHandleCreated && Visible)
            ShowLayout(RouteLayout.Map);
    }

    internal void RemoveSubdivisionPreviewTab()
    {
        if (_preferredMapTab == _subdivisionPreviewTab)
            _preferredMapTab = _routeMapTab;
        if (_selectedPreviewTab == _subdivisionPreviewTab)
            _selectedPreviewTab = _routeMapTab;
        if (!_routePreviewTabs.TabPages.Contains(_subdivisionPreviewTab))
            return;

        if (_routePreviewTabs.SelectedTab == _subdivisionPreviewTab)
            SelectPreviewTab(_routeMapTab);
        _routePreviewTabs.TabPages.Remove(_subdivisionPreviewTab);
    }

    internal void ResetForContextChange()
    {
        RestoreMargins(null);
        _routeReturnFocus = null;
        _routeReturnLayout = RouteLayout.Map;
        SetRouteCommandFeedback(generation: true, "");
        SetRouteCommandFeedback(generation: false, "");
        if (_routeLayout != RouteLayout.Inputs)
            ShowLayout(RouteLayout.Inputs);
        _preferredMapTab = _routeMapTab;
        _selectedPreviewTab = _routeMapTab;
        _pendingPointRows = null;
        _dismissTerrain?.Invoke();
        _routeCentralMeridian.Clear();
        ClearPathValue(_routePly);
        ClearPathValue(_routeKml);
        ClearPathValue(_routeCsv);
        SetSourceChoice(
            RouteSourceChoice.None);

        _routeKmlDirectorySelectorSyncing =
            true;
        try
        {
            _routeKmlDirectoryPaths.Clear();
            _routeKmlDirectorySelector.Items.Clear();
            _routeKmlDirectorySelector.SelectedIndex =
                -1;
        }
        finally
        {
            _routeKmlDirectorySelectorSyncing =
                false;
        }

        ClearSubdivisionPreview();
        _routePartitionOverview.ClearEntries();
        _routeSorties.DataSource =
            null;
        _routePoints.DataSource =
            null;
        ClearRoutePreview();
        _routePreview.SelectedSortieIndex =
            -1;
        _routePreview.SelectedSortieState =
            "";
        _routePreview.Invalidate();
    }

    private static Control BuildCompactParameterCell(
        string label,
        TextBox input)
    {
        var cell = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(2, 0, 4, 0),
            Padding = Padding.Empty
        };
        cell.RowStyles.Add(
            new RowStyle(SizeType.AutoSize));
        cell.RowStyles.Add(
            new RowStyle(SizeType.AutoSize));

        cell.Controls.Add(
            new Label
            {
                Text = label,
                AutoSize = true,
                ForeColor = UiTheme.TextSecondary,
                Margin = new Padding(2, 0, 2, 2)
            },
            0,
            0);

        input.Dock = DockStyle.Fill;
        input.Margin = new Padding(0, 0, 0, 0);
        cell.Controls.Add(
            input,
            0,
            1);

        return cell;
    }

    private string GetPathValue(
        TextBox box)
    {
        string visible =
            box.Text.Trim();
        if (box.Tag is string full &&
            visible.Equals(
                _actions.FormatPathForDisplay(full),
                StringComparison.Ordinal))
        {
            return full;
        }

        return visible;
    }

    private void SetPathValue(
        TextBox box,
        string value)
    {
        string full =
            value?.Trim() ?? "";
        box.Tag =
            string.IsNullOrWhiteSpace(full)
                ? null
                : full;
        box.Text =
            string.IsNullOrWhiteSpace(full)
                ? ""
                : _actions.FormatPathForDisplay(full);

        if (box.TextLength > 0)
        {
            box.SelectionStart =
                box.TextLength;
            box.SelectionLength =
                0;
            box.ScrollToCaret();
        }
    }

    private static void ClearPathValue(
        TextBox box)
    {
        box.Tag =
            null;
        box.Clear();
    }

    private void EditAdvancedSettings()
    {
        var current =
            new RouteAdvancedSettingsState(
                InitialLine:
                    _routeInitialLine.Text,
                LineIncrement:
                    _routeLineIncrement.Text,
                CoordModeIndex:
                    _routeCoordMode.SelectedIndex,
                HeaderlessOrder:
                    _routeHeaderlessOrder.SelectedItem?.ToString()
                    ?? "Point,Y,X",
                CentralMeridian:
                    _routeCentralMeridian.Text,
                PartitionStartSideIndex:
                    _routePartitionStartSide.SelectedIndex,
                StartDirectionIndex:
                    _routeStartDirection.SelectedIndex,
                TakeoffAnchorModeIndex: _takeoffAnchorModeIndex,
                FlightDirectionIndex: _flightDirectionIndex,
                TakeoffAnchorRef: _takeoffAnchorRef,
                StartPoint:
                    _routeStartPoint.Text,
                StartPointChoices:
                    _routeStartPoint.Items
                        .Cast<object>()
                        .Select(item =>
                            item?.ToString() ?? "")
                        .Where(item =>
                            !string.IsNullOrWhiteSpace(item))
                        .ToArray());

        using var dialog =
            new RouteAdvancedSettingsDialog(
                current);
        if (NativeWpf.NativeSpatialDialog.Show(dialog, FindForm()) != DialogResult.OK)
        {
            return;
        }

        RouteAdvancedSettingsState updated =
            dialog.GetSettings();

        _routeInitialLine.Text =
            updated.InitialLine;
        _routeLineIncrement.Text =
            updated.LineIncrement;
        SetCoordModeIndex(
            updated.CoordModeIndex);
        SelectHeaderlessOrderText(
            updated.HeaderlessOrder);
        SetCentralMeridianText(
            updated.CentralMeridian);

        int partitionStartSide =
            Math.Clamp(
                updated.PartitionStartSideIndex,
                0,
                Math.Max(
                    0,
                    _routePartitionStartSide.Items.Count - 1));
        _routePartitionStartSide.SelectedIndex =
            partitionStartSide;

        int startDirection =
            Math.Clamp(
                updated.StartDirectionIndex,
                0,
                Math.Max(
                    0,
                    _routeStartDirection.Items.Count - 1));
        _routeStartDirection.SelectedIndex =
            startDirection;
        _routeStartPoint.Text =
            updated.StartPoint;
        _takeoffAnchorModeIndex = Math.Clamp(updated.TakeoffAnchorModeIndex, 0, 3);
        _flightDirectionIndex = Math.Clamp(updated.FlightDirectionIndex, 0, 4);
        _takeoffAnchorRef = updated.TakeoffAnchorRef;

        UpdateAdvancedSummary();
        _actions.ApplyAdvancedSettings();
    }

    private void UpdateAdvancedSummary()
    {
        if (_routeAdvancedSummary.IsDisposed)
            return;

        _routeAdvancedSummary.Text =
            $"分区起始侧：{GetPartitionStartSideText()} · 起始方向：{GetStartDirectionText()} · 编号/坐标/中央经线";
    }

    private void SetLayoutSelection(RouteLayout layout)
    {
        _routeLayout = layout;
        _routeView.SelectedIndex = (int)layout;
        _editRouteParameters.Visible = layout != RouteLayout.Inputs;
        _loadRouteButton.Visible = layout == RouteLayout.Inputs;
        _checkLinesButton.Visible = layout is RouteLayout.Inputs or RouteLayout.Map;
        _routeSaveFromPreview.Visible = layout is RouteLayout.Map or RouteLayout.Points;
        _routeBackFromOutput.Visible = layout == RouteLayout.Output;
        UiComponents.SetButtonRole(_checkLinesButton, UiButtonRole.Neutral);
    }

    private void ShowLayout(RouteLayout layout)
    {
        SetLayoutSelection(layout);
        bool showPreview = layout is RouteLayout.Map or RouteLayout.Points;
        _routeWorkflowLayout.SuspendLayout();
        try
        {
            if (_routeSetupLayout is { } setup) setup.Visible = layout == RouteLayout.Inputs;
            _routeOutputSection.Visible = layout == RouteLayout.Output;
            if (layout == RouteLayout.Output) _refreshRouteExportSummary?.Invoke();
            if (showPreview)
            {
                TabPage tab = layout == RouteLayout.Points ? _routePointsTab : _preferredMapTab;
                if (_routeEditSection is null)
                {
                    _routeEditSection = BuildRouteEditSection(tab);
                    _routeWorkflowLayout.Controls.Add(_routeEditSection, 0, 1);
                    if (_sortieRows.Count > 0)
                        BindSortieRows(_sortieRows, _selectedSortieIndex);
                }
                else
                {
                    _routeEditSection.Visible = true;
                    SelectPreviewTab(tab);
                }

                if (tab == _routePointsTab)
                    EnsurePointTable();
            }
            else if (_routeEditSection is not null)
            {
                _routeEditSection.Visible = false;
            }
            NormalizeLayout();
        }
        finally
        {
            _routeWorkflowLayout.ResumeLayout(true);
        }

        Control? target = layout switch
        {
            RouteLayout.Inputs => _routeSetupLayout,
            RouteLayout.Output => _routeOutputSection,
            _ => _routeEditSection
        };
        if (target is not null)
            _routeContinuousHost?.ScrollControlIntoView(target);
        if (_nativeRouteActive)
            _nativeRouteScreen?.Refresh();
    }

    private void SelectPreviewTab(TabPage tab)
    {
        _selectedPreviewTab = tab;
        EnsureMapContents(tab);
        if (tab == _subdivisionPreviewTab && !_routePreviewTabs.TabPages.Contains(tab))
            _routePreviewTabs.TabPages.Insert(2, tab);
        _routePreviewTabs.SelectedTab = tab;
    }

    private void EnsureMapContents(TabPage tab)
    {
        if (tab.Controls.Count > 0)
            return;

        if (tab == _routeMapTab)
        {
            _routeMapFrame = new PreviewMapFrame("正式航线", _routePreview, _routePreview.MapLegend, _routeContours);
            _routeContours.CheckedChanged += (_, _) =>
            {
                _routeMapFrame.CloseLegend();
                var layer = _routeContours.Checked && _routePreview.Plan is { } plan ? ReadDesignTerrain?.Invoke(plan) : null;
                _routePreview.SetTerrain(layer);
                if (layer == null) _routeContours.Checked = false;
            };
            _routeTerrainDem.TextChanged += (_, _) => _routeContours.Checked = false;
            tab.Controls.Add(_routeMapFrame);
            RefreshPreviewBoundary();
            if (LaunchSitePlanning.Enabled) tab.Controls.Add(BuildSiteEditorBar());
        }
        else if (tab == _routePartitionTab)
            tab.Controls.Add(_routePartitionOverview);
        else if (tab == _subdivisionPreviewTab)
            tab.Controls.Add(new PreviewMapFrame("工区分区", _routeSubdivisionPreview, _routeSubdivisionPreview.Legend));
    }

    private void RefreshPreviewBoundary()
    {
        if (_routeMapFrame is null || _routePreview.Plan is not { } plan || ReferenceEquals(plan, _previewBoundaryPlan))
            return;
        _previewBoundaryPlan = plan;
        _routeContours.Checked = false;
        _routeMapFrame.CloseLegend();
        _routePreview.SetBoundary(plan.Margins is null ? ResolvePreviewBoundary?.Invoke(plan) ?? [] : []);
    }

    private void EnsurePointTable()
    {
        if (_routePoints.Parent is not null)
            return;
        _routePointsTab.Controls.Add(_routePoints);
        if (_pendingPointRows is { } rows)
        {
            BindPointRows(rows);
            _pendingPointRows = null;
        }
    }

    private void ApplySetupWidthProfile()
    {
        TableLayoutPanel? setup =
            _routeSetupLayout;
        if (setup is null ||
            setup.IsDisposed ||
            setup.ColumnStyles.Count < 2)
        {
            return;
        }

        float dpiScale =
            Math.Max(
                1f,
                DeviceDpi / 96f);
        double logicalWidth =
            ClientSize.Width /
            dpiScale;

        int profile = logicalWidth < 1120 ? 0 : logicalWidth < 1500 ? 1 : 2;
        if (_routeSetupWidthProfile == profile)
            return;

        bool stacked = profile == 0;
        bool rearrange = _routeSetupWidthProfile < 0 || stacked != (_routeSetupWidthProfile == 0);
        _routeSetupWidthProfile = profile;

        setup.SuspendLayout();
        try
        {
            if (rearrange)
            {
                Control[] groups = setup.Controls.Cast<Control>().ToArray();
                setup.ColumnCount = stacked ? 1 : 2;
                setup.RowCount = stacked ? 2 : 1;
                for (int i = 0; i < groups.Length; i++)
                    setup.SetCellPosition(groups[i], new TableLayoutPanelCellPosition(stacked ? 0 : i, stacked ? i : 0));
                setup.RowStyles.Clear();
                setup.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                if (stacked)
                    setup.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            }

            float inputPercent;
            if (profile == 0)
                inputPercent = 60f;
            else if (profile == 1)
                inputPercent = 55f;
            else
                inputPercent = 50f;

            setup.ColumnStyles[0].SizeType = SizeType.Percent;
            setup.ColumnStyles[0].Width = stacked ? 100 : inputPercent;
            setup.ColumnStyles[1].SizeType = SizeType.Percent;
            setup.ColumnStyles[1].Width = stacked ? 0 : 100f - inputPercent;
        }
        finally
        {
            setup.ResumeLayout(true);
        }
    }

    internal void NormalizeLayout()
    {
        ApplySetupWidthProfile();

        // Let the map use larger screens instead of keeping a fixed-height
        // editing strip. The continuous workflow remains scrollable on laptops.
        if (_routeContinuousHost is { } host)
        {
            bool preview = _routeLayout is RouteLayout.Map or RouteLayout.Points;
            host.AutoScroll = !preview || host.ClientSize.Width < LogicalToDeviceUnits(470);
            float height = preview
                ? Math.Max(LogicalToDeviceUnits(205), host.ClientSize.Height - host.Padding.Vertical)
                : 0;
            if (Math.Abs(_routeWorkflowLayout.RowStyles[1].Height - height) > 1f)
                _routeWorkflowLayout.RowStyles[1].Height = height;
        }

        FitPreviewSplit();
    }

    private void FitPreviewSplit()
    {
        if (_routeMainSplit is not { IsDisposed: false } splitter) return;
        int width = splitter.ClientSize.Width;
        int height = splitter.ClientSize.Height;
        if (width < 2 || height < 2) return;

        bool stacked = width < LogicalToDeviceUnits(470);
        var orientation = stacked ? Orientation.Horizontal : Orientation.Vertical;
        if (splitter.Orientation != orientation) splitter.Orientation = orientation;
        int axis = (stacked ? height : width) - splitter.SplitterWidth;
        int min = splitter.Panel1MinSize;
        int max = axis - splitter.Panel2MinSize;
        if (max < min) return;

        int details = stacked
            ? (int)Math.Round(axis * .35)
            : Math.Clamp((int)Math.Round(axis * .35), LogicalToDeviceUnits(212), LogicalToDeviceUnits(294));
        int desired = Math.Clamp(axis - details, min, max);
        if (splitter.SplitterDistance != desired) splitter.SplitterDistance = desired;
    }

    private static void SelectCombo(
        ComboBox box,
        string value)
    {
        int index =
            box.Items.IndexOf(
                value);
        if (index >= 0)
        {
            box.SelectedIndex =
                index;
        }
    }
}
