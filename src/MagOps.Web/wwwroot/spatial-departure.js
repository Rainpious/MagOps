"use strict";

let departure, checklist, profileData, spatial, coordinateDraft;
let checklistDirty = false;

function resetSpatialDeparture() {
  departure = checklist = profileData = spatial = coordinateDraft = undefined;
  checklistDirty = false;
  byId("checklist-card").hidden = true;
  byId("spatial-results").hidden = true;
  byId("equipment-rows").replaceChildren();
  byId("spatial-convert").reset();
  setAutoProjection();
}

async function showDeparture() {
  if (!workspaceState?.project) return;
  const context = workspaceState.context;
  try {
    const next = await api("departure");
    if (context !== workspaceState.context) return;
    departure = next;
    renderEquipment();
    if (byId("profile-details").open) void readProfile();
  } catch (error) { if (workspacePage === "departure") workspaceNotice(error.message); }
}

function renderEquipment() {
  byId("equipment-scope").textContent = departure.area ? departure.area + " · 含项目共享设备" : "全项目";
  byId("equipment-rows").innerHTML = departure.equipment.map(row =>
    '<div class="equipment-row"><div><strong>' + escapeHtml(row.model) + '</strong><span class="soft">' +
    escapeHtml([row.number, row.serial, row.workareaRef ? (workspaceState.areas.find(area => area.id === row.workareaRef)?.name ?? row.workareaRef) : "项目共享",
      "清点 " + workLabel(row.checklistStatus), "放行 " + workLabel(row.releaseStatus)].filter(Boolean).join(" · ")) +
    '</span></div><div class="management-actions"><button type="button" class="button" data-check-equipment="' + escapeHtml(row.id) +
    '">设备清点</button><button type="button" class="link" data-delete-equipment="' + escapeHtml(row.id) +
    '">移除</button></div></div>').join("") || '<p class="soft">当前工区暂无设备。</p>';
}

byId("equipment-add").onclick = () => {
  if (!departure) return;
  editDialog("登记设备", [
    editField("model", "型号", "", { required: true, wide: true }),
    editField("category", "类别", departure.categories[0], { choices: departure.categories }),
    editField("number", "设备编号"),
    editField("type", "设备类型"),
    editField("serial", "序列号"),
    editField("notes", "备注", "", { wide: true, multiline: true }),
    editField("scope", "设备归属", departure.area ? "area" : "shared", { wide: true,
      choices: departure.area ? [["area", departure.area], ["shared", "项目共享"]] : [["shared", "项目共享"]] })
  ], async form => {
    const fields = Object.fromEntries(form);
    await api("departure/equipment", { context: workspaceState.context, ...fields, shared: fields.scope === "shared" });
    dialog.close();
    await showDeparture();
  });
};

