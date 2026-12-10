using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Hosting.Server.Features;

Console.OutputEncoding = Encoding.UTF8;
bool background = args.Contains("--background");
if (args.Contains("--help"))
{
    Console.WriteLine("MagOps.TieLines.Web [--project-hint <项目目录> | --route-project <工程 JSON>] [--boundary <边界 PLY/KML>] [--terrain <DEM GeoTIFF 或地形清单>] [--no-browser]");
    return;
}

string? project = null, boundary = null, terrain = null, projectHint = null, terrainSettings = null;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--route-project": project = args[++i]; break;
        case "--project-hint": projectHint = args[++i]; break;
        case "--boundary": boundary = args[++i]; break;
        case "--terrain": terrain = args[++i]; break;
        case "--terrain-settings": terrainSettings = args[++i]; break;
        case "--no-browser":
        case "--background": break;
        default: throw new ArgumentException("未知参数：" + args[i]);
    }
}

if (terrainSettings is not null)
    MagOps.Infrastructure.Services.TerrainLibraryService.SettingsPathOverride = Path.GetFullPath(terrainSettings);
var session = new WebWorkspaceSession(project, boundary, terrain, projectHint);
string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = [],
    ContentRootPath = AppContext.BaseDirectory,
    WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot")
});
builder.WebHost.ConfigureKestrel(server =>
{
    server.Listen(IPAddress.Loopback, 0);
    server.Limits.MaxRequestBodySize = (1 << 20) + (1 << 13);
});
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping);
var app = builder.Build();

app.Use(async (context, next) =>
{
    var request = context.Request;
    string origin = $"http://127.0.0.1:{context.Connection.LocalPort}";
    if (!request.Host.Equals(new HostString("127.0.0.1", context.Connection.LocalPort)) ||
        request.Headers.Origin.Any(value => value != origin))
    {
        context.Response.StatusCode = 403;
        return;
    }
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'self'; img-src 'self' blob:; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'; object-src 'none'; base-uri 'none'";
    if (request.Path.StartsWithSegments("/api") && request.Headers["X-MagOps-Session"] != token)
    {
        context.Response.StatusCode = 403;
        return;
    }
    try { await next(context); }
    catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException or
        UnauthorizedAccessException or TimeoutException or OverflowException or KeyNotFoundException or TimeZoneNotFoundException or
        System.ComponentModel.Win32Exception or System.Text.Json.JsonException or FormatException or System.Xml.XmlException)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = ex is TieWebConflictException ? 409 : 400;
        await context.Response.WriteAsJsonAsync(new { error = ex.Message });
    }
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/api/workspace", session.Read);
app.MapPost("/api/workspace/open", (OpenWorkspaceRequest input) => session.OpenProject(input));
app.MapGet("/api/workspace/guide", (HttpRequest http) => session.ReadGuide(WorkspaceContext(http)));
app.MapPost("/api/workspace/oasis", (WebOasisHandoff input) => session.OpenOasis(input));
app.MapGet("/api/oasis", (HttpRequest request) => session.ReadOasis(WorkspaceContext(request)));
app.MapPost("/api/oasis/start", async (HttpRequest request) =>
{
    const long limit = 256L << 20;
    var size = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
    if (size is { IsReadOnly: false }) size.MaxRequestBodySize = limit + (1 << 20);
    request.HttpContext.Features.Set<IFormFeature>(new FormFeature(request, new FormOptions { MultipartBodyLengthLimit = limit }));
    var form = await request.ReadFormAsync(request.HttpContext.RequestAborted);
    var input = JsonSerializer.Deserialize<WebOasisRequest>(form["options"].ToString(), new JsonSerializerOptions(JsonSerializerDefaults.Web))
        ?? throw new InvalidDataException("请先确认成图参数。");
    if (form.Files.Count == 0) return session.StartOasis(input, null, null);
    if (form.Files.Count != 1 || form.Files[0].Length is <= 0 or > limit)
        throw new InvalidDataException("请选择一份不超过 256 MB 的成图文件。");
    var file = form.Files[0];
    string name = Path.GetFileName(file.FileName.Replace('\\', '/'));
    if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !MagOps.Infrastructure.Services.OasisSurveyInput.IsSurveyFile(name))
        throw new InvalidDataException("请选择有效的 CSV 或 CSV.GZ 文件。");
    string scratch = Directory.CreateTempSubdirectory("MagOps-oasis-").FullName;
    try
    {
        string path = Path.Combine(scratch, name);
        await using (var output = File.Create(path))
            await file.CopyToAsync(output, request.HttpContext.RequestAborted);
        return session.StartOasis(input, path, scratch);
    }
    catch
    {
        WebWorkspaceSession.RemoveUploadScratch(scratch);
        throw;
    }
});
app.MapGet("/api/oasis/jobs/{id}", (HttpRequest request, string id) => session.GetOasisJob(WorkspaceContext(request), id));
app.MapPost("/api/oasis/jobs/{id}/cancel", (HttpRequest request, string id) => session.GetOasisJob(WorkspaceContext(request), id, cancel: true));
app.MapGet("/api/oasis/file", (HttpRequest request, string run, string name, bool? preview) =>
{
    string path = session.OasisFile(WorkspaceContext(request), run, name);
    string type = Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png", ".jpg" => "image/jpeg", ".kmz" => "application/vnd.google-earth.kmz",
        _ => throw new InvalidDataException("图件格式无效。")
    };
    if (preview == true && type == "application/vnd.google-earth.kmz")
        return Results.File(MagOps.Desktop.OasisMapImage.PreviewOverlay(path), "image/png");
    return Results.File(path, type, preview == true ? null : Path.GetFileName(path));
});
app.MapPost("/api/workspace/browse", (WebProjectBrowse input) => OperatingSystem.IsWindows()
    ? session.BrowseForProject(input)
    : throw new InvalidOperationException("请使用本机路径打开项目。"));
