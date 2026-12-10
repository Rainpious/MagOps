using MagOps.Core.Domain;
using MagOps.Infrastructure.Services;
using MagOps.Infrastructure.Storage;
using MagOps.Reporting;

internal sealed record AddWebEquipment(string Context, string Model, string? Number, string? Category,
    string? Type, string? Serial, string? Notes, bool Shared = false);
internal sealed record WebEquipmentAction(string Context, string Id);
internal sealed record SaveWebChecklist(string Context, string Id, string? Revision, string[] Checked,
    Dictionary<string, int> Quantities);
internal sealed record AddWebChecklistItem(string Context, string Id, string Name, string? Category, string Requirement, int Quantity);
internal sealed record SaveWebReportProfile(string Context, string Revision, string? Id, string Section,
    Dictionary<string, string> Values, bool Remove = false);

internal sealed partial class WebWorkspaceSession
{
    private FieldworkService Fieldwork() => new(_managementStore, _workspaces);

    public object ReadDeparture(string context)
    {
        lock (_gate)
        {
            CheckContext(context);
            string root = RequireRoot();
            var area = _areaId is null ? null : RequireArea(root);
            var equipment = Fieldwork().ListEquipment(root).Where(VisibleEquipment).Select(row => new
            {
                id = EquipmentKey(row), number = row.EquipmentId, row.Model, row.Category, type = row.EquipmentType,
                serial = row.SerialNo, row.Notes, row.WorkareaRef, row.ChecklistStatus, row.TestStatus, row.ReleaseStatus
            }).ToArray();
            var catalog = new EquipmentCatalogService(_managementStore).Load(root);
            return new { area = area?.DisplayName, equipment, catalog.Categories, catalog.ModelsByCategory };
        }
    }

    public object AddEquipment(AddWebEquipment request)
    {
        lock (_gate)
        {
            CheckContext(request.Context);
            string root = RequireRoot();
            using var guard = WorkspaceFileLock.AcquireForRoot(root);
            var catalog = new EquipmentCatalogService(_managementStore);
            string? areaId = request.Shared ? null : RequireArea(root).WorkareaId;
            string category = EquipmentCatalogService.NormalizeCategory(request.Category);
            var equipment = Fieldwork().AddEquipment(root, request.Model, request.Number ?? "", request.Type ?? "",
                request.Serial ?? "", request.Notes ?? "", category, areaId);
            if (!string.IsNullOrWhiteSpace(category)) catalog.AddModel(root, category, request.Model);
            return new { id = EquipmentKey(equipment) };
        }
    }

    public object DeleteEquipment(WebEquipmentAction request)
    {
        lock (_gate)
        {
            CheckContext(request.Context);
            string root = RequireRoot();
            using var guard = WorkspaceFileLock.AcquireForRoot(root);
            var row = RequireEquipment(root, request.Id);
            Fieldwork().DeleteEquipment(root, EquipmentKey(row));
            return new { removed = true };
        }
    }

    public object ReadChecklist(string context, string id)
    {
        lock (_gate)
        {
            CheckContext(context);
            string root = RequireRoot();
            return ChecklistPayload(Fieldwork().GetChecklist(root, EquipmentKey(RequireEquipment(root, id))));
        }
    }

    public object SaveChecklist(SaveWebChecklist request)
    {
        lock (_gate)
        {
            CheckContext(request.Context);
            string root = RequireRoot();
            using var guard = WorkspaceFileLock.AcquireForRoot(root);
            string id = EquipmentKey(RequireEquipment(root, request.Id));
            var fieldwork = Fieldwork();
            var current = fieldwork.GetChecklist(root, id);
            if ((current.Saved?.UpdatedAt ?? "") != (request.Revision ?? ""))
                throw new TieWebConflictException("设备清点已在另一窗口修改，请重新打开清单。");
            return ChecklistPayload(fieldwork.SaveChecklist(root, id, request.Checked, request.Quantities));
        }
    }

