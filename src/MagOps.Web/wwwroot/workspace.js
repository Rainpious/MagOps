"use strict";

const byId = id => document.getElementById(id);
const canvas = byId("map");
const map = canvas.getContext("2d");
const token = location.hash.slice(1);
const dialog = byId("modal");
const escapeHtml = value => String(value).replace(/[&<>"']/g, character =>
  ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[character]));
const length = meters => meters >= 1000 ? (meters / 1000).toFixed(2) + " km" : Math.round(meters) + " m";

let model, active, placing, camera, pointer, savedRevision;
let zoom = 1, panX = 0, panY = 0, busy = false, dragged = false, stopped = false;
let background = false;
class ApiError extends Error {
  constructor(message, status) {
    super(message);
    this.status = status;
  }
}
let targets = [];

async function api(path, body, signal) {
  const headers = { "X-MagOps-Session": token };
  if (workspaceState) headers["X-MagOps-Workspace"] = workspaceState.context;
  const isForm = body instanceof FormData;
  if (body !== undefined && !isForm) headers["Content-Type"] = "application/json";
  const response = await fetch("/api/" + path, {
    headers, signal, method: body === undefined ? "GET" : "POST", body: isForm ? body : JSON.stringify(body)
  });
  if (response.ok) return response.json();
  const problem = await response.json().catch(() => ({}));
  throw new ApiError(problem.error || (response.status === 403 ? "请使用启动程序打开的网页地址。" : "读取或写入工程失败。"), response.status);
}

function notice(message = "", retry = false) {
  byId("notice-text").textContent = message;
  byId("notice").hidden = !message;
  byId("reload-conflict").hidden = !retry;
}

function showError(error) {
  notice(error.message, [400, 409].includes(error.status));
}

function render() {
  const status = byId("save-status");
  status.textContent = model?.draft ? "未保存" : model ?
    model.revision === savedRevision ? "已保存" : "已读取工程" : "正在读取工程";
  status.dataset.kind = model?.draft ? "draft" : "saved";
  const primary = byId("primary");
  primary.disabled = !model || busy || Boolean(placing) || stopped;
  primary.textContent = model?.draft ? "保存设计" : model?.sorties.length ? "导出作业 KML" : "布设切割线";
  byId("layout").disabled = !model || busy || stopped;
  byId("reset").disabled = busy || stopped;
  byId("stop-workspace").hidden = !background || stopped;
  byId("stop-workspace").disabled = busy;
  const desktop = byId("open-desktop");
  desktop.hidden = !model?.canOpenDesktop || stopped;
  desktop.disabled = busy || Boolean(model?.draft || placing);
  desktop.title = model?.draft ? "先保存设计，再打开同一工程" : "在 WPF 中打开当前已保存的航线工程";
  if (!model) { byId("advanced-editor").hidden = true; return; }

  byId("project-name").textContent = model.project;
  byId("project-name").title = model.project;
  byId("project-file").textContent = model.projectFile;
  byId("project-file").title = model.projectFile;
  byId("area-name").textContent = model.area;
  byId("boundary-name").textContent = model.boundary;
  byId("boundary-name").title = model.boundary;
  byId("mains-count").textContent = model.mains.length + " 段";
  byId("tie-metric").innerHTML = "切割线 <strong>" + model.lines.length + " 条</strong>";
  byId("sortie-caption").hidden = model.sorties.length === 0;
  byId("sortie-empty").hidden = model.sorties.length > 0;
  byId("sorties").innerHTML = model.sorties.map(flight => {
    const pair = flight.legs.map(leg => leg.motherName).join(" / ");
    return `<button class="sortie" data-flight="${escapeHtml(flight.id)}" aria-pressed="${flight.id === active}"
      title="${escapeHtml(pair)}"><strong>${escapeHtml(flight.id)}</strong><span class="sortie-pair">${escapeHtml(pair)}</span>
      <span class="sortie-distance">${length(flight.flightM)}</span></button>`;
  }).join("");
  renderDetails();
  renderEditors();
  draw();
}

