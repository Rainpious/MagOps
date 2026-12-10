"use strict";

let editedLineId;

const editorButton = (id, label) => `<button type="button" class="link" data-edit="${id}">${label}</button>`;
const numberField = (name, label, value, min = "", max = "") =>
  `<label>${label}<input type="number" name="${name}" value="${value}" min="${min}" max="${max}" step="any" required></label>`;
const pickOption = (key, label, selected = false) =>
  `<option value="${escapeHtml(key)}"${selected ? " selected" : ""}>${escapeHtml(label)}</option>`;
const editorForm = (contents, submit = "应用到预览") =>
  `<form><div class="form-options">${contents}</div>${errorOutput}
    <div class="dialog-actions">${cancelButton}<button type="submit" class="button primary">${submit}</button></div></form>`;
const metre = value => value.toFixed(2);
const editTarget = () => ({ revision: model.revision, draft: model.draft });

function geometryFields(settings) {
  return `${numberField("bearing", "方位角（°）", settings.bearing, 0, 360)}
    ${numberField("spacing", "正式线距（m）", settings.spacing, .01)}
    <div class="field-pair">${numberField("before", "起端外延（m）", settings.before, 0)}
      ${numberField("after", "末端外延（m）", settings.after, 0)}</div>
    <label>布设依据<select name="standard">${[...new Set([...model.standards, settings.standard])]
      .map(standard => pickOption(standard, standard, settings.standard === standard)).join("")}</select></label>
    <label>设计说明<input type="text" name="note" value="${escapeHtml(settings.note ?? "")}" maxlength="300"></label>`;
}

function readGeometry(input) {
  return {
    bearing: Number(input.get("bearing")), spacing: Number(input.get("spacing")),
    before: Number(input.get("before")), after: Number(input.get("after")),
    standard: input.get("standard"), note: input.get("note")
  };
}

function focusSortieLine(id) {
  const flight = model.sorties.find(item => item.id === id);
  if (flight && !flight.legs.some(leg => leg.motherId === editedLineId))
    editedLineId = flight.legs[0]?.motherId;
}

function renderEditors() {
  const section = byId("advanced-editor");
  section.hidden = !model;
  if (!model) return;
  let line = model.lines.find(item => item.id === editedLineId);
  if (!line) {
    focusSortieLine(active);
    line = model.lines.find(item => item.id === editedLineId) ?? model.lines[0];
    editedLineId = line?.id;
  }
  byId("advanced-commands").innerHTML = `
    ${line ? `<label>切割线<select id="edit-line-select">${model.lines
      .map(item => pickOption(item.id, item.name, item.id === line.id)).join("")}</select></label>
    <p class="tiny">区内 ${length(line.insideM)} · 外延 ${length(line.extensionM)} · 合计 ${length(line.totalM)}
      ${line.extensionsRecommended ? "" : " · 外延待核"}</p>` : ""}
    <div class="command-list">
      ${line ? editorButton("cuts", "母线切点") + editorButton("flight", "架次与续航") : ""}
      ${line?.pairIds.length === 2 ? editorButton("pair", "整组定位") : ""}
      ${line && !line.existingControlLineId && !line.pairIds.length ? editorButton("update", "修改单线") : ""}
      ${editorButton("draw", "添加单线")}
      ${line ? editorButton("remove", line.pairIds.length === 2 ? "移除线组" : "移除单线") : ""}
      ${editorButton("control", "登记原测线为控制线")}
      ${line ? editorButton("crossings", "查看本线交点") : ""}
      ${editorButton("coverage", "正式测线交会")}
      ${line ? editorButton("reference", "导出设计资料") : ""}
    </div>`;
}

async function edit(path, values) {
  const next = await api(path, { target: editTarget(), ...values });
  byId("result").hidden = true;
  attachModel(next);
}

function showCuts(line) {
  const distance = Math.hypot(line.departure.end.x - line.approach.start.x,
    line.departure.end.y - line.approach.start.y);
  const row = value => `<div class="field-pair">${numberField("cut", "自起端外延端点量起（m）", value, 0, distance)}
    <button type="button" class="link cut-remove">移除</button></div>`;
  openDialog(`${line.name} · 母线切点`, editorForm(`<p class="soft">母线长 ${metre(distance)} m。切点距端点和相邻切点至少 1 m。</p>
    <div class="cut-table">${line.cutFractions.map(fraction => row(fraction * distance)).join("")}</div>
    <button type="button" class="link" id="cut-add">添加切点</button>`), async input => {
    await edit("edit-cuts", { lineId: line.id, fractions: input.getAll("cut").map(value => Number(value) / distance) });
    dialog.close();
  });
  const list = dialog.querySelector(".cut-table");
  list.onclick = event => event.target.closest(".cut-remove")?.parentElement.remove();
  byId("cut-add").onclick = () => {
    list.insertAdjacentHTML("beforeend", row(""));
    list.lastElementChild.querySelector("input").focus();
  };
}

