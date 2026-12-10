"use strict";

let processingWorkspace, processingReview, processingTrack, qualitySource;
let processingHandoff;
let processingDirty = false;
const procNumber = (value, digits = 2) => value == null ? "—" : Number(value).toLocaleString("zh-CN", {maximumFractionDigits:digits});
const procContext = () => workspaceState.context;
const procRoute = () => byId("processing-route").value;
const procDate = () => byId("processing-date").value || null;
const procBatch = () => byId("processing-batch-row").hidden ? null : byId("processing-batch").value || null;
const option = (id, label, selected) => '<option value="' + escapeHtml(id) + '"' +
  (id === selected ? " selected" : "") + ">" + escapeHtml(label) + "</option>";

function resetProcessing() {
  processingWorkspace = processingReview = processingTrack = qualitySource = undefined;
  processingHandoff = undefined;
  processingDirty = false;
  byId("processing-batch-row").hidden = true;
  for (const id of ["processing-review","processing-output","quality-check-form","quality-result"]) byId(id).hidden = true;
  byId("quality-csv").value = "";
  byId("quality-check-csv").value = "";
  byId("quality-source-status").textContent = "";
}

function beginProcessingFromField() {
  if (!dayFilter() || workspaceBusy || busy) return;
  if (processingDirty && !window.confirm("放弃尚未保存的航段核验？")) return;
  processingDirty = false;
  processingHandoff = { day:dayFilter() };
  workspaceNotice();
  showWorkspacePage("processing");
}

function processingReadPath() {
  return processingHandoff ? "processing?" + new URLSearchParams(processingHandoff) : "processing";
}

function processingRequest(route = procRoute()) {
  return {context:procContext(),route,date:procDate(),batch:procBatch(),pinFlightContext:!!processingHandoff};
}

async function readProcessingWorkspace() {
  if (!workspaceState?.area) return;
  const context = procContext();
  try {
    const state = await api(processingReadPath());
    if (procContext() !== context) return;
    processingWorkspace = state;
    if (workspacePage === "processing" && !processingDirty) {
      const route = byId("processing-route"), date = byId("processing-date");
      route.replaceChildren(new Option("选择本工区航线", ""), ...state.routes.map(row => new Option(row.name,row.id)));
      route.value = state.route ?? "";
      date.value = state.date ?? "";
      const batch = byId("processing-batch");
      const flights = state.handoff?.flights ?? [];
      byId("processing-batch-row").hidden = flights.length === 0 && !state.batch;
      batch.replaceChildren(new Option("整个作业日", "*"),
        ...flights.map(row => new Option(row.label + (row.versionAvailable ? "" : " · 设计待核"), row.id)));
      if (state.batch && !flights.some(row => row.id === state.batch)) batch.add(new Option(state.batch,state.batch));
      batch.value = state.batch ?? "*";
      displayProcessingReview(state.current);
      showProcessingFiles(state.product);
      if (!state.current && state.restore) {
        byId("processing-input-status").textContent = "正在读取已保存的航段核验…";
        let loaded;
        try { loaded = await api("processing/analyze",processingRequest(state.route)); }
        catch (error) {
          if (procContext() === context && workspacePage === "processing" && route.value === state.route && !processingDirty) {
            byId("processing-input-status").textContent = "上次核验暂时无法恢复。请核对作业日和航线，再匹配实飞测线。";
            workspaceNotice(error.message);
          }
          return;
        }
        if (procContext() === context && workspacePage === "processing" && route.value === state.route && !processingDirty) {
          displayProcessingReview(loaded);
          byId("processing-input-status").textContent = state.handoff?.message ?? "已读取保存的核验。";
        }
      } else byId("processing-input-status").textContent = state.hasData
        ? (state.handoff?.message ?? (state.hasSaved && !state.current ? "已发现核验文件。选择对应航线后匹配实飞测线。" : "请选择实飞使用的设计。"))
        : "请先在外业管理导入本工区原始数据。";
    }
    if (workspacePage === "quality" && !qualitySource)
      byId("quality-source-status").textContent = state.current?.savedHash || state.restore
        ? "可直接使用分线页已保存的核验。" : "请先在分线与处理保存实飞核验。";
  } catch(error) { if (workspaceState?.context === context) workspaceNotice(error.message); }
}