function renderDetails() {
  const flight = model.sorties.find(item => item.id === active);
  const card = byId("details");
  card.hidden = !flight;
  if (!flight) return;
  const involved = model.lines.filter(line => flight.legs.some(leg => leg.motherId === line.id));
  card.innerHTML = `<div class="details-title"><h2>飞行顺序</h2><span id="active-sortie" class="quiet-id">${escapeHtml(flight.id)}</span></div>
    <ol class="steps">${flight.steps.map((step, index) => `<li class="step ${step.isConnector ? "connector" : ""}">
      <span class="step-number" aria-hidden="true">${index + 1}</span><span>${escapeHtml(step.label)}</span>
      <span class="step-length">${length(step.distanceM)}</span></li>`).join("")}</ol>
    <div class="kv"><span>作业航程</span><strong>${length(flight.workM)}</strong></div>
    <div class="kv"><span>预计飞行（含往返）</span><strong>${length(flight.flightM)}</strong></div>
    <details class="detail-extra"><summary>覆盖、外延与续航</summary>
      <div class="kv"><span>达到两次交会</span><strong>${model.covered} / ${model.coverageTotal}</strong></div>
      <div class="kv"><span>计入续航的航程</span><strong>${length(flight.totalM)} / ${length(flight.limitM)}</strong></div>
      ${involved.map(line => `<div class="kv"><span>${escapeHtml(line.name)} · 区内 / 外延</span><strong>
      ${length(line.insideM)} / ${length(line.extensionM)}</strong></div>`).join("")}
    </details>`;
}

function attachModel(next) {
  model = next;
  if (!model.sorties.some(flight => flight.id === active)) active = model.sorties[0]?.id;
  notice([
    model.stale ? `${model.stale} 条旧切割线使用了之前的边界或正式测线，请在 WPF 复核后再使用。` : "",
    model.pending ? `${model.pending} 个子区的正式测线尚未生成。` : ""
  ].filter(Boolean).join(" "));
  render();
}

async function run(operation, error = showError) {
  if (busy) return;
  busy = true;
  render();
  try { await operation(); }
  catch (failure) { error(failure); }
  finally { busy = false; render(); }
}

function openDialog(title, contents, onSubmit) {
  byId("modal-title").textContent = title;
  byId("modal-content").innerHTML = contents;
  const form = dialog.querySelector("form");
  const error = form.querySelector(".dialog-error");
  const submit = form.querySelector("button[type=submit]");
  form.addEventListener("submit", event => {
    event.preventDefault();
    const input = new FormData(form);
    submit.disabled = true;
    error.textContent = "";
    void run(async () => {
      try { await onSubmit(input); }
      finally { submit.disabled = false; }
    }, failure => {
      error.textContent = failure.message;
      if (failure.status === 409) {
        dialog.close();
        showError(failure);
      }
    });
  });
  dialog.showModal();
}

const cancelButton = '<button type="button" class="button" data-close-dialog>取消</button>';
const errorOutput = '<output class="dialog-error" aria-live="polite"></output>';

function showLayout() {
  openDialog("布设切割线", `<form><p class="soft">每组两条，垂直正式测线（${model.bearing.toFixed(1)}°）。</p>
    <div class="form-options">
      <label>组数<input name="groups" type="number" required min="1" max="500" value="${model.groups}"></label>
      <label>组内间距（m）<input name="interval" type="number" required min="0.01" step="any" value="${model.interval}"></label>
      <label class="choice"><input name="mode" type="radio" value="center" checked>居中布设</label>
      <label class="choice"><input name="mode" type="radio" value="map">在图上点选第一条线的位置</label>
      ${model.canReplaceLegacy ? '<label class="choice"><input name="legacy" type="checkbox">用最近的旧线组重排</label>' : ""}
    </div>
    <details class="advanced-form"><summary>方位、外延与布设依据</summary>
      <div class="form-options">${geometryFields(model.geometry)}</div>
    </details>
    <p class="soft">居中重排会更新上一批居中线组。</p>
    ${errorOutput}<div class="dialog-actions">${cancelButton}<button type="submit" class="button primary">预览布设</button></div></form>`,
    async input => {
      const layout = { revision: model.revision, groups: Number(input.get("groups")), intervalM: Number(input.get("interval")),
        replaceLegacy: input.has("legacy"), draft: model.draft, settings: readGeometry(input) };
      if (input.get("mode") === "map") {
        dialog.close();
        setPlacement(layout);
        return;
      }
      if (await preview(layout)) dialog.close();
    });
}