function showFlightSettings(line) {
  const pair = line.pairIds.map(id => model.lines.find(item => item.id === id));
  const first = pair[0]?.layout?.firstMotherId ?? "";
  let budgetEdited = false, pairingEdited = false;
  const budget = model.budget;
  const directionOptions = lead => {
    const selected = pair.find(item => item.id === lead);
    const options = [pickOption("", "自动")];
    if (selected) {
      const a = selected.approach.start, b = selected.departure.end;
      const ns = Math.abs(b.y - a.y) >= Math.abs(b.x - a.x);
      const forward = ns ? (b.y >= a.y ? "北" : "南") : (b.x >= a.x ? "东" : "西");
      const reverse = ns ? (b.y >= a.y ? "南" : "北") : (b.x >= a.x ? "西" : "东");
      options.push(pickOption("forward", forward + "端直连"), pickOption("reverse", reverse + "端直连"));
    }
    return options.join("");
  };
  openDialog("架次与续航", editorForm(`
    <p class="soft">工程单架次上限 ${length(model.limit)}。变更续航预算后重新编排全部切割架次。</p>
    ${numberField("speed", "估算航速（m/s）", budget.speedMps, .01, 1000)}
    ${numberField("minutes", "可用航时（min，0 仅按航程）", budget.availableMinutes, 0, 10000)}
    ${numberField("access", "额外往返预留（m）", budget.accessAllowanceM, 0, 10000000)}
    ${pair.length === 2 ? `<label>本组先飞<select name="first">${pickOption("", "自动", !first)}
      ${pair.map(item => pickOption(item.id, item.name, item.id === first)).join("")}</select></label>
      <label>连接端<select name="reverse">${directionOptions(first)}</select></label>` : ""}`, "预览编排"), async input => {
    if (!budgetEdited && !pairingEdited) { dialog.close(); return; }
    const reverse = input.get("reverse");
    await edit("edit-flight", {
      budget: budgetEdited ? { speedMps: Number(input.get("speed")), availableMinutes: Number(input.get("minutes")),
        accessAllowanceM: Number(input.get("access")) } : null,
      pairing: pairingEdited ? { lineId: line.id, firstMotherId: input.get("first") || null,
        firstLegReverse: reverse === "reverse" ? true : reverse === "forward" ? false : null } : null
    });
    dialog.close();
  });
  const form = dialog.querySelector("form");
  const lead = form.elements.first;
  if (lead) {
    const direction = form.elements.reverse;
    const reverse = pair[0].layout?.firstLegReverse;
    direction.value = reverse === true ? "reverse" : reverse === false ? "forward" : "";
    lead.onchange = () => { direction.innerHTML = directionOptions(lead.value); pairingEdited = true; };
    direction.onchange = () => { pairingEdited = true; };
  }
  form.addEventListener("input", event => {
    if (["speed", "minutes", "access"].includes(event.target.name)) budgetEdited = true;
  });
}

function signedOffset(line, point) {
  const a = line.approach.end, b = line.departure.start;
  const dx = b.x - a.x, dy = b.y - a.y;
  return ((point.x - a.x) * dy - (point.y - a.y) * dx) / Math.hypot(dx, dy);
}

function showPair(line) {
  const mate = model.lines.find(item => item.id !== line.id && line.pairIds.includes(item.id));
  const anchor = line.approach.end;
  const gap = signedOffset(line, mate.approach.end);
  const apply = (point, signedGap) => edit("edit-line", { operation: "move-pair", lineId: line.id, point, signedGap });
  openDialog(`${line.name} / ${mate.name} · 整组定位`, editorForm(`
    <div class="field-pair">${numberField("east", "通过点 E（m）", anchor.x)}
      ${numberField("north", "通过点 N（m）", anchor.y)}</div>
    ${numberField("gap", "组内间距（m）", Math.abs(gap), .01)}
    <label class="choice"><input type="checkbox" name="flip">将配对线移到另一侧</label>
    <label>定位方式<select name="method"><option value="coordinates">采用输入坐标</option>
      <option value="anchor">在图上指定选中线通过点</option>
      <option value="distance">在图上指定配对线通过点</option></select></label>`), async input => {
    const signedGap = Math.sign(gap) * Number(input.get("gap")) * (input.has("flip") ? -1 : 1);
    const method = input.get("method");
    if (method === "anchor") {
      dialog.close();
      setPlacement({ instruction: "在地图上选取当前切割线的通过点。", action: point => apply(point, signedGap) });
    } else if (method === "distance") {
      dialog.close();
      setPlacement({ instruction: "在地图上选取配对线的通过点。", action: point => apply(anchor, signedOffset(line, point)) });
    } else {
      await apply({ x: Number(input.get("east")), y: Number(input.get("north")) }, signedGap);
      dialog.close();
    }
  });
}

