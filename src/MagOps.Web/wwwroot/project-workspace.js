"use strict";

let workspaceState;
let workspacePage = "project";
let formalActive;
let workspaceBusy = false;
const formalCanvas = byId("formal-map");
const formalMap = formalCanvas.getContext("2d");

function workspaceNotice(message = "") {
  const element = byId("workspace-notice");
  element.textContent = message;
  element.hidden = !message;
}

function showWorkspacePage(page) {
  workspacePage = page;
  for (const [name, section] of [["project", "project-page"], ["archive", "archive-page"], ["departure", "departure-page"], ["spatial", "spatial-page"], ["formal", "formal-page"], ["ties", "route-page"], ["field", "field-page"], ["processing", "processing-page"], ["oasis", "oasis-page"], ["quality", "quality-page"]]) {
    byId(section).hidden = name !== page;
    const button = byId("nav-" + name);
    if (name === page) button.setAttribute("aria-current", "page");
    else button.removeAttribute("aria-current");
  }
  byId(page === "spatial" ? "spatial-boundary-host" : "project-boundary-host").append(byId("boundary-card"));
  if (page === "project") {
    void readWorkflowGuide();
    if (byId("management-options").open) void readManagement();
  }
  if (page === "departure") void showDeparture();
  if (page === "spatial") void showSpatial();
  if (page === "field") void readFieldWorkspace();
  if (page === "processing" || page === "quality") void readProcessingWorkspace();
  if (page === "oasis") void readOasisWorkspace();
  if (page === "archive") void readArchive();
  if (page === "formal") renderFormal();
  if (page === "ties") render();
}

function renderWorkspace() {
  const state = workspaceState;
  if (!state) return;
  const area = state.area;
  const project = byId("project-picker"), workarea = byId("area-card");
  project.querySelector("summary").textContent = state.project ? "切换项目" : "打开项目";
  workarea.querySelector("summary").textContent = area ? "切换工区" : "选择工区";
  byId("project-page").classList.toggle("workflow-ready", Boolean(area));
  byId("project-name").textContent = state.project?.displayName ?? "未打开";
  byId("project-name").title = state.project?.root ?? "";
  byId("area-name").textContent = area?.name ?? (state.legacyStart && model ? model.area : "未选择");
  byId("area-card").hidden = !state.project;
  byId("management-options").hidden = !state.project;
  byId("management-panel").hidden = !state.project;
  byId("area-form").hidden = state.areas.length === 0;
  byId("workarea-create").hidden = state.areas.length > 0;
  byId("nav-archive").disabled = !state.project;
  byId("nav-departure").disabled = !state.project;
  byId("nav-spatial").disabled = !area;
  byId("nav-field").disabled = !area;
  byId("nav-processing").disabled = !area;
  byId("nav-oasis").disabled = !area;
  byId("nav-quality").disabled = !area;
  byId("boundary-card").hidden = !area;
  byId("nav-formal").disabled = !area;
  byId("nav-ties").disabled = !state.hasRoute;
  byId("continue-formal").disabled = !area?.boundary && !state.hasRoute;
  byId("generate-formal").disabled = !area?.boundary || workspaceBusy;
  byId("bound-state").textContent = area?.boundary ? "已绑定 " + area.boundary : "请导入本工区边界。";
  byId("boundary-meridian").value = area?.meridian ?? "";
  byId("boundary-file").value = "";
  const root = byId("project-root");
  if (state.project) root.value = state.project.root;
  const recent = byId("recent-projects");
  recent.replaceChildren();
  for (const path of state.recent) {
    if (path === state.project?.root) continue;
    const button = document.createElement("button");
    button.type = "button";
    button.className = "link";
    button.textContent = path.split(/[\\/]/).filter(Boolean).at(-1) ?? path;
    button.title = path;
    button.onclick = () => openWorkspaceProject(path);
    recent.append(button);
  }
  const areas = byId("workarea-select");
  areas.replaceChildren(new Option("选择工区", ""), ...state.areas.map(item => new Option(item.name, item.id)));
  areas.value = area?.id ?? "";
  const routes = byId("existing-route");
  const prior = routes.value;
  routes.replaceChildren(...state.routes.map(item => new Option(item.name, item.id)));
  const activeRoute = state.routes.find(item =>
    state.activeRoute?.replaceAll("\\", "/").endsWith("/" + item.id.replaceAll("\\", "/")));
  if (activeRoute) routes.value = activeRoute.id;
  else if (state.routes.some(item => item.id === prior)) routes.value = prior;
  byId("existing-route-form").hidden = state.routes.length === 0;
}