async function preview(settings) {
  let next = await api("layout", settings);
  if (next.review) {
    if (!window.confirm("以下切割线已有人工定位或切点，重排会改变位置。继续？\n" + next.review.join("、"))) return false;
    next = await api("layout", { ...settings, reviewEdits: true });
  }
  byId("result").hidden = true;
  attachModel(next);
  return true;
}

function setPlacement(settings) {
  placing = settings;
  byId("map-shell").classList.toggle("is-placing", Boolean(settings));
  byId("hint").hidden = !settings;
  if (settings) byId("placement-instruction").textContent = settings.instruction ?? "点击工区内的位置布设首条线。";
  render();
}

function kmlHeightFields(choice, height, id) {
  const profile = model.kmlProfile;
  const checked = profile.includeElevation;
  return `<div class="form-options">
    <label class="choice"><input type="checkbox" name="${choice}" id="${id}" ${checked ? "checked" : ""}
      ${profile.hasTerrain || checked ? "" : "disabled"}>按地形换算绝对高程</label>
    <small class="soft">地形来源 ${escapeHtml(profile.terrainSource || "尚未绑定")}</small>
    <label data-kml-height ${checked ? "" : "hidden"}>目标离地高（m）<input type="number" name="${height}" min="0" step="any"
      ${checked ? "required" : "disabled"} value="${Number(profile.aglM)}"></label>
    <small class="soft" data-kml-mode>${checked ? "KML 写入绝对高程" : "KML 不写高程"}</small></div>`;
}

function bindKmlHeight(choice, height) {
  const fields = dialog.querySelector("form").elements;
  fields[choice].onchange = () => {
    const checked = fields[choice].checked;
    fields[height].disabled = !checked;
    fields[height].required = checked;
    fields[height].closest("[data-kml-height]").hidden = !checked;
    dialog.querySelector("[data-kml-mode]").textContent = checked ? "KML 写入绝对高程" : "KML 不写高程";
  };
}

function showExport() {
  openDialog("导出作业 KML", `<form><p class="soft">每架次一个文件，包含切割线执行段与线间直连。</p>
    <div class="export-pick">${model.sorties.map(flight => `<label>
      <input type="checkbox" name="sortie" value="${escapeHtml(flight.id)}" checked><strong>${escapeHtml(flight.id)}</strong>
      <span>${length(flight.workM)}</span></label>`).join("")}</div>
    ${kmlHeightFields("terrain", "agl", "export-terrain")}
    ${errorOutput}<div class="dialog-actions">${cancelButton}<button type="submit" class="button primary">导出 KML</button></div></form>`,
    async input => {
      const sorties = input.getAll("sortie");
      if (!sorties.length) throw new Error("请选择至少一个架次。");
      const output = await api("export", { revision: model.revision, sorties,
        includeElevation: input.has("terrain"), aglM: input.has("agl") ? Number(input.get("agl")) : null });
      dialog.close();
      renderExport(output, `已导出 ${output.files.length} 个架次`);
    });
  bindKmlHeight("terrain", "agl");
}

function renderExport(output, label, target = "result") {
  const result = byId(target);
  result.innerHTML = `<p>${escapeHtml(label)} · ${escapeHtml(output.directory)}</p>`;
  if (output.profile) {
    model.kmlProfile = output.profile;
    const detail = document.createElement("div");
    detail.className = "soft";
    detail.textContent = output.profile.includeElevation
      ? `绝对高程 · 离地 ${output.profile.aglM} m · ${output.profile.terrainSource}` : "无高程";
    result.append(detail);
  }
  const addDownload = (file, element) => {
    element.className = "link";
    element.textContent = "下载 " + file;
    element.addEventListener("click", async event => {
      event.preventDefault();
      try {
        const response = await fetch(`/api/kml/${output.batch}/${encodeURIComponent(file)}`, { headers: { "X-MagOps-Session": token } });
        if (!response.ok) throw new Error("无法读取已导出的文件。");
        const url = URL.createObjectURL(await response.blob());
        const link = document.createElement("a");
        link.href = url;
        link.download = file;
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
      } catch (failure) {
        if (target === "result") notice(failure.message);
        else workspaceNotice(failure.message);
      }
    });
    result.append(element);
  };
  output.files.forEach(file => addDownload(file, document.createElement("button")));
  if (output.details) {
    const link = document.createElement("a");
    link.href = "#";
    addDownload(output.details, link);
  }
  result.hidden = false;
}

