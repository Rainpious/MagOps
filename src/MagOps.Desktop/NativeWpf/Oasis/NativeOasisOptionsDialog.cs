using System.Globalization;
using MagOps.Infrastructure.Services;
using Wpf = System.Windows;
using Wc = System.Windows.Controls;
using Wa = System.Windows.Automation;

namespace MagOps.Desktop.NativeWpf.Oasis;

internal static class NativeOasisOptionsDialog
{
    internal static OasisMapOptions? Show(Wpf.FrameworkElement owner, OasisPreparation prep, string defaultEngine, string area)
    {
        var root = new Wc.DockPanel { Margin = new Wpf.Thickness(14) };
        var fields = new Wc.StackPanel();
        fields.Children.Add(NativeOwnedUi.Text(prep.IsLevelled ? "dT · 从成品网格化开始" : "dTgz · 先调用 Oasis 微调平",
            15));
        var parameters = Grid();
        fields.Children.Add(parameters);
        var engine = Field(parameters, "本机 omscore.exe", defaultEngine);
        var pickerButton = NativeOwnedUi.Button("选择 Oasis 安装程序…", () =>
        {
            var picker = NativeOwnedUi.OpenFile("选择 Oasis 安装程序", "Oasis 原生程序|omscore.exe");
            if (NativeOwnedUi.ShowFile(root, picker)) engine.Text = picker.FileName;
        });
        Row(parameters, "", pickerButton);
        var spacing = Field(parameters, "实测线距（m）", Format(prep.Spacing));
        var bearing = Field(parameters, "测线方位（°，格网北顺时针）", Format(Math.Round(prep.Azimuth, 2) % 180));

        var advancedFields = Grid();
        var advanced = new Wc.Expander { Header = "调整格距试算与滤波参数", Content = advancedFields,
            Margin = new Wpf.Thickness(0, 5, 0, 5) };
        fields.Children.Add(advanced);
        var strip = Field(advancedFields, "连续空隙判定长度（m）", Format(prep.Spacing));
        var first = Field(advancedFields, "候选格距起点（m）", PrepInt(prep.FirstCell));
        var step = Field(advancedFields, "候选格距步长（m）", "1");
        var last = Field(advancedFields, "候选格距上限（m）", Format(Math.Max(Math.Max(prep.FirstCell, 3), Math.Ceiling(prep.Spacing / 2))));
        var hanning = Field(advancedFields, "汉宁滤波遍数", "5");
        var amplitude = Field(advancedFields, "化极振幅校正倾角（°）", "20");

        var outputs = Grid();
        fields.Children.Add(outputs);
        int[] presets = [0, 20, 50, 100];
        var presetChoices = new Wc.WrapPanel();
        var checkBoxes = presets.Select(height => new Wc.CheckBox { Content = $"{height} m", IsChecked = height == 20,
            Margin = new Wpf.Thickness(0, 3, 13, 3) }).ToArray();
        foreach (var check in checkBoxes) presetChoices.Children.Add(check);
        Row(outputs, "上延距离（可多选）", presetChoices);
        var extras = Field(outputs, "其他上延距离（m）", "");
        extras.ToolTip = "输入多个距离，如 30, 75";
        var title = Field(outputs, "图件名称", area);
        var scale = new Wc.ComboBox { ItemsSource = new[] { "自动", "全量程", "手动锁定" }, SelectedIndex = 0 };
        Row(outputs, "色标", scale);
        var hint = NativeOwnedUi.Text("磁场用全量程，一阶、二阶垂导用 P99", subdued: true);
        Row(outputs, "", hint);
        var lockedFields = Grid();
        fields.Children.Add(lockedFields);
        var fieldLimit = Field(lockedFields, "磁场上限（± nT）", "");
        var firstLimit = Field(lockedFields, "一阶垂导上限（± nT/m）", "");
        var secondLimit = Field(lockedFields, "二阶垂导上限（± nT/m²）", "");
        void ShowLocked()
        {
            lockedFields.Visibility = scale.SelectedIndex == 2 ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            hint.Text = scale.SelectedIndex == 1 ? "三组色标均按最大绝对值向上圆整" :
                scale.SelectedIndex == 2 ? "各量纲使用填写值，多个高度共用范围" : "磁场用全量程，一阶、二阶垂导用 P99";
        }
        ShowLocked();
        scale.SelectionChanged += (_, _) => ShowLocked();
        var formatRow = Grid();
        fields.Children.Add(formatRow);
        var format = new Wc.ComboBox { ItemsSource = new[] { "PNG", "JPG" }, SelectedIndex = 0 };
        Row(formatRow, "成果图片（同时保存 KMZ）", format);
        var error = NativeOwnedUi.Text("");
        error.Foreground = NativeOwnedUi.Brush("#8C332D");
        Wc.DockPanel.SetDock(error, Wc.Dock.Bottom);
        var dialog = NativeOwnedUi.Dialog(owner, "Oasis 航磁成图", 650, 620, root);
        OasisMapOptions? selected = null;
        NativeOwnedUi.AddButtons(root, dialog, "生成成果", () =>
        {
            try
            {
                string executable = engine.Text.Trim();
                if (!File.Exists(executable) || !Path.GetFileName(executable).Equals("omscore.exe", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请指定本机 Oasis 的 omscore.exe。");
                var heights = checkBoxes.Select((check, index) => (check, value: presets[index]))
                    .Where(item => item.check.IsChecked == true).Select(item => (double)item.value)
                    .Concat(extras.Text.Split([',', '，', ';', '；', ' '], StringSplitOptions.RemoveEmptyEntries)
                        .Select(value => Number(value, "上延距离"))).Distinct().ToArray();
                double lineSpacing = Positive(spacing, "实测线距");
                double azimuth = Number(bearing.Text, "测线方位");
                int low = Integer(first, "候选格距起点");
                int high = Integer(last, "候选格距上限");
                int increment = Integer(step, "候选格距步长");
                int passes = Integer(hanning, "汉宁滤波遍数");
                double angle = Number(amplitude.Text, "化极振幅校正倾角");
                if (heights.Length == 0 || heights.Any(height => height is < 0 or > 100000) ||
                    azimuth is < 0 or >= 180 || low < 1 || high < low || increment < 1 ||
                    passes is < 1 or > 100 || Math.Abs(angle) > 90)
                    throw new InvalidDataException("请核对测线方位、候选格距、滤波及上延距离。");
                var colours = scale.SelectedIndex == 2
                    ? new OasisMapScale(OasisScaleMode.Locked, Positive(fieldLimit, "磁场上限"),
                        Positive(firstLimit, "一阶垂导上限"), Positive(secondLimit, "二阶垂导上限"))
                    : new OasisMapScale(scale.SelectedIndex == 1 ? OasisScaleMode.Full : OasisScaleMode.Auto);
                selected = new OasisMapOptions(executable, lineSpacing, azimuth, low, increment, high,
                    Positive(strip, "连续空隙判定长度"), heights, (string)format.SelectedItem, passes, angle)
                { AreaTitle = title.Text, Scale = colours };
                return true;
            }
            catch (InvalidDataException ex) { error.Text = ex.Message; return false; }
        });
        root.Children.Add(error);
        root.Children.Add(new Wc.ScrollViewer { Content = fields, VerticalScrollBarVisibility = Wc.ScrollBarVisibility.Auto });
        return dialog.ShowDialog() == true ? selected : null;
    }

    private static string Format(double value) => value.ToString(CultureInfo.InvariantCulture);
    private static string PrepInt(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static double Positive(Wc.TextBox field, string label)
    {
        var number = Number(field.Text, label);
        return number > 0 ? number : throw new InvalidDataException(label + "须大于零。");
    }

    private static double Number(string text, string label) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value)
            ? value : throw new InvalidDataException(label + "须填写有限数值。");

    private static int Integer(Wc.TextBox field, string label) =>
        int.TryParse(field.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value :
            throw new InvalidDataException(label + "须填写整数。");

    private static Wc.Grid Grid()
    {
        var grid = new Wc.Grid { Margin = new Wpf.Thickness(0, 6, 0, 0) };
        grid.ColumnDefinitions.Add(new Wc.ColumnDefinition { Width = new Wpf.GridLength(218) });
        grid.ColumnDefinitions.Add(new Wc.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        return grid;
    }

    private static Wc.TextBox Field(Wc.Grid grid, string label, string value)
    {
        var box = new Wc.TextBox { Text = value, MinHeight = 27, Padding = new Wpf.Thickness(5, 3, 5, 3) };
        Wa.AutomationProperties.SetName(box, label);
        Row(grid, label, box);
        return box;
    }

    private static void Row(Wc.Grid grid, string label, Wpf.FrameworkElement view)
    {
        int row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new Wc.RowDefinition { Height = Wpf.GridLength.Auto });
        var caption = NativeOwnedUi.Text(label, subdued: true);
        caption.VerticalAlignment = Wpf.VerticalAlignment.Center;
        caption.Margin = new Wpf.Thickness(0, 0, 8, 5);
        view.Margin = new Wpf.Thickness(0, 0, 0, 5);
        Wc.Grid.SetRow(caption, row);
        Wc.Grid.SetRow(view, row);
        Wc.Grid.SetColumn(view, 1);
        grid.Children.Add(caption);
        grid.Children.Add(view);
    }
}
