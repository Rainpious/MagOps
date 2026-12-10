"use strict";

let fieldWorkspace;
let fieldTab = "data";
let fieldDatePinned = false;

function resetField() {
  fieldWorkspace = undefined;
  fieldDatePinned = false;
  byId("field-date").value = "";
  byId("field-output").hidden = true;
  byId("field-import-output").textContent = "";
}

function selectFieldTab(tab) {
  fieldTab = tab;
  for (const name of ["data", "records", "progress"]) {
    byId("field-" + name).hidden = name !== tab;
    document.querySelector('[data-field-tab="' + name + '"]').setAttribute("aria-pressed", String(name === tab));
  }
  renderFieldDetails();
}

async function readFieldWorkspace(preferDate = false) {
  if (!workspaceState?.area) return;
  const context = workspaceState.context;
  try {
    const data = await api("field");
    if (workspaceState.context !== context) return;
    fieldWorkspace = data;
    const input = byId("field-date");
    const rememberedDay = sessionStorage.getItem(fieldDayKey());
    if (!input.value && rememberedDay) {
      input.value = rememberedDay;
      fieldDatePinned = true;
    }
    if (!input.value || preferDate && !fieldDatePinned)
      input.value = data.analysis?.dates.filter(day => day.hasFlightData).at(-1)?.date ??
        data.progress[0]?.date ?? data.flights[0]?.date ?? data.today;
    byId("field-workarea").textContent = data.area;
    byId("field-zone").textContent = "项目时区 " + data.timeZone;
    const routes = byId("field-route");
    const old = routes.value;
    routes.replaceChildren(new Option("选择当前工区的航线工程", ""),
      ...data.routes.map(route => new Option(route.name, route.id)));
    routes.value = data.routes.some(route => route.id === old) ? old : fieldRouteOfDay(data);
    byId("field-expected").value = data.dailySorties;
    byId("field-relocations").value = data.relocations;
    selectFieldTab(fieldTab);
  } catch (error) { if (workspacePage === "field") workspaceNotice(error.message); }
}

const dayFilter = () => byId("field-date").value;
const fieldDayKey = () => "magops-workday:" + workspaceState.project.root + "|" + workspaceState.area.id;
function fieldRouteOfDay(data) {
  const day = dayFilter();
  const clean = path => (path ?? "").replaceAll("\\","/").toLowerCase();
  const progress = data.progress.find(row=>row.date===day);
  const bound = data.flights.filter(row=>row.date===day && row.status!=="PLANNED" && row.route_version)
    .map(row=>clean(row.route_version));
  const isRoute = (route,path) => path === clean(route.path) || path.endsWith("/"+clean(route.path));
  const versions = data.routes.filter(route=>bound.some(path=>isRoute(route,path)));
  if (versions.length === 1) return versions[0].id;
  if (versions.length > 1) return "";
  return data.routes.find(route=>isRoute(route,clean(progress?.route_source)))?.id ?? "";
}
function chooseFieldDay() {
  fieldDatePinned = !!dayFilter();
  if (fieldDatePinned) sessionStorage.setItem(fieldDayKey(),dayFilter());
  else sessionStorage.removeItem(fieldDayKey());
  if (fieldWorkspace) byId("field-route").value = fieldRouteOfDay(fieldWorkspace);
  renderFieldDetails();
}
const coverageLabels = { COVERED: "已覆盖", COMPLETE: "覆盖完整", PARTIAL: "有缺口",
  NO_BASE: "缺少基站数据", NO_ACCEPTED_BASE: "无可用基站样本", NO_COVERAGE: "未覆盖", MISSING_BASE: "缺少基站数据" };
const flightLabels = { PLANNED: "计划", COMPLETED: "完成", RECORDED: "已登记", DRAFT: "草稿",
  READY: "待交接", HANDED_OFF: "已交接", ...workLabels };
const labelField = value => flightLabels[value] ?? value;