function displayProcessingReview(review) {
  processingReview = review;
  processingTrack = undefined;
  processingDirty = false;
  byId("processing-identify").hidden = !review?.blockedReasons.some(reason => reason.startsWith("AMBIGUOUS_IDENTITY:"));
  byId("processing-review").hidden = !review;
  byId("processing-generate").disabled = !review?.savedHash || review.isReviewDraft || !review.passes.some(p => p.qualityStatus === "PASS" && !p.isQualityRepeat);
  if (!review) return;
  const labels = new Map(review.tasks.map(task => [task.id,task.label]));
  const assigned = new Map(review.manualLegAssignments.map(row => [row.flightLegId,row]));
  const anomalies = new Map(review.anomalyDecisions.map(row => [row.anomalyId,row]));
  const passed = review.passes.filter(p=>p.qualityStatus==="PASS"&&p.reviewConfirmed).length;
  byId("processing-summary").textContent = review.windows.length + " 个飞行窗口 · " + review.passes.length +
    " 个匹配航段 · " + passed + " 个通过 · " + procNumber(review.selectedPoints,0) + " 个待处理测点";
  byId("processing-summary").title = "设计 SHA-256 " + review.routeSha256;
  byId("processing-reviewer").value = review.passes.find(p => p.confirmedBy)?.confirmedBy ?? byId("processing-reviewer").value;
  byId("processing-passes").innerHTML = review.passes.map(pass => {
    const name = labels.get(pass.task) ?? pass.task;
    const status = ["PASS","FAIL"].includes(pass.qualityStatus) ? pass.qualityStatus : "PENDING";
    return '<tr data-pass="' + escapeHtml(pass.id) + '" data-leg="' + escapeHtml(pass.leg) + '"><th scope="row"><button type="button" class="link" data-focus="' + escapeHtml(pass.leg) + '">' +
      escapeHtml(name) + '</button><small>' + procNumber(pass.samples,0) + " 点 · " + escapeHtml(pass.executionDirection === "REVERSE" ? "反向" : "正向") +
      '</small></th><td>' + procNumber(pass.plannedCoverage*100,1) + "% / " + procNumber(pass.p95CrossTrackM) + ' m</td><td><select aria-label="核验 ' +
      escapeHtml(name) + '">' + option("PENDING","待核验",status) + option("PASS","通过",status) + option("FAIL","排除",status) +
      '</select></td><td><input type="checkbox" aria-label="复飞 ' + escapeHtml(name) + '"' + (pass.isQualityRepeat ? " checked" : "") + '></td></tr>';
  }).join("") || '<tr><td colspan="4">当前没有匹配到设计测线。请核对设计版本或人工归属。</td></tr>';
  const toAssign = review.legs.filter(leg => (!leg.surveyTaskStableId && leg.classification.includes("UNRESOLVED")) || assigned.has(leg.id));
  byId("processing-legs").innerHTML = toAssign.map(leg => {
    const selection = assigned.get(leg.id);
    const candidates = new Set(leg.candidateTaskStableIds);
    const sorted = [...review.tasks].sort((a,b) => Number(candidates.has(b.id)) - Number(candidates.has(a.id)));
    return '<div class="processing-evidence" data-assignment="' + escapeHtml(leg.id) + '">' +
      '<button type="button" class="link" data-focus="' + escapeHtml(leg.id) + '">实飞航段 ' + procNumber(leg.pointCount,0) + ' 点</button>' +
      '<select aria-label="人工归属">' + option("","未归属",selection?.surveyTaskStableId) +
      sorted.map(task => option(task.id,task.label + (candidates.has(task.id) ? " · 候选" : ""),selection?.surveyTaskStableId)).join("") +
      '</select><input type="text" aria-label="归属依据" placeholder="归属依据" value="' + escapeHtml(selection?.reason ?? "") + '"></div>';
  }).join("");
  byId("processing-anomalies").innerHTML = review.anomalies.map(row => {
    const state = anomalies.get(row.anomalyId);
    return '<div class="processing-evidence" data-anomaly="' + escapeHtml(row.anomalyId) + '" data-leg="' + escapeHtml(row.flightLegId) + '">' +
      '<button type="button" class="link" data-focus="' + escapeHtml(row.flightLegId) + '">' + procNumber(row.count,0) +
      ' 个异常点' + (row.affectsSelection ? " · 涉及选用点" : "") + '</button><select aria-label="异常处理">' + option("","沿用识别结果",state?.decision ?? "") + option("EXCLUDE","排除",state?.decision) +
      option("RESTORE","恢复",state?.decision) + '</select><input aria-label="异常处理依据" placeholder="处理依据" value="' + escapeHtml(state?.reason ?? "") +
      '"><small class="soft">' + escapeHtml(row.reason) + "</small></div>";
  }).join("");
  const known = {UNRESOLVED_LEGS:"未归属航段",PASS_REVIEW_REQUIRED:"待核验航段",QC_REVIEW_REQUIRED:"待确认质量",PRODUCTION_SELECTION_REVIEW:"设计覆盖",
    PRODUCTION_ANOMALY_EXCLUDED:"已扣除异常点",PRODUCTION_ANOMALY_REVIEW:"需复核的停留区间",AMBIGUOUS_IDENTITY:"测线身份"};
  byId("processing-warnings").innerHTML = review.blockedReasons.map(reason => {
    const split = reason.indexOf(":");
    return "<li>" + escapeHtml((known[reason.slice(0,split)] ? known[reason.slice(0,split)] + " · " : "") + (split > 0 ? reason.slice(split+1).trim() : reason)) + "</li>";
  }).join("");
  drawProcessing();
}