async function showChecklist(id) {
  const data = await api("departure/checklist?" + new URLSearchParams({ id }));
  checklist = data;
  checklistDirty = false;
  byId("checklist-card").hidden = false;
  byId("checklist-title").textContent = data.model + " · 设备清点";
  byId("checklist-count").textContent = "必备 " + data.requiredChecked + "／" + data.requiredTotal +
    " · 可选 " + data.optionalChecked + "／" + data.optionalTotal;
  byId("checklist-save").disabled = byId("checklist-export").disabled = !data.available;
  byId("checklist-rows").innerHTML = data.items.map(item =>
    '<div class="calibration-row"><label><input name="checked" type="checkbox" value="' + escapeHtml(item.id) + '"' +
    (item.checked ? " checked" : "") + '> ' + escapeHtml(item.name) + ' · ' +
    (item.requirement === "REQUIRED" ? "必备" : "可选") +
    '<small>' + escapeHtml([item.section, item.check].filter(Boolean).join(" · ")) + '</small></label>' +
    (item.quantityEditable ? '<label>数量 <input name="quantity" type="number" min="0" value="' + Number(item.quantity ?? 0) +
      '" aria-label="' + escapeHtml(item.name + "数量") + '" data-item="' + escapeHtml(item.id) + '">' + escapeHtml(item.quantityUnit) + '</label>' : "") +
    '</div>').join("") || '<p class="soft">当前型号可按任务添加自定义清点项。</p>';
}
byId("equipment-rows").onclick = event => {
  const check = event.target.closest("[data-check-equipment]");
  const remove = event.target.closest("[data-delete-equipment]");
  if (check) {
    if (checklistDirty && !confirm("放弃尚未保存的设备清点修改？")) return;
    void workspaceAction(() => showChecklist(check.dataset.checkEquipment));
  }
  if (remove && confirm("移除所选设备及其清点记录？")) void workspaceAction(async () => {
    await api("departure/remove", { context: workspaceState.context, id: remove.dataset.deleteEquipment });
    if (checklist?.id === remove.dataset.deleteEquipment) {
      checklist = undefined;
      checklistDirty = false;
      byId("checklist-card").hidden = true;
    }
    await showDeparture();
  });
};
byId("equipment-checklist").onchange = () => { checklistDirty = true; };
byId("equipment-checklist").onsubmit = event => {
  event.preventDefault();
  const data = new FormData(event.currentTarget);
  const quantities = Object.fromEntries([...event.currentTarget.querySelectorAll("[data-item]")].map(input => [input.dataset.item, Number(input.value)]));
  void workspaceAction(async () => {
    await api("departure/checklist", { context: workspaceState.context, id: checklist.id, revision: checklist.revision,
      checked: data.getAll("checked"), quantities });
    await showChecklist(checklist.id);
    await showDeparture();
    workspaceNotice("设备清点已保存。");
  });
};
byId("checklist-custom").onclick = () => {
  if (checklistDirty && !confirm("放弃尚未保存的设备清点修改？")) return;
  editDialog("添加清点项", [
    editField("name", "名称", "", { wide: true, required: true }),
    editField("category", "类型", "工具"),
    editField("requirement", "要求", "OPTIONAL", { choices: [["OPTIONAL", "可选"], ["REQUIRED", "必备"]] }),
    editField("quantity", "默认数量", "1", { type: "number", required: true })
  ], async input => {
    const item = Object.fromEntries(input);
    await api("departure/checklist/add", { context: workspaceState.context, id: checklist.id, ...item, quantity: Number(item.quantity) });
    dialog.close();
    await showChecklist(checklist.id);
  });
};
byId("checklist-export").onclick = () => void workspaceAction(async () => {
  const output = await api("departure/checklist/export", { context: workspaceState.context, id: checklist.id });
  await downloadArchiveFile(output.path);
  workspaceNotice("设备清单已导出。");
});

async function readProfile() {
  try {
    const context = workspaceState.context;
    const result = await api("departure/profile");
    if (context !== workspaceState.context) return;
    profileData = result;
    const select = byId("profile-section");
    const old = select.value;
    select.replaceChildren(...result.sections.map(section => new Option(section.name, section.key)));
    if (result.sections.some(section => section.key === old)) select.value = old;
    renderProfile();
  } catch (error) { workspaceNotice(error.message); }
}
function renderProfile() {
  const key = byId("profile-section").value;
  const section = profileData.sections.find(item => item.key === key);
  const entries = profileData.profile.entries.filter(entry => entry.section === key);
  byId("profile-add").disabled = key === "project" && entries.length > 0;
  byId("profile-rows").innerHTML = entries.map(entry => '<div class="equipment-row"><strong>' +
    escapeHtml(entry.values[section.columns[0].key] || section.name) +
    '</strong><div class="management-actions"><button class="button" type="button" data-profile-edit="' + escapeHtml(entry.id) +
    '">编辑</button><button class="link" type="button" data-profile-remove="' + escapeHtml(entry.id) +
    '">移除</button></div></div>').join("") || '<p class="soft">暂无登记。</p>';
}
function editProfile(entry) {
  const section = profileData.sections.find(item => item.key === byId("profile-section").value);
  editDialog(section.name, section.columns.map(column => editField(column.key, escapeHtml(column.name +
    (column.unit ? "（" + column.unit + "）" : "")), entry?.values[column.key] ?? "")), async input => {
    profileData = await api("departure/profile", { context: workspaceState.context, revision: profileData.revision,
      id: entry?.id, section: section.key, values: Object.fromEntries(input) });
    dialog.close();
    renderProfile();
  });
}
byId("profile-details").addEventListener("toggle", () => { if (byId("profile-details").open && workspacePage === "departure") void readProfile(); });
byId("profile-section").onchange = renderProfile;
byId("profile-add").onclick = () => { if (profileData) editProfile(); };
byId("profile-rows").onclick = event => {
  const edit = event.target.closest("[data-profile-edit]");
  const remove = event.target.closest("[data-profile-remove]");
  if (edit) editProfile(profileData.profile.entries.find(entry => entry.id === edit.dataset.profileEdit));
  if (remove && confirm("移除所选字典记录？")) void workspaceAction(async () => {
    profileData = await api("departure/profile", { context: workspaceState.context, revision: profileData.revision,
      id: remove.dataset.profileRemove, section: byId("profile-section").value, values: {}, remove: true });
    renderProfile();
  });
};