function renderFieldDetails() {
  if (!fieldWorkspace) return;
  if (fieldTab === "data") renderFieldData();
  else if (fieldTab === "records") renderFieldRecords();
  else renderFieldProgress();
}
function renderFieldData() {
  const scan = fieldWorkspace.analysis;
  const coverage = byId("field-coverage");
  byId("field-counts").textContent = scan ? "UAV " + scan.uav.toLocaleString() + " 点 · GSM " + scan.gsm.toLocaleString() + " 点" : "";
  byId("field-overview").innerHTML = scan?.dates.length ? '<div class="field-days">' + scan.dates.map(item =>
    '<button type="button" class="button" aria-pressed="' + (item.date === dayFilter()) + '" data-field-day="' +
    escapeHtml(item.date) + '">' + escapeHtml(item.date) + '</button>').join("") + '</div>' :
    '<p class="soft">导入后可按项目时区检查机载和基站数据。</p>';
  const current = scan?.dates.find(day => day.date === dayFilter());
  const info = current?.coverage;
  if (!current) coverage.replaceChildren();
  else coverage.innerHTML = '<div class="field-cover" data-covered="' + (info?.coveragePercent === 100) + '">' +
    '<strong>UAV ' + current.uavRecordCount.toLocaleString() + ' 点 · GSM ' + current.baseRecordCount.toLocaleString() + ' 点</strong>' +
    (info ? '<progress max="100" value="' + Number(info.coveragePercent) + '" aria-label="日变覆盖率"></progress>' +
      '<p class="soft">' + escapeHtml(coverageLabels[info.status] ?? info.status) + " · " + info.coveragePercent.toFixed(1) +
      '% · 未覆盖 ' + info.uncoveredUavRecords.toLocaleString() + ' 点 · Base 排除 ' + info.rejectedBaseRecords.toLocaleString() + ' 点</p>' +
      info.reasons.map(reason => '<p class="soft">' + escapeHtml(reason) + "</p>").join("") : '<p class="soft">当日没有可核对覆盖的机载点。</p>') + '</div>';
  const issues = scan ? [...scan.consistencyIssues, ...scan.issues] : [];
  byId("field-issues-panel").hidden = !issues.length;
  byId("field-scan-issues").innerHTML = issues.map(raw => '<p class="soft">' + escapeHtml(
    [raw.severity, raw.code ?? raw.status, raw.relativePath ?? raw.sourceFile, raw.message ?? raw.detail].filter(Boolean).join(" · ")
  ) + "</p>").join("");
  const files = fieldWorkspace.files;
  byId("field-file-total").textContent = files.length + " 份";
  byId("field-catalog").innerHTML = files.length ? '<table class="archive-table"><thead><tr><th>文件</th><th>识别类型</th>' +
    '<th>记录数</th><th>导入批次</th><th>实飞关联</th></tr></thead><tbody>' +
    files.map(file => '<tr><td>' + escapeHtml(file.original_file_name) + '<span class="tiny">' +
      escapeHtml(file.sha256) + '</span></td><td>' + escapeHtml(file.sensor_family || "待扫描") + '</td><td>' +
      Number(file.record_count).toLocaleString() + '</td><td>' + escapeHtml(file.import_batch_id) + '</td><td>' +
      escapeHtml(fieldWorkspace.linked[file.relative_path]?.join("、") || "—") + "</td></tr>").join("") + "</tbody></table>" :
    '<p class="soft">当前工区暂无入库记录。</p>';
}
function fieldRow(kind, id, title, details, editable = true) {
  return '<div class="equipment-row"><div><strong>' + escapeHtml(title) + '</strong><span class="soft">' +
    escapeHtml(details.filter(Boolean).join(" · ")) + '</span></div>' + (editable ?
      '<button class="button" type="button" data-field-record="' + kind + '" data-record-id="' + escapeHtml(id) + '">打开</button>' :
      '<span class="tiny">项目级历史记录</span>') + '</div>';
}
function renderFieldRecords() {
  const data = fieldWorkspace;
  const day = dayFilter();
  byId("field-flights").innerHTML = data.flights.filter(row => row.date === day).map(row => fieldRow("flight",row.batch_id,row.batch_id,
    [row.design_link?.sortieId, row.aircraft, row.operator, labelField(row.status), row.raw_artifacts.length + " 份原始文件", row.notes])).join("") ||
    '<p class="soft">当日暂无架次记录。</p>';
  byId("field-stations").innerHTML = data.stations.filter(row => row.date === day).map(row => fieldRow("base",row.record_id,row.station_id || row.record_id,
    [row.site, row.longitude && row.latitude ? row.longitude + "°, " + row.latitude + "°" : "", row.sampling_interval_s ? row.sampling_interval_s + " s" : "", row.notes],
    row.workarea_ref === data.areaId)).join("") || '<p class="soft">当日暂无日变站记录。</p>';
  byId("field-logs").innerHTML = data.logs.filter(row => row.date === day).map(row => fieldRow("daily",row.log_id,row.site || row.date,
    [row.weather, labelField(row.handoff_status), row.notes],row.workarea_ref === data.areaId)).join("") ||
    '<p class="soft">当日暂无现场日志。</p>';
}
function renderFieldProgress() {
  const progress = fieldWorkspace.progress.find(row => row.date === dayFilter());
  byId("field-briefing").hidden = !progress;
  const summary = progress && (!progress.recognition_evidence && progress.today_completed_survey_line_km === 0
    ? "历史进度等待按实飞核验证据重新核对。" : progress.progress_summary);
  byId("field-progress-result").innerHTML = progress ? '<p>' + escapeHtml(summary) + '</p><p class="soft">' +
    escapeHtml(progress.data_summary) + '</p><p class="soft">' + escapeHtml(progress.next_action_summary) + '</p>' +
    progress.warnings.map(text => '<p class="soft">' + escapeHtml(text) + '</p>').join("") :
    '<p class="soft">选择作业日和航线版本后，可按实际机载数据核对进度。</p>';
}
function fieldFormValues() {
  return { context: workspaceState.context, date: dayFilter(), route: byId("field-route").value,
    dailySorties: Number(byId("field-expected").value), relocations: Number(byId("field-relocations").value) };
}
function fieldOutput(result) {
  const output = byId("field-output");
  output.replaceChildren();
  for (const path of result.files) {
    const item = document.createElement("button");
    item.className = "link";
    item.type = "button";
    item.textContent = "下载 " + path.split("/").at(-1);
    item.onclick = () => void downloadArchiveFile(path).catch(error => workspaceNotice(error.message));
    output.append(item);
  }
  output.hidden = result.files.length === 0;
}

