"use strict";

let guideRequest = 0;

function focusWorkflow(id) {
  const control = byId(id);
  control.scrollIntoView({ block: "nearest" });
  control.focus({ preventScroll: true });
}

function openWorkflowPage(page, focus) {
  workspaceNotice();
  showWorkspacePage(page);
  if (focus) focusWorkflow(focus);
}

function openWorkflowRoute() {
  openWorkflowPage("formal");
  if (workspaceState.hasRoute) return;
  const routes = workspaceState.routes;
  byId("formal-parameters").open = true;
  if (routes.length !== 1) {
    focusWorkflow(routes.length ? "existing-route" : "generate-formal");
    return;
  }
  if (!canChangeDesign()) return;
  void workspaceAction(async () => {
    const next = await api("workspace/open-route", { context: workspaceState.context, id: routes[0].id });
    applyWorkspace(next.workspace, next.route);
    renderFormal();
  });
}

function openWorkflowOasis(product) {
  oasisHandoffSha = product?.sha256;
  openWorkflowPage("oasis", "oasis-heading");
}

async function readWorkflowGuide() {
  const request = ++guideRequest;
  const context = workspaceState?.context;
  const guide = byId("workflow-guide");
  guide.hidden = true;
  if (!workspaceState?.area || workspacePage !== "project") return;
  try {
    const progress = await api("workspace/guide");
    if (request === guideRequest && workspacePage === "project" && workspaceState.context === context)
      renderWorkflowGuide(progress);
  } catch (error) {
    if (request === guideRequest && workspacePage === "project" && workspaceState.context === context)
      workspaceNotice(error.message);
  }
}

function renderWorkflowGuide(progress) {
  const hasBoundary = Boolean(workspaceState.area.boundary);
  const routeCount = workspaceState.routes.length;
  const hasDesign = workspaceState.hasRoute || routeCount > 0;
  const {fileCount, reviewSaved, product, canMap} = progress;
  const boundary = () => openWorkflowPage("spatial", "boundary-file");
  const field = () => openWorkflowPage("field", "field-heading");
  const processing = () => openWorkflowPage("processing", "processing-heading");
  const currentProduct = product?.routeCurrent && product.routeSha256;
  const steps = [
    { label: "工区边界", summary: hasBoundary ? "已设置" : "添加边界文件", done: hasBoundary, open: boundary },
    { label: "航线设计", summary: hasDesign ? (routeCount > 1 ? routeCount + " 份设计" : "已有设计") : "布设并导出", done: hasDesign, open: openWorkflowRoute, enabled: hasBoundary || hasDesign },
    { label: "飞行数据", summary: fileCount ? "已导入 " + fileCount + " 个文件" : "飞完后导入", done: fileCount > 0, open: field },
    { label: "分线与成图", summary: currentProduct ? "已有成图资料" : reviewSaved ? "已保存实飞核验" : "核对飞行与测线", done: currentProduct, open: processing, enabled: Boolean(fileCount || product || reviewSaved) }
  ];
  const next = !hasBoundary && !hasDesign ? {
    step: 0, title: "确定工区边界", description: "选择本工区的边界文件。已经归档的边界可以在「资料与归档」直接使用。",
    action: "添加工区边界"
  } : canMap ? {
    step: 3, title: "用已生成的资料成图", description: product.date
      ? "使用本工区 " + product.date + " 的处理成果生成图件。"
      : "使用本工区的处理成果生成图件。",
    action: "打开 Oasis 成图", open: () => openWorkflowOasis(product)
  } : currentProduct ? {
    step: 3, title: "查看成图资料", description: "当前工区已经生成处理成果，可以查看或下载。",
    action: "查看成图资料"
  } : reviewSaved ? {
    step: 3, title: "继续处理已经核对的实飞", description: "打开分线与处理，检查已保存的结果，生成成图资料。",
    action: "继续分线与处理"
  } : !hasDesign ? {
    step: 1, title: "绘制正式航线", description: fileCount
      ? "已有飞行数据。请先登记当时使用的测线设计，再核对当天飞行。"
      : "在地图上查看本工区的正式测线。按任务填写方向和线距。",
    action: fileCount ? "查看航线设计" : "绘制正式航线"
  } : fileCount ? {
    step: 2, title: "核对当天飞行数据", description: "确认作业日期，点「检查当天飞过的测线」。",
    action: "查看飞行数据"
  } : {
    step: 1, title: "核对航线并导出", description: "查看航线地图和每趟航程。飞完后，从下面的「飞行数据」导入原始文件。",
    action: "查看航线"
  };

  byId("guide-title").textContent = next.title;
  byId("guide-description").textContent = next.description;
  const primary = byId("guide-primary");
  primary.textContent = next.action;
  primary.onclick = next.open ?? steps[next.step].open;
  byId("guide-steps").replaceChildren(...steps.map((step, index) => {
    const button = document.createElement("button");
    button.type = "button";
    button.className = "guide-step";
    button.disabled = step.enabled === false;
    if (index === next.step) button.setAttribute("aria-current", "step");
    button.dataset.done = String(Boolean(step.done));
    const label = document.createElement("strong");
    label.textContent = step.label;
    const status = document.createElement("span");
    status.textContent = step.summary;
    button.append(label, status);
    button.onclick = step.open;
    return button;
  }));
  byId("workflow-guide").hidden = false;
}

byId("guide-field-from-formal").onclick = () => openWorkflowPage("field", "field-heading");
