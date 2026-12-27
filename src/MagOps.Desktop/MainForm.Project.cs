using MagOps.Core;
using MagOps.Core.Domain;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    private Button? _projectContinueButton;
    private Action? _projectContinue;

    private void SetProjectNextAction(string detail, string? label = null, Action? action = null)
    {
        _projectContinue = action;
        if (_projectContinueButton is not null)
        {
            _projectContinueButton.Text = label ?? "";
            _projectContinueButton.Visible = action is not null;
        }
        _projectNextActionValue.Text = detail;
        _toolTip.SetToolTip(_projectNextActionValue, detail);
    }

    private void BuildProjectTab()
    {
        var page = new TabPage("项目看板")
        {
            Padding = Padding.Empty,
            BackColor = UiTheme.Workspace
        };

        _projectDashboardSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            FixedPanel = FixedPanel.Panel2,
            IsSplitterFixed = true,
            TabStop = false,
            SplitterWidth = 3,
            // Do not set large Panel*MinSize values before Dock layout has assigned
            // a real client size. WinForms can otherwise throw during construction.
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = UiTheme.Border
        };

        var managementRoot = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 560,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = new Padding(10, 10, 10, 5),
            BackColor = UiTheme.Workspace
        };
        managementRoot.RowStyles.Add(new RowStyle(SizeType.Absolute, 252));
        managementRoot.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var overview = UiComponents.Card(new Padding(14, 12, 14, 12));
        overview.Margin = new Padding(0, 0, 0, 8);
        var overviewLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = UiTheme.Surface
        };
        overviewLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
        overviewLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        overviewLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        overviewLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = UiTheme.Surface
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var identity = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = UiTheme.Surface
        };
        identity.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        identity.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _projectNameValue.Dock = DockStyle.Fill;
        _projectNameValue.AutoSize = false;
        _projectNameValue.AutoEllipsis = true;
        _projectNameValue.TextAlign = ContentAlignment.MiddleLeft;
        _projectNameValue.Font = UiTheme.TitleFont;
        _projectNameValue.ForeColor = UiTheme.TextPrimary;
        _projectNameValue.Margin = Padding.Empty;
        identity.Controls.Add(_projectNameValue, 0, 0);

        _projectRootValue.Dock = DockStyle.Fill;
        _projectRootValue.AutoSize = false;
        _projectRootValue.AutoEllipsis = true;
        _projectRootValue.TextAlign = ContentAlignment.MiddleLeft;
        _projectRootValue.ForeColor = UiTheme.TextSecondary;
        _projectRootValue.Margin = Padding.Empty;
        identity.Controls.Add(_projectRootValue, 0, 1);
        header.Controls.Add(identity, 0, 0);

        var context = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 3,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = UiTheme.Surface
        };
        context.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        context.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++)
            context.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / 3));


        static Label MetaCaption(string text) => new()
        {
            Text = text,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Font = UiTheme.CaptionFont,
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = UiTheme.TextSecondary,
            Margin = new Padding(0, 0, 8, 0)
        };
        static void PrepareMetaValue(Label label)
        {
            label.Dock = DockStyle.Fill;
            label.AutoSize = false;
            label.AutoEllipsis = true;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.Margin = Padding.Empty;
        }

        PrepareMetaValue(_projectStatusValue);
        PrepareMetaValue(_projectCurrentWorkareaValue);
        PrepareMetaValue(_projectCentralMeridianValue);
        _projectNameValue.Text = "打开项目开始作业";
        _projectStatusValue.Text = "未载入";
        UiComponents.ApplyStatusBadge(_projectStatusValue, "PENDING");
        _projectCurrentWorkareaValue.Text = "未选择";
        _projectCentralMeridianValue.Text = "未记录";
        context.Controls.Add(MetaCaption("状态"), 0, 0);
        context.Controls.Add(_projectStatusValue, 1, 0);
        context.Controls.Add(MetaCaption("当前工区"), 0, 1);
        context.Controls.Add(_projectCurrentWorkareaValue, 1, 1);
        context.Controls.Add(MetaCaption("中央子午线"), 0, 2);
        context.Controls.Add(_projectCentralMeridianValue, 1, 2);
        header.Controls.Add(context, 1, 0);
        overviewLayout.Controls.Add(header, 0, 0);

        var stats = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            Margin = new Padding(0, 6, 0, 6),
            Padding = Padding.Empty,
            BackColor = UiTheme.Surface
        };
        for (int i = 0; i < 4; i++)
            stats.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        stats.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        stats.Controls.Add(UiComponents.StatTile("工区", _projectWorkareaCountValue), 0, 0);
        stats.Controls.Add(UiComponents.StatTile("未完成任务", _projectOpenTaskCountValue), 1, 0);
        stats.Controls.Add(UiComponents.StatTile("资料", _projectArtifactCountValue), 2, 0);
        stats.Controls.Add(UiComponents.StatTile("未解决问题", _projectIssueCountValue), 3, 0);
        _projectWorkareaCountValue.Text = "0";
        _projectOpenTaskCountValue.Text = "0";
        _projectArtifactCountValue.Text = "0";
        _projectIssueCountValue.Text = "0";
        for (int i = 0; i < stats.Controls.Count; i++)
        {
            Control tile = stats.Controls[i];
            tile.Margin = i == 0
                ? new Padding(0, 0, 5, 0)
                : i == stats.Controls.Count - 1
                    ? new Padding(5, 0, 0, 0)
                    : new Padding(5, 0, 5, 0);
        }
        overviewLayout.Controls.Add(stats, 0, 1);

        var gateRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = UiTheme.Surface
        };
        gateRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        gateRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        gateRow.Controls.Add(new Label
        {
            Text = "作业门禁",
            Anchor = AnchorStyles.Left | AnchorStyles.Top,
            AutoSize = true,
            Font = UiTheme.SectionFont,
            ForeColor = UiTheme.TextPrimary,
            Margin = new Padding(0, 2, 12, 0)
        }, 0, 0);

        _projectGatePanel.Dock = DockStyle.Fill;
        _projectGatePanel.WrapContents = true;
        _projectGatePanel.AutoScroll = false;
        _projectGatePanel.FlowDirection = FlowDirection.LeftToRight;
        _projectGatePanel.Margin = Padding.Empty;
        _projectGatePanel.Padding = new Padding(0, 2, 0, 0);
        _projectGatePanel.BackColor = UiTheme.Surface;
        foreach (string gate in AppConstants.GateNames)
        {
            var chip = new Label
            {
                AutoSize = true,
                BorderStyle = BorderStyle.None,
                Padding = new Padding(7, 3, 7, 3),
                Margin = new Padding(0, 1, 5, 1),
                Text = $"{UiText.Display(gate)} · 待确认",
                Font = UiTheme.CaptionFont,
                Cursor = Cursors.Hand,
                Tag = gate
            };
            chip.Click += (_, _) => RunUi(
                "查看门禁详情",
                () => ShowGateDetail((string)chip.Tag!));
            _projectGateLabels[gate] = chip;
            _projectGatePanel.Controls.Add(chip);
        }
        gateRow.Controls.Add(_projectGatePanel, 1, 0);
        overviewLayout.Controls.Add(gateRow, 0, 3);

        var next = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.AccentSoft,
            Padding = new Padding(10, 4, 10, 4),
            Margin = new Padding(0, 5, 0, 0)
        };
        var nextLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = UiTheme.AccentSoft
        };
        nextLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        nextLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        nextLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var nextTitle = new Label
        {
            Text = "下一步",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font(Font, FontStyle.Bold),
            ForeColor = UiTheme.Accent,
            AutoSize = true,
            Margin = new Padding(0, 0, 8, 0)
        };
        nextLayout.Controls.Add(nextTitle, 0, 0);
        _projectNextActionValue.Text = "可打开已有项目，或从「项目与工区」新建。";
        _projectNextActionValue.Dock = DockStyle.Fill;
        _projectNextActionValue.AutoSize = false;
        _projectNextActionValue.AutoEllipsis = true;
        _projectNextActionValue.TextAlign = ContentAlignment.MiddleLeft;
        _projectNextActionValue.ForeColor = UiTheme.TextPrimary;
        _projectNextActionValue.Margin = Padding.Empty;
        nextLayout.Controls.Add(_projectNextActionValue, 1, 0);
        _projectContinueButton = Button("继续作业", (_, _) => _projectContinue?.Invoke(), UiButtonRole.Primary);
        _projectContinueButton.Visible = false;
        nextLayout.Controls.Add(_projectContinueButton, 2, 0);
        var startProject = Button("新建项目…", (_, _) => RunUi("新建项目", CreateNewProject));
        var startActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty
        };
        startActions.Controls.Add(startProject);
        next.Controls.Add(nextLayout);
        next.Controls.Add(startActions);
        overviewLayout.Controls.Add(next, 0, 2);

        // Retain the legacy summary label as a backing/diagnostic value for code
        // compatibility, but the dashboard now presents the same data as cards.
        _projectStatsValue.Visible = false;
        overview.Controls.Add(overviewLayout);
        managementRoot.Controls.Add(overview, 0, 0);

        _projectDataSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            SplitterWidth = 6,
            // SplitterDistance is normalized after the control has real bounds.
            Margin = Padding.Empty,
            BackColor = UiTheme.Border
        };

        var workareaGroup = new GroupBox
        {
            Text = "工区",
            Dock = DockStyle.Fill,
            Padding = new Padding(8),
            Margin = new Padding(0, 0, 3, 0)
        };
        var workareaLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        workareaLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        workareaLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var projectButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            AutoScroll = false,
            Margin = Padding.Empty
        };
        projectButtons.Controls.Add(Button(
            "工区状态",
            (_, _) => RunUi("修改工区状态", ChangeWorkareaStatus)));
        var managementMenu = new ContextMenuStrip();
        managementMenu.Items.Add("同步工区", null, (_, _) => RunUi("同步工区", () =>
        {
            _workspace.SyncWorkareas(Root);
            _artifactPreparedRoot = "";
            RefreshProject();
            RefreshArtifacts();
            RefreshWorkareaContextSelectors();
        }));
        managementMenu.Items.Add("项目状态", null, (_, _) =>
            RunUi("修改项目状态", ChangeProjectStatus));
        managementMenu.Items.Add("门禁状态", null, (_, _) =>
            RunUi("修改门禁", ChangeGate));
        _projectTimeZoneItem.Click += (_, _) => RunUi("项目时区", EditProjectTimeZone);
        managementMenu.Items.Add(_projectTimeZoneItem);
        managementMenu.Items.Add(new ToolStripSeparator());
        managementMenu.Items.Add("数据校验", null, (_, _) =>
            RunUi("管理数据校验", ValidateManagementData));
        managementMenu.Items.Add("检查目录引用…", null, (_, _) =>
            RunUi("检查目录引用", CheckProjectReferences));
        managementMenu.Items.Add("创建快照", null, (_, _) =>
            RunUi("创建管理快照", CreateManagementSnapshot));
        var configurationMenu = new ToolStripMenuItem("程序配置");
        configurationMenu.DropDownItems.Add("更新 IGRF 系数…", null, (_, _) =>
            RunUi("更新 IGRF 系数", UpdateIgrfConfiguration));
        configurationMenu.DropDownItems.Add("恢复内置 IGRF", null, (_, _) =>
            RunUi("恢复内置 IGRF", RestoreEmbeddedIgrfConfiguration));
        configurationMenu.DropDownItems.Add("目录布局规则…", null, (_, _) =>
            RunUi("打开目录布局规则", OpenFolderLayoutConfiguration));
        managementMenu.Items.Add(configurationMenu);
        var managementButton = Button("项目管理 ▾", (_, _) => { }, UiButtonRole.Subtle);
        managementButton.ContextMenuStrip = managementMenu;
        managementButton.Disposed += (_, _) => managementMenu.Dispose();
        managementButton.Click += (_, _) =>
            managementMenu.Show(managementButton, new Point(0, managementButton.Height));
        projectButtons.Controls.Add(managementButton);
        workareaLayout.Controls.Add(projectButtons, 0, 0);

        GridFactory.SetEmptyText(
            _workareaGrid,
            "尚无已登记工区。可在顶部“项目与工区”菜单新建。");
        _workareaGrid.CellFormatting += (_, e) =>
        {
            if (e.ColumnIndex < 0 || _workareaGrid.Columns[e.ColumnIndex].DataPropertyName != nameof(WorkareaRecord.Meridian)) return;
            e.Value = e.Value is WorkareaMeridian meridian ? $"{meridian.Value:0.########}°" : "未确认";
            e.CellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            e.FormattingApplied = true;
        };
        _workareaGrid.DoubleClick += (_, _) => RunUi("修改工区状态", ChangeWorkareaStatus);
        workareaLayout.Controls.Add(_workareaGrid, 0, 1);
        workareaGroup.Controls.Add(workareaLayout);
        _projectDataSplit.Panel1.Controls.Add(workareaGroup);

        var taskGroup = new GroupBox
        {
            Text = "任务",
            Dock = DockStyle.Fill,
            Padding = new Padding(8),
            Margin = new Padding(3, 0, 0, 0)
        };
        var taskLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        taskLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        taskLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var taskButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            AutoScroll = false,
            Margin = Padding.Empty
        };
        taskButtons.Controls.Add(Button(
            "新增任务",
            (_, _) => RunUi("新增任务", AddTask),
            UiButtonRole.Neutral));
        var editTask = Button("编辑任务", (_, _) => RunUi("编辑任务", EditTask));
        void UpdateTaskActions() => editTask.Visible = _taskGrid.CurrentRow?.DataBoundItem is not null;
        _taskGrid.SelectionChanged += (_, _) => UpdateTaskActions();
        _taskGrid.DataBindingComplete += (_, _) => UpdateTaskActions();
        UpdateTaskActions();
        taskButtons.Controls.Add(editTask);
        managementMenu.Items.Add("查看任务锁", null, (_, _) => RunUi("查看任务锁", ShowTaskLock));
        taskLayout.Controls.Add(taskButtons, 0, 0);

        GridFactory.SetEmptyText(
            _taskGrid,
            "暂无任务。可点击“新增任务”建立项目工作项。");
        _taskGrid.DoubleClick += (_, _) => RunUi("编辑任务", EditTask);
        taskLayout.Controls.Add(_taskGrid, 0, 1);
        taskGroup.Controls.Add(taskLayout);
        _projectDataSplit.Panel2.Controls.Add(taskGroup);

        managementRoot.Controls.Add(_projectDataSplit, 0, 1);
        _projectDashboardSplit.Panel1.AutoScroll = true;
        void FitProjectOverview()
        {
            bool loaded = _projectWorkareaContext.Current.HasProject;
            int gateWidth = _projectGatePanel.ClientSize.Width;
            int gateHeight = loaded && gateWidth > 0
                ? _projectGatePanel.GetPreferredSize(new Size(gateWidth, 0)).Height : 0;
            if (overviewLayout.RowStyles[3].Height != gateHeight)
                overviewLayout.RowStyles[3].Height = gateHeight;
            int height = (int)Math.Ceiling(overviewLayout.RowStyles.Cast<RowStyle>().Sum(style => style.Height)) +
                         overview.Padding.Vertical + overview.Margin.Vertical + 2;
            if (managementRoot.RowStyles[0].Height != height)
                managementRoot.RowStyles[0].Height = height;
            int minimum = height + LogicalToDeviceUnits(210) + managementRoot.Padding.Vertical;
            int contentHeight = Math.Max(minimum, _projectDashboardSplit.Panel1.ClientSize.Height);
            if (managementRoot.Height != contentHeight)
                managementRoot.Height = contentHeight;
        }
        _projectGatePanel.Layout += (_, _) => FitProjectOverview();
        _projectDashboardSplit.Panel1.SizeChanged += (_, _) => FitProjectOverview();
        _projectDashboardSplit.Panel1.Controls.Add(managementRoot);

        void RefreshOverview()
        {
            bool loaded = _projectWorkareaContext.Current.HasProject;
            header.Visible = stats.Visible = gateRow.Visible = _projectDataSplit.Visible = loaded;
            _projectDashboardSplit.Panel2Collapsed = !loaded;
            overviewLayout.RowStyles[0].Height = loaded ? LogicalToDeviceUnits(52) : 0;
            overviewLayout.RowStyles[1].Height = loaded ? LogicalToDeviceUnits(40) : 0;
            bool showNext = _projectNextActionValue.Text.Length > 0;
            startActions.Visible = !loaded;
            nextLayout.Visible = loaded && showNext;
            next.Visible = !loaded || showNext;
            overviewLayout.RowStyles[2].Height = !loaded || showNext ? LogicalToDeviceUnits(49) : 0;
            FitProjectOverview();
        }
        _projectWorkareaContext.Changed += (_, _) => RefreshOverview();
        _projectNextActionValue.TextChanged += (_, _) => RefreshOverview();
        RefreshOverview();

        var artifactsGroup = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Surface,
            Padding = new Padding(12, 3, 8, 3)
        };
        var artifactsSummary = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        artifactsSummary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        artifactsSummary.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        artifactsSummary.Controls.Add(new Label
        {
            Text = "原始资料",
            Dock = DockStyle.Fill,
            AutoSize = false,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = UiTheme.TextSecondary,
            Margin = new Padding(0, 0, 12, 0)
        }, 0, 0);
        artifactsSummary.Controls.Add(
            UiComponents.Button(
                "打开资料与归档",
                (_, _) => NavigateFeature(FeatureIds.ArtifactWorkspace),
                UiButtonRole.Neutral),
            1,
            0);
        artifactsGroup.Controls.Add(artifactsSummary);
        _projectDashboardSplit.Panel2.Controls.Add(artifactsGroup);
        void FitArchiveBar()
        {
            var split = _projectDashboardSplit;
            if (split.Panel2Collapsed) return;
            int available = split.ClientSize.Height - split.SplitterWidth;
            int footer = LogicalToDeviceUnits(42);
            if (available >= split.Panel1MinSize + footer &&
                split.SplitterDistance != available - footer)
                split.SplitterDistance = available - footer;
        }
        _projectDashboardSplit.SizeChanged += (_, _) => FitArchiveBar();
        _projectDashboardSplit.DpiChangedAfterParent += (_, _) => FitArchiveBar();

        var overviewPage = new TabPage("概览") { BackColor = UiTheme.Workspace };
        overviewPage.Controls.Add(_projectDashboardSplit);
        _projectWorkspaceTabs.TabPages.Add(overviewPage);
        _projectWorkspaceTabs.TabPages.Add(BuildDirectoryManagementPage());
        _projectWorkspaceTabs.Dock = DockStyle.Fill;
        _projectWorkspaceTabs.SelectedIndexChanged += (_, _) =>
        {
            if (_projectWorkspaceTabs.SelectedIndex == 1) RunUi("读取目录管理", RefreshDirectoryManagement);
        };
        page.Controls.Add(_projectWorkspaceTabs);
        RegisterFeaturePage(FeatureIds.ProjectDashboard, page);
        _projectWorkareaContext.Changed += (_, _) => FitArchiveBar();
    }

    private void NormalizeProjectDataSplit(int workareaCount, int taskCount)
    {
        if (_projectDataSplit is null || _projectDataSplit.IsDisposed)
            return;

        int available = _projectDataSplit.ClientSize.Width - _projectDataSplit.SplitterWidth;
        if (available < 700)
            return;

        double ratio;
        if (taskCount == 0)
            ratio = 0.70;
        else if (workareaCount == 0 && taskCount <= 3)
            ratio = 0.42;
        else if (workareaCount > taskCount * 2)
            ratio = 0.52;
        else if (taskCount > workareaCount * 2)
            ratio = 0.40;
        else
            ratio = 0.46;

        int min1 = Math.Min(_projectDataSplit.Panel1MinSize, available / 3);
        int min2 = Math.Min(_projectDataSplit.Panel2MinSize, available / 3);
        int desired = Math.Clamp(
            (int)Math.Round(available * ratio),
            Math.Max(260, min1),
            Math.Max(261, available - Math.Max(280, min2)));
        if (desired > 0 && desired < available)
            _projectDataSplit.SplitterDistance = desired;
    }

    private void ResetProjectDisplayForContextChange()
    {
        _projectNameValue.Text = "当前项目尚未读取";
        _projectRootValue.Text = Root;
        _toolTip.SetToolTip(_projectRootValue, Root);
        _projectStatusValue.Text = "待初始化 / 刷新";
        UiComponents.ApplyStatusBadge(_projectStatusValue, "PENDING");
        _projectCentralMeridianValue.Text = "未读取";
        _toolTip.SetToolTip(_projectCentralMeridianValue, "请选择已初始化项目后刷新空间基准。");
        _projectCurrentWorkareaValue.Text = "未选择";
        _toolTip.SetToolTip(_projectCurrentWorkareaValue, "尚未选择当前工区。");
        foreach (Label label in new[] { _projectWorkareaCountValue, _projectOpenTaskCountValue, _projectArtifactCountValue, _projectIssueCountValue })
        {
            label.Text = "—";
            label.ForeColor = UiTheme.TextSecondary;
        }
        _projectStatsValue.Text = "尚无当前项目统计。";
        SetProjectNextAction("选择一个项目，再选择要继续作业的工区。");
        foreach ((string gate, Label label) in _projectGateLabels)
        {
            label.Text = $"{UiText.Display(gate)} · 未读取";
            UiComponents.ApplyStatusBadge(label, "PENDING");
            _toolTip.SetToolTip(label, "尚未读取当前项目门禁。");
        }
        foreach (DataGridView grid in new[] { _workareaGrid, _taskGrid, _equipmentGrid, _flightGrid, _baseGrid, _dailyGrid, _issueGrid })
            grid.DataSource = null;
        _projectTimeZone = ProjectTime.Beijing;
        _projectTimeZoneItem.Text = "项目时区…";
    }

    private void RefreshProject()
    {
        if (!HasArtifactRegistryWorker(Root))
        {
            IndependentArtifactTransaction.Recover(Root, _store);
            _artifacts.RefreshFreshnessStatus(Root);
        }
        RefreshProjectSummary();
    }

    private void SuggestWorkareaAction(WorkareaRecord workarea, IReadOnlyList<ArtifactRecord> artifacts)
    {
        var registered = artifacts.Where(row =>
            string.Equals(row.WorkareaRef, workarea.WorkareaId, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(row.FreshnessStatus, "STALE", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(row.ChangeStatus, "MISSING", StringComparison.OrdinalIgnoreCase));
        bool HasStage(string operation) => registered.Any(row =>
            row.ProcessingStage.Equals(operation, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(Path.Combine(Root, row.Path)));

        if (registered.Any(row => row.Role.Equals("processing", StringComparison.OrdinalIgnoreCase) &&
            row.Name.Contains("处理用", StringComparison.Ordinal) &&
            (row.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ||
             row.Name.EndsWith(".csv.gz", StringComparison.OrdinalIgnoreCase)) &&
            File.Exists(Path.Combine(Root, row.Path))))
            SetProjectNextAction("当前工区已有处理用 CSV，可核对来源后成图。", "进入 Oasis 成图", () => NavigateFeature(FeatureIds.OasisProcessing));
        else if (HasStage("route_export"))
            SetProjectNextAction("当前工区已有航线导出，可导入或核对实飞数据。", "进入外业管理", () => NavigateFeature(FeatureIds.FieldOperations));
        else if (workarea.Boundary is { } boundary && File.Exists(Path.Combine(Root, boundary.RelativePath)))
            SetProjectNextAction($"工区边界已登记 · {Path.GetFileName(boundary.RelativePath)}", "进入航线设计", () => NavigateFeature(FeatureIds.RouteDesign));
        else
            SetProjectNextAction("可在坐标与空间查看已有边界或导入拐点。", "核对工区边界", () => NavigateFeature(FeatureIds.Coordinates));
    }

    private void RefreshProjectSummary()
    {
        EnsureRememberedWorkareaContextLoaded();
        var ws =
            _workspace.ReadWorkareaSpatialContext(Root, CurrentWorkareaRelativePath);
        var workareas = _workspace.GetWorkareas(Root);
        var tasks = _workspace.GetTasks(Root);
        var artifacts = _artifacts.List(Root);
        var equipment = _fieldwork.ListEquipment(Root);
        var flights = _fieldwork.ListFlights(Root);
        var issues = _fieldwork.ListIssues(Root);

        _projectNameValue.Text = ws.DisplayName;
        _projectTimeZone = WorkspaceService.ResolveProjectTimeZone(ws);
        _projectTimeZoneItem.Text = "项目时区 · " + ProjectTime.Label(_projectTimeZone) + "…";
        _projectStatusValue.Text = UiText.Display(ws.Status);
        UiComponents.ApplyStatusBadge(_projectStatusValue, ws.Status);
        _projectRootValue.Text = Root;
        _toolTip.SetToolTip(_projectRootValue, Root);

        _projectCentralMeridianValue.Text = ws.CentralMeridian.HasValue
            ? $"{ws.CentralMeridian.Value:0.########}°E"
            : "未记录";
        RefreshGlobalSpatialReference(ws);
        _toolTip.SetToolTip(
            _projectCentralMeridianValue,
            ws.CentralMeridian.HasValue
                ? $"工区中央子午线：{ws.CentralMeridian.Value:0.########}°E" +
                  (string.IsNullOrWhiteSpace(ws.CentralMeridianSource)
                      ? ""
                      : $"\r\n来源：{ws.CentralMeridianSource}") +
                  (string.IsNullOrWhiteSpace(ws.CentralMeridianConfirmedAt)
                      ? ""
                      : $"\r\n确认时间：{ws.CentralMeridianConfirmedAt}")
                : WorkspaceService.IsLegacyCoordinateDerivedCentralMeridianSource(
                        ws.CentralMeridianSource) ||
                    ws.CentralMeridianSource.StartsWith(
                        "LEGACY_COORDINATE_DERIVED_INVALIDATED",
                        StringComparison.OrdinalIgnoreCase)
                    ? "历史 Coordinate/Oasis PLY 派生中央子午线已失效。请通过坐标首次转换、航线反算确认或顶部设置确认工区空间基准。"
                    : "尚未确认工区中央子午线。首次坐标转换可确认工区值，也可通过航线反算或顶部设置确认；坐标登记和导出不修改工区空间基准。");

        WorkareaRecord? currentWorkarea = workareas.FirstOrDefault(x =>
            x.Path.Equals(CurrentWorkareaRelativePath, StringComparison.OrdinalIgnoreCase));
        _projectCurrentWorkareaValue.Text = currentWorkarea?.DisplayName
            ?? (string.IsNullOrWhiteSpace(CurrentWorkareaRelativePath)
                ? "未选择"
                : Path.GetFileName(CurrentWorkareaRelativePath.TrimEnd('/', '\\')));
        _toolTip.SetToolTip(
            _projectCurrentWorkareaValue,
            string.IsNullOrWhiteSpace(CurrentWorkareaRelativePath)
                ? "尚未选择当前工区。"
                : CurrentWorkareaRelativePath);

        int openTasks = tasks.Count(x => !x.Status.Equals("DONE", StringComparison.OrdinalIgnoreCase));
        int openIssues = issues.Count(x => !x.Status.Equals("RESOLVED", StringComparison.OrdinalIgnoreCase));
        _projectWorkareaCountValue.Text = workareas.Count.ToString();
        _projectOpenTaskCountValue.Text = openTasks.ToString();
        _projectArtifactCountValue.Text = artifacts.Count.ToString();
        _projectIssueCountValue.Text = openIssues.ToString();
        _projectIssueCountValue.ForeColor = openIssues > 0
            ? UiTheme.Warning
            : UiTheme.Success;
        _projectOpenTaskCountValue.ForeColor = openTasks > 0
            ? UiTheme.TextPrimary
            : UiTheme.Success;

        _projectStatsValue.Text =
            $"工区 {workareas.Count}　|　任务 {openTasks}/{tasks.Count} 未完成　|　" +
            $"资料 {artifacts.Count}　|　设备 {equipment.Count}　|　" +
            $"飞行架次 {flights.Count}　|　未解决问题 {openIssues}";

        string? attentionGate = AppConstants.GateNames.FirstOrDefault(gate =>
        {
            string gateStatus = ws.Gates.TryGetValue(gate, out string? value)
                ? value
                : "PENDING";
            return gateStatus.Equals("BLOCKED", StringComparison.OrdinalIgnoreCase) ||
                   gateStatus.Equals("REVIEW_REQUIRED", StringComparison.OrdinalIgnoreCase);
        });
        TaskRecord? nextTask = tasks.FirstOrDefault(x =>
            !x.Status.Equals("DONE", StringComparison.OrdinalIgnoreCase));
        if (openIssues > 0)
            SetProjectNextAction($"项目有 {openIssues} 个现场问题待处理。", "查看外业记录", () => NavigateFeature(FeatureIds.FieldOperations));
        else if (attentionGate is not null)
            SetProjectNextAction($"请核对“{UiText.Display(attentionGate)}”作业确认项。");
        else if (nextTask is not null)
            SetProjectNextAction($"继续任务：{nextTask.Title}。可在下方任务列表查看。");
        else if (currentWorkarea is null)
        {
            if (workareas.Count == 0)
                SetProjectNextAction("先登记工区，再导入边界。", "新建工区…", () => RunUi("新建工区", CreateNewWorkarea));
            else
                SetProjectNextAction("在顶栏选择要继续作业的工区。", "选择工区", () => _headerWorkareaSelector.Focus());
        }
        else
            SuggestWorkareaAction(currentWorkarea, artifacts);

        foreach (string gate in AppConstants.GateNames)
        {
            string status = ws.Gates.TryGetValue(gate, out string? value)
                ? value
                : "PENDING";
            if (_projectGateLabels.TryGetValue(gate, out Label? label))
            {
                label.Text = $"{UiText.Display(gate)} · {UiText.Display(status)}";
                UiComponents.ApplyStatusBadge(label, status);
                if (status.Equals("PENDING", StringComparison.OrdinalIgnoreCase) && !SystemInformation.HighContrast)
                    label.BackColor = UiTheme.Surface;
                string tooltip = $"{UiText.Display(gate)}门禁：{UiText.Display(status)}";
                if (ws.GateRecords.TryGetValue(gate, out GateRecord? record))
                {
                    if (!string.IsNullOrWhiteSpace(record.Note))
                        tooltip += $"\r\n说明：{record.Note}";
                    if (!string.IsNullOrWhiteSpace(record.ConfirmedBy))
                        tooltip += $"\r\n确认：{record.ConfirmedBy} {record.ConfirmedAt}";
                    if (record.EvidenceArtifacts.Count > 0)
                        tooltip += $"\r\n证据：{string.Join("；", record.EvidenceArtifacts.Take(3))}";
                }
                _toolTip.SetToolTip(label, tooltip);
            }
        }

        _workareaGrid.DataSource = null;
        _workareaGrid.DataSource = workareas;
        GridHeaders.Apply(_workareaGrid, new Dictionary<string, string>
        {
            [nameof(WorkareaRecord.DisplayName)] = "工区",
            [nameof(WorkareaRecord.Status)] = "状态",
            [nameof(WorkareaRecord.Meridian)] = "中央经线",
            [nameof(WorkareaRecord.Path)] = "路径",
            [nameof(WorkareaRecord.Notes)] = "备注",
            [nameof(WorkareaRecord.UpdatedAt)] = "更新时间"
        },
        [nameof(WorkareaRecord.EntityType), nameof(WorkareaRecord.WorkareaId), nameof(WorkareaRecord.SubareaId),
         nameof(WorkareaRecord.Gates), nameof(WorkareaRecord.Extra),
         nameof(WorkareaRecord.Boundary), nameof(WorkareaRecord.PreviousDisplayNames)]);
        string[] workareaColumns =
        [
            nameof(WorkareaRecord.DisplayName), nameof(WorkareaRecord.Status), nameof(WorkareaRecord.Meridian),
            nameof(WorkareaRecord.Notes), nameof(WorkareaRecord.Path), nameof(WorkareaRecord.UpdatedAt)
        ];
        for (int index = 0; index < workareaColumns.Length; index++)
            if (_workareaGrid.Columns[workareaColumns[index]] is { } column) column.DisplayIndex = index;

        _taskGrid.DataSource = null;
        _taskGrid.DataSource = tasks;
        _taskGrid.ColumnHeadersVisible = tasks.Count > 0;
        _taskGrid.ScrollBars = tasks.Count > 0 ? ScrollBars.Both : ScrollBars.None;
        GridHeaders.Apply(_taskGrid, new Dictionary<string, string>
        {
            [nameof(TaskRecord.TaskId)] = "任务编号",
            [nameof(TaskRecord.Title)] = "任务",
            [nameof(TaskRecord.Workarea)] = "工区",
            [nameof(TaskRecord.Owner)] = "负责人",
            [nameof(TaskRecord.Due)] = "截止",
            [nameof(TaskRecord.Priority)] = "优先级",
            [nameof(TaskRecord.Status)] = "状态",
            [nameof(TaskRecord.Notes)] = "备注",
            [nameof(TaskRecord.UpdatedAt)] = "更新时间"
        },
        [nameof(TaskRecord.Subarea), nameof(TaskRecord.CreatedAt), nameof(TaskRecord.Extra)]);

        NormalizeProjectDataSplit(workareas.Count, tasks.Count);
        GridFactory.SetEmptyText(
            _workareaGrid,
            "尚无已登记工区。\r\n首次向工区写入资料时可选择或创建目标工区。");
        GridFactory.SetEmptyText(
            _taskGrid,
            "暂无任务。\r\n可点击“新增任务”建立项目工作项。");
        SetStatus($"项目 {ws.DisplayName} / {UiText.Display(ws.Status)}");
    }

    private void ShowGateDetail(string gate)
    {
        WorkspaceRecord ws = _workspace.GetWorkspace(Root);
        string status = ws.Gates.TryGetValue(gate, out string? value)
            ? value
            : "PENDING";

        var lines = new List<string>
        {
            $"门禁：{UiText.Display(gate)}",
            $"状态：{UiText.Display(status)}"
        };

        if (ws.GateRecords.TryGetValue(gate, out GateRecord? record))
        {
            if (!string.IsNullOrWhiteSpace(record.Note))
                lines.Add($"说明：{record.Note}");
            if (!string.IsNullOrWhiteSpace(record.ConfirmedBy))
                lines.Add($"确认人：{record.ConfirmedBy}");
            if (!string.IsNullOrWhiteSpace(record.ConfirmedAt))
                lines.Add($"确认时间：{record.ConfirmedAt}");
            if (record.EvidenceArtifacts.Count > 0)
            {
                lines.Add("");
                lines.Add("证据：");
                lines.AddRange(record.EvidenceArtifacts.Select(x => "• " + x));
            }
        }

        ShowProjectInformation(string.Join(Environment.NewLine, lines), $"{UiText.Display(gate)}门禁详情");
    }

    private void ValidateManagementData()
    {
        EnsureInitialized();
        var result = _migration.Validate(Root);
        ShowProjectInformation(result.Status == "PASS"
                ? $"管理数据校验通过。数据版本：{result.SchemaVersion}"
                : $"管理数据校验失败：\r\n{string.Join("\r\n", result.Errors)}",
            "管理数据校验", warning: result.Status != "PASS");
    }

    private void CreateManagementSnapshot()
    {
        EnsureInitialized();
        var values = PromptDialog.Show(this, "创建管理数据快照",
        [
            new("reason", "快照原因", "manual")
        ]);
        if (values is null) return;
        string? path = _snapshots.Create(Root, values["reason"]);
        ShowProjectInformation(
            path is null ? "当前没有可快照的管理文件。" : $"管理数据快照已创建：\r\n{path}", "管理快照");
    }

    private void ChangeProjectStatus()
    {
        EnsureInitialized();
        var ws = _workspace.GetWorkspace(Root);
        var values = PromptDialog.Show(this, "修改项目状态",
        [
            new("status", "目标状态", ws.Status, AppConstants.ProjectStatuses),
            new("note", "说明/依据", "", Multiline: true)
        ]);
        if (values is null) return;
        _workspace.SetProjectStatus(Root, values["status"], values["note"]);
        RefreshProject();
    }

    private void ChangeGate()
    {
        EnsureInitialized();
        var values = PromptDialog.Show(this, "修改门禁",
        [
            new("gate", "门禁", AppConstants.GateNames[0], AppConstants.GateNames),
            new("status", "状态", "PENDING", AppConstants.GateStatuses),
            new("confirmed_by", "确认人"),
            new("evidence", "证据路径", "", Multiline: true),
            new("note", "说明/依据", "", Multiline: true)
        ], height: 560);
        if (values is null) return;

        var evidence = SplitValues(values["evidence"]);
        _workspace.SetGate(Root, values["gate"], values["status"], values["note"], evidence, values["confirmed_by"]);
        RefreshProject();
    }

    private void ChangeWorkareaStatus()
    {
        EnsureInitialized();
        if (_workareaGrid.CurrentRow?.DataBoundItem is not WorkareaRecord row)
            throw new InvalidOperationException("请先在工区表中选择一行。");
        ChangeWorkareaStatus(row);
    }

    private void ChangeWorkareaStatus(WorkareaRecord row)
    {
        EnsureInitialized();
        var values = PromptDialog.Show(this, $"修改工区状态 - {row.DisplayName}",
        [
            new("status", "目标状态", row.Status, AppConstants.ProjectStatuses),
            new("note", "说明/依据", row.Notes, Multiline: true)
        ]);
        if (values is null) return;

        _workspace.SetWorkareaStatus(Root, row.WorkareaId, values["status"], values["note"]);
        RefreshProject();
    }

    private void AddTask()
    {
        EnsureInitialized();
        var workareas = _workspace.GetWorkareas(Root).Select(x => x.DisplayName).Prepend("").ToArray();
        var values = PromptDialog.Show(this, "新增任务",
        [
            new("title", "任务标题", Required: true),
            new("workarea", "工区", "", workareas),
            new("owner", "负责人"),
            new("due", "截止日期"),
            new("priority", "优先级", "P1", ["P0", "P1", "P2", "P3"]),
            new("notes", "备注", "", Multiline: true)
        ], height: 520);
        if (values is null) return;

        _workspace.AddTask(Root, values["title"], values["workarea"], values["owner"], values["due"], values["priority"], values["notes"]);
        RefreshProject();
    }

    private void EditTask()
    {
        EnsureInitialized();
        if (_taskGrid.CurrentRow?.DataBoundItem is not TaskRecord task)
            throw new InvalidOperationException("请先选择一条任务。");
        EditTask(task);
    }

    private void EditTask(TaskRecord task)
    {
        EnsureInitialized();
        var workareas = _workspace.GetWorkareas(Root).Select(x => x.DisplayName).Prepend("").ToArray();
        var values = PromptDialog.Show(this, $"编辑任务 - {task.TaskId}",
        [
            new("title", "任务标题", task.Title, Required: true),
            new("workarea", "工区", task.Workarea, workareas),
            new("owner", "负责人", task.Owner),
            new("due", "截止日期", task.Due),
            new("priority", "优先级", task.Priority, ["P0", "P1", "P2", "P3"]),
            new("status", "状态", task.Status, AppConstants.TaskStatuses),
            new("notes", "备注", task.Notes, Multiline: true)
        ], height: 580);
        if (values is null) return;

        task.Title = values["title"];
        task.Workarea = values["workarea"];
        task.Owner = values["owner"];
        task.Due = values["due"];
        task.Priority = values["priority"];
        task.Status = values["status"];
        task.Notes = values["notes"];
        _workspace.UpdateTask(Root, task);
        RefreshProject();
    }

    private void ShowTaskLock()
    {
        EnsureInitialized();
        var info = _workspace.ReadTaskLock(Root);
        ShowProjectInformation(
            $"状态：{UiText.Display(info.Status)}\r\n任务编号：{info.TaskId}\r\n对话线：{info.DialogueLine}\r\n对话标识：{info.DialogueId}\r\n允许写入范围：{info.AllowedWriteScope}\r\n交接状态：{UiText.Display(info.HandoffStatus)}\r\n\r\n{info.Path}",
            "当前任务锁");
    }

    private static List<string> SplitValues(string value) =>
        (value ?? "").Split([',', '，', ';', '；', '\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}

internal static class GridHeaders
{
    public static void Apply(
        DataGridView grid,
        IReadOnlyDictionary<string, string> names,
        IEnumerable<string>? hidden = null,
        IReadOnlyCollection<string>? rightAligned = null)
    {
        foreach (DataGridViewColumn column in grid.Columns)
        {
            if (names.TryGetValue(column.DataPropertyName, out string? title))
                column.HeaderText = title;
            if (UiTheme.IsNumericColumn(column) || rightAligned?.Contains(column.DataPropertyName) == true)
                column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            var alignment = column.InheritedStyle?.Alignment ?? DataGridViewContentAlignment.NotSet;
            column.HeaderCell.Style.Alignment = alignment == DataGridViewContentAlignment.NotSet
                ? DataGridViewContentAlignment.MiddleLeft : alignment;
        }

        if (hidden is not null)
        {
            foreach (string property in hidden)
            {
                if (grid.Columns.Contains(property))
                    grid.Columns[property]!.Visible = false;
            }
        }

        grid.CellFormatting -= LocalizeCell;
        grid.CellFormatting += LocalizeCell;
    }

    internal static void UseFlushRightNumericHeaders(DataGridView grid)
    {
        grid.CellPainting -= PaintNumericHeader;
        grid.CellPainting += PaintNumericHeader;
    }

    // The native header reserves space at the trailing edge for sorting, even
    // without a glyph. Move the glyph to the leading edge so digits and labels align.
    private static void PaintNumericHeader(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (sender is not DataGridView grid || e.Graphics is null || e.RowIndex != -1 ||
            e.ColumnIndex < 0 || e.CellStyle?.Alignment != DataGridViewContentAlignment.MiddleRight ||
            SystemInformation.HighContrast)
            return;

        e.Paint(e.ClipBounds, e.PaintParts & ~DataGridViewPaintParts.ContentForeground);
        int inset = grid.LogicalToDeviceUnits(4);
        var bounds = Rectangle.Inflate(e.CellBounds, -inset, 0);
        bounds.Width -= e.CellStyle.Padding.Right;
        var glyph = grid.Columns[e.ColumnIndex].HeaderCell.SortGlyphDirection;
        if (glyph != SortOrder.None)
        {
            int center = bounds.Left + inset;
            int mid = bounds.Top + bounds.Height / 2;
            using var pen = new Pen(e.CellStyle.ForeColor);
            int tip = glyph == SortOrder.Ascending ? mid - inset / 2 : mid + inset / 2;
            int tail = 2 * mid - tip;
            e.Graphics.DrawLines(pen, [new Point(center - inset / 2, tail), new Point(center, tip), new Point(center + inset / 2, tail)]);
            bounds.X += inset * 2;
            bounds.Width -= inset * 2;
        }
        if (bounds.Width > 0)
            TextRenderer.DrawText(e.Graphics, Convert.ToString(e.FormattedValue), e.CellStyle.Font ?? grid.Font,
                bounds, e.CellStyle.ForeColor,
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        e.Handled = true;
    }

    private static void LocalizeCell(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (sender is not DataGridView grid || e.ColumnIndex < 0 || e.ColumnIndex >= grid.Columns.Count)
            return;

        string property = grid.Columns[e.ColumnIndex].DataPropertyName;

        if (property.EndsWith("At", StringComparison.OrdinalIgnoreCase) ||
            property.Equals("ModifiedAt", StringComparison.OrdinalIgnoreCase))
        {
            if (e.Value is string timeText &&
                DateTimeOffset.TryParse(timeText, out DateTimeOffset parsed))
            {
                e.Value = parsed.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
                e.FormattingApplied = true;
                return;
            }
        }

        if (!UiText.ShouldTranslateGridProperty(property))
            return;

        if (grid.Columns[e.ColumnIndex] is DataGridViewCheckBoxColumn)
            return;

        if (e.Value is bool boolean)
        {
            e.Value = boolean ? "是" : "否";
            e.FormattingApplied = true;
            return;
        }

        if (e.Value is string text && UiText.TryDisplay(text, out string display))
        {
            e.Value = display;
            e.FormattingApplied = true;
        }
    }
}