function evidenceInputs(kind, row) {
  const attached = new Set(kind === "flight" ? row?.raw_artifacts ?? [] : row?.artifacts ?? []);
  const available = fieldWorkspace.files.filter(file => file.status !== "MISSING");
  return '<details class="wide"><summary>关联本工区原始文件</summary><div class="field-evidence">' +
    available.map(file => '<label><input name="file" value="' + escapeHtml(file.file_id) + '" type="checkbox"' +
      (attached.has(file.relative_path) ? " checked" : "") + '>' + escapeHtml(file.original_file_name) + '</label>').join("") + '</div></details>';
}

function editFieldRecord(kind, row) {
  if (!fieldWorkspace || !dayFilter()) return;
  const area = fieldWorkspace;
  const text = (name, label, value, wide = false) => editField(name,label,value ?? "", {wide});
  const note = (name, label, value) => editField(name,label,value ?? "", {wide:true,multiline:true});
  const select = (name, label, value, choices) => editField(name,label,value, {choices,wide:true});
  const equipment = [["","未登记"], ...area.equipment.map(row => [row.id,[row.model,row.equipmentId].filter(Boolean).join(" ")])];
  const selectedDates = dayFilter();
  const date = editField("date","项目作业日",row?.date ?? selectedDates,{type:"date",wide:true,required:true});
  const evidence = evidenceInputs(kind,row);
  let fields, title, routeHash, initialRoute;
  if (kind === "flight") {
    title = row ? "更新架次 " + row.batch_id : "登记飞行架次";
    const knownRoute = area.routes.find(route => row?.route_version?.replaceAll("\\","/").endsWith(route.id.replaceAll("\\","/")))?.id;
    const route = knownRoute ?? (row ? "" : fieldRouteOfDay(area));
    initialRoute = route;
    fields = [date,
      select("route","设计航线版本",route,[["","稍后关联"], ...area.routes.map(option => [option.id,option.name])]),
      select("sortie","设计架次","",[["","未关联"]]),
      select("aircraft","无人机",row?.design_link?.aircraftRef ?? "",equipment),
      select("magnetometer","磁力仪",row?.design_link?.magnetometerRef ?? "",equipment),
      select("station","日变站",row?.design_link?.baseStationRef ?? "",[["","未关联"], ...area.stations.filter(station => station.date === selectedDates)
        .map(station => [station.record_id,station.station_id || station.record_id])]),
      text("operator","飞手",row?.operator), select("status","状态",row?.status ?? "PLANNED",area.flightStatuses.map(code => [code,labelField(code)])),
      text("start","起飞时间",row?.start),text("end","结束时间",row?.end), note("result","现场结果",row?.result),note("notes","备注",row?.notes),evidence];
  } else if (kind === "base") {
    title = row ? "更新日变站" : "登记日变站";
    fields = [date, editField("station","站号",row?.station_id ?? "",{ required:true }),text("site","位置",row?.site),
      text("longitude","十进制经度",row?.longitude),text("latitude","十进制纬度",row?.latitude),text("elevation","高程（m）",row?.elevation_m),
      text("crs","坐标基准",row?.crs ?? "WGS84"),text("timeBasis","时间基准",row?.time_basis ?? "UTC"),text("interval","采样间隔（s）",row?.sampling_interval_s),
      text("start","开始时间",row?.start),text("end","结束时间",row?.end),
      select("status","状态",row?.status ?? "RECORDED",["RECORDED","REVIEW_REQUIRED","BLOCKED"].map(code => [code,labelField(code)])),
      note("notes","备注",row?.notes),evidence];
  } else {
    title = "现场日志";
    row ??= area.logs.find(log=>log.date===selectedDates && log.workarea_ref===area.areaId);
    fields = [date,text("weather","天气",row?.weather),text("site","地点",row?.site),
      note("completed","完成任务",row?.completed_tasks?.join("\n")),note("newFiles","新增资料",row?.new_files?.join("\n")),
      note("anomalies","异常",row?.anomalies?.join("\n")),note("next","下一步",row?.next_actions?.join("\n")),
      select("status","交接状态",row?.handoff_status ?? "DRAFT",["DRAFT","READY","HANDED_OFF"].map(code=>[code,labelField(code)])),
      note("notes","备注",row?.notes)];
  }
  let designChanged = false;
  editDialog(title,fields,async input => {
    const submittedDate = input.get("date");
    const values = Object.fromEntries(input);
    delete values.file;
    if (routeHash) values.routeHash = routeHash;
    if (kind === "flight") {
      values.aircraftText = row?.aircraft ?? "";
      values.magnetometerText = row?.magnetometer ?? "";
      values.stationText = row?.base_station ?? "";
    }
    const result = await api("field/record",{context:workspaceState.context,kind,id:row?.batch_id ?? row?.record_id ?? row?.log_id,
      revision:row?.updated_at,date:submittedDate,values,files:kind === "daily" ? null : input.getAll("file"),
      keepDesign:kind === "flight" && !!row && !designChanged});
    dialog.close();
    byId("field-date").value = result.date ?? submittedDate;
    await readFieldWorkspace();
    workspaceNotice("记录已保存。");
  });
  const form = dialog.querySelector("form");
  if (row) form.elements.date.readOnly = true;
  if (kind === "flight") {
    const route = form.elements.route;
    const station = form.elements.station;
    form.elements.date.addEventListener("change", () => {
      const current = station.value;
      const choices = area.stations.filter(item => item.date === form.elements.date.value);
      station.replaceChildren(new Option("未关联",""), ...choices.map(item => new Option(item.station_id || item.record_id,item.record_id)));
      if (choices.some(item => item.record_id === current)) station.value = current;
      route.value = "";
      void load();
    });
    let fill = 0;
    const load = async () => {
      const mark = ++fill;
      const chosen = route.value;
      const submit = form.querySelector('[type="submit"]');
      routeHash = undefined;
      form.elements.sortie.replaceChildren(new Option("未关联",""));
      if (!chosen) { submit.disabled=false; return; }
      submit.disabled=true;
      const message = form.querySelector(".dialog-error");
      message.textContent = "";
      try {
        const detail = await api("field/route?" + new URLSearchParams({id:chosen}));
        if (mark !== fill || !dialog.open) return;
        routeHash=detail.sha256;
        form.elements.sortie.replaceChildren(new Option("未关联",""), ...detail.sorties.map(id=>new Option(id,id)));
        if (chosen === initialRoute && detail.sorties.includes(row?.design_link?.sortieId))
          form.elements.sortie.value=row.design_link.sortieId;
        if (!designChanged && row?.design_link?.routeSha256 && row.design_link.routeSha256 !== routeHash)
          message.textContent = "此航线已更新。保存备注时沿用原航线版本，调整航线或设计架次后会登记新版本。";
      } catch(error) { if (mark === fill && dialog.open) message.textContent=error.message; }
      finally { if(mark===fill) submit.disabled=false; }
    };
    route.onchange = () => { designChanged = true; void load(); };
    form.elements.sortie.onchange = () => { designChanged = true; };
    void load();
  }
}

