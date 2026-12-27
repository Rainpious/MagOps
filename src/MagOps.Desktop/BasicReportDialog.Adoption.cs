using System.Text.Json;
using MagOps.Reporting;

namespace MagOps.Desktop;

internal sealed partial class BasicReportDialog
{
    private const string ImageFilter = "PNG、JPEG 图片|*.png;*.jpg;*.jpeg";
    private const string AllFiles = "所有文件|*.*";
    private static BasicReportData Copy(BasicReportData data) => BasicReportData.Parse(data.ToJson());

    private void Adopt(BasicReportData data, string message, string? page = null)
    {
        if (data.Plates.Any(p => !ReportPlate.Roles.Contains(p.Role)))
            throw new InvalidDataException("请核对图件用途，存在未支持的图件分类。");
        _beforeAdoption = Read();
        _undo.Enabled = true;
        Write(data);
        if (page != null) _navigation.SelectedItem = page;
        Status(message + "　尚未保存。");
    }

    private Task UndoAdoption()
    {
        if (_beforeAdoption != null && Confirm("将恢复上次引用前的采用字典，之后手工填写的内容也会撤回。确认继续吗？"))
        {
            Write(_beforeAdoption);
            _beforeAdoption = null;
            _undo.Enabled = false;
            Status("已恢复引用前的资料，请核对后保存。");
        }
        return Task.CompletedTask;
    }

    private Task FillFromPage()
    {
        var d = Read();
        BasicReportAdoption.FillEmpty(d, _input);
        Adopt(d, "已用报告编写页的资料补空，保留已填写文字。", BasicFields.Front);
        return Task.CompletedTask;
    }