function drawProcessing() {
  const canvas=byId("processing-map");
  if (!processingReview || !canvas.clientWidth) return;
  const target = processingReview.legs.find(leg=>leg.id===processingTrack);
  const passing = new Set(processingReview.passes.map(row=>row.leg));
  const nearby = processingReview.legs.filter(leg=>passing.has(leg.id) || leg.id===processingTrack);
  const all=processingReview.tasks.flatMap(row=>row.coords).concat(nearby.flatMap(row=>row.coords));
  const coords=all.length ? all : processingReview.legs.flatMap(row=>row.coords);
  if(!coords.length) return;
  const ratio=window.devicePixelRatio||1;
  const width=canvas.clientWidth, height=canvas.clientHeight;
  canvas.width=Math.round(width*ratio); canvas.height=Math.round(height*ratio);
  const ctx=canvas.getContext("2d"); ctx.scale(ratio,ratio);
  ctx.fillStyle="#e9f0ee";ctx.fillRect(0,0,width,height);
  let west=Infinity,east=-Infinity,south=Infinity,north=-Infinity;
  for (const [lon,lat] of coords) {west=Math.min(west,lon);east=Math.max(east,lon);south=Math.min(south,lat);north=Math.max(north,lat);}
  const correction=Math.cos((north+south)*Math.PI/360);
  const dx=Math.max((east-west)*correction,1e-6),dy=Math.max(north-south,1e-6);
  const scale=Math.min((width-42)/dx,(height-42)/dy);
  function stroke(points,color,size,dash=[]) {
    if(points.length<2) return;
    ctx.strokeStyle=color; ctx.lineWidth=size;ctx.setLineDash(dash);ctx.beginPath();
    points.forEach(([lon,lat],i)=>{
      const x=width/2+(lon-(west+east)/2)*correction*scale,y=height/2-(lat-(south+north)/2)*scale;
      if(i)ctx.lineTo(x,y);else ctx.moveTo(x,y);
    });
    ctx.stroke();
  }
  processingReview.tasks.forEach(row=>stroke(row.coords,"#546c81",1.2,[3,3]));
  nearby.forEach(row=>stroke(row.coords,"#137862",1.8));
  if(target)stroke(target.coords,"#b54329",3);
}

function showProcessingFiles(product, manifest) {
  const panel = byId("processing-output");
  panel.hidden = !processingReview && !product;
  const files=byId("processing-files");
  const summary = byId("processing-product-context");
  files.replaceChildren();
  summary.hidden = !product;
  const oasis = byId("processing-open-oasis");
  oasis.hidden = true;
  oasis.onclick = () => openWorkflowOasis(product);
  if (product) {
    const sameDate = (product.date || "") === (procDate() || "");
    const sameRoute = product.route && product.route === procRoute();
    const current = sameDate && sameRoute && product.routeCurrent && (product.batch ?? null) === (procBatch() === "*" ? null : procBatch());
    oasis.hidden = !product.routeCurrent ||
      (!current && Boolean(procRoute() || procDate()));
    const known = product.route ? ["设计 "+product.route, product.batch ? "批次 "+product.batch : ""].filter(Boolean) : ["设计版本未登记"];
    summary.textContent = [current ? "当前范围成果" : "已有成果", product.date || (product.route ? "全部作业日" : "作业日未登记"),
      ...known, product.routeCurrent ? "" : "原航线版本已变化"].filter(Boolean).join(" · ");
    summary.title = product.routeSha256 ? "设计 SHA-256 " + product.routeSha256 : "";
    addWorkspaceFile(files,product.csv,current ? "下载处理用 CSV" : "下载已有处理用 CSV");
  }
  if (manifest) addWorkspaceFile(files,manifest,"下载输出清单");
}

