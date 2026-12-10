"use strict";

let oasisState, oasisInput, oasisJob, oasisRun, oasisHandoffSha, oasisPreviewUrl, oasisPreviewAbort;
let oasisRequest = 0, oasisWatch = 0, oasisStarting = false;

const oasisName = path => path?.split(/[\\/]/).at(-1) ?? "";

function oasisMessage(text = "") {
  byId("oasis-status").textContent = text;
  byId("oasis-status").hidden = !text;
}

function clearOasisPreview() {
  oasisPreviewAbort?.abort();
  oasisPreviewAbort = undefined;
  const image = byId("oasis-image");
  image.hidden = true;
  image.removeAttribute("src");
  if (oasisPreviewUrl) URL.revokeObjectURL(oasisPreviewUrl);
  oasisPreviewUrl = undefined;
  byId("oasis-download").disabled = true;
}

function resetOasis() {
  oasisRequest++;
  oasisWatch++;
  oasisState = oasisInput = oasisJob = oasisRun = oasisHandoffSha = undefined;
  oasisStarting = false;
  byId("oasis-form").reset();
  byId("oasis-input").value = "";
  byId("oasis-advanced").open = false;
  byId("oasis-results").hidden = true;
  clearOasisPreview();
  oasisMessage();
  showOasisScale();
  renderOasisSource();
}

function renderOasisSource() {
  const product = oasisState?.product;
  const running = oasisStarting || oasisJob?.status === "running";
  const canUse = product?.routeCurrent && (!oasisHandoffSha || product.sha256 === oasisHandoffSha);
  const title = byId("oasis-source-title");
  title.textContent = oasisInput?.name ?? (product ? workspaceState.area.name + " 的处理成果" :
    oasisState ? "当前工区暂无成图资料" : "正在读取工区资料");
  title.title = oasisInput?.name ?? oasisName(product?.csv);
  byId("oasis-source-info").textContent = oasisInput ? "手动选择的文件将保存为本次成图的输入。" :
    !product ? "在分线与处理中生成成图资料，或选择已有的 CSV。" :
    !canUse ? "已有成果的设计版本或处理文件已变化，请在分线与处理中确认。" :
    [product.date ? "作业日 " + product.date : null, product.batch, oasisName(product.csv)].filter(Boolean).join(" · ");
  byId("oasis-use-current").hidden = !oasisInput;
  byId("oasis-use-current").disabled = running;
  byId("oasis-picker").disabled = running;
  byId("oasis-settings").disabled = running;
  byId("oasis-cancel").hidden = oasisJob?.status !== "running";
  byId("oasis-generate").disabled = running || !oasisState?.engineReady || !(canUse || oasisInput);
}

function showOasisScale() {
  const mode = byId("oasis-scale").value;
  byId("oasis-locked").hidden = mode !== "locked";
  const labels = {
    auto: ["标准蓝白红", "磁场全量程 · 垂向导数 P99"],
    full: ["蓝白红全量程", "各量纲取组内最大绝对值"],
    locked: ["手动锁定色标", "各量纲使用所填上限"]
  };
  [byId("oasis-mode-summary").textContent, byId("oasis-scale-hint").textContent] = labels[mode];
}

function selectOasisInput(file) {
  if (oasisStarting || oasisJob?.status === "running") return;
  if (file && !/\.csv(?:\.gz)?$/i.test(file.name)) {
    oasisMessage("请选择 CSV 或 CSV.GZ 文件。");
    return;
  }
  oasisInput = file;
  if (!file) byId("oasis-input").value = "";
  if (oasisState?.engineReady) oasisMessage();
  renderOasisSource();
}

async function readOasisWorkspace(preferredRun) {
  if (!workspaceState?.area) return;
  const context = workspaceState.context;
  const request = ++oasisRequest;
  try {
    const data = await api("oasis");
    if (request !== oasisRequest || workspaceState.context !== context || workspacePage !== "oasis") return;
    oasisState = data;
    oasisJob = data.job;
    renderOasisSource();
    const selection = byId("oasis-run");
    const previous = preferredRun ?? selection.value;
    selection.replaceChildren(...data.runs.map(run => new Option(
      run.id.slice(6, 14).replace(/(\d{4})(\d{2})(\d{2})/, "$1-$2-$3") + " " +
      run.id.slice(15, 21).replace(/(\d{2})(\d{2})(\d{2})/, "$1:$2:$3") + " · " + run.heights.join(" / ") + " m · " + run.format, run.id)));
    if (data.runs.some(run => run.id === previous)) selection.value = previous;
    byId("oasis-run-wrap").hidden = data.runs.length <= 1;
    showOasisRun();
    if (oasisJob?.status === "running") {
      oasisMessage(oasisJob.message);
      void watchOasis(oasisJob.id, context);
    } else if (!data.engineReady) oasisMessage("本机未找到 Oasis montaj。安装后重新打开本页即可成图，已有图件仍可查看。");
    else if (oasisHandoffSha && data.product?.sha256 !== oasisHandoffSha)
      oasisMessage("处理文件已变化。请回分线与处理确认来源后再打开成图。");
  } catch (error) {
    if (request === oasisRequest && workspaceState.context === context && workspacePage === "oasis") oasisMessage(error.message);
  }
}