async function workspaceAction(operation) {
  if (workspaceBusy || busy || stopped) return;
  workspaceBusy = true;
  workspaceNotice();
  byId("generate-formal").disabled = true;
  try { await operation(); }
  catch (failure) {
    workspaceNotice(failure.message);
    if (failure.status === 409) byId("reset").focus();
  } finally {
    workspaceBusy = false;
    byId("generate-formal").disabled = !workspaceState?.area?.boundary;
  }
}

function canChangeDesign() {
  if (checklistDirty && !window.confirm("放弃尚未保存的设备清点修改？")) return false;
  if (processingDirty && !window.confirm("放弃尚未保存的分线核验？")) return false;
  return !model?.draft || window.confirm("放弃当前尚未保存的切割线预览？");
}

function resetWorkspaceRoute() {
  model = active = formalActive = savedRevision = undefined;
  setPlacement(null);
  zoom = 1;
  panX = panY = 0;
  for (const name of ["result", "formal-result"]) byId(name).hidden = true;
  render();
  renderFormal();
  byId("formal-parameters").open = true;
}

function applyWorkspace(value, route) {
  const same = workspaceState?.context === value.context;
  workspaceState = value;
  if (!same) {
    resetWorkspaceRoute();
    resetArchive();
    resetSpatialDeparture();
    resetFormalTools();
    resetField();
    resetProcessing();
    resetOasis();
    byId("project-picker").open = !value.project;
    byId("area-card").open = !value.area;
    management = undefined;
  }
  if (route) {
    attachModel(route);
    loadFormalParameters();
  }
  renderWorkspace();
  if (workspacePage === "project" && !same) void readWorkflowGuide();
}

async function showOpenedProject(state) {
  if (state.areas.length === 1) {
    state = await api("workspace/workarea", { context: state.context, id: state.areas[0].id });
  }
  applyWorkspace(state);
  showWorkspacePage("project");
  if (!state.area) focusWorkflow(state.areas.length ? "workarea-select" : "workarea-create");
}

function openWorkspaceProject(path) {
  if (!canChangeDesign()) return;
  return workspaceAction(async () => {
    await showOpenedProject(await api("workspace/open", { path, context: workspaceState.context }));
  });
}

async function refreshWorkspace(initial = false) {
  if (!initial && !canChangeDesign()) return;
  return workspaceAction(async () => {
    const state = await api("workspace");
    applyWorkspace(state);
    if (state.hasRoute) {
      attachModel(await api("project"));
      loadFormalParameters();
      renderWorkspace();
    }
    if (initial) showWorkspacePage(state.hasRoute && state.legacyStart ? "ties" : "project");
    else if ((!state.project && workspacePage === "archive") || (!state.area && ["formal", "field", "spatial", "processing", "oasis", "quality"].includes(workspacePage)) || (!state.hasRoute && workspacePage === "ties")) showWorkspacePage("project");
    else showWorkspacePage(workspacePage);
  });
}

