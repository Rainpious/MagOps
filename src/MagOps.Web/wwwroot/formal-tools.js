"use strict";

let formalEndpoint, pendingTerrain, terrainRequest, gapReview;

function parsePartitionCuts(value) {
  const lines = value.split(/\r?\n/).map(line => line.trim()).filter(Boolean);
  return lines.map(line => {
    const points = line.split(/[\s,，]+/).map(Number);
    if (points.length !== 4 || points.some(point => !Number.isFinite(point))) throw new Error("每条分区切线须填写四个投影坐标数值。");
    return { start: { x: points[0], y: points[1] }, end: { x: points[2], y: points[3] } };
  });
}
function resetFormalTools() {
  formalEndpoint = pendingTerrain = gapReview = undefined;
  byId("formal-gap-request").hidden = true;
  byId("formal-endpoints").value = "";
  byId("formal-endpoint-name").textContent = "";
  byId("clear-formal-endpoints").hidden = true;
  byId("formal-terrain-request").hidden = true;
}
function renderTerrainRequest() {
  const form = byId("formal-terrain-form");
  const resolution = Number(byId("formal-terrain-model").value);
  const count = pendingTerrain?.["missing" + resolution];
  byId("formal-terrain-request").hidden = !pendingTerrain;
  if (!pendingTerrain) return;
  byId("formal-terrain-coverage").textContent = pendingTerrain.area + " · " + extentText(pendingTerrain.extent) +
    " · 缺 " + count + " 幅 · 沿线核对 " + pendingTerrain.sampleCount + " 个采样点";
  form.querySelector('[type="submit"]').disabled = Boolean(terrainRequest);
}
function applyFormalBuild(next, input) {
  if (next.pendingGaps) {
    gapReview = { original: input, rows: next.pendingGaps };
    byId("formal-gap-request").hidden = false;
    byId("formal-gap-lines").innerHTML = '<table class="archive-table"><thead><tr><th>测线</th><th>断段</th><th>规则</th></tr></thead><tbody>' +
      gapReview.rows.map((row, index) => '<tr><td>' + escapeHtml(row.line) + '</td><td>' +
        escapeHtml(row.segmentCount + " 段 · " + row.gapDistance.toFixed(1) + " " + row.gapUnit) +
        '</td><td><select aria-label="' + escapeHtml(row.line + "断段规则") + '" name="gap' + index +
        '"><option value="SPLIT">分割</option><option value="CONNECT">连接区内段</option></select></td></tr>').join("") + '</tbody></table>';
    return;
  }
  gapReview = undefined;
  byId("formal-gap-request").hidden = true;
  if (next.pendingTerrain) {
    pendingTerrain = next.pendingTerrain;
    byId("formal-terrain-model").value = "30";
    renderTerrainRequest();
    return;
  }
  applyWorkspace(next.workspace, next.route);
  renderFormal();
  workspaceNotice("正式航线已保存。" + (next.disconnectedLines ? "已处理 " + next.disconnectedLines + " 条断段测线。" : ""));
}
byId("formal-gap-cancel").onclick = () => {
  gapReview = undefined;
  byId("formal-gap-request").hidden = true;
};
byId("formal-gap-form").onsubmit = event => {
  event.preventDefault();
  if (!gapReview) return;
  const data = new FormData(event.currentTarget);
  const request = { ...gapReview.original, gapRules: gapReview.rows.map((row, index) => ({
    line: row.line, fingerprint: row.fingerprint, action: data.get("gap" + index)
  })) };
  void workspaceAction(async () => applyFormalBuild(await api("workspace/generate", request), request));
};
byId("formal-terrain-model").onchange = renderTerrainRequest;
byId("formal-terrain-cancel").onclick = async () => {
  if (!pendingTerrain) return;
  const target = pendingTerrain;
  terrainRequest?.abort();
  try { await api("workspace/terrain/cancel", { context: workspaceState.context, id: target.id }); }
  catch (error) { workspaceNotice(error.message); }
  if (target.id === pendingTerrain?.id) {
    pendingTerrain = undefined;
    renderTerrainRequest();
    workspaceNotice("已取消本次地形补齐和生成。");
  }
};
byId("formal-terrain-form").onsubmit = event => {
  event.preventDefault();
  if (!pendingTerrain || terrainRequest) return;
  void workspaceAction(async () => {
    const controller = new AbortController();
    terrainRequest = controller;
    renderTerrainRequest();
    workspaceNotice("正在下载缺失瓦片并逐点检查高程…");
    const job = pendingTerrain.id;
    const heartbeat = setInterval(() => {
      void api("workspace/terrain/progress?" + new URLSearchParams({ id: job })).then(status => {
        if (status.message && pendingTerrain?.id === job && terrainRequest === controller) workspaceNotice(status.message);
      }).catch(() => {});
    }, 1500);
    try {
      const next = await api("workspace/terrain/continue", {
        context: workspaceState.context, id: pendingTerrain.id, resolution: Number(byId("formal-terrain-model").value)
      }, controller.signal);
      applyFormalBuild(next);
    } catch (error) {
      if (error.name !== "AbortError") throw error;
    } finally {
      clearInterval(heartbeat);
      terrainRequest = undefined;
      renderTerrainRequest();
    }
  });
};
byId("clear-formal-endpoints").onclick = () => {
  formalEndpoint = undefined;
  byId("formal-endpoints").value = "";
  byId("formal-endpoint-name").textContent = "";
  byId("clear-formal-endpoints").hidden = true;
};
async function formalSource() {
  const file = byId("formal-endpoints").files[0];
  if (file) {
    const input = new FormData();
    input.set("endpoints", file);
    input.set("context", workspaceState.context);
    formalEndpoint = await api("workspace/endpoints", input);
    byId("formal-endpoints").value = "";
    byId("formal-endpoint-name").textContent = formalEndpoint.name;
    byId("clear-formal-endpoints").hidden = false;
  }
  return formalEndpoint?.path;
}