async function watchOasis(id, context) {
  const watch = ++oasisWatch;
  try {
    while (watch === oasisWatch && workspaceState.context === context && workspacePage === "oasis") {
      const job = await api("oasis/jobs/" + id);
      if (watch !== oasisWatch || workspaceState.context !== context || workspacePage !== "oasis") return;
      oasisJob = job;
      oasisMessage(job.message);
      renderOasisSource();
      if (job.status === "completed") {
        await readOasisWorkspace(job.run);
        return;
      }
      if (job.status !== "running") return;
      await new Promise(resolve => setTimeout(resolve, 450));
    }
  } catch (error) {
    if (watch === oasisWatch && workspaceState.context === context && workspacePage === "oasis") {
      oasisMessage(error.message);
      void readOasisWorkspace();
    }
  }
}

function showOasisRun() {
  clearOasisPreview();
  oasisRun = oasisState?.runs.find(item => item.id === byId("oasis-run").value);
  byId("oasis-results").hidden = !oasisRun;
  if (!oasisRun) return;
  const run = oasisRun;
  const current = oasisState.product?.routeCurrent && run.sha256 === oasisState.product.sha256;
  byId("oasis-run-summary").textContent = [run.cell + " m 格距", "上延 " + run.heights.join(" / ") + " m",
    current ? "当前工区处理成果" : run.source].filter(Boolean).join(" · ");
  byId("oasis-run-summary").title = "输入 SHA-256 " + run.sha256;

  const files = byId("oasis-files");
  files.replaceChildren();
  function row(label, note, actions) {
    const item = document.createElement("div");
    item.className = "oasis-result-row";
    const title = document.createElement("strong");
    title.textContent = label;
    const description = document.createElement("small");
    description.textContent = note;
    item.append(title, description);
    const buttons = document.createElement("div");
    for (const [caption, name, previewTitle, explanation] of actions) {
      const action = document.createElement("button");
      action.type = "button";
      action.className = "link";
      action.dataset.oasisFile = name;
      action.textContent = caption;
      action.onclick = event => {
        if (event.isTrusted && matchMedia("(max-width: 870px)").matches)
          byId("oasis-preview-title").scrollIntoView({ block:"center" });
        void showOasisFile(run, name, previewTitle, explanation);
      };
      buttons.append(action);
    }
    item.append(buttons);
    files.append(item);
  }
  const format = run.format.toLowerCase();
  function comparisonTitle(index) { return run.heights[index] === 0 ? "原观测面对照图" : run.heights[index] + " m 上延对照图"; }
  run.comparisons.forEach((file, i) => row(comparisonTitle(i), "dT、上延、化极与一阶垂导", [
    ["查看合并图", file, comparisonTitle(i), ""]
  ]));
  for (const legend of run.legends) {
    const note = "±" + legend.limit + " " + legend.unit + " · " + legend.caption;
    row(legend.title, note, [
      ["查看单图", legend.name + "." + format, legend.title, note],
      ["预览 KMZ", legend.name + ".kmz", legend.title + " · KMZ", "格网北朝上，透明区域为无数据区。可下载 KMZ 叠加到底图。"]
    ]);
  }
  files.querySelector("button")?.click();
}

async function oasisFile(run, name, preview, signal) {
  const query = new URLSearchParams({run:run.id, name, preview});
  const response = await fetch("/api/oasis/file?" + query,
    {headers:{"X-MagOps-Session":token,"X-MagOps-Workspace":workspaceState.context}, signal});
  if (!response.ok) throw new Error((await response.json().catch(() => ({}))).error || "读取图件失败。");
  return response.blob();
}

