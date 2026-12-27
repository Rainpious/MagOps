# MagOps 航磁项目工作台

[![下载最新版 Windows x64](https://img.shields.io/badge/Windows_x64-下载最新版-087D72?style=for-the-badge&logo=github)](https://github.com/Rainpious/MagOps/releases/latest)
[![最新版本](https://img.shields.io/github/v/release/Rainpious/MagOps?label=release)](https://github.com/Rainpious/MagOps/releases/latest)
[![发布附件累计下载量](https://img.shields.io/github/downloads/Rainpious/MagOps/total?label=downloads)](https://github.com/Rainpious/MagOps/releases)
[![MIT 许可证](https://img.shields.io/badge/license-MIT-40556A)](LICENSE)

**[直接下载 v1.0.3 · Windows x64 ZIP · 106 MB](https://github.com/Rainpious/MagOps/releases/download/v1.0.3/MagOps-v1.0.3-win-x64.zip)**　|　[最新版与更新说明](https://github.com/Rainpious/MagOps/releases/latest)　|　[快速上手](#快速上手)　|　[从源码构建](#从源码构建)

MagOps 将航线设计、外业记录、磁测数据处理、质量验算、成图和报告编写放在同一个 Windows 桌面工作台中。每个项目可管理多个工区。

MagOps is a Windows desktop app for aeromagnetic surveys, flight planning, magnetic data processing, quality control and mapping. [Download the latest Windows x64 release](https://github.com/Rainpious/MagOps/releases/latest), extract the ZIP and run `MagOps.exe`.

## 下载与运行

1. 打开[最新发布页](https://github.com/Rainpious/MagOps/releases/latest)，在 **Assets** 中下载文件名以 **`-win-x64.zip`** 结尾的程序包。需要校验文件时，可一并下载同页的 `SHA256SUMS.txt`。
2. 右键点击 ZIP，选择 **全部解压**，解压到一个新文件夹。
3. 打开解压后的文件夹，双击 **`MagOps.exe`**。程序包自带 .NET 运行时，无需安装 Python 或开发工具。

**找不到 MagOps.exe？** 绿色 **Code → Download ZIP** 和 **Source code** 提供源码。请返回[发布页](https://github.com/Rainpious/MagOps/releases/latest)选择 Windows x64 程序包。

## 快速上手

首次使用时，点击顶部「项目与工区 → 新建项目…」，再从同一菜单新建工区。已有项目可直接点击「打开项目…」，然后在顶栏选择工区。初次试用建议使用项目副本。

| 想做什么 | 在左侧选择 | 第一步 |
| --- | --- | --- |
| 规划航线 | 设计 → 坐标与空间 | 确认工区范围和投影，再进入「绘制航线」 |
| 从外业记录开始 | 数据处理 → 分线与处理 | 核对数据来源、作业日期和航段 |
| 已有分线 CSV | 成果 → [质量验算](#质量验算) | 选择要检查的指标，核对输入字段 |
| 处理磁测数据 | 成果 → [数据处理与成图](#数据处理与成图) | 载入 CSV 或 CSV.GZ，核对磁场列和投影 |
| 使用 Oasis 成图 | 成果 → [Oasis成图](#oasis-航磁成图) | 准备分线数据，确认已安装并授权所需 Oasis montaj 模块 |
| 查阅 GSM-19T V7 外业指南 | 帮助 → 说明书 | 点击「打开互动指南」 |

![MagOps v1.0.3 主界面，左侧为作业导航，顶部选择项目和工区，右侧显示 GSM-19T V7 说明书入口](docs/images/magops-desktop.png)

## 数据处理与成图

在「成果 → 数据处理与成图」载入 CSV 或 CSV.GZ，先核对磁场列、投影和处理历史。左侧选择处理步骤，中间比较图件和差值，右侧调整参数。方向改正默认仅估计。可分别采用测点、网格或图件。静态试验可独立验算噪声和一致性。

## 质量验算

进入「成果 → 质量验算」，可计算设计偏航距、动态噪声和离地飞高。支持拖入实飞 CSV，可按测线导出结果。飞高默认使用实测海拔和当前工区 DEM，导出逐点明细及逐线平均飞高。实测海拔和 DEM 高程基准相容时生成离地飞高，单点缺项保留为空并列明原因。偏航距和动态噪声可独立计算。

## Oasis 航磁成图

进入「成果 → Oasis成图」，载入分线后的 dT 或 dTgz 测点 CSV，选择上延距离后生成单图、对应 KMZ 和每个高度的四联图。默认采用 Oasis 原生色卡和颜色分级，也可选择统一色标或自定义色标。图片和 KMZ 可分别设置显示倍率，默认均为 8×，最高 16×。显示倍率不改变计算格距。读取 IGRF 倾角后，按可调阈值选择化极或化赤，默认阈值为 20°。处理顺序为先化极或化赤，再上延。需要本机安装具备相应处理模块与授权的 Oasis montaj。

## 地形预览

在「坐标与空间」保存工区范围 KML 后，程序会匹配本地地形，并按设置补齐缺失瓦片。区域预览、正式航线和检查线可显示等高线，缩放地图会调整显示密度。导出航线时仍会核查沿线地形覆盖。

## 切割线作业航线

进入“绘制航线 → 切割线设计”，从工区边界布设成对切割线，在架次列表或地图上选择执行段。架次旁分别显示含起降往返的预计飞行航程和写入 KML 的作业航程。点击“按架次导出 KML”，每个架次得到一个文件，按飞行顺序连接切割线执行段。按架次导出会读取工区绑定的 DEM 与航线页的离地高度。请先核对起降侧、执行顺序和地形覆盖。

## 报告编写

打开项目和工区后，从「报告编写」维护项目单位、人员、平台和磁探头型号资料，生成 Word 草稿并查看输入来源。平泉式工作稿使用随程序内置的空白模板。塔尔曼式工作稿需选择具备对应内容控件和题注的兼容 .dotx，可按设备台账更新平台、探头、日变基站及站点字段。更新前可核对差异，手工解释与备注随工作稿保存。

## 解决哪些问题

磁测项目的时间往往花在反复画线、拆分数据、核对时间与坐标、查找地形，以及确认“这份成果来自哪批原始数据”上。MagOps 将这些步骤放进同一工作区，减少地图、表格和文件夹之间的反复切换。下面说明具体可做的事情；目前没有统一的节时基准测试，不承诺固定效率提升比例。

### 自动绘制航线、划分子工作区

面对不规则工区，手工设计通常要重复画平行测线、裁切边界、调整方向，再拆成可执行的航线；边界或测线距一变，又需要逐条检查。

MagOps 可以在工区边界基础上配置航线参数，生成航线并在预览图中核对；支持分区绘制与调整、分区状态保存及重开恢复，并导出 KML。重复检查线与独立交叉检查线分别管理，便于区分用途和关联关系。导入的 OVKML、已支持结构的 OVOBJ 踏勘轨迹可作为切割工区时的道路参考。

这样可以把精力放在“分区是否合理、测线方向是否适合现场”上，减少逐条复制测线、重新描边和重开项目后重做分区的操作。起降点推荐与编辑目前已冻结；道路参考也不代表软件已经确认道路可通行或起降位置安全。

### 数据预处理

外业数据往往分散在不同日期、仪器和架次目录中。进入后续处理前，需要找齐资料、检查字段、核对时间，再区分有效作业段和转弯、转场等其他记录；只靠文件名和表格筛选，容易反复返工。

MagOps 提供原始资料扫描与核对、航段和分线候选核验，以及处理用 CSV 输出入口。已有中间 CSV 也可通过明确的坐标字段映射进入空间分线，保留已有数值及处理阶段，避免把已经处理过的数据再次当成原始数据改正。候选归属需要结合预览和人工核验，不能把自动识别直接当作最终测线成果。

配套表格工具支持 CSV/TXT/TSV 合并、表头对齐、线号整理、分组统计和动态噪声计算，减少逐表复制粘贴和重复编写临时公式。具体入口和输入要求以界面提示为准，不是任意仪器格式都能直接导入。

### 日变与地面磁测

日变处理费时的不只是计算，还包括确认测量记录与基站记录是否处在同一时间基准、哪些记录有有效改正依据，以及多次观测应归到哪个测点。

MagOps 可检查已支持的 GSM 原始记录；在明确 session、时间及选择映射后，导出日变试算与点统计，保留原值、时间假设和未改正原因。统计按仪器、session、状态和完整点号区分，提供均值与中位数，便于对照复核。日变质量视图帮助查看相关时间区间及原因，减少从结果逐行反查来源的工作。

这些输出仍属于需要复核的试算资料：软件不会替未知时间补造 UTC，也不把一次导出视为正式验收通过。

### 坐标与地形

边界、测线和外部成果可能采用不同坐标表达；如果每次都手动整理经纬度、确认坐标轴和中央经线，再逐张寻找覆盖工区的地形瓦片，准备工作会被反复打断。

MagOps 集中提供坐标转换、空间文件检查、边界与面积处理，以及共享 GeoTIFF 地形库。地形下载可按范围检查本地覆盖并补齐缺失瓦片，让多个项目复用同一公共库，减少重复下载和散落的地形副本。

坐标系、时间和高程基准仍需明确确认。Copernicus DEM 与 AW3D30 都是 DSM，不能直接等同于裸地 DTM；地形覆盖也不意味着飞行高度与安全条件已经核验。

### 工区与成果管理

当一个项目包含多个工区、多个处理批次和外部软件输出时，单靠“最终版”“最终版2”等文件名，很难判断成果是否过期、是否属于当前工区，或输入数据是否已改变。

MagOps 将资料登记、工区归属、成果身份和文件变化检查放在项目中管理。外部成果可以整包登记并保留来源声明及文件校验信息，帮助发现缺失或变化，减少逐个文件比对和重新整理交接清单的工作。外部成果登记后仍需审查，不会自动标记为质量通过。

### 保留桌面入口，也提供命令行

桌面界面适合预览和人工核验；CLI 提供项目查询、数据检查、试算、地形下载和成果登记等入口，可用于重复执行已明确参数的步骤。运行 `cli/MagOps.Cli.exe` 查看命令入口。

## 地形设置

打开“绘制航线 → 地形库 → 地形下载设置”，选定公共库后输入 WGS84 范围。默认匿名下载 Copernicus DEM GLO-30（约 30 米），也可选择 GLO-90（约 90 米）。已有瓦片按来源和 SHA-256 复用。点击“保存设置”可更改默认数据源和自动补下载选项。选择 JAXA AW3D30 时显示该数据源的账号设置。

Copernicus DEM 提供 EGM2008 米制地表高程。下载后可在“按当前范围匹配瓦片”中选用，并随离线瓦片包携带来源记录。公开源缺片时提示检查覆盖范围。两种分辨率和不同高程基准的资料应分别选用。[数据目录](https://registry.opendata.aws/copernicus-dem/) · [Copernicus 许可与署名](https://dataspace.copernicus.eu/explore-data/data-collections/copernicus-contributing-missions/collections-description/COP-DEM) · [JAXA 数据政策](https://earth.jaxa.jp/en/data/policy/)

命令行可用 `plan-dem --input bounds.json` 预览瓦片，用 `ensure-dem --input bounds.json` 补入已设置的默认公共库。例：`{"west":12.2,"south":47.2,"east":12.4,"north":47.4}`。可加 `"resolution":90` 选择 GLO-90。查询单点时令东西经度相等、南北纬度相等。

## 当前进度

- 起降点规划已冻结，前端不提供推荐或编辑入口。踏勘轨迹保留为工区切割参考。
- 日变处理等试算结果需要人工核验，不代表正式生产验收；质量提示也不替代飞行安全审查。
- 项目变更预览只生成影响信息，不执行目录删除、迁移等操作。
- OVOBJ 属于厂商格式，兼容性仅覆盖已实现和测试的结构，不保证所有版本。
- 网络下载可能遇到 TLS 或网络故障；离线已入库瓦片可复用。

## 从源码构建

需要 Windows x64 和 .NET 10 SDK（版本见 `global.json`）。

```powershell
dotnet build MagOps.CSharp.sln -c Release
dotnet run --project tests/MagOps.SmokeTests/MagOps.SmokeTests.csproj -c Release
dotnet run --project src/MagOps.Desktop/MagOps.Desktop.csproj -c Release
```

发布自带运行时的桌面程序：

```powershell
dotnet publish src/MagOps.Desktop/MagOps.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o dist/MagOps
```

源码按 `Core`、`Infrastructure`、`Application`、`Reporting`、`Desktop` 和 `Cli` 分层。`tests/MagOps.SmokeTests` 是可独立运行的回归测试入口。公开模板和边界样例使用合成坐标；不包含实际项目资料、内部工作记录及私有验收脚本。

## 反馈与协议

通过 [Issues](https://github.com/Rainpious/MagOps/issues) 提交问题，请附软件版本、复现步骤和经过脱敏的示例，勿上传账号或业务原始数据。

MagOps 自有代码以 [MIT](LICENSE) 协议发布。第三方模型、运行时与外部数据的说明见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