    public object AddChecklistItem(AddWebChecklistItem request)
    {
        lock (_gate)
        {
            CheckContext(request.Context);
            string root = RequireRoot();
            var row = RequireEquipment(root, request.Id);
            return ChecklistPayload(Fieldwork().AddCustomChecklistItem(root, EquipmentKey(row), request.Name,
                request.Category ?? "工具", request.Requirement, request.Quantity));
        }
    }

    public object ExportChecklist(WebEquipmentAction request)
    {
        lock (_gate)
        {
            CheckContext(request.Context);
            string root = RequireRoot();
            var row = RequireEquipment(root, request.Id);
            string directory = string.IsNullOrEmpty(row.WorkareaRef)
                ? Path.Combine(ProjectPaths.DataDirectory(root), "设备清点")
                : Path.Combine(root, RequireArea(root).Path, "设备清点");
            string destination = GlobalWorkspaceService.UniqueFile(Path.Combine(directory, WorkspaceService.Slug(row.Model) + "_设备清点.csv"));
            Fieldwork().ExportEquipmentChecklistCsv(root, EquipmentKey(row), destination);
            _artifacts.RegisterGeneratedFile(root, destination, "equipment_checklist");
            return new { path = Path.GetRelativePath(root, destination).Replace('\\', '/') };
        }
    }

    public object ReadReportProfile(string context)
    {
        lock (_gate)
        {
            CheckContext(context);
            var (profile, revision) = ProjectReportProfile.Load(RequireRoot());
            return new { profile, revision, sections = ProjectReportProfile.Sections };
        }
    }

    public object SaveReportProfile(SaveWebReportProfile request)
    {
        lock (_gate)
        {
            CheckContext(request.Context);
            string root = RequireRoot();
            var (profile, revision) = ProjectReportProfile.Load(root);
            if (revision != request.Revision) throw new TieWebConflictException("报告资料字典已更新，请重开后再编辑。");
            int index = request.Id is null ? -1 : profile.Entries.FindIndex(entry => entry.Id == request.Id);
            if (request.Id is not null && index < 0) throw new InvalidDataException("资料字典记录已不存在。");
            if (request.Remove)
            {
                if (index < 0) throw new InvalidDataException("请选择要移除的字典记录。");
                profile.Entries.RemoveAt(index);
            }
            else if (index < 0) profile.Entries.Add(new() { Section = request.Section, Values = request.Values });
            else profile.Entries[index] = new() { Id = request.Id!, Section = request.Section, Values = request.Values };
            profile.Save(root, revision);
            return ReadReportProfile(request.Context);
        }
    }

    private bool VisibleEquipment(EquipmentRecord row) =>
        string.IsNullOrEmpty(row.WorkareaRef) || _areaId is null || row.WorkareaRef == _areaId;

    private EquipmentRecord RequireEquipment(string root, string id) =>
        Fieldwork().ListEquipment(root).SingleOrDefault(row => VisibleEquipment(row) && EquipmentKey(row) == id)
        ?? throw new InvalidDataException("此设备不在当前工区或项目共享设备台账内。");

    private static string EquipmentKey(EquipmentRecord row) => string.IsNullOrEmpty(row.RecordId) ? row.EquipmentId : row.RecordId;

    private static object ChecklistPayload(ChecklistView view) => new
    {
        view.Available, id = EquipmentKey(view.Equipment), view.Equipment.Model, view.Status, view.RequiredTotal, view.RequiredChecked,
        view.OptionalTotal, view.OptionalChecked, revision = view.Saved?.UpdatedAt ?? "",
        items = view.Items.Select(row => new
        {
            id = row.Item.ItemId, row.Item.Section, row.Item.Category, row.Item.Name, row.Item.Check, row.Item.Requirement,
            row.Item.QuantityEditable, row.Item.MinQuantity, row.Item.QuantityUnit, row.Checked, row.Quantity
        })
    };
}