    private Task Shared()
    {
        var d = Read();
        ReportSharedItem[] current = d.SharedReviewed || d.Shared.Count > 0 ? [.. d.Shared] : _input.SharedItems;
        using var dialog = new ReportSharedSourcesDialog(ReportSharedSources.Read(_root, _area, _id, d["Date"]), current);
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            var changes = BasicReportAdoption.SelectShared(d, dialog.Selection);
            if (changes.Count > 0)
            {
                var summary = string.Join("\n", changes.Take(12).Select(s => s.Length > 76 ? s[..76] + "…" : s));
                if (changes.Count > 12) summary += $"\n另有 {changes.Count - 12} 项。";
                if (!Confirm($"采用 {dialog.Selection.Length} 项共用资料，字典涉及 {changes.Count} 项调整。\n{summary}\n\n" +
                    "保留已修改的字段。现场日志和工区进度仅登记来源，不自动写入正文。可撤销本次引用。继续吗？"))
                    return Task.CompletedTask;
            }
            Adopt(d, $"已登记 {d.Shared.Count} 项共用资料。当前人员 {d.People.Count} 行，设备 {d.Instruments.Count} 行。请核对署名和岗位。", Personnel);
        }
        return Task.CompletedTask;
    }

    private async Task Boundary()
    {
        var d = Read();
        await Background("正在核对设计边界…", () => { BasicReportAdoption.FromBoundary(d, _input); return true; });
        if (Confirm($"采用 {_input.DesignBoundaryKml}\n{_input.BoundaryDatum}　中央经线 {_input.BoundaryCentralMeridian}°\n" +
            $"依据　{_input.BoundaryEvidence}\n\n替换为 {d.Corners.Count} 个拐点，设计面积 {d["Planned"]} km²。保留核定完成面积。"))
            Adopt(d, "已采用设计边界与面积。请核对区块名称和坐标。", Range);
    }

    private async Task ImportDesign()
    {
        var data = Read();
        using var dialog = new OpenFileDialog { Title = "选择本工区联络线设计", Filter = "检查线设计|check-lines.json|设计 JSON|*.json" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string path = dialog.FileName;
        var design = await Background("核对切割线版本、分段及项目身份…", () => _store.ReadTieDesign(path));
        using var form = new Form
        {
            Text = "核对联络线设计长度",
            Size = new Size(670, 380),
            StartPosition = FormStartPosition.CenterParent,
            MinimumSize = new Size(570, 300),
            Font = UiTheme.BodyFont
        };
        var summary = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Text = $"本版 {design.Count} 条，未计入旧版及其他记录 {design.Excluded} 条。\r\n" +
                $"区内段 {design.InsideKm:0.######} km，外延 {design.ExtensionKm:0.######} km，合计 {design.TotalKm:0.######} km。\r\n" +
                $"状态　{design.Status}　{(design.ReferenceOnly ? "仅供审阅，缺少可核实的当前工区已保存版本。" : "项目与工区匹配。")}\r\n" +
                $"设计版本　{design.Version}\r\n\r\n请选择本次报告采用的设计长度。将替换表 1-1 的联络线设计量，实测里程与实测条数保持不变。"
        };
        var bar = Actions();
        var inside = UiComponents.Button("采用区内段", (_, _) => form.DialogResult = DialogResult.Yes);
        var all = UiComponents.Button("含两端外延", (_, _) => form.DialogResult = DialogResult.No);
        var cancel = UiComponents.Button("取消", (_, _) => form.DialogResult = DialogResult.Cancel, UiButtonRole.Subtle);
        form.CancelButton = cancel;
        bar.Controls.AddRange([inside, all, cancel]);
        UiComponents.SetDialogContent(form, summary, bar, UiTheme.PagePadding);
        UiTheme.Apply(form);
        var result = form.ShowDialog(this);
        if (result is not (DialogResult.Yes or DialogResult.No)) return;
        design.ApplyTo(data, result == DialogResult.No);
        Adopt(data, "已引用联络线设计。请核对工作量表的设计值，实测量需另行确认。", Designs);
    }

    private Task RemoveDesign()
    {
        var data = Read();
        int i = _tables[Designs].CurrentRow?.Index ?? -1;
        if (i < 0 || i >= data.DesignLines.Count) throw new InvalidDataException("请选择一项记录。");
        string kind = data.DesignLines[i].Kind;
        if (!Confirm($"移除本次引用的全部{kind}设计记录及其设计里程？实测记录和原文件保留。")) return Task.CompletedTask;
        data.DesignLines.RemoveAll(l => l.Kind == kind);
        if (kind == ReportLineDesign.Tie)
        {
            data.Evidence.RemoveAll(l => l.Role is "联络线设计文件" or "联络线设计身份");
            data["TiePlan"] = "";
        }
        else
        {
            foreach (var line in data.Repeats) line.DesignId = "";
            data["RepeatPlan"] = "";
        }
        Adopt(data, "已移除本次引用的设计记录。", Designs);
        return Task.CompletedTask;
    }

    private async Task ImportTrialBatch()
    {
        var dir=StaticBatch.Folder(_root,_area);
        using var picker=new OpenFileDialog{InitialDirectory=dir,Filter="工区试验|静态试验.json"};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        var path=picker.FileName;
        if(!Path.GetFullPath(path).StartsWith(Path.GetFullPath(dir)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择当前工区内的记录。");
        var expectedHash=ReportSnapshotBuilder.Hash(path);
        var batch=StaticBatch.Open(path);
        if(batch.Review!=null && MessageBox.Show(this,batch.Review.Description+"。是否引用排除后的统计？",
            "复核人工排除",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        if(batch.Kind=="PAIR")
        {
            var extra=batch.Comparison is {} p?$"\n1 s 居中极差 {p.Centered.Range:G7} nT，{p.Centered.Count} 对。\n日期修正 {p.Days} 天，补偿 {p.Seconds} 秒。":"";
            string summary=$"{batch.Name} 一致性参考证据，最近点极差 {batch.Range:G7} nT，配对 {batch.Matches} 点。"+extra;
            bool table=false;
            if(batch.Comparison!=null)
            {
                var choice=MessageBox.Show(this,summary+"\n\n是否在第二章加入双方法统计表？\n选“否”仅引用证据，质量结论另行填写。",
                    "静态一致性",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2);
                if(choice==DialogResult.Cancel)return;
                table=choice==DialogResult.Yes;
            }
            else if(!Confirm(summary+"\n仅引用证据？")) return;
            var data=Read();
            _store.AdoptStaticPair(data,path,table,expectedHash);
            Adopt(data,table?"已引用一致性统计表及配套证据。":"已引用一致性证据，质量结论另行填写。",Evidence);
            return;
        }
        await Survey(true,batch.Trial(path),batch,path,expectedHash);
    }
    private async Task Survey(bool staticOnly,ReportStaticTrial? trial=null,StaticBatch? batch=null,string? manifest=null,string? expectedHash=null)
    {
        var d = Read();
        if (!staticOnly && !File.Exists(_input.ProductionCsv)) throw new InvalidDataException("此项需要在报告编写页选择正式测线 CSV。也可单独导入逐线统计表或直接出审阅稿。");
        var snapshot = await Background("正在读取正式测线及独立静态试验…", () => staticOnly ?
            _store.ReadStaticTrials(trial==null?_input:_input with {StaticTrials=[trial]}) : _store.ReadSurvey(_input));
        if(batch!=null)
        {
            var item=snapshot.StaticTrials.Single();
            if(item.NoiseNt!=batch.Noise||item.NoiseWindows!=batch.Windows)throw new InvalidDataException("重算与试验结果不符。");
        }
        int survey = snapshot.Survey?.Mothers.Count(m => m.Role == "SURVEY") ?? 0;
        if (survey == 0 && snapshot.StaticTrials.Count == 0)
            throw new InvalidDataException("未取得可引用的母线或静态试验。请先在报告编写页核对测线身份、统计口径及试验范围。");
        SurveySelection? selection = survey > 0 ? SelectSurveyScope(d, snapshot) : null;
        if (survey > 0 && selection == null) return;
        if (survey == 0 && !Confirm($"引用独立试验 {snapshot.StaticTrials.Count} 项，保留逐线表。按类型更新试验并刷新相关自动图。\n" +
            string.Join("\n", snapshot.Warnings.Take(6)) + "\n\n确认引用吗？")) return;
        string block = selection?.Block ?? "";
        string materialStatus = "";
        string dir = await Background("正在保存统计快照和试验曲线…", () =>
        {
            BasicReportAdoption.FromSnapshot(d, snapshot, block, selection?.Indicators);
            if(batch!=null) _store.BindNoiseBatch(d,manifest!,expectedHash!);
            var folder = Path.Combine(_store.DirectoryPath, "引用记录", DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(folder);
            string snapshotFile = Path.Combine(folder, "正式测线与试验.json");
            File.WriteAllText(snapshotFile, JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true }));
            string sourceRole = survey == 0 ? "独立静态试验" : BasicReportAdoption.SurveySnapshotRole(block);
            d.Evidence.RemoveAll(e => e.Role == sourceRole);
            BasicReportAdoption.Track(d, sourceRole, snapshotFile);
            int number = 0;
            void Image(string role, string name, byte[] bytes, bool reference)
            {
                string path = Path.Combine(folder, $"{++number:D3}_{role}.png");
                File.WriteAllBytes(path, bytes);
                var plate = new ReportPlate
                {
                    Role = role,
                    Block = name,
                    Path = path,
                    ReferenceOnly = reference,
                    Batch = Path.GetFileName(folder),
                    Sha256 = ReportSnapshotBuilder.Hash(path)
                };
                BasicReportAdoption.BindComputedPlate(d, plate);
                d.Plates.Add(plate);
            }
            bool Affected(ReportPlate p)
            {
                if (p.Role is ReportPlate.Air or ReportPlate.Ground)
                    return snapshot.StaticTrials.Any(t => t.Kind == (p.Role == ReportPlate.Air ? "AIR" : "GROUND"));
                if (selection == null) return false;
                if (p.Role == ReportPlate.Repeat) return selection.Whole && d.RepeatSelection == null;
                if (p.Role != ReportPlate.Material && !selection.Indicators.Contains(p.Role)) return false;
                return p.Block.Trim() == block || selection.Whole && p.Role == ReportPlate.Material &&
                    d.Corners.Select(c => c.Block.Trim()).Distinct().SequenceEqual([p.Block.Trim()]);
            }
            d.Plates.RemoveAll(p => Affected(p) && p.DerivedFrom.Length > 0);
            foreach (var p in d.Plates.Where(Affected)) p.ReferenceOnly = true;
            bool materialEligible = selection != null && (selection.Whole || block.Length > 0 &&
                d.Corners.Select(c => c.Block.Trim()).Distinct().SequenceEqual([block]));
            if (materialEligible && !d.Plates.Any(p => p.Role == ReportPlate.Material && (Affected(p) || p.Block.Trim().Length == 0)))
            {
                try
                {
                    var material = _store.Material(snapshot, d);
                    Image(ReportPlate.Material, material.Block, BasicMaterialDrawing.Render(material), true);
                    materialStatus = "已生成实际材料图供复核。";
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    materialStatus = "实际材料图未生成。" + ex.Message;
                }
            }
            foreach (var t in snapshot.StaticTrials)
            {
                string role = t.Kind switch { "AIR" => ReportPlate.Air, "GROUND" => ReportPlate.Ground, _ => "" };
                bool exists = d.Plates.Any(p => p.Role == role && (p.Block == t.Name ||
                    p.Block == "" && snapshot.StaticTrials.Count(r => r.Kind == t.Kind) == 1));
                if (role.Length == 0 || exists) continue;
                double interval = snapshot.Inputs.StaticTrials.Single(r => r.Name == t.Name).SampleIntervalSeconds;
                if (BasicRepeatDrawing.RenderTrial(t, interval) is { } bytes)
                    Image(role, t.Name, bytes, true);
            }
            if (selection?.Whole == true && snapshot.Survey != null && d.RepeatSelection == null && !d.Plates.Any(p => p.Role == ReportPlate.Repeat))
                foreach (var r in snapshot.Survey.Repeats.Where(r => !r.Excluded))
                    if (BasicRepeatDrawing.RenderSurvey(r) is { } bytes) Image(ReportPlate.Repeat, r.Name, bytes, true);
            return folder;
        });
        Adopt(d, $"{materialStatus}已引用统计资料。请核对快照与参考标记。{dir}", staticOnly ? Trials : Lines);
    }

    private async Task ImportLines()
    {
        var d = Read();
        using var dialog = new OpenFileDialog { Title = "选择逐线统计 CSV，可多选偏航距、离地飞高和动态噪声表", Filter = "统计表|*.csv", Multiselect = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string? block = Ask("填写本次导入的区块名，单区可留空", "");
        if (block == null) return;
        string[] names = dialog.FileNames;
        string summary = await Background("正在按区块、线号核对逐线表…", () =>
            BasicReportAdoption.FromLineTables(d, names, block));
        if (Confirm(summary + "\n\n确认将结果写入当前编辑表吗？各列的对应关系可在统计批次中查看。"))
            Adopt(d, "已更新逐线统计。请核对测线数和单位，再到统计批次中核定。", Lines);
    }

    private async Task AddPlates()
    {
        var d = Read();
        using var dialog = new OpenFileDialog { Title = "按同一来源批次添加图件", Filter = ImageFilter, Multiselect = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string? batch = Ask("图件批次或处理版本", "");
        if (batch == null) return;
        var files = dialog.FileNames;
        int index = d.Plates.Count;
        await Background("登记图件指纹…", () =>
        {
            foreach (string file in files)
                d.Plates.Add(new() { Role = SuggestRole(file), Batch = batch, Path = file, Sha256 = ReportSnapshotBuilder.Hash(file) });
            return true;
        });
        Adopt(d, $"新增 {files.Length} 张图。请逐张核对用途、区块、线号和批次，名称识别仅供提示。", Figures);
        _tables[Figures].CurrentCell = _tables[Figures][0, index];
    }

    private static string SuggestRole(string file)
    {
        string name = Path.GetFileNameWithoutExtension(file);
        if (name.Contains("一阶") || name.Contains("垂导一")) return ReportPlate.First;
        if (name.Contains("二阶") || name.Contains("垂导二")) return ReportPlate.Second;
        string? hit = ReportPlate.Roles.FirstOrDefault(role => name.Contains(role, StringComparison.Ordinal));
        return hit ?? ReportPlate.Other;
    }

    private async Task ChangePlate()
    {
        var data = Read();
        int index = _tables[Figures].CurrentRow?.Index ?? -1;
        if (index < 0 || index >= data.Plates.Count) throw new InvalidDataException("请先选择要更换的图件行。");
        using var dialog = new OpenFileDialog { Title = "核对并采用新的图片", Filter = ImageFilter };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var plate = data.Plates[index];
        plate.Path = dialog.FileName;
        plate.DerivedFrom = "";
        plate.SourceId = "";
        plate.ReferenceOnly = true;
        plate.Sha256 = await Background("核对新图指纹…", () => ReportSnapshotBuilder.Hash(plate.Path));
        Adopt(data, "已更换图件。请同步核实来源批次。", Figures);
        _tables[Figures].CurrentCell = _tables[Figures][0, index];
    }

    private async Task AddEvidence()
    {
        var d = Read();
        using var dialog = new OpenFileDialog { Title = "选择要留存指纹的来源文件", Filter = AllFiles, Multiselect = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string? label = Ask("资料用途及采用范围", "");
        if (string.IsNullOrEmpty(label)) return;
        string[] files = dialog.FileNames;
        await Background("登记资料来源…", () =>
        {
            foreach (string file in files) BasicReportAdoption.Track(d, label, file);
            return true;
        });
        Adopt(d, $"已登记 {files.Length} 项来源。", Evidence);
    }

    private async Task ReviewFile()
    {
        var d = Read();
        int index = _tables[Evidence].CurrentRow?.Index ?? -1;
        if (index < 0 || index >= d.Evidence.Count) throw new InvalidDataException("请先选择要核对的文件。");
        var source = d.Evidence[index];
        string hash = await Background("核对来源文件…", () => ReportSnapshotBuilder.Hash(source.Path));
        if (source.Sha256 == hash) { Status("采用时指纹与当前文件一致。"); return; }
        if (Confirm($"{source.Role}\n{source.Path}\n原指纹　{source.Sha256}\n现指纹　{hash}\n\n" +
            "仅登记新指纹，不会重算数据。已逐项核对字典与新来源一致并确认采用吗？"))
        {
            source.Sha256 = hash;
            Adopt(d, "已登记核对后的来源指纹。", Evidence);
        }
    }

    private async Task ImportSnapshot()
    {
        using var dialog = new OpenFileDialog { Title = "选择基础成果版采用快照或前期报告采用字典", Filter = "采用快照|*.json" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string file = dialog.FileName;
        var d = await Background("正在核对采用快照…", () => _store.ReadSnapshot(file));
        if (Confirm($"项目　{d["Title"]}\n工作区　{d["Area"]}\n拐点 {d.Corners.Count} 个，逐线记录 {d.Lines.Count} 条，图件 {d.Plates.Count} 张。\n" +
            "请核实项目、工区与来源批次。将替换当前编辑内容，工作稿保持不变，是否继续？"))
            Adopt(d, "已读入快照。请检查来源有效性。", BasicFields.Front);
    }

    private string? Ask(string caption, string value)
    {
        using var form = new Form
        {
            Text = caption,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(530, 96),
            MinimizeBox = false,
            MaximizeBox = false,
            FormBorderStyle = FormBorderStyle.FixedDialog
        };
        var editor = new TextBox { Text = value };
        var ok = UiComponents.Button("确定", (_, _) => form.DialogResult = DialogResult.OK, UiButtonRole.Primary);
        var cancel = UiComponents.Button("取消", (_, _) => form.DialogResult = DialogResult.Cancel);
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        var bar = Actions();
        bar.Controls.AddRange([ok, cancel]);
        UiComponents.SetDialogContent(form, editor, bar, UiTheme.PagePadding);
        UiTheme.Apply(form);
        return form.ShowDialog(this) == DialogResult.OK ? editor.Text.Trim() : null;
    }
}