function addWorkspaceFile(parent,path,label) {
  const button=document.createElement("button");
  button.className="link";
  button.type="button";
  button.textContent=label ?? path.split("/").at(-1);
  button.onclick=()=>void downloadArchiveFile(path).catch(error=>workspaceNotice(error.message));
  parent.append(button);
}

byId("nav-processing").onclick=()=>{
  if (workspacePage === "field") return beginProcessingFromField();
  workspaceNotice();showWorkspacePage("processing");
};
byId("nav-quality").onclick = () => openWorkflowPage("quality");
byId("processing-to-quality").onclick = () => {
  openWorkflowPage("quality");
  void loadQualitySource();
};
byId("processing-input").onsubmit=event=>{
  event.preventDefault();
  if(processingDirty&&!window.confirm("放弃尚未保存的航段核验？"))return;
  void workspaceAction(async()=>{
    workspaceNotice("正在匹配飞行窗口与设计测线…");
    const found=await api("processing/analyze",processingRequest());
    displayProcessingReview(found);
    showProcessingFiles(processingWorkspace?.product);
    workspaceNotice();
  });
};
byId("processing-identify").onclick=()=>void workspaceAction(async()=>{
  const result=await api("processing/identify",processingRequest(processingReview.routeId));
  const state=await api(processingReadPath());
  byId("processing-route").replaceChildren(...state.routes.map(row=>new Option(row.name,row.id)));
  byId("processing-route").value=result.route;
  const found=await api("processing/analyze",processingRequest(result.route));
  displayProcessingReview(found);
  showProcessingFiles(state.product);
});
for(const id of ["processing-route","processing-date","processing-batch"]) byId(id).addEventListener("change",()=>{
  if (processingDirty&&!window.confirm("放弃尚未保存的航段核验？")) {
    byId("processing-route").value=processingReview.routeId;
    byId("processing-date").value=processingReview.date??"";
    byId("processing-batch").value=processingReview.batch??"*";
    return;
  }
  displayProcessingReview(null);
  if (id !== "processing-route" && processingHandoff) {
    const day = procDate();
    processingHandoff = day ? {day,...(id === "processing-batch" && procBatch() ? {batch:procBatch()} : {})} : undefined;
    void readProcessingWorkspace();
  }
  showProcessingFiles(processingWorkspace?.product);
});
byId("processing-review").addEventListener("click",event=>{
  const selected=event.target.closest("[data-focus]");
  if(selected){processingTrack=selected.dataset.focus;drawProcessing();}
});
new ResizeObserver(drawProcessing).observe(byId("processing-map"));
byId("processing-review").addEventListener("input",()=>{
  processingDirty=true;
  byId("processing-generate").disabled=true;
});
byId("processing-save").onclick=()=>void workspaceAction(async()=>{
  const assignments=[...document.querySelectorAll("[data-assignment]")].flatMap(row=>{
    const task=row.querySelector("select").value;
    return task?[{flightLegId:row.dataset.assignment,surveyTaskStableId:task,reason:row.querySelector("input").value.trim()}]:[];
  });
  const prior=new Map(processingReview.manualLegAssignments.map(row=>[row.flightLegId,row.surveyTaskStableId]));
  const next=new Map(assignments.map(row=>[row.flightLegId,row.surveyTaskStableId]));
  const unchanged=leg=>prior.get(leg)===next.get(leg);
  const passes=[...document.querySelectorAll("[data-pass]")].filter(row=>unchanged(row.dataset.leg)).map(row=>({
    id:row.dataset.pass,status:row.querySelector("select").value,repeat:row.querySelector("input").checked
  }));
  const anomalies=[...document.querySelectorAll("[data-anomaly]")].filter(row=>unchanged(row.dataset.leg)).flatMap(row=>{
    const decision=row.querySelector("select").value;
    return decision?[{anomalyId:row.dataset.anomaly,decision,reason:row.querySelector("input").value.trim()}]:[];
  });
  workspaceNotice("正在保存航段核验…");
  const saved=await api("processing/review",{context:procContext(),revision:processingReview.revision,
    reviewer:byId("processing-reviewer").value,passes,assignments,anomalies});
  displayProcessingReview(saved);
  workspaceNotice("核验已保存。");
});
byId("processing-t0").onchange=()=>{ byId("processing-fixed-wrap").hidden=byId("processing-t0").value!=="FIXED"; };
byId("processing-export").onsubmit=event=>{
  event.preventDefault();
  void workspaceAction(async()=>{
    workspaceNotice("正在计算日变、IGRF 和 dTgz…");
    const result=await api("processing/export",{context:procContext(),revision:processingReview.revision,
      t0:byId("processing-t0").value,fixedT0:byId("processing-fixed").valueAsNumber});
    showProcessingFiles(result.product,result.manifest);
    if (result.csv) { processingWorkspace.csv=result.csv; processingWorkspace.product=result.product; }
    workspaceNotice(result.csv ? "已生成 " + procNumber(result.processingRecordCount,0) +
      " 行成图资料，可以继续成图或下载。" : result.processingOutputWarning);
  });
};