byId("formal-edit").onclick = () => {
  const sortie = model?.formal?.sorties.find(item => item.id === formalActive);
  if (!sortie || !sortie.canEdit || !canChangeDesign()) return;
  const actions = [["reverse", "交换各测线的起止端"], ["point", "调整一个航点坐标"], ["move-next", "末两条移到下一架次"],
    ["move-prev", "取下一架次前两条"], ["cut", "按切割线分割母线"]];
  editDialog("编辑正式架次 " + sortie.id, [
    editField("action", "编辑方式", "reverse", { choices: actions, wide: true }),
    editField("point", "航点", "0", { choices: sortie.points.map((point, index) => [String(index), (index + 1) + " · " + point.line]), wide: true }),
    editField("x", "东向 X 或切割起点 E"),
    editField("y", "北向 Y 或切割起点 N"),
    editField("x2", "切割终点 E"),
    editField("y2", "切割终点 N"),
    editField("lines", "母线编号，逗号分隔", "", { wide: true })
  ], async data => {
    const action = data.get("action");
    const value = name => data.get(name) === "" ? null : Number(data.get(name));
    if (action === "point" && (value("x") === null || value("y") === null)) throw new Error("请填写东、北坐标。");
    if (action === "cut" && ["x", "y", "x2", "y2"].some(name => value(name) === null)) throw new Error("请填写切割起终点坐标。");
    const updated = await api("workspace/edit-formal", {
      revision: model.revision, id: sortie.id, action, point: Number(data.get("point")),
      x: value("x") ?? 0, y: value("y") ?? 0, x2: value("x2") ?? 0, y2: value("y2") ?? 0,
      lines: data.get("lines")?.split(/[,，\s]+/).filter(Boolean)
    });
    dialog.close();
    attachModel(updated);
    renderFormal();
    workspaceNotice("正式航线修改已保存。");
  });
  const fields = dialog.querySelector("form").elements;
  const update = () => {
    const action = fields.action.value;
    const names = action === "point" ? ["point", "x", "y"] : action === "cut" ? ["x", "y", "x2", "y2", "lines"] : [];
    for (const name of ["point", "x", "y", "x2", "y2", "lines"]) fields[name].closest("label").hidden = !names.includes(name);
    if (action === "point") {
      const point = sortie.points[Number(fields.point.value)];
      fields.x.value = point.x;
      fields.y.value = point.y;
    }
  };
  fields.action.onchange = fields.point.onchange = update;
  update();
};

byId("formal-result-import").onsubmit = event => {
  event.preventDefault();
  void workspaceAction(async () => {
    await api("workspace/formal-result", { context: workspaceState.context, path: byId("formal-result-path").value });
    workspaceNotice("正式航线结果已登记到当前工区。");
  });
};
