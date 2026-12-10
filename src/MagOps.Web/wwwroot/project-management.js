"use strict";

let management;
const workLabels = {
  PRECHECK: "预检", ACTIVE: "进行中", PAUSED: "暂停", REVIEW_REQUIRED: "待复核", BLOCKED: "受阻",
  RELEASED: "已交付", PENDING: "待确认", PASSED: "通过", DEFERRED: "暂缓", TODO: "待办",
  IN_PROGRESS: "进行中", DONE: "已完成", REJECTED: "不通过", FAILED: "失败", UNREVIEWED: "待审核",
  source: "来源", coordinate: "坐标", equipment: "设备", route: "航线", field: "外业", processing: "处理", report: "报告",
  raw: "原始资料", registry: "台账", route_result: "航线成果", derived: "派生成果", figure: "图件", reporting: "报告",
  external_software: "第三方软件", project_management: "项目管理", workarea: "工区", other: "其他", unclassified: "待分类"
};
function workLabel(value) {
  return workLabels[value] ?? value;
}

function editField(name, label, value = "", options = {}) {
  const { choices, wide, multiline, required, type = "text" } = options;
  let control;
  if (choices) {
    control = '<select name="' + name + '"' + (required ? " required" : "") + ">" + choices.map(choice => {
      const [key, title] = Array.isArray(choice) ? choice : [choice, workLabel(choice)];
      return '<option value="' + escapeHtml(key) + '"' + (key === value ? " selected" : "") + ">" +
        escapeHtml(title) + "</option>";
    }).join("") + "</select>";
  } else if (multiline) {
    control = '<textarea name="' + name + '" rows="3"' + (required ? " required" : "") + ">" + escapeHtml(value) + "</textarea>";
  } else {
    control = '<input name="' + name + '" type="' + type + '" value="' + escapeHtml(value) + '"' + (required ? " required" : "") + ">";
  }
  return '<label' + (wide ? ' class="wide"' : "") + '>' + label + control + "</label>";
}

function editDialog(title, fields, submit, options = {}) {
  openDialog(title, '<form class="web-edit">' + (options.description ?? "") +
    '<div class="field-grid">' + fields.join("") + '</div>' + errorOutput +
    '<div class="dialog-actions">' + cancelButton + '<button type="submit" class="button primary">' +
    (options.button ?? "保存") + "</button></div></form>", submit);
}

function showManagementOutput(title, value) {
  const contents = typeof value === "string" ? value : JSON.stringify(value, null, 2);
  openDialog(title, '<form class="web-edit"><pre class="web-dialog-output">' +
    escapeHtml(contents) + "</pre>" + errorOutput +
    '<div class="dialog-actions"><button type="submit" class="button">关闭</button></div></form>',
  () => dialog.close());
}

async function readManagement() {
  if (!workspaceState?.project) return;
  const mark = workspaceState.context;
  try {
    const value = await api("workspace/management");
    if (workspaceState.context !== mark) return;
    management = value;
    renderManagement();
  } catch (error) {
    if (workspaceState.context === mark && workspacePage === "project") workspaceNotice(error.message);
  }
}

function renderManagement() {
  const data = management;
  byId("management-summary").textContent = [
    workLabel(data.project.status), data.project.timeZoneId, data.areas.length + " 个工区",
    data.tasks.filter(task => task.status !== "DONE").length + " 项未完成任务", data.artifactCount + " 份资料"
  ].join(" · ");
  byId("directory-recover").hidden = !data.pendingRenames.length;
  byId("management-gates").innerHTML = data.gates.map(gate => '<button type="button" class="button" data-gate="' +
    escapeHtml(gate.name) + '">' + escapeHtml(workLabel(gate.name)) + '<span class="tiny">' +
    escapeHtml(workLabel(gate.status)) + '</span></button>').join("");
  byId("management-tasks").innerHTML = data.tasks.length ? data.tasks.map(task =>
    '<button type="button" class="button task-row" data-task="' + escapeHtml(task.id) + '"><span>' + escapeHtml(task.title) +
    '</span><span class="tiny">' + escapeHtml([task.workarea || "项目级", task.priority, workLabel(task.status)].join(" · ")) +
    "</span></button>").join("") : '<p class="soft">暂无任务。</p>';
  for (const button of document.querySelectorAll('[data-manage="area-name"], [data-manage="area-status"], [data-manage="preview-directory"]'))
    button.disabled = !data.areas.length;
}