byId("nav-project").onclick = () => { workspaceNotice(); showWorkspacePage("project"); };
byId("nav-departure").onclick = () => { workspaceNotice(); showWorkspacePage("departure"); };
byId("nav-spatial").onclick = () => { workspaceNotice(); showWorkspacePage("spatial"); };
byId("nav-formal").onclick = byId("continue-formal").onclick = () => { workspaceNotice(); showWorkspacePage("formal"); };
byId("nav-ties").onclick = byId("continue-ties").onclick = () => { workspaceNotice(); showWorkspacePage("ties"); };
byId("management-options").addEventListener("toggle", () => {
  if (byId("management-options").open) void readManagement();
});
byId("project-browse").onclick = () => {
  if (!workspaceState || !canChangeDesign()) return;
  void workspaceAction(async () => {
    workspaceNotice("请在弹出的窗口中选择项目文件夹。");
    const result = await api("workspace/browse", { context: workspaceState.context });
    workspaceNotice();
    if (!result.canceled) await showOpenedProject(result.opened);
  });
};
byId("project-form").onsubmit = event => {
  event.preventDefault();
  void openWorkspaceProject(byId("project-root").value);
};
byId("area-form").onsubmit = event => {
  event.preventDefault();
  if (!canChangeDesign()) return;
  void workspaceAction(async () => {
    const state = await api("workspace/workarea", { context: workspaceState.context, id: byId("workarea-select").value });
    applyWorkspace(state);
    if (byId("management-options").open) void readManagement();
  });
};
byId("boundary-file").onchange = event => {
  if (/\.ply$/i.test(event.currentTarget.files[0]?.name ?? "") && !byId("boundary-meridian").value)
    byId("boundary-advanced").open = true;
};
byId("boundary-form").onsubmit = event => {
  event.preventDefault();
  if (!canChangeDesign()) return;
  const data = new FormData(event.currentTarget);
  data.set("context", workspaceState.context);
  void workspaceAction(async () => {
    applyWorkspace(await api("workspace/boundary", data));
    if (workspacePage === "spatial") await showSpatial();
    byId("continue-formal").focus();
  });
};
byId("formal-form").onsubmit = event => {
  event.preventDefault();
  if (!canChangeDesign()) return;
  const fields = event.currentTarget.elements;
  const input = {
    context: workspaceState.context, azimuth: fields.azimuth.valueAsNumber, spacingM: fields.spacingM.valueAsNumber,
    maxSortieKm: fields.maxSortieKm.valueAsNumber, startDirection: Number(fields.startDirection.value),
    initialLine: fields.initialLine.valueAsNumber, lineStep: fields.lineStep.valueAsNumber,
    splitGaps: fields.gapMode.value === "split", connectGaps: fields.gapMode.value === "connect",
    checkTerrain: fields.checkTerrain.checked, partitions: fields.partitions.valueAsNumber,
    reviewGaps: fields.gapMode.value === "review", partitionAxis: Number(fields.partitionAxis.value)
  };
  void workspaceAction(async () => {
    input.partitionCuts = parsePartitionCuts(fields.partitionCuts.value);
    input.endpointCsv = await formalSource();
    const next = await api("workspace/generate", input);
    applyFormalBuild(next, input);
  });
};
byId("existing-route-form").onsubmit = event => {
  event.preventDefault();
  if (!canChangeDesign()) return;
  void workspaceAction(async () => {
    const next = await api("workspace/open-route", { context: workspaceState.context, id: byId("existing-route").value });
    applyWorkspace(next.workspace, next.route);
    renderFormal();
  });
};
byId("formal-export").onclick = () => {
  if (!model?.formal?.canExport) return;
  openDialog("导出正式航线 KML", '<form><p class="dialog-message">每个正式架次生成一个 KML 文件。</p>' +
    '<div class="export-pick">' + model.formal.sorties.map(flight =>
      '<label><input type="checkbox" name="formalSortie" checked value="' + escapeHtml(flight.id) + '"><strong>' +
      escapeHtml(flight.id) + '</strong><span>' + length(flight.meters) + '</span></label>').join("") + '</div>' +
    kmlHeightFields("withHeight", "height", "formal-export-terrain") +
    '<div class="dialog-error" role="alert"></div><div class="dialog-actions">' +
    '<button type="submit" class="button primary">导出 KML</button></div></form>', async input => {
      const includeElevation = input.has("withHeight");
      const sorties = input.getAll("formalSortie");
      if (!sorties.length) throw new Error("请选择至少一个正式架次。");
      const output = await api("workspace/export-formal", {
        revision: model.revision, includeElevation, sorties, aglM: includeElevation ? Number(input.get("height")) : null
      });
      dialog.close();
      renderExport(output, "正式航线 KML", "formal-result");
    });
  bindKmlHeight("withHeight", "height");
};