app.MapPost("/api/workspace/initialize", (InitializeWebProject input) => session.InitializeProject(input));
app.MapGet("/api/workspace/management", (HttpRequest http) => session.ReadManagement(WorkspaceContext(http)));
app.MapPost("/api/workspace/manage", (ManagementRequest input) => session.Manage(input));
app.MapPost("/api/workspace/task", (SaveWebTask input) => session.SaveTask(input));
app.MapGet("/api/departure", (HttpRequest request) => session.ReadDeparture(WorkspaceContext(request)));
app.MapPost("/api/departure/equipment", (AddWebEquipment input) => session.AddEquipment(input));
app.MapPost("/api/departure/remove", (WebEquipmentAction input) => session.DeleteEquipment(input));
app.MapGet("/api/departure/checklist", (HttpRequest request, string id) => session.ReadChecklist(WorkspaceContext(request), id));
app.MapPost("/api/departure/checklist", (SaveWebChecklist input) => session.SaveChecklist(input));
app.MapPost("/api/departure/checklist/add", (AddWebChecklistItem input) => session.AddChecklistItem(input));
app.MapPost("/api/departure/checklist/export", (WebEquipmentAction input) => session.ExportChecklist(input));
app.MapGet("/api/departure/profile", (HttpRequest request) => session.ReadReportProfile(WorkspaceContext(request)));
app.MapPost("/api/departure/profile", (SaveWebReportProfile input) => session.SaveReportProfile(input));
app.MapGet("/api/field", (HttpRequest http) => session.ReadField(WorkspaceContext(http)));
app.MapGet("/api/processing", (HttpRequest http, string? day, string? batch) => session.ReadProcessing(WorkspaceContext(http), day, batch));
app.MapPost("/api/processing/analyze", (WebReviewStart input) => session.AnalyzeProcessing(input));
app.MapPost("/api/processing/identify", (WebReviewStart input) => session.IdentifyLegacyDesign(input));
app.MapPost("/api/processing/review", (WebReviewSave input) => session.SaveProcessingReview(input));
app.MapPost("/api/processing/export", (WebProcessingExport input) => session.ExportProcessing(input));
app.MapPost("/api/quality/input", (WebCheckInput input) => session.LoadCheckQuality(input));
app.MapPost("/api/quality/check-lines", (WebCheckCalculation input) => session.CalculateCheckQuality(input));
app.MapPost("/api/quality/offset/inspect", (WebOffsetInput input) => session.InspectOffset(input));
app.MapPost("/api/quality/offset/run", (WebOffsetInput input) => session.RunOffset(input));
app.MapPost("/api/quality/dynamic-noise/run", (WebDynamicNoiseInput input) => session.RunDynamicNoise(input));
app.MapGet("/api/field/route", (HttpRequest http, string id) => session.ReadFieldRoute(WorkspaceContext(http), id));
app.MapPost("/api/field/record", (WebFieldRecord input) => session.SaveFieldRecord(input));
app.MapPost("/api/field/import", (WebFieldImport input) => session.ImportField(input));
app.MapPost("/api/field/scan", (WebFieldAnalysis input) => session.ScanField(input));
app.MapPost("/api/field/progress", (WebFieldAnalysis input) => session.SaveFieldProgress(input));
app.MapPost("/api/field/export", (WebFieldAnalysis input) => session.ExportField(input));
app.MapPost("/api/field/briefing", (WebFieldAnalysis input) => session.ExportField(input, briefing: true));
app.MapPost("/api/field/upload", async (HttpRequest request) =>
{
    const long limit = 256L << 20;
    var size = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
    if (size is { IsReadOnly: false }) size.MaxRequestBodySize = limit + (1 << 20);
    if (!request.HasFormContentType) throw new InvalidDataException("请选择外业文件。");
    request.HttpContext.Features.Set<IFormFeature>(new FormFeature(request, new FormOptions { MultipartBodyLengthLimit = limit }));
    var form = await request.ReadFormAsync(request.HttpContext.RequestAborted);
    if (form.Files.Count is < 1 or > 256 || form.Files.Sum(file => file.Length) > limit)
        throw new InvalidDataException("每批可上传至多 256 个文件及 256 MB。大批量用本机路径。");
    string stage = Directory.CreateTempSubdirectory("MagOps-field-").FullName;
    try
    {
        var files = new List<string>();
        var modified = form["modified"];
        foreach (var file in form.Files)
        {
            string name = Path.GetFileName(file.FileName.Replace('\\', '/'));
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidDataException("外业文件名无效。");
            var directory = Directory.CreateDirectory(Path.Combine(stage, files.Count.ToString())).FullName;
            string path = Path.Combine(directory, name);
            await using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                await file.CopyToAsync(stream, request.HttpContext.RequestAborted);
            if (modified.Count == form.Files.Count && long.TryParse(modified[files.Count], out long ms) &&
                ms is >= 0 and <= 253402300799999)
                File.SetLastWriteTimeUtc(path, DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime);
            files.Add(path);
        }
        return session.ImportField(new(form["context"].ToString(), files.ToArray()), stage);
    }
    finally { WebWorkspaceSession.RemoveUploadScratch(stage); }
});
app.MapGet("/api/archive", (HttpRequest http, string? scope, string? search, string? role, string? extension, bool? missing, int? offset) =>
    session.ReadArchive(WorkspaceContext(http), scope, search, role, extension, missing ?? false, offset ?? 0));