async function showSpatial() {
  if (!workspaceState?.area) return;
  const context = workspaceState.context;
  try {
    const next = await api("spatial");
    if (context !== workspaceState.context) return;
    spatial = next;
    renderSpatial();
  } catch (error) { if (workspacePage === "spatial") workspaceNotice(error.message); }
}
function renderSpatial() {
  const item = spatial;
  byId("spatial-scope").textContent = item.area + (item.source ? " · " + item.source : "");
  byId("spatial-meridian").value = item.meridian ?? "";
  if (item.meridian !== null) byId("spatial-convert").elements.meridian.placeholder = item.meridian;
  const boundary = item.boundary;
  const extent = boundary?.extent;
  byId("spatial-boundary").textContent = item.boundaryError ?? (boundary ?
    boundary.sourceName + " · " + extentText(extent) : "当前工区尚未绑定边界。");
  const outline = byId("spatial-outline");
  outline.hidden = !boundary;
  if (boundary) drawSpatialOutline(outline, boundary);
  const terrain = item.terrain;
  byId("spatial-terrain").textContent = item.terrainError ?? (terrain?.tiles ?
    terrain.tiles.map(tile => (tile.source?.provider ?? tile.source?.model ?? "") + " " + tile.originalName).join(" · ") :
    terrain?.name ?? "当前工区尚未绑定地形。");
  byId("spatial-library").textContent = item.library ? "资料库 " + item.library : "";
  byId("spatial-download").querySelector('[type="submit"]').disabled = !boundary;
  byId("spatial-local-terrain").querySelector('[type="submit"]').disabled = !boundary;
}
function drawSpatialOutline(canvas, boundary) {
  const ratio = window.devicePixelRatio || 1;
  const width = canvas.clientWidth, height = canvas.clientHeight;
  if (!width || !height) return;
  canvas.width = width * ratio;
  canvas.height = height * ratio;
  const paint = canvas.getContext("2d");
  paint.setTransform(ratio,0,0,ratio,0,0);
  const bounds = boundary.extent;
  const factor = Math.cos((bounds.south + bounds.north) / 2 * Math.PI / 180);
  const scale = Math.min((width - 24) / Math.max(1e-9,(bounds.east - bounds.west)*factor),
    (height - 24) / Math.max(1e-9,bounds.north - bounds.south));
  const x = lon => width / 2 + (lon - (bounds.west + bounds.east) / 2) * factor * scale;
  const y = lat => height / 2 - (lat - (bounds.south + bounds.north) / 2) * scale;
  paint.beginPath();
  for (const polygon of boundary.polygons) {
    for (const ring of [polygon.outerRing,...polygon.innerRings]) {
      const first = ring[0];
      paint.moveTo(x(first.longitude),y(first.latitude));
      for (const point of ring.slice(1)) paint.lineTo(x(point.longitude),y(point.latitude));
      paint.closePath();
    }
  }
  paint.fillStyle = "#d7eade";
  paint.fill("evenodd");
  paint.strokeStyle = "#17644f";
  paint.lineWidth = 1.3;
  paint.stroke();
}
new ResizeObserver(() => {
  if (spatial?.boundary) drawSpatialOutline(byId("spatial-outline"), spatial.boundary);
}).observe(byId("spatial-outline"));