function loadFormalParameters() {
  const formal = model?.formal;
  if (!formal?.sorties.length) return;
  const fields = byId("formal-form").elements;
  for (const name of ["azimuth", "spacingM", "maxSortieKm", "initialLine", "lineStep"])
    fields[name].value = formal[name] ?? fields[name].defaultValue;
  const corner = ["西南", "西北", "东南", "东北"].findIndex(label => formal.startDirection?.includes(label));
  fields.startDirection.value = String(Math.max(0, corner));
  byId("formal-parameters").open = false;
}

function renderFormal() {
  const flights = model?.formal?.sorties ?? [];
  const box = byId("formal-results-card");
  box.hidden = flights.length === 0;
  byId("formal-map-empty").hidden = Boolean(model);
  byId("formal-map-label").textContent = model ? model.mains.length + " 段正式测线 · " + flights.length + " 架次" : "";
  if (!flights.some(flight => flight.id === formalActive)) formalActive = flights[0]?.id;
  const over = flights.some(flight => flight.overLimit);
  byId("formal-export").disabled = !model?.formal?.canExport || over;
  byId("formal-over-limit").hidden = !over;
  byId("formal-edit").disabled = !flights.find(flight => flight.id === formalActive)?.canEdit;
  const list = byId("formal-sorties");
  list.replaceChildren(...flights.map(flight => {
    const button = document.createElement("button");
    button.type = "button";
    button.className = "sortie";
    button.dataset.formalFlight = flight.id;
    button.setAttribute("aria-pressed", String(flight.id === formalActive));
    const label = document.createElement("strong");
    label.textContent = flight.id;
    const distance = document.createElement("span");
    distance.textContent = length(flight.meters) + (flight.overLimit ? " · 超限" : "");
    button.append(label, distance);
    button.onclick = () => {
      formalActive = flight.id;
      byId("formal-edit").disabled = !flight.canEdit;
      for (const item of list.children)
        item.setAttribute("aria-pressed", String(item.dataset.formalFlight === formalActive));
      drawFormal();
    };
    return button;
  }));
  drawFormal();
}

function drawFormal() {
  const width = formalCanvas.clientWidth, height = formalCanvas.clientHeight;
  if (!width || !height) return;
  const ratio = window.devicePixelRatio || 1;
  formalCanvas.width = width * ratio;
  formalCanvas.height = height * ratio;
  formalMap.setTransform(ratio, 0, 0, ratio, 0, 0);
  if (!model?.polygons.length) return;
  const rings = model.polygons.flatMap(polygon => [polygon.outerRing, ...polygon.holes]);
  const selected = model.formal?.sorties.find(flight => flight.id === formalActive);
  const points = rings.flat().concat(selected?.points ?? []);
  const bounds = points.reduce((box, point) => ({
    left: Math.min(box.left, point.x), right: Math.max(box.right, point.x),
    bottom: Math.min(box.bottom, point.y), top: Math.max(box.top, point.y)
  }), { left: Infinity, right: -Infinity, bottom: Infinity, top: -Infinity });
  const scale = Math.min((width - 32) / Math.max(1, bounds.right - bounds.left),
    (height - 32) / Math.max(1, bounds.top - bounds.bottom));
  const x = value => width / 2 + (value - (bounds.left + bounds.right) / 2) * scale;
  const y = value => height / 2 - (value - (bounds.bottom + bounds.top) / 2) * scale;
  function trace(path) {
    formalMap.moveTo(x(path[0].x), y(path[0].y));
    for (const point of path.slice(1)) formalMap.lineTo(x(point.x), y(point.y));
  }
  formalMap.beginPath();
  for (const ring of rings) { trace(ring); formalMap.closePath(); }
  formalMap.fillStyle = "#f7faf4";
  formalMap.fill("evenodd");
  formalMap.lineWidth = 1.2;
  formalMap.strokeStyle = "#456057";
  formalMap.stroke();
  formalMap.beginPath();
  for (const line of model.mains) trace([line.start, line.end]);
  formalMap.lineWidth = 1;
  formalMap.strokeStyle = "#91a59a";
  formalMap.stroke();
  if (selected?.points.length) {
    formalMap.beginPath();
    trace(selected.points);
    formalMap.strokeStyle = "#087258";
    formalMap.lineWidth = 2.5;
    formalMap.stroke();
  }
}

new ResizeObserver(drawFormal).observe(formalCanvas);