async function manageProject(action, values = {}) {
  const result = await api("workspace/manage", { context: workspaceState.context, action, ...values });
  if (result.workspace) {
    applyWorkspace(result.workspace);
    await readManagement();
  }
  return result;
}

function manageForm(action, title, fields, body = {}, options = {}) {
  editDialog(title, fields, async input => {
    const result = await manageProject(action, { ...body, ...Object.fromEntries(input) });
    dialog.close();
    if (result.path) workspaceNotice("已保存 " + result.path);
    if (result.workspace && !result.path) workspaceNotice("已保存。");
    if (result.validation) showManagementOutput("管理数据校验",
      result.validation.status === "PASS" ? "校验通过。" : result.validation.errors.join("\n"));
    if (result.previewId) showDirectoryPreview(result);
  }, options);
}

function showDirectoryPreview(result) {
  const lines = [result.sourceRelativePath + " → " + result.targetRelativePath, ...result.blockers, ...result.changedFiles];
  if (!result.canApply) return showManagementOutput("目录更名预览", lines.join("\n"));
  editDialog("目录更名预览", [], async () => {
    if (!window.confirm("确认执行已预览的工区目录更名？")) return;
    await manageProject("apply-directory", { id: result.previewId });
    dialog.close();
    workspaceNotice("工区目录已更名。可打开保存的航线继续作业。");
  }, { description: '<pre class="web-dialog-output">' + escapeHtml(lines.join("\n")) + "</pre>", button: "执行更名" });
}

function chooseManage(action) {
  if (!management || busy || workspaceBusy) return;
  const areaOptions = management.areas.map(area => [area.id, area.name]);
  const areaId = workspaceState.area?.id ?? management.areas[0]?.id ?? "";
  const currentArea = management.areas.find(area => area.id === areaId);
  const project = management.project;
  const note = value => editField("note", "说明", value, { multiline: true, wide: true });
  const value = (label, initial = "") => editField("value", label, initial, { wide: true, required: true });
  const areaField = () => editField("id", "工区", areaId, { choices: areaOptions, required: true, wide: true });
  switch (action) {
    case "register-area": return manageForm(action, "登记工区", [value("工区名称")]);
    case "project-name": return manageForm(action, "修改项目名称", [value("显示名称", project.displayName)]);
    case "area-name":
      return manageForm(action, "修改工区名称", [areaField(), value("显示名称", currentArea?.name)]);
    case "timezone": return manageForm(action, "项目时区", [value("时区 ID", project.timeZoneId)]);
    case "project-status":
      return manageForm(action, "项目状态", [
        editField("status", "状态", project.status, { choices: management.projectStatuses, wide: true }), note("")
      ]);
    case "area-status":
      manageForm(action, "工区状态", [areaField(),
        editField("status", "状态", currentArea?.status, { choices: management.projectStatuses, wide: true }), note(currentArea?.notes ?? "")]);
      dialog.querySelector('[name="id"]').onchange = event => {
        const area = management.areas.find(item => item.id === event.target.value);
        dialog.querySelector('[name="status"]').value = area.status;
        dialog.querySelector('[name="note"]').value = area.notes;
      };
      return;
    case "snapshot": return manageForm(action, "创建管理快照", [value("快照原因", "manual")]);
    case "preview-directory":
      if (canChangeDesign()) return manageForm(action, "工区目录更名", [areaField(), value("新文件夹名称")], {}, { button: "预览影响" });
      return;
    case "recover-directory":
      if (canChangeDesign()) return manageForm(action, "恢复目录更名", [
        editField("id", "未完成事务", management.pendingRenames[0], { choices: management.pendingRenames, wide: true })
      ], {}, { button: "恢复到更名前" });
      return;
    default:
      return workspaceAction(async () => {
        const result = await manageProject(action);
        if (action === "validate") showManagementOutput("管理数据校验",
          result.validation.status === "PASS" ? "校验通过，数据版本 " + result.validation.schemaVersion : result.validation.errors.join("\n"));
        else if (action === "task-lock") showManagementOutput("任务锁", result.taskLock);
        else if (action === "layout") showManagementOutput("当前目录规则", result.layout);
        else if (result.path) workspaceNotice("已保存 " + result.path);
        else workspaceNotice("项目工区已同步。");
      });
  }
}

