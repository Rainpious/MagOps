using System.Globalization;

namespace MagOps.Desktop;

internal static class FieldClockControls
{
    internal static Label Note(string name) => new()
    {
        Name="time."+name, AutoSize=true, ForeColor=UiTheme.TextSecondary, Margin=new Padding(4,6,4,6),
        UseMnemonic=false, Anchor=AnchorStyles.Left
    };
    internal static FlowLayoutPanel Flow() => new() { Dock=DockStyle.Top, WrapContents=true, AutoSize=true, Margin=Padding.Empty };
    internal static ComboBox Choice(string name,string label,int width) => new()
    {
        Name="time."+name, AccessibleName=label, Width=width, DropDownWidth=Math.Max(width,440),
        DropDownStyle=ComboBoxStyle.DropDownList, Anchor=AnchorStyles.Left
    };
    internal static DataGridView Table(string name,string label) => new()
    {
        Name="time."+name, AccessibleName=label, ReadOnly=true, AllowUserToAddRows=false, AllowUserToDeleteRows=false,
        Dock=DockStyle.Fill, AutoGenerateColumns=false, MultiSelect=false, RowHeadersVisible=false,
        SelectionMode=DataGridViewSelectionMode.FullRowSelect, ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize
    };

    internal static void Columns(DataGridView grid, params (string Name,int Width)[] columns)
    {
        foreach (var (text,width) in columns)
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText=text, Name=text, MinimumWidth=width,
                FillWeight=width, AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill, SortMode=DataGridViewColumnSortMode.NotSortable });
    }

    internal static string FormatClock(DateTime? day) => day?.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF",CultureInfo.InvariantCulture) ?? "待核";
    internal static string Utc(DateTimeOffset stamp) => FormatClock(stamp.UtcDateTime);
    internal static string Offset(int minutes) => $"UTC{(minutes<0 ? "−" : "+")}{Math.Abs(minutes)/60:00}:{Math.Abs(minutes)%60:00}";
    internal static string Serial(string value) => value.Length == 0 ? "未识别" : value;
    internal static string Percent(double? percent) => percent is double value ? $"{value:0.0000}%" : "无参照";
}