function extentText(extent) {
  return [extent.west, extent.east, extent.south, extent.north].map(value => Number(value).toFixed(5))
    .reduce((parts, value, index) => parts + (index === 0 ? "" : index === 2 ? "° E · " : "～") + value, "") + "° N";
}
byId("spatial-meridian-form").onsubmit = event => {
  event.preventDefault();
  if (!canChangeDesign()) return;
  void workspaceAction(async () => {
    applyWorkspace(await api("spatial/meridian", { context: workspaceState.context, value: byId("spatial-meridian").valueAsNumber }));
    await showSpatial();
    workspaceNotice("工区中央子午线已保存。");
  });
};
byId("spatial-download").onsubmit = event => {
  event.preventDefault();
  void workspaceAction(async () => {
    workspaceNotice("正在匹配、补齐工区瓦片并核对覆盖…");
    spatial = await api("spatial/terrain/download", { context: workspaceState.context, resolution: Number(byId("spatial-model").value) });
    renderSpatial();
    workspaceNotice("地形已绑定到 " + spatial.area + "。");
  });
};
byId("spatial-library-choice").onclick = () => editDialog("设置公共地形库", [
  editField("path", "本机地形库路径", spatial?.library ?? "", { required: true, wide: true })
], async data => {
  spatial = await api("spatial/terrain/library", { context: workspaceState.context, path: data.get("path") });
  dialog.close();
  renderSpatial();
});
byId("spatial-local-terrain").onsubmit = event => {
  event.preventDefault();
  void workspaceAction(async () => {
    spatial = await api("spatial/terrain/bind", { context: workspaceState.context, path: byId("spatial-terrain-path").value });
    renderSpatial();
    workspaceNotice("本机地形已核对并绑定。");
  });
};
const coordinateForm = byId("spatial-convert");
function setAutoProjection() {
  const fields = coordinateForm.elements;
  const auto = Number(fields.projection.value) === 0 && Number(fields.mode.value) !== 2;
  fields.auto.disabled = !auto;
  fields.auto.checked = auto;
}
coordinateForm.elements.mode.onchange = coordinateForm.elements.projection.onchange = setAutoProjection;
coordinateForm.oninput = () => {
  coordinateDraft = undefined;
  byId("spatial-results").hidden = true;
};
coordinateForm.onsubmit = event => {
  event.preventDefault();
  const fields = coordinateForm.elements;
  const input = { context: workspaceState.context, input: fields.input.value, mode: Number(fields.mode.value), projection: Number(fields.projection.value),
    meridian: Number.isFinite(fields.meridian.valueAsNumber) ? fields.meridian.valueAsNumber : null,
    auto: !fields.auto.disabled && fields.auto.checked, datum: fields.datum.value, utmZone: Number(fields.zone.value),
    southern: fields.south.checked, northingFirst: fields.northFirst.checked,
    falseEasting: Number(fields.falseE.value), falseNorthing: Number(fields.falseN.value) };
  void workspaceAction(async () => {
    const { batch } = await api("spatial/convert", input);
    coordinateDraft = input;
    renderCoordinateBatch(batch);
  });
};
function renderCoordinateBatch(batch) {
  byId("spatial-results").hidden = false;
  byId("spatial-converted-summary").textContent = batch.results.length + " 点 · 中央子午线 " + batch.centralMeridian + "°" +
    (batch.warning ? " · " + batch.warning : "");
  byId("spatial-points").innerHTML = '<table class="archive-table"><thead><tr><th>点号</th><th>经度</th><th>纬度</th><th>X（m）</th><th>Y（m）</th></tr></thead><tbody>' +
    batch.results.slice(0, 200).map((point, index) => "<tr><td>" + escapeHtml(point.pointId || index + 1) + "</td><td>" +
    escapeHtml(point.longitudeDecimal) + "</td><td>" + escapeHtml(point.latitudeDecimal) + "</td><td>" + point.x.toFixed(3) +
    "</td><td>" + point.y.toFixed(3) + "</td></tr>").join("") + "</tbody></table>";
}
byId("spatial-results").onclick = event => {
  const button = event.target.closest("[data-spatial-output]");
  if (!button || !coordinateDraft) return;
  const action = button.dataset.spatialOutput;
  if (action === "boundary" && !canChangeDesign()) return;
  void workspaceAction(async () => {
    const result = await api("spatial/convert", { ...coordinateDraft, action });
    if (result.workspace) {
      applyWorkspace(result.workspace);
      await showSpatial();
      workspaceNotice("转换范围已绑定到当前工区。");
    } else {
      await downloadArchiveFile(result.path);
      workspaceNotice(action === "register" ? "转换点已登记并导出。" : "坐标成果已导出。");
    }
  });
};
