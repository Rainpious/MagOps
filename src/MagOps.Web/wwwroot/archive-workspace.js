"use strict";

let archiveData, archiveJobId, archiveOffset = 0, archiveQuery = 0;

function resetArchive() {
  archiveQuery++;
  archiveData = archiveJobId = undefined;
  archiveOffset = 0;
  byId("archive-filter").reset();
  byId("archive-rows").replaceChildren();
  byId("archive-total").textContent = "";
  byId("archive-report").replaceChildren();
  byId("archive-progress-box").hidden = true;
}

async function readArchive() {
  if (!workspaceState?.project) return;
  const mark = workspaceState.context;
  const request = ++archiveQuery;
  const query = new URLSearchParams({
    scope: byId("archive-scope").value, search: byId("archive-search").value,
    role: byId("archive-role").value, extension: byId("archive-extension").value,
    missing: String(byId("archive-missing").checked), offset: String(archiveOffset)
  });
  try {
    const data = await api("archive?" + query);
    if (mark !== workspaceState.context || request !== archiveQuery) return;
    archiveData = data;
    renderArchive();
    if (data.activeJob && !archiveJobId) {
      void watchArchive(data.activeJob).catch(error => workspaceNotice(error.message));
    }
  } catch (error) {
    if (mark === workspaceState.context && workspacePage === "archive") workspaceNotice(error.message);
  }
}

function updateArchiveSelectors() {
  const options = byId("archive-scope");
  const scope = options.value;
  const workarea = workspaceState.area;
  options.replaceChildren(new Option("全部工区", ""),
    new Option("项目级", "project"), new Option("归属待核", "review"),
    ...archiveData.areas.map(item => new Option(item.name, item.id)));
  if ([...options.options].some(option => option.value === scope)) options.value = scope;
  const roles = byId("archive-role");
  const role = roles.value;
  roles.replaceChildren(new Option("全部类型", ""), ...archiveData.roles.map(item => new Option(workLabel(item), item)));
  if (archiveData.roles.includes(role)) roles.value = role;
  byId("archive-working-scope").disabled = !archiveData.areas.some(item => item.id === options.value);
  byId("archive-target").textContent = workarea ? "归档至 " + workarea.name : "请先在项目看板选择工区";
  for (const control of document.querySelectorAll("#archive-upload-form input, #archive-upload-form button, #archive-path-form button"))
    control.disabled = !workarea || Boolean(archiveJobId);
}

function archiveArea(row) {
  return row.workareaAssignmentStatus === "ASSIGNED" ? row.areaName ?? row.workareaRef :
    row.workareaAssignmentStatus === "PROJECT" ? "项目级" : "待核查";
}

function canUseArchiveBoundary(row) {
  return row.scanStatus !== "MISSING" && row.workareaAssignmentStatus === "ASSIGNED" &&
    row.workareaRef === workspaceState.area?.id && /\.(kml|ply)$/i.test(row.name);
}

function renderArchive() {
  updateArchiveSelectors();
  const data = archiveData;
  byId("archive-total").textContent = data.total + " 份";
  byId("archive-manifest").hidden = !data.lastManifest;
  byId("archive-paging").hidden = data.total <= 100;
  byId("archive-prev").disabled = archiveOffset === 0;
  byId("archive-next").disabled = archiveOffset + 100 >= data.total;
  byId("archive-rows").innerHTML = data.rows.length ? data.rows.map((row, index) =>
    '<tr data-archive-row="' + index + '"><td><button class="link" type="button" data-archive-action="details">' + escapeHtml(row.name) +
    '</button><span class="tiny">' + escapeHtml(row.path) + '</span></td><td>' + escapeHtml(archiveArea(row)) +
    '</td><td>' + escapeHtml(workLabel(row.role)) + '<span class="tiny">' +
    escapeHtml(workLabel(row.processingStage) + (row.scanStatus === "MISSING" ? " · 缺失" : "")) +
    '</span></td><td>' + escapeHtml(row.notes) + '</td><td>' + (canUseArchiveBoundary(row)
      ? '<button class="link" type="button" data-archive-action="boundary">用作工区边界</button>' : '') +
    '<button class="link" type="button" data-archive-action="edit">编辑资料</button></td></tr>'
  ).join("") : '<tr><td colspan="5" class="soft">没有符合条件的资料。</td></tr>';
}