app.MapPost("/api/archive/edit", (EditWebArtifact input) => session.SaveArtifact(input));
app.MapPost("/api/archive/boundary", (WebArchiveBoundary input) => session.BindArchivedBoundary(input));
app.MapPost("/api/archive/scan", (HttpRequest http, bool? hash) => session.ScanArchive(WorkspaceContext(http), hash ?? false));
app.MapGet("/api/archive/partials", (HttpRequest http) => session.InspectPartialArchive(WorkspaceContext(http)));
app.MapGet("/api/archive/file", (HttpRequest http, string path) =>
    Results.File(session.ArchiveFile(WorkspaceContext(http), path), "application/octet-stream", Path.GetFileName(path)));
app.MapPost("/api/archive/paths", (WebArchivePaths input) => session.StartArchive(input.Context, input.Paths));
app.MapGet("/api/archive/jobs/{id}", (HttpRequest http, string id) => session.GetArchiveJob(WorkspaceContext(http), id));
app.MapPost("/api/archive/jobs/{id}/cancel", (WebArchiveContext input, string id) => session.GetArchiveJob(input.Context, id, cancel: true));
app.MapPost("/api/archive/upload", async (HttpRequest request) =>
{
    const long uploadLimit = 256L << 20;
    var size = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
    if (size is { IsReadOnly: false }) size.MaxRequestBodySize = uploadLimit + (1 << 20);
    if (!request.HasFormContentType) throw new InvalidDataException("请选择需要归档的文件。");
    request.HttpContext.Features.Set<IFormFeature>(new FormFeature(request, new FormOptions { MultipartBodyLengthLimit = uploadLimit }));
    var form = await request.ReadFormAsync(request.HttpContext.RequestAborted);
    if (form.Files.Count is < 1 or > 256 || form.Files.Sum(file => file.Length) > uploadLimit)
        throw new InvalidDataException("上传每批至多 256 个文件、总计 256 MB；较大批次请使用本机路径。");
    string context = form["context"].ToString();
    string scratch = Directory.CreateTempSubdirectory("MagOps-archive-").FullName;
    bool queued = false;
    try
    {
        var paths = new List<string>();
        var modified = form["modified"];
        foreach (var file in form.Files)
        {
            string name = Path.GetFileName(file.FileName.Replace('\\', '/'));
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidDataException("归档文件名无效。");
            string directory = Directory.CreateDirectory(Path.Combine(scratch, paths.Count.ToString())).FullName;
            string path = Path.Combine(directory, name);
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await file.CopyToAsync(output, request.HttpContext.RequestAborted);
            if (modified.Count == form.Files.Count && long.TryParse(modified[paths.Count], out long unixMilliseconds) &&
                unixMilliseconds is >= 0 and <= 253402300799999)
                File.SetLastWriteTimeUtc(path, DateTimeOffset.FromUnixTimeMilliseconds(unixMilliseconds).UtcDateTime);
            paths.Add(path);
        }
        var result = session.StartArchive(context, paths.ToArray(), scratch);
        queued = true;
        return result;
    }
    finally { if (!queued) WebWorkspaceSession.RemoveUploadScratch(scratch); }
});