function showSingle(line) {
  const boundary = model.polygons[0].outerRing;
  const center = boundary.reduce((sum, point) => ({ x: sum.x + point.x / boundary.length,
    y: sum.y + point.y / boundary.length }), { x: 0, y: 0 });
  const anchor = line?.approach.end ?? center;
  const settings = line ? { bearing: line.bearing, spacing: line.spacing, before: line.approach.length,
    after: line.departure.length, standard: line.standard, note: line.designNote } : model.geometry;
  let number = 1;
  const occupied = new Set(model.lines.map(item => item.name));
  while (occupied.has("Q" + String(number).padStart(2, "0"))) number++;
  openDialog(line ? `修改 ${line.name}` : "添加单线", editorForm(`
    <label>线号<input name="lineName" type="text" required maxlength="80"
      value="${escapeHtml(line?.name ?? "Q" + String(number).padStart(2, "0"))}"></label>
    <div class="field-pair">${numberField("east", "通过点 E（m）", anchor.x)}
      ${numberField("north", "通过点 N（m）", anchor.y)}</div>
    <label>定位方式<select name="method"><option value="coordinates">采用输入坐标</option>
      <option value="map">在图上选通过点</option><option value="two">地图两点定向</option></select></label>
    <details class="advanced-form"><summary>方位、外延与布设依据</summary>
      <div class="form-options">${geometryFields(settings)}</div></details>`), async input => {
    const parameters = readGeometry(input);
    const apply = (point, bearing = parameters.bearing) => edit("edit-line", { operation: "draw",
      lineId: line?.id ?? null, name: input.get("lineName").trim(), point, settings: { ...parameters, bearing } });
    switch (input.get("method")) {
      case "map":
        dialog.close();
        setPlacement({ instruction: "点击地图选取单线通过点。", action: point => apply(point) });
        break;
      case "two":
        dialog.close();
        setPlacement({ instruction: "点击地图选取单线第一点。", action: first => ({
          instruction: "点击地图选取单线第二点。",
          action: other => {
            if (Math.hypot(other.x - first.x, other.y - first.y) < 1) throw new Error("两点间距至少 1 m。");
            const bearing = (Math.atan2(other.x - first.x, other.y - first.y) * 180 / Math.PI + 360) % 360;
            return apply(first, bearing);
          }
        }) });
        break;
      default:
        await apply({ x: Number(input.get("east")), y: Number(input.get("north")) });
        dialog.close();
    }
  });
}

function showControl() {
  const mains = [...new Map(model.mains.map(line => [line.lineId, line])).values()];
  openDialog("登记原测线为控制线", editorForm(`<label>正式测线<select name="mainId">${mains
    .map(line => pickOption(line.lineId, line.label)).join("")}</select></label>
    ${numberField("spacing", "正式线距（m）", model.geometry.spacing, .01)}
    <label>布设依据<select name="standard">${model.standards
      .map(standard => pickOption(standard, standard, model.standard === standard)).join("")}</select></label>
    <label>设计说明<input type="text" name="note" maxlength="300"></label>`), async input => {
    await edit("edit-line", { operation: "control", lineId: input.get("mainId"), settings: {
      ...model.geometry, spacing: Number(input.get("spacing")), standard: input.get("standard"), note: input.get("note")
    }});
    dialog.close();
  });
}

function showTable(title, headings, rows) {
  byId("modal-title").textContent = title;
  byId("modal-content").innerHTML = `<div class="crossing-list"><table>
    <thead><tr>${headings.map(value => `<th scope="col">${escapeHtml(value)}</th>`).join("")}</tr></thead>
    <tbody>${rows.map(row => `<tr>${row.map(value => `<td>${escapeHtml(value)}</td>`).join("")}</tr>`).join("")}</tbody>
    </table></div><div class="dialog-actions"><button type="button" class="button" data-close-dialog>关闭</button></div>`;
  dialog.showModal();
}

function showCoverage() {
  const unique = [...new Map(model.mains.map(line => [line.lineId, line])).values()];
  const rows = unique.filter(line => Object.hasOwn(model.coverage, line.lineId)).map(line => {
    const count = model.coverage[line.lineId];
    return [line.label, count, count < 2 ? "待补" : "满足"];
  });
  showTable("正式测线交会", ["测线", "交会数", "两次交会"], rows);
}

byId("advanced-commands").addEventListener("change", event => {
  if (event.target.id !== "edit-line-select") return;
  editedLineId = event.target.value;
  renderEditors();
  byId("edit-line-select").focus();
  draw();
});

byId("advanced-commands").addEventListener("click", event => {
  const button = event.target.closest("[data-edit]");
  if (!button || busy || placing) return;
  const line = model.lines.find(item => item.id === editedLineId);
  switch (button.dataset.edit) {
    case "cuts": showCuts(line); break;
    case "flight": showFlightSettings(line); break;
    case "pair": showPair(line); break;
    case "update": showSingle(line); break;
    case "draw": showSingle(); break;
    case "control": showControl(); break;
    case "coverage": showCoverage(); break;
    case "crossings": showTable(`${line.name} · 主测线交点`, ["测线", "E（m）", "N（m）"],
      line.crossings.map(hit => [hit.label, metre(hit.point.x), metre(hit.point.y)])); break;
    case "remove":
      if (window.confirm(`从当前设计中${button.textContent} ${line.name}？`))
        void run(() => edit("edit-line", { operation: "remove", lineId: line.id }));
      break;
    case "reference":
      void run(async () => {
        renderExport(await api("export-reference", { target: editTarget() }),
          model.draft ? "已导出设计草稿资料" : "已导出设计参考资料");
      });
      break;
  }
});