function showQualitySeries() {
  if(!qualitySource)return;
  const repeat=byId("quality-mode").value==="REPEAT";
  byId("quality-tolerance-wrap").hidden=!repeat;
  const scoped=qualitySource.channel==="RawMagNt";
  for(const [id,field] of [["quality-originals","main"],["quality-checks","check"]]){
    const group=qualitySource.series.filter(row=>field==="main" ? row.role!=="CHECK" && (!scoped || !row.repeat) :
      row.role!=="ORIGINAL" && (!scoped || !repeat || row.repeat));
    byId(id).innerHTML=group.map(row=>'<label><input type="checkbox" value="'+escapeHtml(row.id)+'"> <span>'+
      escapeHtml(row.name+" · "+row.pass)+'</span><small>'+procNumber(row.points,0)+' 点</small></label>').join("") ||
      '<p class="soft">暂无可选实测航段。</p>';
  }
}
byId("quality-mode").onchange=()=>{showQualitySeries();byId("quality-result").hidden=true;};
function loadQualitySource(csv = null, checkCsv = null) {
  return workspaceAction(async()=>{
    let review=processingReview;
    if(!csv&&(!review?.savedHash)){
      const pending=await api("processing");
      review=pending.current??(pending.restore?await api("processing/analyze",{
        context:procContext(),route:pending.route,date:pending.date,batch:pending.batch}):null);
    }
    if(checkCsv&&!csv)throw new Error("使用独立检查线文件时，请同时填写原测 CSV。");
    if (!csv && !review?.savedHash) throw new Error("请先在分线与处理保存实飞核验。");
    const loaded=await api("quality/input",{context:procContext(),csv,checkCsv,revision:review?.revision});
    qualitySource=loaded;
    byId("quality-source-status").textContent=loaded.series.length+" 个实测航段可核对";
    byId("quality-check-form").hidden=false;
    byId("quality-result").hidden=true;
    showQualitySeries();
  });
}
byId("quality-current").onclick = () => void loadQualitySource();
byId("quality-input").onsubmit=event=>{
  event.preventDefault();
  void loadQualitySource(byId("quality-csv").value.trim() || null, byId("quality-check-csv").value.trim() || null);
};
byId("quality-check-form").onsubmit=event=>{
  event.preventDefault();
  const exportResult=event.submitter?.value==="export";
  void workspaceAction(async()=>{
    const checked=id=>[...byId(id).querySelectorAll("input:checked")].map(row=>row.value);
    const response=await api("quality/check-lines",{context:procContext(),source:qualitySource.source,mode:byId("quality-mode").value,
      originals:checked("quality-originals"),checks:checked("quality-checks"),matchToleranceM:byId("quality-tolerance").valueAsNumber,export:exportResult});
    const result=response.result;
    byId("quality-result").hidden=false;
    byId("quality-summary").textContent=result.count ? result.channel+" · "+procNumber(result.count,0)+" 个有效配对 · 差值 RMS "+
      procNumber(result.rmsDifferenceNt)+" nT · 单线精度参考 "+procNumber(result.precisionNt)+" nT" : "没有符合条件的实测配对，精度留空。";
    byId("quality-method").textContent=result.method;
    byId("quality-pairs").innerHTML=result.pairs.map(row=>"<tr><td>"+escapeHtml(row.original)+"</td><td>"+escapeHtml(row.check)+"</td><td>"+
      procNumber(row.count,0)+"</td><td>"+procNumber(row.repeatLengthM)+"</td><td>"+procNumber(row.precisionNt)+"</td></tr>").join("");
    const files=byId("quality-files");files.replaceChildren();
    response.output.forEach(path=>addWorkspaceFile(files,path));
  });
};
