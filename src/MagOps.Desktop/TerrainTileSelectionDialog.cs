using MagOps.Infrastructure.Services;
namespace MagOps.Desktop;
internal sealed class TerrainTileSelectionDialog : Form
{
    private readonly ListBox _list=new(){Dock=DockStyle.Fill,SelectionMode=SelectionMode.MultiExtended};
    private readonly List<TerrainAsset> _assets;
    private readonly TerrainTileExtentPanel _map = new();
    public IReadOnlyList<TerrainAsset> SelectedAssets=>_assets;
    public TerrainTileSelectionDialog(IReadOnlyList<TerrainAsset> assets, string? preferredSource = null)
    {
        Text = "确认候选瓦片及优先顺序";
        Size = new Size(850, 450);
        MinimumSize = new Size(560, 350);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        var preferred = assets.Where(a => a.Source?.Provider == preferredSource && preferredSource is not null).ToList();
        _assets = preferred.Count > 0 ? preferred : assets.ToList();
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(10)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var note = new Label
        {
            AutoSize = true,
            Text = "列表从上到下优先；移除不需要的重叠来源。NoData尝试下一项。确认不代表高程基准已核验。"
        };
        layout.Controls.Add(note, 0, 0);
        var preview = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
            Margin = Padding.Empty };
        preview.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 57));
        preview.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 43));
        preview.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _list.HorizontalScrollbar = true;
        preview.Controls.Add(new PreviewMapFrame("候选瓦片范围", _map, _map.Legend), 0, 0);
        preview.Controls.Add(_list, 1, 0);
        layout.Controls.Add(preview, 0, 1);
        _list.SelectedIndexChanged += (_, _) => _map.SelectTiles(_list.SelectedIndices.Cast<int>());
        _map.TilePicked += index => _list.SelectedIndex = index;
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true
        };
        void Add(string text, Action action, UiButtonRole role = UiButtonRole.Neutral) =>
            buttons.Controls.Add(UiComponents.Button(text, (_, _) => action(), role));
        if (_assets.Count < assets.Count)
            Add("加入其他来源", () => { foreach (var asset in assets.Except(_assets).ToArray()) _assets.Add(asset); RefreshList(); });
        Add("上移",()=>MoveSelected(-1));Add("下移",()=>MoveSelected(1));
        Add("移除",()=>{foreach(int i in _list.SelectedIndices.Cast<int>().OrderDescending().ToArray())_assets.RemoveAt(i);RefreshList();});
        Add("确认使用",()=>{if(_assets.Count==0)return;NativeWpf.NativeSpatialDialog.Complete(this, DialogResult.OK);}, UiButtonRole.Primary);
        Add("取消",()=>{NativeWpf.NativeSpatialDialog.Complete(this, DialogResult.Cancel);}, UiButtonRole.Subtle);
        layout.Controls.Add(buttons, 0, 2);
        Controls.Add(layout);
        UiComponents.WrapDialogText(layout, note);
        Load += (_, _) => UiLayout.FitFormToWorkingArea(this, Owner);
        RefreshList();
    }
    private void RefreshList()
    {
        _list.Items.Clear();
        for (int i = 0; i < _assets.Count; i++)
        {
            var asset = _assets[i];
            _list.Items.Add($"{i + 1}. {asset.OriginalName} · {asset.HeightDatum} · {asset.Sha256[..12]}");
        }
        UiTheme.FitListWidth(_list);
        _map.SetTiles(_assets);
    }
    private void MoveSelected(int delta){int i=_list.SelectedIndex,j=i+delta;if(i<0||j<0||j>=_assets.Count)return;(_assets[i],_assets[j])=(_assets[j],_assets[i]);RefreshList();_list.SelectedIndex=j;}
}
