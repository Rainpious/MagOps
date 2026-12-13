using System.Drawing.Drawing2D;
using static MagOps.Desktop.PreviewMapStyle;

namespace MagOps.Desktop;

internal sealed partial class TieLineDesigner
{
    private readonly Button legendToggle = new() { Text = "图例  ▴", AutoSize = true, TabStop = true, FlatStyle = FlatStyle.Flat, BackColor = Color.White };
    private readonly TableLayoutPanel legendHost = new() { Dock = DockStyle.Right, ColumnCount = 1, RowCount = 2, BackColor = Color.White };
    private readonly Canvas legendBody = new() { AutoScroll = true, Dock = DockStyle.Fill, BackColor = Color.White };
    private MapInk[] legendItems = [];
    private bool legendExpanded = true;
    internal readonly CheckBox TerrainToggle = new() { Text = "等高线", AutoSize = true, Anchor = AnchorStyles.Left };
    private float Unit => wpfMapUnit ?? map.DeviceDpi / 96f;

    private void InstallMapLegend()
    {
        legendToggle.FlatAppearance.BorderColor = Color.Silver;
        legendToggle.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        legendBody.Paint += PaintLegend;
        legendHost.RowStyles.Add(new(SizeType.AutoSize));
        legendHost.RowCount = 3;
        legendHost.RowStyles.Add(new(SizeType.AutoSize));
        legendHost.RowStyles.Add(new(SizeType.Percent,100));
        legendHost.ColumnStyles.Add(new(SizeType.Percent,100));
        legendHost.Controls.Add(legendToggle,0,0);
        legendHost.Controls.Add(TerrainToggle,0,1);
        legendHost.Controls.Add(legendBody,0,2);
        TerrainToggle.CheckedChanged += (_, _) =>
        {
            terrain = TerrainToggle.Checked ? LoadTerrain() : null;
            if (terrain == null) TerrainToggle.Checked = false;
            map.Invalidate();
            NotifyPresentationChanged();
        };
        map.Controls.Add(legendHost);
        void ResizeLegend()
        {
            // Leave room for the count, units, and a scrollbar in short windows.
            legendHost.Width=legendExpanded ? TextRenderer.MeasureText("至少两次交会  999 条",Font).Width
                + (int)Math.Ceiling(61*Unit) + SystemInformation.VerticalScrollBarWidth
                : legendToggle.PreferredSize.Width + legendToggle.Margin.Horizontal;
            legendBody.Visible=legendExpanded;
            TerrainToggle.Visible=legendExpanded;
            map.Invalidate();
        }
        legendToggle.Click += (_,_) =>
        {
            legendExpanded = !legendExpanded;
            legendToggle.Text = legendExpanded ? "图例  ▴" : "图例  ▾";
            ResizeLegend();
        };
        map.DpiChangedAfterParent += (_,_) => ResizeLegend();
        ResizeLegend();
    }

    private float LegendWidth => legendHost.Width;

    private void UpdateLegend(HashSet<MapInk> visible)
    {
        legendBody.Visible=legendExpanded;
        if (!legendExpanded) return;
        var entries=Enum.GetValues<MapInk>().Where(visible.Contains).ToArray();
        int step=(int)Math.Ceiling(Math.Max(23*Unit,Font.Height+3*Unit));
        legendBody.AutoScrollMinSize=new Size(0,step*entries.Length);
        legendItems=entries;
        legendBody.Invalidate();
    }

    private void PaintLegend(object? sender, PaintEventArgs e)
    {
        var g=e.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        float u=Unit, x=0, top=legendBody.AutoScrollPosition.Y;
        int step=(int)Math.Ceiling(Math.Max(23*u,Font.Height+3*u));
        using var background = new SolidBrush(Color.FromArgb(249,251,252));
        g.FillRectangle(background,0,top,legendBody.ClientSize.Width,step*legendItems.Length);
        for (int i=0;i<legendItems.Length;i++)
        {
            var kind=legendItems[i]; float cy=top+(i+.5f)*step;
            using var pen = MapPen(kind,u);
            if (kind is MapInk.Home or MapInk.Handle or MapInk.Cut)
                DrawMapSymbol(g,kind,new(x+25*u,cy),u);
            else
            {
                g.DrawLine(pen,x+5*u,cy,x+45*u,cy);
                if (kind is MapInk.Connector or MapInk.Access || kind == MapInk.Group && CurrentFlight != null)
                    Chevron(g,new(x+25*u,cy),1,0,pen.Color,u);
            }
            string label=kind == MapInk.Group && CurrentFlight == null ? "当前线组" : Style(kind).Label;
            int? count=kind switch
            {
                MapInk.Zero=>mainCoverage.Values.Count(n=>n==0),
                MapInk.One=>mainCoverage.Values.Count(n=>n==1),
                MapInk.Covered=>mainCoverage.Values.Count(n=>n>=2),
                _=>null
            };
            if (count.HasValue) label+=$"  {count} 条";
            g.DrawString(label, Font, Brushes.DarkSlateGray, x+49*u,cy-Font.Height/2f);
        }
    }
}