app.MapPost("/api/workspace/workarea", (SelectWorkareaRequest input) => session.SelectWorkarea(input));
app.MapPost("/api/workspace/open-route", (OpenRouteRequest input) => session.OpenRoute(input));
app.MapPost("/api/workspace/generate", (GenerateRouteRequest input) => session.Generate(input));
app.MapPost("/api/workspace/terrain/continue", (TerrainContinueRequest input, HttpContext http) =>
    session.CompletePendingRouteAsync(input, http.RequestAborted));
app.MapGet("/api/workspace/terrain/progress", (HttpRequest request, string id) => session.ReadTerrainProgress(WorkspaceContext(request), id));
app.MapPost("/api/workspace/terrain/cancel", (TerrainContinueRequest input) => session.CancelPendingRoute(input));
app.MapGet("/api/spatial", (HttpRequest request) => session.ReadSpatial(WorkspaceContext(request)));
app.MapPost("/api/spatial/convert", (WebCoordinates input) => session.ConvertCoordinates(input));
app.MapPost("/api/spatial/meridian", (WebMeridian input) => session.ConfirmMeridian(input));
app.MapPost("/api/spatial/terrain/library", (WebTerrainRequest input) => session.ConfigureTerrainLibrary(input));
app.MapPost("/api/spatial/terrain/bind", (WebTerrainRequest input) => session.BindLocalTerrain(input));
app.MapPost("/api/spatial/terrain/download", (WebTerrainRequest input, HttpContext http) => session.DownloadSpatialTerrain(input, http.RequestAborted));
app.MapPost("/api/workspace/formal-result", (OpenWorkspaceRequest input) => session.ImportFormalResult(input));
app.MapPost("/api/workspace/endpoints", async (HttpRequest request) =>
{
    if (!request.HasFormContentType) throw new InvalidDataException("请选择端点 CSV。");
    var form = await request.ReadFormAsync(request.HttpContext.RequestAborted);
    var file = form.Files.GetFile("endpoints");
    if (file is null || file.Length is <= 0 or > (1 << 20))
        throw new InvalidDataException("端点 CSV 须小于或等于 1 MB。");
    using var content = file.OpenReadStream();
    return session.UploadEndpoints(form["context"].ToString(), file.FileName, content);
});