function draw() {
  const width = canvas.clientWidth, height = canvas.clientHeight;
  if (!width || !height) return;
  const ratio = window.devicePixelRatio || 1;
  const pixels = [Math.round(width * ratio), Math.round(height * ratio)];
  if (canvas.width !== pixels[0] || canvas.height !== pixels[1]) {
    canvas.width = pixels[0]; canvas.height = pixels[1];
  }
  map.setTransform(ratio, 0, 0, ratio, 0, 0);
  map.fillStyle = "#eaf0e6";
  map.fillRect(0, 0, width, height);
  if (!model) return;

  const points = model.polygons.flatMap(polygon => polygon.outerRing)
    .concat(model.sorties.flatMap(flight => flight.legs.flatMap(leg => [leg.start, leg.end])));
  const [left, right, bottom, top] = points.reduce(([loX, hiX, loY, hiY], point) => [
    Math.min(loX, point.x), Math.max(hiX, point.x), Math.min(loY, point.y), Math.max(hiY, point.y)
  ], [Infinity, -Infinity, Infinity, -Infinity]);
  const scale = zoom * Math.min(Math.max(1, width - 92) / Math.max(right - left, 1),
    Math.max(1, height - 56) / Math.max(top - bottom, 1));
  const originX = (width - (right - left) * scale) / 2 + panX;
  const originY = (height - (top - bottom) * scale) / 2 + panY;
  camera = { scale, originX, originY, left, top };
  const project = point => ({ x: originX + (point.x - left) * scale, y: originY + (top - point.y) * scale });
  const stroke = (a, b, color, weight, dash = []) => {
    map.beginPath(); map.moveTo(a.x, a.y); map.lineTo(b.x, b.y);
    map.strokeStyle = color; map.lineWidth = weight; map.setLineDash(dash); map.stroke();
  };

  const rawStep = 54 / scale;
  const magnitude = Math.pow(10, Math.floor(Math.log10(rawStep)));
  const stepM = [1, 2, 5, 10].map(factor => factor * magnitude).find(step => step > rawStep);
  const stepPx = stepM * scale;
  for (let x = ((originX % stepPx) + stepPx) % stepPx; x < width; x += stepPx)
    stroke({ x, y: 0 }, { x, y: height }, "#dce5d9", 1);
  for (let y = ((originY % stepPx) + stepPx) % stepPx; y < height; y += stepPx)
    stroke({ x: 0, y }, { x: width, y }, "#dce5d9", 1);

  function ring(points) {
    points.forEach((point, index) => {
      const p = project(point);
      if (index === 0) map.moveTo(p.x, p.y); else map.lineTo(p.x, p.y);
    });
    map.closePath();
  }
  for (const polygon of model.polygons) {
    map.beginPath();
    ring(polygon.outerRing);
    polygon.holes.forEach(ring);
    map.fillStyle = "#f7faf3"; map.fill("evenodd");
    map.setLineDash([]); map.strokeStyle = "#456057"; map.lineWidth = 1.7; map.stroke();
  }
  if (byId("layer-formal").checked)
    model.mains.forEach(line => stroke(project(line.start), project(line.end), "#9aafa6", .8));

  const current = model.sorties.find(flight => flight.id === active);
  targets = [];
  function paintFlight(flight, selected) {
    const color = selected ? "#087258" : "#537c99";
    flight.legs.forEach((leg, index) => {
      const a = project(leg.start), b = project(leg.end);
      if (index > 0) {
        const prev = project(flight.legs[index - 1].end);
        stroke(prev, a, selected ? "#8d5591" : "#997ca4", selected ? 2.5 : 1.4, [5, 4]);
        targets.push({ id: flight.id, a: prev, b: a });
      }
      stroke(a, b, color, selected ? 3.25 : 1.85);
      targets.push({ id: flight.id, motherId: leg.motherId, a, b });
      const distance = Math.hypot(b.x - a.x, b.y - a.y);
      if (distance < 24) return;
      const dx = (b.x - a.x) / distance, dy = (b.y - a.y) / distance;
      const tip = { x: a.x + dx * distance * .68, y: a.y + dy * distance * .68 };
      const size = selected ? 7 : 5;
      map.beginPath(); map.moveTo(tip.x, tip.y);
      map.lineTo(tip.x - size * dx + 3.5 * dy, tip.y - size * dy - 3.5 * dx);
      map.lineTo(tip.x - size * dx - 3.5 * dy, tip.y - size * dy + 3.5 * dx);
      map.closePath(); map.fillStyle = color; map.fill();
    });
    if (selected) {
      const base = project(flight.launchRecovery);
      if (byId("layer-return").checked) {
        stroke(base, project(flight.legs[0].start), "#596d7a", 1.4, [3, 3]);
        stroke(project(flight.legs.at(-1).end), base, "#596d7a", 1.4, [3, 3]);
      }
      map.beginPath(); map.arc(base.x, base.y, 4, 0, Math.PI * 2);
      map.fillStyle = "#ffffff"; map.fill();
      map.strokeStyle = color; map.lineWidth = 1.5; map.stroke();
    }
  }
  model.sorties.filter(flight => flight !== current).forEach(flight => paintFlight(flight, false));
  if (current) paintFlight(current, true);
  if (byId("layer-cuts").checked)
    for (const line of model.lines) {
      const a = line.approach.start, b = line.departure.end;
      for (const cut of line.cutFractions) {
        const p = project({ x: a.x + (b.x - a.x) * cut, y: a.y + (b.y - a.y) * cut });
        map.beginPath(); map.arc(p.x, p.y, 4, 0, Math.PI * 2);
        map.fillStyle = "#fff8e5"; map.fill();
        map.strokeStyle = "#9a6221"; map.lineWidth = 1.5; map.stroke();
      }
    }

  map.fillStyle = "#38594d"; map.font = "12px Segoe UI, sans-serif";
  map.fillText("北", 20, 24);
  stroke({ x: 26, y: 49 }, { x: 26, y: 30 }, "#38594d", 1.8);
  stroke({ x: 21, y: 37 }, { x: 26, y: 30 }, "#38594d", 1.8);
  stroke({ x: 31, y: 37 }, { x: 26, y: 30 }, "#38594d", 1.8);
  stroke({ x: 18, y: height - 17 }, { x: 18 + stepPx, y: height - 17 }, "#38594d", 2);
  map.fillText(length(stepM), 18, height - 22);
}