function choiceIncluding(current, list) {
  return list.includes(current) ? list : [current, ...list];
}

function editArchiveRow(row) {
  const areas = [["!keep", "保留当前归属（" + archiveArea(row) + "）"], ["", "项目级"],
    ...archiveData.areas.map(item => [item.id, item.name])];
  editDialog("编辑 " + row.name, [
    editField("workareaId", "工区归属", "!keep", { choices: areas, wide: true }),
    editField("notes", "备注", row.notes, { multiline: true, wide: true }),
    editField("selected", "纳入作业", row.selected === null ? "keep" : String(row.selected), {
      choices: [["keep", "未选择"], ["true", "选用"], ["false", "不选用"]]
    }),
    editField("version", "版本", row.versionLabel),
    editField("role", "资料类型", row.role, { choices: choiceIncluding(row.role, archiveData.roles) }),
    editField("stage", "处理阶段", row.processingStage, { choices: choiceIncluding(row.processingStage, archiveData.stages) }),
    editField("quality", "质量状态", row.qualityStatus, { choices: choiceIncluding(row.qualityStatus, archiveData.qualities), wide: true })
  ], async input => {
    const body = Object.fromEntries(input);
    if (body.workareaId === "!keep") delete body.workareaId;
    body.selected = body.selected === "keep" ? null : body.selected === "true";
    const saved = await api("archive/edit", {
      context: workspaceState.context, path: row.path, revision: row.revision, ...body
    });
    dialog.close();
    await readArchive();
    workspaceNotice("已保存 " + saved.name + " 的资料信息。");
  }, { description: '<p class="dialog-message">' + escapeHtml(row.path) + "</p>" });
}

function archiveRowDetails(row) {
  const rows = [
    ["项目内路径", row.path], ["工区", archiveArea(row)], ["处理阶段", workLabel(row.processingStage)],
    ["选用", row.selected === null ? "未选择" : row.selected ? "选用" : "不选用"],
    ["SHA-256", row.sha256 ?? row.hashStatus], ["来源", row.sourceRef || row.sourceKind],
    ["大小", row.sizeBytes.toLocaleString() + " B"], ["备注", row.notes]
  ];
  const html = '<dl class="archive-detail">' + rows.map(([name, value]) =>
    "<dt>" + name + "</dt><dd>" + escapeHtml(value) + "</dd>").join("") + "</dl>";
  editDialog(row.name, [], async () => {
    await downloadArchiveFile(row.path);
    dialog.close();
  }, { description: html, button: "下载归档文件" });
}

function useArchiveBoundary(row) {
  if (!canUseArchiveBoundary(row) || !canChangeDesign()) return;
  if (workspaceState.area.boundary && !window.confirm("将当前工区边界改为「" + row.name + "」？")) return;
  const context = workspaceState.context;
  const bind = async (meridian = null) => {
    const next = await api("archive/boundary", { context, path: row.path, revision: row.revision, meridian });
    if (dialog.open) dialog.close();
    applyWorkspace(next);
    showWorkspacePage("spatial");
    workspaceNotice("已将「" + row.name + "」设为本工区边界，可以继续绘制正式航线。");
    focusWorkflow("continue-formal");
  };
  if (/\.ply$/i.test(row.name) && workspaceState.area.meridian == null) {
    editDialog("确认边界坐标", [editField("meridian", "中央子午线（°）", "", { type: "number", required: true })],
      input => bind(Number(input.get("meridian"))), { button: "使用这份边界" });
    dialog.querySelector('[name="meridian"]').step = "any";
  } else void workspaceAction(() => bind());
}