app.MapPost("/api/workspace/boundary", async (HttpRequest request) =>
{
    if (!request.HasFormContentType) throw new InvalidDataException("请使用文件上传导入工区边界。");
    var form = await request.ReadFormAsync();
    var file = form.Files.GetFile("boundary");
    if (file is null || file.Length == 0 || file.Length > 1 << 20)
        throw new InvalidDataException("请选择有效的边界文件，文件大小须小于或等于 1 MB。");
    string meridianText = form["meridian"].ToString();
    double? meridian = string.IsNullOrWhiteSpace(meridianText) ? null :
        double.Parse(meridianText, System.Globalization.CultureInfo.InvariantCulture);
    using var source = file.OpenReadStream();
    return session.ImportBoundary(form["context"].ToString(), file.FileName, source, meridian);
});
string WorkspaceContext(HttpRequest request) => request.Headers["X-MagOps-Workspace"].ToString();
object Route(HttpContext http, Func<TieWebSession, object> operation) =>
    session.WithRoute(WorkspaceContext(http.Request), operation);
app.MapGet("/api/project", (HttpContext http) => Route(http, route => route.Read()));
app.MapPost("/api/layout", (HttpContext http, LayoutRequest input) => Route(http, route => route.Layout(input)));
app.MapPost("/api/edit-cuts", (HttpContext http, TieCutsRequest input) => Route(http, route => route.EditCuts(input)));
app.MapPost("/api/edit-flight", (HttpContext http, TieFlightSettingsRequest input) => Route(http, route => route.EditFlightSettings(input)));
app.MapPost("/api/edit-line", (HttpContext http, TieLineEditRequest input) => Route(http, route => route.EditLine(input)));
app.MapPost("/api/export-reference", (HttpContext http, TieReferenceExportRequest input) => Route(http, route => route.ExportReference(input)));
app.MapPost("/api/save", (HttpContext http, SaveRequest input) => Route(http, route => route.Save(input)));
app.MapPost("/api/export", (HttpContext http, ExportRequest input) => Route(http, route => route.Export(input)));
app.MapPost("/api/workspace/edit-formal", (HttpContext http, FormalEditRequest input) => Route(http, route => route.EditFormal(input)));
app.MapPost("/api/workspace/export-formal", (HttpContext http, FormalExportRequest input) => Route(http, route => route.ExportFormal(input)));
app.MapPost("/api/open-desktop", (HttpContext http, OpenDesktopRequest input) => Route(http, route => route.OpenDesktop(input)));
app.MapGet("/api/host", () => new { background });
if (background)
    app.MapPost("/api/stop", (HttpContext context) =>
    {
        session.PrepareStop();
        context.Response.OnCompleted(() =>
        {
            app.Lifetime.StopApplication();
            return Task.CompletedTask;
        });
        return Results.Ok(new { message = "本机网页工作台已关闭。" });
    });
app.MapGet("/api/kml/{batch}/{file}", (string batch, string file) =>
    session.FindExport(batch, file) is { } path
        ? Results.File(path, Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".kml" => "application/vnd.google-earth.kml+xml",
            ".csv" => "text/csv",
            _ => "application/json"
        }, file)
        : Results.NotFound());

await app.StartAsync();
string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
string url = address + "/#" + token;
Console.WriteLine("MagOps URL " + url);
if (!args.Contains("--no-browser"))
{
    try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
    catch (System.ComponentModel.Win32Exception) { Console.WriteLine("可将控制台中的地址复制到浏览器。"); }
}
await app.WaitForShutdownAsync();