byId("nav-field").onclick = () => { workspaceNotice(); showWorkspacePage("field"); };
byId("field-refresh").onclick = () => void readFieldWorkspace();
byId("field-date").onchange = chooseFieldDay;
byId("field-to-processing").onclick = () => beginProcessingFromField();
byId("field-page").onclick = event => {
  const tab = event.target.closest("[data-field-tab]");
  const day = event.target.closest("[data-field-day]");
  const add = event.target.closest("[data-field-add]");
  const edit = event.target.closest("[data-field-record]");
  if (tab) selectFieldTab(tab.dataset.fieldTab);
  if (day) { byId("field-date").value = day.dataset.fieldDay; chooseFieldDay(); }
  if (add) editFieldRecord(add.dataset.fieldAdd);
  if (edit) {
    const kind=edit.dataset.fieldRecord, id=edit.dataset.recordId;
    const row=kind==="flight" ? fieldWorkspace.flights.find(item=>item.batch_id===id) : kind==="base" ?
      fieldWorkspace.stations.find(item=>item.record_id===id) : fieldWorkspace.logs.find(item=>item.log_id===id);
    editFieldRecord(kind,row);
  }
};
byId("field-scan").onclick = () => void workspaceAction(async () => {
  workspaceNotice("正在识别机载、基站数据及时间覆盖…");
  await api("field/scan",fieldFormValues());
  await readFieldWorkspace(true);
  workspaceNotice("扫描和覆盖核对已完成。");
});
byId("field-integrate").onclick = () => void workspaceAction(async () => {
  workspaceNotice("正在生成完整机载与基站整合表…");
  fieldOutput(await api("field/export",fieldFormValues()));
  workspaceNotice("整合表及来源清单已保存。");
});
byId("field-progress-form").onsubmit = event => {
  event.preventDefault();
  void workspaceAction(async () => {
    await api("field/progress",fieldFormValues());
    await readFieldWorkspace();
    workspaceNotice("作业进度已保存。");
  });
};
byId("field-briefing").onclick = () => void workspaceAction(async () => fieldOutput(await api("field/briefing",fieldFormValues())));
async function fieldImport(operation) {
  return workspaceAction(async () => {
    workspaceNotice("正在复制原始数据、校验并分析时间覆盖…");
    const result = await operation();
    byId("field-import-output").textContent = "已入库 " + result.importedCount + " 份 · 重复跳过 " + result.duplicateCount + " 份";
    await readFieldWorkspace(true);
    workspaceNotice();
  });
}
byId("field-upload").onsubmit = event => {
  event.preventDefault();
  const files=[...byId("field-files").files];
  if(!files.length)return;
  const data=new FormData();
  data.set("context",workspaceState.context);
  for (const file of files) { data.append("files",file); data.append("modified",String(file.lastModified)); }
  void fieldImport(async () => {
    if (files.length > 256 || files.reduce((total,file)=>total+file.size,0) > 256 * 1024 * 1024)
      throw new Error("每批至多 256 个文件和 256 MB。较大批次可使用本机路径。");
    const value=await api("field/upload",data);
    byId("field-files").value="";
    return value;
  });
};
byId("field-path-form").onsubmit = event => {
  event.preventDefault();
  const paths=byId("field-paths").value.split(/\r?\n/).map(value=>value.trim()).filter(Boolean);
  void fieldImport(() => api("field/import",{context:workspaceState.context,paths,recursive:byId("field-recurse").checked}));
};
byId("field-drop").ondragover = event => event.preventDefault();
byId("field-drop").ondrop = event => {
  event.preventDefault();
  if(event.dataTransfer.files.length) byId("field-files").files=event.dataTransfer.files;
};