function mapPoint(event) {
  const bounds = canvas.getBoundingClientRect();
  return { x: event.clientX - bounds.left, y: event.clientY - bounds.top };
}

function hit(point) {
  let best = 9, found;
  for (const target of targets) {
    const {a, b} = target;
    const dx = b.x - a.x, dy = b.y - a.y;
    const t = Math.max(0, Math.min(1, ((point.x - a.x) * dx + (point.y - a.y) * dy) / (dx * dx + dy * dy || 1)));
    const distance = Math.hypot(point.x - a.x - t * dx, point.y - a.y - t * dy);
    if (distance <= best) { best = distance; found = target; }
  }
  return found;
}

function select(id, reveal = false) {
  if (!model.sorties.some(flight => flight.id === id)) return;
  active = id;
  focusSortieLine(id);
  byId("sorties").querySelectorAll("[data-flight]").forEach(button => {
    const selected = button.dataset.flight === active;
    button.setAttribute("aria-pressed", String(selected));
    if (selected && reveal) {
      const parent = byId("sorties");
      if (button.offsetTop < parent.offsetTop + parent.scrollTop || button.offsetTop + button.offsetHeight > parent.offsetTop + parent.scrollTop + parent.clientHeight)
        button.scrollIntoView({ block: "nearest" });
    }
  });
  renderDetails();
  renderEditors();
  draw();
}