byId("archive-rows").onclick = event => {
  const command = event.target.closest("[data-archive-action]");
  if (!command || !archiveData) return;
  const row = archiveData.rows[Number(command.closest("tr").dataset.archiveRow)];
  if (command.dataset.archiveAction === "edit") editArchiveRow(row);
  else if (command.dataset.archiveAction === "boundary") useArchiveBoundary(row);
  else archiveRowDetails(row);
};

async function downloadArchiveFile(path) {
  const response = await fetch("/api/archive/file?" + new URLSearchParams({ path }), {
    headers: { "X-MagOps-Session": token, "X-MagOps-Workspace": workspaceState.context }
  });
  if (!response.ok) throw new Error((await response.json().catch(() => ({}))).error || "下载归档文件失败。");
  const url = URL.createObjectURL(await response.blob());
  const link = document.createElement("a");
  link.href = url;
  link.download = path.split(/[\\/]/).at(-1);
  link.click();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

function archiveProgress(message, done, total) {
  byId("archive-progress-box").hidden = false;
  const progress = byId("archive-progress");
  if (total > 0) {
    progress.max = total;
    progress.value = Math.min(total, done);
  } else progress.removeAttribute("value");
  byId("archive-progress-message").textContent = message;
}

function uploadArchive(files) {
  const data = new FormData();
  data.set("context", workspaceState.context);
  for (const file of files) {
    data.append("files", file);
    data.append("modified", String(file.lastModified));
  }
  return new Promise((resolve, reject) => {
    const request = new XMLHttpRequest();
    request.open("POST", "/api/archive/upload");
    request.setRequestHeader("X-MagOps-Session", token);
    request.responseType = "json";
    request.upload.onprogress = event => archiveProgress("正在传入文件…", event.loaded, event.total);
    request.onerror = () => reject(new Error("传入文件中断。"));
    request.onload = () => request.status >= 200 && request.status < 300 && request.response?.id ?
      resolve(request.response) : reject(new Error(request.response?.error || (request.status === 413 ? "上传批次超限，请使用本机路径。" : "原始资料传入失败。")));
    request.send(data);
  });
}

async function watchArchive(id) {
  const startingContext = workspaceState.context;
  archiveJobId = id;
  byId("archive-cancel").hidden = false;
  byId("archive-cancel").disabled = false;
  if (archiveData) updateArchiveSelectors();
  archiveProgress("正在准备归档…", 0, 0);
  let result;
  try {
    while (workspaceState.context === startingContext && archiveJobId === id && !stopped) {
      const job = await api("archive/jobs/" + encodeURIComponent(id));
      if (workspaceState.context !== startingContext) return;
      if (job.error) throw new Error(job.error);
      const progress = job.progress;
      if (progress) {
        const label = progress.totalFiles > 0 ? progress.currentIndex + "／" + progress.totalFiles + " · " : "";
        archiveProgress(label + progress.message, progress.currentBytes, progress.currentTotalBytes);
      }
      if (job.done) {
        result = job.result;
        writeArchiveReport(result);
        break;
      }
      await new Promise(resolve => setTimeout(resolve, 300));
    }
  } finally {
    if (archiveJobId === id) {
      archiveJobId = undefined;
      byId("archive-cancel").hidden = true;
      byId("archive-progress-box").hidden = true;
      await readArchive();
    }
  }
}

function writeArchiveReport(result) {
  const status = { COMPLETED: "归档完成", PARTIAL: "部分完成", CANCELLED: "已取消", FAILED: "归档失败" };
  const summary = status[result.status] + " · 归档 " + result.archivedCount + " · 重复跳过 " +
    result.skippedDuplicateCount + " · 失败 " + result.failedCount;
  const parent = byId("archive-report");
  parent.replaceChildren();
  const title = document.createElement("strong");
  title.textContent = summary;
  const folder = document.createElement("p");
  folder.className = "tiny";
  folder.textContent = result.destinationDirectory;
  parent.append(title, folder);
  const errors = result.items.filter(item => item.status === "FAILED");
  for (const item of errors) {
    const error = document.createElement("p");
    error.className = "soft";
    error.textContent = item.sourcePath + " · " + item.note;
    parent.append(error);
  }
}

byId("nav-archive").onclick = byId("go-archive").onclick = () => { workspaceNotice(); showWorkspacePage("archive"); };
byId("boundary-from-archive").onclick = () => openWorkflowPage("archive");
byId("archive-reload").onclick = () => { workspaceNotice(); void readArchive(); };
byId("archive-filter").onsubmit = event => {
  event.preventDefault();
  archiveOffset = 0;
  void readArchive();
};
byId("archive-clear").onclick = () => {
  byId("archive-filter").reset();
  archiveOffset = 0;
  void readArchive();
};
for (const id of ["archive-role", "archive-scope", "archive-missing"]) byId(id).onchange = () => {
  archiveOffset = 0;
  void readArchive();
};
byId("archive-prev").onclick = () => { archiveOffset = Math.max(0, archiveOffset - 100); void readArchive(); };
byId("archive-next").onclick = () => { archiveOffset += 100; void readArchive(); };
byId("archive-working-scope").onclick = () => {
  if (!canChangeDesign()) return;
  void workspaceAction(async () => {
    const state = await api("workspace/workarea", { context: workspaceState.context, id: byId("archive-scope").value });
    applyWorkspace(state);
    await readArchive();
  });
};
byId("archive-upload-form").onsubmit = event => {
  event.preventDefault();
  const files = [...byId("archive-files").files];
  if (!files.length || !workspaceState?.area || archiveJobId) return;
  void workspaceAction(async () => {
    if (files.length > 256 || files.reduce((sum, file) => sum + file.size, 0) > 256 * 1024 * 1024)
      throw new Error("上传每批至多 256 个文件、总计 256 MB；较大批次可使用本机路径。");
    try {
      const job = await uploadArchive(files);
      byId("archive-files").value = "";
      await watchArchive(job.id);
    } catch (error) {
      byId("archive-progress-box").hidden = true;
      throw error;
    }
  });
};
byId("archive-path-form").onsubmit = event => {
  event.preventDefault();
  if (!workspaceState?.area || archiveJobId) return;
  void workspaceAction(async () => {
    const paths = byId("archive-paths").value.split(/\r?\n/).map(path => path.trim()).filter(Boolean);
    const job = await api("archive/paths", { context: workspaceState.context, paths });
    byId("archive-path-form").parentElement.open = false;
    await watchArchive(job.id);
  });
};
const archiveDrop = byId("archive-drop");
archiveDrop.ondragover = event => {
  event.preventDefault();
  if (!byId("archive-files").disabled) archiveDrop.classList.add("is-target");
};
archiveDrop.ondragleave = () => archiveDrop.classList.remove("is-target");
archiveDrop.ondrop = event => {
  event.preventDefault();
  archiveDrop.classList.remove("is-target");
  if (byId("archive-files").disabled || !event.dataTransfer.files.length) return;
  byId("archive-files").files = event.dataTransfer.files;
};
byId("archive-cancel").onclick = async () => {
  if (!archiveJobId) return;
  byId("archive-cancel").disabled = true;
  try {
    await api("archive/jobs/" + encodeURIComponent(archiveJobId) + "/cancel", { context: workspaceState.context });
  } catch (error) { workspaceNotice(error.message); }
};
byId("archive-manifest").onclick = () =>
  void downloadArchiveFile(archiveData.lastManifest).catch(error => workspaceNotice(error.message));
byId("archive-scan").onclick = () => void scanArchive(false);
byId("archive-hash").onclick = () => void scanArchive(true);
async function scanArchive(withHash) {
  return workspaceAction(async () => {
    await api("archive/scan?hash=" + withHash, {});
    await readArchive();
    workspaceNotice(withHash ? "台账已扫描并计算哈希。" : "台账已扫描。");
  });
}
byId("archive-partials").onclick = () => void workspaceAction(async () => {
  const result = await api("archive/partials");
  showManagementOutput("未完成的导入", result.files.length ? result.files.join("\n") : "未发现未完成的导入文件。");
});