async function showOasisFile(run, name, title, note) {
  clearOasisPreview();
  const request = new AbortController();
  oasisPreviewAbort = request;
  byId("oasis-preview-title").textContent = title;
  byId("oasis-preview-note").textContent = note || "正在读取图件…";
  for (const button of byId("oasis-files").querySelectorAll("button"))
    button.setAttribute("aria-pressed", String(button.dataset.oasisFile === name));
  try {
    const blob = await oasisFile(run, name, true, request.signal);
    if (request.signal.aborted || request !== oasisPreviewAbort) return;
    const image = byId("oasis-image");
    oasisPreviewUrl = URL.createObjectURL(blob);
    image.src = oasisPreviewUrl;
    image.alt = title;
    image.hidden = false;
    byId("oasis-preview-note").textContent = note;
    const download = byId("oasis-download");
    download.textContent = name.endsWith(".kmz") ? "下载 KMZ" : "下载图片";
    download.disabled = false;
    download.onclick = async () => {
      try {
        const file = await oasisFile(run, name, false);
        if (run !== oasisRun) return;
        const url = URL.createObjectURL(file);
        const link = document.createElement("a");
        link.href = url;
        link.download = name;
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
      } catch (error) { if (run === oasisRun) oasisMessage(error.message); }
    };
  } catch (error) {
    if (!request.signal.aborted && request === oasisPreviewAbort) byId("oasis-preview-note").textContent = error.message;
  }
}

byId("nav-oasis").onclick = () => {
  oasisHandoffSha = undefined;
  openWorkflowPage("oasis", "oasis-heading");
};
byId("oasis-scale").onchange = showOasisScale;
byId("oasis-run").onchange = showOasisRun;
byId("oasis-picker").onclick = () => byId("oasis-input").click();
byId("oasis-input").onchange = event => selectOasisInput(event.target.files[0]);
byId("oasis-use-current").onclick = () => selectOasisInput(undefined);
const oasisDrop = byId("oasis-input").parentElement;
oasisDrop.ondragover = event => { if (event.dataTransfer.types.includes("Files")) event.preventDefault(); };
oasisDrop.ondrop = event => {
  event.preventDefault();
  if (event.dataTransfer.files.length === 1) selectOasisInput(event.dataTransfer.files[0]);
};

byId("oasis-form").onsubmit = async event => {
  event.preventDefault();
  if (byId("oasis-generate").disabled) return;
  const context = workspaceState.context;
  const more = byId("oasis-more-heights").value.trim().split(/[\s,，;；]+/).filter(Boolean).map(Number);
  const heights = [byId("oasis-height").valueAsNumber, ...more];
  if (heights.some(value => !Number.isFinite(value) || value < 0 || value > 100000)) {
    oasisMessage("上延距离须在 0–100000 m 之间。");
    return;
  }
  const fields = { field:"limit-field", firstDerivative:"limit-first", secondDerivative:"limit-second",
    spacing:"spacing", azimuth:"azimuth", firstCell:"first", cellStep:"step", lastCell:"last",
    stripLength:"strip", hanningPasses:"hanning", amplitude:"amplitude" };
  const options = { context, sha256:oasisState.product?.sha256, heights, format:byId("oasis-format").value, scale:byId("oasis-scale").value };
  for (const [key, id] of Object.entries(fields)) {
    const value = byId("oasis-" + id).valueAsNumber;
    if (Number.isFinite(value)) options[key] = value;
  }
  const data = new FormData();
  data.set("options", JSON.stringify(options));
  if (oasisInput) data.set("input", oasisInput, oasisInput.name);
  oasisStarting = true;
  renderOasisSource();
  oasisMessage("正在提交成图任务…");
  try {
    const job = await api("oasis/start", data);
    if (workspaceState.context !== context) return;
    oasisJob = job;
    oasisMessage(job.message);
    if (workspacePage === "oasis") void watchOasis(job.id, context);
  } catch (error) {
    if (workspaceState.context === context) oasisMessage(error.message);
  } finally {
    if (workspaceState.context === context) {
      oasisStarting = false;
      renderOasisSource();
    }
  }
};
byId("oasis-cancel").onclick = async event => {
  const control = event.currentTarget;
  const context = workspaceState.context;
  control.disabled = true;
  try { await api("oasis/jobs/" + oasisJob.id + "/cancel", {}); }
  catch (error) { if (workspaceState.context === context) oasisMessage(error.message); }
  finally { control.disabled = false; }
};