function editGate(gate) {
  editDialog(workLabel(gate.name) + "门禁", [
    editField("status", "状态", gate.status, { choices: management.gateStatuses }),
    editField("confirmedBy", "确认人", gate.confirmedBy),
    editField("evidence", "证据路径，每行一项", gate.evidence.join("\n"), { wide: true, multiline: true }),
    editField("note", "说明", gate.note, { wide: true, multiline: true })
  ], async input => {
    const form = Object.fromEntries(input);
    await manageProject("gate", { id: gate.name, ...form, evidence: form.evidence.split(/\r?\n/).filter(Boolean) });
    dialog.close();
  });
}

function editTask(task) {
  const choices = [["", "项目级"], ...management.areas.map(item => [item.id, item.name])];
  let area = management.areas.find(item => item.name === task?.workarea || item.path === task?.workarea)?.id;
  if (!area && task?.workarea) {
    area = "!retain";
    choices.push([area, task.workarea]);
  }
  const fields = [
    editField("title", "任务标题", task?.title, { required: true, wide: true }),
    editField("workareaId", "工区", area ?? "", { choices }),
    editField("owner", "负责人", task?.owner),
    editField("due", "截止日期", task?.due),
    editField("priority", "优先级", task?.priority ?? "P1", { choices: ["P0", "P1", "P2", "P3"] }),
    editField("notes", "备注", task?.notes, { multiline: true, wide: true })
  ];
  if (task) fields.splice(5, 0, editField("status", "状态", task.status, { choices: management.taskStatuses }));
  editDialog(task ? "编辑任务" : "新增任务", fields, async input => {
    const body = Object.fromEntries(input);
    if (body.workareaId === "!retain") delete body.workareaId;
    await api("workspace/task", { context: workspaceState.context, id: task?.id, revision: task?.revision, ...body });
    dialog.close();
    await readManagement();
  });
}

byId("management-panel").addEventListener("click", event => {
  const manage = event.target.closest("[data-manage]");
  const gate = event.target.closest("[data-gate]");
  const task = event.target.closest("[data-task]");
  if (manage) chooseManage(manage.dataset.manage);
  if (gate) editGate(management.gates.find(item => item.name === gate.dataset.gate));
  if (task) editTask(management.tasks.find(item => item.id === task.dataset.task));
});
byId("task-add").onclick = () => { if (management) editTask(); };
byId("project-create").onclick = () => {
  if (!workspaceState || !canChangeDesign()) return;
  editDialog("新建项目", [
    '<div class="wide"><button type="button" class="button" id="create-project-folder">选择保存文件夹</button></div>',
    editField("path", "保存位置", "", { required: true, wide: true }),
    editField("name", "项目名称（选填）", "", { wide: true })
  ], async input => {
    const state = await api("workspace/initialize", { context: workspaceState.context, ...Object.fromEntries(input) });
    dialog.close();
    await showOpenedProject(state);
  }, { button: "创建项目" });
  byId("create-project-folder").onclick = async event => {
    const button = event.currentTarget;
    const form = button.closest("form");
    const error = form.querySelector(".dialog-error");
    button.disabled = true;
    error.textContent = "";
    try {
      const result = await api("workspace/browse", { context: workspaceState.context, selectOnly: true });
      if (!result.canceled) {
        form.elements.path.value = result.path;
        form.elements.name.focus();
      }
    } catch (failure) { error.textContent = failure.message; }
    finally { button.disabled = false; }
  };
};

byId("workarea-create").onclick = () => {
  if (!workspaceState?.project || workspaceState.areas.length) return;
  editDialog("新建工区", [editField("value", "工区名称", "", { required: true, wide: true })], async input => {
    const result = await api("workspace/manage", { context: workspaceState.context, action: "register-area", value: input.get("value") });
    dialog.close();
    await showOpenedProject(result.workspace);
  }, { button: "创建工区" });
};