canvas.addEventListener("pointerdown", event => {
  if (event.button !== 0 || placing || !model) return;
  pointer = mapPoint(event);
  dragged = false;
  canvas.setPointerCapture(event.pointerId);
});
canvas.addEventListener("pointerup", () => { pointer = null; });
canvas.addEventListener("pointercancel", () => { pointer = null; dragged = false; });
canvas.addEventListener("pointermove", event => {
  if (placing) return;
  const point = mapPoint(event);
  if (pointer && (dragged || Math.hypot(point.x - pointer.x, point.y - pointer.y) > 3)) {
    dragged = true;
    panX += point.x - pointer.x; panY += point.y - pointer.y;
    pointer = point;
    draw();
  }
  canvas.style.cursor = dragged && pointer ? "grabbing" : hit(point) ? "pointer" : "";
});
canvas.addEventListener("click", event => {
  if (!camera || !model || busy || dragged) { dragged = false; return; }
  const point = mapPoint(event);
  if (placing) {
    const world = { x: camera.left + (point.x - camera.originX) / camera.scale, y: camera.top - (point.y - camera.originY) / camera.scale };
    void run(async () => {
      if (placing.action) {
        const next = await placing.action(world);
        setPlacement(next ?? null);
      } else if (await preview({ ...placing, point: world })) setPlacement(null);
    });
  } else {
    const selected = hit(point);
    if (selected) {
      if (selected.motherId) editedLineId = selected.motherId;
      select(selected.id, true);
    }
  }
});

byId("sorties").addEventListener("click", event => {
  const button = event.target.closest("[data-flight]");
  if (button) select(button.dataset.flight);
});
byId("zoom-in").onclick = () => { zoom = Math.min(16, zoom * 1.35); draw(); };
byId("zoom-out").onclick = () => { zoom = Math.max(.35, zoom / 1.35); draw(); };
byId("zoom-reset").onclick = () => { zoom = 1; panX = panY = 0; draw(); };
byId("layers").onclick = () => {
  const panel = byId("layers-pop");
  panel.hidden = !panel.hidden;
  byId("layers").setAttribute("aria-expanded", String(!panel.hidden));
};
for (const id of ["layer-formal", "layer-cuts", "layer-return"]) byId(id).onchange = draw;
byId("reset").onclick = () => refreshWorkspace();
byId("reload-conflict").onclick = () => refreshWorkspace();
byId("cancel-placement").onclick = () => { setPlacement(null); notice(); };
byId("open-desktop").onclick = () => run(async () => {
  const result = await api("open-desktop", { revision: model.revision });
  notice(result.message);
});
byId("stop-workspace").onclick = () => {
  if (model?.draft && !window.confirm("放弃布设预览并关闭网页工作台？")) return;
  return run(async () => {
    const result = await api("stop", {});
    model = undefined;
    placing = undefined;
    stopped = true;
    for (const id of ["project-page", "archive-page", "departure-page", "spatial-page", "formal-page", "route-page", "field-page", "processing-page", "quality-page"]) byId(id).hidden = true;
    for (const id of ["nav-project", "nav-archive", "nav-departure", "nav-spatial", "nav-formal", "nav-ties", "nav-field", "nav-processing", "nav-quality", "reset"]) byId(id).disabled = true;
    workspaceNotice(result.message);
  }, failure => workspaceNotice(failure.message));
};
byId("layout").onclick = () => { setPlacement(null); showLayout(); };
byId("modal-x").onclick = () => dialog.close();
dialog.addEventListener("click", event => { if (event.target.closest("[data-close-dialog]")) dialog.close(); });
document.addEventListener("keydown", event => { if (event.key === "Escape" && placing) setPlacement(null); });
byId("primary").onclick = () => {
  if (model.draft) void run(async () => {
    const saved = await api("save", { draft: model.draft });
    savedRevision = saved.revision;
    attachModel(saved);
  });
  else if (model.sorties.length) showExport();
  else showLayout();
};

document.addEventListener("DOMContentLoaded", () => {
  new ResizeObserver(draw).observe(canvas);
  void api("host").then(host => { background = host.background; render(); }).catch(() => {});
  void refreshWorkspace(true);
});
