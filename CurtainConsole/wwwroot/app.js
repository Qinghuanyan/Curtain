/* Curtain 控制台前端脚本 —— 从 index.html 拆出（REQ-053 批 D）。
   桥：WebView2 postMessage；无 WebView2 时走内置 mock，便于浏览器里审查。*/
(() => {
  "use strict";

  const webview = window.chrome && window.chrome.webview;
  let seq = 0;
  const pending = new Map();

  // R10：桥调用必须有超时与拒绝路径——WebView2 被挂起或桥断时，绝不能留下悬挂的 Promise。
  const BRIDGE_TIMEOUT = 15000;
  function call(cmd, args) {
    if (!webview) return Promise.resolve(mock(cmd, args));
    const id = ++seq;
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        pending.delete(id);
        reject(new Error("桥超时：" + cmd));
      }, BRIDGE_TIMEOUT);
      pending.set(id, {
        resolve: (r) => { clearTimeout(timer); resolve(r); },
        reject: (e) => { clearTimeout(timer); reject(e); },
      });
      try {
        webview.postMessage({ id, cmd, args: args || {} });
      } catch (e) {
        pending.delete(id);
        clearTimeout(timer);
        reject(e instanceof Error ? e : new Error(String(e)));
      }
    });
  }

  if (webview) {
    webview.addEventListener("message", (e) => {
      const msg = e.data || {};
      if (msg.event === "hotkey") { onHotkey(msg.result || {}); return; }
      if (msg.event === "state") { onBackgroundState(msg.message || ""); return; }
      const done = pending.get(msg.id);
      if (done) { pending.delete(msg.id); done.resolve(msg.result); }
    });
  }

  const PAGES = [["processes", "进程"], ["objects", "对象"], ["verify", "自检"], ["settings", "设置"]];
  const ICONS = {
    processes: '<path d="M4 6h4v4H4zM10 6h10M4 14h4v4H4zM10 14h10"/>',
    objects: '<path d="M4 5h6v6H4zM14 5h6v6h-6zM4 15h6v4H4zM14 15h6v4h-6z"/>',
    verify: '<path d="M4 12l5 5L20 6"/>',
    settings: '<path d="M12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6Z"/><path d="M4 12h2m12 0h2M12 4v2m0 12v2"/>'
  };

  const state = {
    page: "processes",
    tab: "paths",
    q: "",
    onlyHidden: false,
    onlyWin: false,
    expanded: new Set(),
    data: null,
    hotkey: true,
    busy: false,
    selKey: "",           // 键盘导航当前选中的应用
    pick: null,           // 拾取到的窗口（hwnd/title/pid）
    autoChecked: false,   // 启动检查更新只跑一次
    pending: new Set(),   // 后台注入中的 pid（本地乐观 + 服务端回执合并）
    overrides: new Map(), // key -> 本地乐观的隐藏状态，避免"点完又弹回去"
    loadTimer: 0
  };

  const $ = (s, r = document) => r.querySelector(s);
  const $$ = (s, r = document) => [...r.querySelectorAll(s)];
  // R26 转义覆盖 5 个危险字符（补单引号）
  const esc = (s) => String(s == null ? "" : s).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  // R26 渲染收口：所有 HTML 注入只经这一处，转义审计只有一个入口
  function setHtml(sel, markup) {
    const el = typeof sel === "string" ? $(sel) : sel;
    if (el) el.innerHTML = markup;
    return el;
  }
  // R18：JS 里的平滑滚动同样要尊重 prefers-reduced-motion
  const reduceMotion = window.matchMedia("(prefers-reduced-motion: reduce)");
  const scrollMode = () => (reduceMotion.matches ? "auto" : "smooth");

  /* ---------------- toast ---------------- */
  function toast(text, kind = "") {
    const host = $("#toasts");
    const el = document.createElement("div");
    el.className = "toast " + kind;
    el.textContent = text;
    host.appendChild(el);
    setTimeout(() => el.remove(), 3600);
    while (host.children.length > 4) host.firstElementChild.remove();
  }

  function onHotkey(result) {
    if (result.hidden) toast(`已全部隐藏（${result.count} 个进程）· ${result.summary || ""}`, "ok");
    else toast("已全部恢复（隐藏规则已清空）", "ok");
    load();
  }

  /* ---------------- 导航 ---------------- */
  setHtml("#nav", PAGES.map(([id, label]) => `
    <li><button data-page="${id}" aria-current="${id === state.page ? "page" : "false"}">
      <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" aria-hidden="true">${ICONS[id]}</svg>
      <span>${label}</span></button></li>`).join(""));

  function go(page) {
    state.page = page;
    $$("#nav button").forEach((b) => b.setAttribute("aria-current", b.dataset.page === page ? "page" : "false"));
    PAGES.forEach(([id]) => { $("#page-" + id).hidden = id !== page; });
    if (state.data) render();
  }

  document.addEventListener("click", (e) => {
    // 点空白/切页收起"再点一次"待确认态；点命令按钮本身不算（允许连着确认两个）。
    if (!e.target.closest("[data-cmd]")) disarmAll();

    const nav = e.target.closest("[data-page]");
    if (nav) return go(nav.dataset.page);

    const expand = e.target.closest("[data-expand]");
    if (expand) {
      const key = expand.dataset.expand;
      if (state.expanded.has(key)) state.expanded.delete(key); else state.expanded.add(key);
      return renderProcesses();
    }

    const cmd = e.target.closest("[data-cmd]");
    if (cmd) return run(cmd.dataset.cmd, cmd);

    const delObject = e.target.closest("[data-del-object]");
    if (delObject) {
      return command("delRule", { kind: delObject.dataset.delObject, value: delObject.dataset.delValue })
        .then((r) => toast((r && r.summary) || "已删除", "ok"));
    }

    const pickMode = e.target.closest("[data-pick-mode]");
    if (pickMode && state.pick) {
      return call("addWindowRule", { hwnd: state.pick.hwnd, mode: pickMode.dataset.pickMode }).then((r) => {
        toast((r && (r.summary || r.error)) || "已应用窗口规则", r && r.ok ? "ok" : "bad");
        state.pick = null;
        $("#pick-actions").hidden = true;
        load();
      });
    }

    if (e.target.closest("[data-pick-cancel]")) {
      state.pick = null;
      $("#pick-actions").hidden = true;
      return;
    }

    const retry = e.target.closest("[data-retry-pids]");
    if (retry) {
      return Promise.all(retry.dataset.retryPids.split(",").map((pid) => call("reinjectPid", { pid: Number(pid) })))
        .then(() => { toast("已提交重试", "ok"); load(); });
    }

    const applyProfile = e.target.closest("[data-profile-apply]");
    if (applyProfile) {
      return command("applyProfile", { name: applyProfile.dataset.profileApply }).then((r) => {
        toast((r && (r.summary || r.error)) || "已应用", r && r.ok ? "ok" : "bad");
      });
    }

    const deleteProfile = e.target.closest("[data-profile-delete]");
    if (deleteProfile) {
      return command("deleteProfile", { name: deleteProfile.dataset.profileDelete }).then((r) => {
        toast((r && (r.summary || r.error)) || "已删除", r && r.ok ? "ok" : "bad");
      });
    }

    const tab = e.target.closest("[data-tab]");
    if (tab) {
      state.tab = tab.dataset.tab;
      $$("#tabs button").forEach((b) => {
        const on = b.dataset.tab === state.tab;
        b.setAttribute("aria-selected", String(on));
        b.tabIndex = on ? 0 : -1;           // 单一 tab 序列（APG roving tabindex）
      });
      return renderObjects();
    }
  });

  document.addEventListener("change", async (e) => {
    const group = e.target.closest("[data-hide-group]");
    if (group) {
      const app = findApp(group.dataset.hideGroup);
      // 行级开关写"按应用"规则（重启后仍生效）；单实例开关才写 pid。
      if (app) await command("setHideApp", { name: app.name, pids: app.pids, desired: group.checked });
      return;
    }

    const single = e.target.closest("[data-hide-pid]");
    if (single) {
      await command("setHidePid", { pid: Number(single.dataset.hidePid), desired: single.checked });
      return;
    }

    const tb = e.target.closest("[data-taskbar-group]");
    if (tb) {
      const app = findApp(tb.dataset.taskbarGroup);
      if (app) await command("setTaskbar", { name: app.name, pids: app.pids, desired: tb.checked });
      return;
    }

    const cap = e.target.closest("[data-capture-group]");
    if (cap) {
      const app = findApp(cap.dataset.captureGroup);
      if (app) await command("setCapture", { name: app.name, pids: app.pids, desired: cap.checked });
      return;
    }

    const hotkey = e.target.closest("#hotkey-toggle");
    if (hotkey) {
      state.hotkey = hotkey.checked;
      await call("setHotkey", { enabled: hotkey.checked });
      toast(hotkey.checked ? "已启用 Ctrl+Alt+H" : "已停用 Ctrl+Alt+H");
    }

    const auto = e.target.closest("#autoupdate-toggle");
    if (auto) {
      await call("setAutoUpdate", { enabled: auto.checked });
      toast(auto.checked ? "启动时会检查更新" : "已关闭启动检查更新");
    }

    const tray = e.target.closest("#tray-toggle");
    if (tray) {
      await call("setCloseToTray", { enabled: tray.checked });
      toast(tray.checked ? "关闭窗口时会缩到托盘" : "关闭窗口即退出");
    }
  });

  async function pickWindow() {
    if (!webview) { toast("预览模式不支持拾取窗口", "warn"); return; }
    toast("窗口马上隐藏，2.5 秒内把鼠标移到目标窗口上", "warn");
    const result = await call("pickWindow");
    if (!result || !result.ok) { toast((result && result.error) || "没取到窗口", "bad"); return; }

    const pid = Number(result.pid);
    const app = state.data && state.data.apps.find((a) => a.pids.includes(pid));
    if (!app) { toast(`取到的是系统窗口（PID ${pid}），列表里没有它`, "bad"); return; }

    state.expanded.add(app.key);
    state.q = ""; state.onlyHidden = false; state.onlyWin = false;
    $("#q").value = ""; syncQClear(); syncChips(); renderProcesses();

    state.pick = { hwnd: result.hwnd, title: result.title, pid };
    $("#pick-text").textContent = `已选中窗口：${result.title || "(无标题)"}（PID ${pid}）`;
    $("#pick-actions").hidden = false;

    const row = $(`[data-hide-group="${CSS.escape(app.key)}"]`)?.closest(".row");
    if (row) {
      row.scrollIntoView({ block: "center", behavior: scrollMode() });
      row.classList.add("flash");
      setTimeout(() => row.classList.remove("flash"), 1600);
    }
    toast(`已定位：${app.display}（PID ${pid}）`, "ok");
  }

  document.addEventListener("keydown", (e) => {
    if (!state.data || state.page !== "processes") return;

    const tag = (e.target.tagName || "").toLowerCase();
    if (tag === "input" || tag === "textarea" || tag === "select") {
      if (e.key === "Escape") { clearFilters(); e.target.blur(); }
      return;
    }

    const apps = visibleApps();
    if (apps.length === 0) return;

    const index = Math.max(0, apps.findIndex((a) => a.key === state.selKey));

    if (e.key === "ArrowDown" || e.key === "ArrowUp") {
      e.preventDefault();
      const next = e.key === "ArrowDown"
        ? Math.min(apps.length - 1, index + (state.selKey ? 1 : 0))
        : Math.max(0, index - 1);
      state.selKey = apps[next].key;
      renderProcesses();
      document.querySelector(`[data-hide-group="${CSS.escape(state.selKey)}"]`)?.closest(".row")?.scrollIntoView({ block: "nearest" });
      return;
    }

    if (e.key === " ") {
      e.preventDefault();
      const app = apps[index];
      if (app) command("setHideApp", { name: app.name, pids: app.pids, desired: !app.hidden });
      return;
    }

    if (e.key === "Enter") {
      const app = apps[index];
      if (app) { state.expanded.add(app.key); renderProcesses(); }
      return;
    }

    if (e.key === "Escape") clearFilters();
  });

  // Esc 取消所有"再点一次"待确认态（任意页面）
  document.addEventListener("keydown", (e) => {
    if (e.key === "Escape" && armedButtons.size) disarmAll();
  });

  // tablist 键盘：←→ Home End 切换，走与点击同一条路径（APG Tabs）
  $("#tabs").addEventListener("keydown", (e) => {
    const keys = ["ArrowLeft", "ArrowRight", "Home", "End"];
    if (!keys.includes(e.key)) return;
    const tabs = $$("#tabs button");
    const i = tabs.indexOf(document.activeElement);
    if (i < 0) return;
    e.preventDefault();
    const next = e.key === "Home" ? 0
      : e.key === "End" ? tabs.length - 1
        : (i + (e.key === "ArrowRight" ? 1 : -1) + tabs.length) % tabs.length;
    tabs[next].click();
    tabs[next].focus();
  });

  const qClear = $("#q-clear");
  function syncQClear() { qClear.hidden = $("#q").value.length === 0; }
  // R24：输入防抖——别每敲一个字就全量重渲
  const debounce = (fn, ms) => { let t = 0; return (...a) => { clearTimeout(t); t = setTimeout(() => fn(...a), ms); }; };
  const applyQuery = debounce((value) => { state.q = value.trim().toLowerCase(); renderProcesses(); }, 120);
  $("#q").addEventListener("input", (e) => { syncQClear(); applyQuery(e.target.value); });
  qClear.addEventListener("click", () => { $("#q").value = ""; state.q = ""; syncQClear(); $("#q").focus(); renderProcesses(); });
  $("#f-hidden").addEventListener("click", () => { state.onlyHidden = !state.onlyHidden; syncChips(); renderProcesses(); });
  $("#f-win").addEventListener("click", () => { state.onlyWin = !state.onlyWin; syncChips(); renderProcesses(); });

  function syncChips() {
    $("#f-hidden").setAttribute("aria-pressed", String(state.onlyHidden));
    $("#f-win").setAttribute("aria-pressed", String(state.onlyWin));
  }

  function clearFilters() {
    state.q = ""; state.onlyHidden = false; state.onlyWin = false;
    $("#q").value = ""; syncQClear(); syncChips(); renderProcesses();
  }

  const findApp = (key) => (state.data ? state.data.apps.find((a) => a.key === key) : null);

  /* ---------------- 命令 ---------------- */
  // 注入在后台跑，命令本身立刻返回；这里先做乐观回显 + "处理中"标记，等后台事件再刷新。
  function scheduleLoad(delay = 120) {
    clearTimeout(state.loadTimer);
    state.loadTimer = setTimeout(load, delay);
  }

  function markPending(pids, overrides) {
    (pids || []).forEach((pid) => state.pending.add(Number(pid)));
    if (overrides) overrides.forEach((value, pid) => state.overrides.set(Number(pid), value));
    renderProcesses();
  }

  // 忙碌态必须可见（R2）；互斥锁必须在 finally 释放，异常也要解锁（R3）。
  function setBusy(on) {
    state.busy = on;
    document.documentElement.dataset.busy = on ? "1" : "0";
    const main = $("#main");
    if (main) main.setAttribute("aria-busy", on ? "true" : "false");
    $$("[data-cmd]").forEach((b) => { b.disabled = on; });
  }

  async function command(cmd, args) {
    if (state.busy) return;
    setBusy(true);
    try {
      const pids = args && args.pids ? args.pids : (args && args.pid ? [args.pid] : []);
      const overrides = cmd === "setHide" && args ? new Map(pids.map((p) => [Number(p), !!args.desired])) : null;

      if (pids.length) markPending(pids, overrides);

      let result;
      try {
        result = await call(cmd, args);
      } catch (err) {
        toast("操作失败：" + (err && err.message ? err.message : String(err)), "bad");
        return;
      }

      if (result && result.summary) {
        const failed = /失败|受保护|无权/.test(result.summary);
        toast(result.summary, failed ? "bad" : "ok");
      }

      scheduleLoad(80);
    } finally {
      setBusy(false);
    }
  }

  function onBackgroundState(message) {
    if (message) toast(message, /失败|受保护|无权/.test(message) ? "bad" : "ok");
    scheduleLoad(60);
  }

  // 破坏性操作：按钮先变"再点一次确认"，再点一次才执行。
  // 不设自动过期（WCAG 2.2.1：时限不可调即缺陷）：Esc 或点其它地方取消；每个按钮各自独立（R4）。
  const armedButtons = new Set();
  function disarm(btn) {
    if (!btn) return;
    btn.dataset.armed = "0";
    btn.classList.remove("armed");
    if (btn.dataset.armedLabel) { btn.textContent = btn.dataset.armedLabel; delete btn.dataset.armedLabel; }
    armedButtons.delete(btn);
  }
  function disarmAll() { [...armedButtons].forEach(disarm); }
  function arm(btn, label) {
    if (btn.dataset.armed === "1") return true;
    btn.dataset.armed = "1";
    btn.dataset.armedLabel = btn.textContent;
    btn.classList.add("armed");
    btn.textContent = label;
    armedButtons.add(btn);
    return false;
  }
  function run(name, button) {
    if (name === "detach-all") {
      // 脱离注入只卸 DLL：开关仍然亮（规则还在）。说清楚，否则会被当成"没生效"。
      return command("detachAll").then(() => toast("已脱离注入：DLL 全部卸载，规则保留（开关仍亮）。要清空规则点「清空规则」", "ok"));
    }
    if (name === "restore-all") {
      if (!arm(button, "再点一次确认清空")) return;
      disarm(button);
      return command("restoreAll").then(() => toast("已清空全部显式规则", "ok"));
    }
    if (name === "refresh") { return load(); }
    if (name === "reinject-all") {
      return command("reinjectAll").then((r) => toast((r && r.summary) || "已提交重新注入", "ok"));
    }
    if (name === "check-update") {
      return call("checkUpdate").then((r) => {
        toast(r && r.hasUpdate ? `发现新版本 ${r.latest}` : `已是最新（${(r && r.latest) || "?"}）`, r && r.hasUpdate ? "ok" : "");
        load();
      });
    }
    if (name === "download-update") {
      toast("开始下载并校验…", "warn");
      return call("downloadUpdate").then((r) => {
        toast((r && (r.summary || r.error)) || "下载失败", r && r.ok ? "ok" : "bad");
        load();
      });
    }
    if (name === "open-verify") {
      return call("openVerifyWindow").then(() => toast("已打开验证窗：在「采集预览」里对照", "ok"));
    }
    if (name === "capture-preview") {
      return call("capturePreview").then(() => toast("采集预览已打开：看不到的窗口就是已被排除", "ok"));
    }
    if (name === "open-release") {
      return call("openUrl", { url: "https://github.com/Qinghuanyan/Curtain/releases/latest" });
    }
    if (name === "toggle-pause") {
      return command("togglePause").then((r) => toast((r && r.summary) || "已切换暂停", "ok"));
    }
    if (name === "save-profile") {
      const input = $("#profile-name");
      const value = input.value.trim();
      if (!value) { input.focus(); toast("先给场景起个名字", "warn"); return; }
      return command("saveProfile", { name: value }).then((r) => {
        if (r && r.ok) { input.value = ""; toast(r.summary || "已保存", "ok"); }
        else { toast((r && r.error) || "保存失败", "bad"); }
        load();
      });
    }
    if (name === "pick-window") { return pickWindow(); }
    if (name === "restart-elevated") {
      return call("restartElevated").then((r) => {
        toast((r && (r.summary || r.error)) || "已请求提权重启", r && r.ok ? "ok" : "bad");
      });
    }
    if (name === "full-restore") {
      if (!arm(button, "再点一次完全还原")) return;
      disarm(button);
      return command("fullRestore").then((r) => toast((r && r.summary) || "已完全还原", "ok"));
    }
    if (name === "clear-log") { return call("clearLog").then(load); }
    if (name === "export-log") {
      return call("exportLog").then((r) => {
        toast(r && r.ok ? `日志已导出：${r.path}` : "导出失败（今天还没有日志）", r && r.ok ? "ok" : "bad");
        load();
      });
    }
    if (name === "open-log-folder") { return call("openLogFolder"); }
    if (name === "clear-filters") { return clearFilters(); }
    if (name === "add-rule") {
      const kind = $("#add-kind").value, value = $("#add-value").value.trim();
      if (!value) { $("#add-value").focus(); return; }
      return command("addRule", { kind, value }).then(() => { $("#add-value").value = ""; toast(`已加入隐藏：${value}`, "ok"); });
    }
  }

  /* ---------------- 渲染 ---------------- */
  function render() {
    if (!state.data) return;
    renderChrome();
    if (state.page === "processes") renderProcesses();
    if (state.page === "objects") renderObjects();
    if (state.page === "verify") renderVerify();
    if (state.page === "settings") renderSettings();
    if (state.busy) setBusy(true); // 重渲出来的新按钮也要跟着置灰
  }

  function renderChrome() {
    const d = state.data;
    $("#version").textContent = `${d.version.version} · 构建 ${d.version.build}`;
    $("#version").title = d.version.display;
    $("#cfgPath").textContent = d.paths.config;
    // 顶部五段状态 + 前置链：先回答"为什么没生效"，再列数据
    const all = d.apps;
    const configured = all.filter((a) => a.hidden || a.taskbar || a.capture || a.nameRule).length;
    const working = all.filter((a) => a.injectedCurrent > 0).length;
    const failed = all.filter((a) => a.instances.some((i) => i.lastResult)).length;
    const pending = all.filter((a) => (a.capture || a.taskbar) && a.injectedCurrent === 0 && !a.instances.some((i) => i.lastResult)).length;
    const statsEl = $("#stats");
    if (statsEl) {
      const cells = [["全部", all.length, ""], ["有规则", configured, ""], ["生效中", working, "on"],
        ["待生效", pending, pending ? "warn" : ""], ["做不到", failed, failed ? "bad" : ""]];
      setHtml(statsEl, cells.map((p) => '<span class="stat ' + p[2] + '"><b class="num">' + p[1] + '</b>' + p[0] + '</span>').join(""));
    }
    const pre = $("#prereq");
    if (pre) {
      const hideRules = (d.ruleSummary && d.ruleSummary.hiddenRules) || 0;
      // 没有隐藏规则时，"接入任务管理器"这件事根本不存在：别摆一条永远"未接入"的提示。
      if (hideRules === 0) {
        pre.hidden = true;
      } else {
      const observers = ((d.ruleSummary && d.ruleSummary.observers) || 0);
      const rs = d.ruleSummary || {};
      // 用用户能认的程序名（任务管理器 / 资源管理器），不用"查看程序"这种抽象称呼；0/2 这种数字对用户没有意义
      const steps = [
        ["控制台", d.elevated ? "已提权" : "未提权", !!d.elevated],
        ["任务管理器", rs.observerTaskmgr ? "已接入" : "未接入", !!rs.observerTaskmgr],
        ["资源管理器", rs.observerExplorer ? "已接入" : "未接入", !!rs.observerExplorer],
        ["待生效", pending + " 个", pending === 0],
      ];
      setHtml(pre, '<span class="pre-lead">隐藏只改「别人看到的结果」：任务管理器与资源管理器必须先接入，否则它们看到的仍是真相</span>'
        + steps.map(([t, s, ok]) => '<span class="pre-step ' + (ok ? "ok" : "warn") + '">' + t + ' · ' + s + '</span>').join('<span class="pre-arrow">→</span>')
        + ((pending > 0 || !rs.observerTaskmgr || !rs.observerExplorer) ? '<button class="btn primary pre-btn" data-cmd="reinject-all">立即接入</button>' : ""));
      pre.hidden = false;
      }
    }

    const elevBanner = $("#elev-banner");
    if (elevBanner) elevBanner.hidden = d.elevated !== false;

    const summary = d.ruleSummary || { hiddenRules: 0, injected: 0, observers: 0 };
    const banner = $("#stale-banner");
    if (banner) {
      // 后端会给出"为什么任务管理器还看得见"（未提权 / 还没补上），优先显示它。
      const hint = String(summary.observerHint || "");
      const hideStale = (summary.hiddenRules || 0) > 0 && (summary.observers || 0) === 0;
      const windowStale = d.apps.some((a) => (a.capture || a.taskbar) && a.injectedCurrent === 0);
      const stale = !!hint || hideStale || windowStale;
      banner.hidden = !stale;
      const text = $("#stale-text");
      if (text && stale) {
        text.textContent = hint || (hideStale
          ? `有 ${summary.hiddenRules} 条隐藏规则，但任务管理器 / 资源管理器还没接入，隐藏暂时看不到效果。`
          : "有窗口规则（防截屏 / 任务栏）的目标进程还没注入，规则暂未生效。");
      }
    }

    const paused = !!(d.config && d.config.paused);
    const pauseButton = $("#pause-btn");
    if (pauseButton) pauseButton.textContent = paused ? "恢复" : "暂停";
    const pausedTag = $("#paused-tag");
    if (pausedTag) pausedTag.hidden = !paused;
  }

  function renderProfiles() {
    const d = state.data;
    const list = $("#profile-list");
    const empty = $("#profile-empty");
    const profiles = (d && d.profiles) || [];

    $("#profile-path").textContent = (d && d.paths && d.paths.profiles) || "%APPDATA%\\Curtain\\profiles.json";
    setHtml(list, profiles.map((p) => `
      <li>
        <div>
          <div class="name">${esc(p.name)}</div>
          <div class="dim u-caption">${p.pids} 个实例 · ${p.apps} 个应用${p.hidetaskbar ? " · 任务栏" : ""}${p.hidecapture ? " · 采集排除" : ""}</div>
        </div>
        <div class="stack">
          <button class="btn" data-profile-apply="${esc(p.name)}">应用</button>
          <button class="btn ghost" data-profile-delete="${esc(p.name)}">删除</button>
        </div>
      </li>`).join(""));

    empty.hidden = profiles.length > 0;
    list.hidden = profiles.length === 0;
  }

  function renderSkeleton() {
    $("#rows").className = "skel";
    setHtml("#rows", Array.from({ length: 8 }).map(() => `
      <div class="row">
        <div class="cell"><span class="sk w60"></span></div>
        <div class="cell"><span class="sk w40"></span></div>
        <div class="cell win-col"><span class="sk w30"></span></div>
        <div class="cell right"><span class="sk track"></span></div>
        <div class="cell right"><span class="sk track"></span></div>
        <div class="cell right"><span class="sk track"></span></div>
      </div>`).join(""));
    $("#rows-empty").hidden = true;
  }

  // 把本地乐观状态贴回服务端数据：用户在等后台注入时，开关不会"自己弹回去"。
  function applyOverrides(apps) {
    if (!state.overrides.size) return apps;

    return apps.map((a) => {
      let changed = false;
      const instances = a.instances.map((i) => {
        if (state.overrides.has(i.pid)) {
          changed = true;
          return { ...i, hidden: state.overrides.get(i.pid) };
        }
        return i;
      });

      if (!changed) return a;

      const hiddenCount = instances.filter((i) => i.hidden).length;
      return { ...a, instances, hiddenCount, hidden: hiddenCount === instances.length };
    });
  }

  // 当前筛选/排序后的应用列表（键盘导航与渲染共用一份，避免两处逻辑漂移）。
  function visibleApps() {
    const d = state.data;
    let apps = applyOverrides(d.apps.slice());

    if (state.onlyHidden) apps = apps.filter((a) => a.hiddenCount > 0);
    if (state.onlyWin) apps = apps.filter((a) => a.windows > 0);
    if (state.q) {
      apps = apps.filter((a) =>
        (a.name + " " + a.display + " " + a.pids.join(" ") + " " + a.instances.map((i) => i.title).join(" ")).toLowerCase().includes(state.q));
    }

    // 异常优先：做不到 → 待生效 → 部分生效 → 已生效 → 无规则（人来这里是处理异常的）
    const rank = (a) => {
      const on = a.hidden || a.taskbar || a.capture || a.nameRule;
      if (a.instances.some((i) => i.lastResult)) return 0;
      if (!on) return 4;
      if (a.injectedCurrent === 0) return 1;
      if (a.injectedCurrent < a.count) return 2;
      return 3;
    };
    apps.sort((a, b) => (rank(a) - rank(b)) || (b.hiddenCount - a.hiddenCount) || (b.windows - a.windows) || a.display.localeCompare(b.display));
    return apps;
  }

  // 焦点保持（R1）：轮询重渲前记住焦点控件，重渲后放回原位。
  function focusToken() {
    const a = document.activeElement;
    return a && a.dataset ? a.dataset.fk || null : null;
  }
  function restoreFocus(token) {
    if (!token) return;
    const el = document.querySelector('[data-fk="' + CSS.escape(token) + '"]');
    if (el) el.focus({ preventScroll: true });
  }
  // 给每行控件挂稳定标识（据它还原焦点），比手写进模板少一半改动面。
  function tagFocus() {
    $$("#rows [data-expand]").forEach((el) => { el.dataset.fk = "expand:" + el.dataset.expand; });
    $$("#rows [data-hide-group]").forEach((el) => { el.dataset.fk = "hide:" + el.dataset.hideGroup; });
    $$("#rows [data-taskbar-group]").forEach((el) => { el.dataset.fk = "tb:" + el.dataset.taskbarGroup; });
    $$("#rows [data-capture-group]").forEach((el) => { el.dataset.fk = "cap:" + el.dataset.captureGroup; });
    $$("#rows [data-hide-pid]").forEach((el) => { el.dataset.fk = "hidepid:" + el.dataset.hidePid; });
  }

  let lastRowSig = "";
  // R24：内容没变就不重建 DOM（5 秒轮询重建会丢焦点、丢选区）
  function renderProcesses(force) {
    const apps = visibleApps();
    const sig = JSON.stringify(apps) + "|" + [...state.expanded].join(",") + "|" + state.selKey
      + "|" + state.pending.size + "|" + JSON.stringify(state.data.ruleSummary || {})
      + "|" + state.q + state.onlyHidden + state.onlyWin;
    if (!force && sig === lastRowSig) return;
    lastRowSig = sig;
    const token = focusToken();

    $("#rows").className = "";
    setHtml("#rows", apps.map((a) => rowHtml(a)).join(""));
    tagFocus();
    restoreFocus(token);

    // 空态动作必须幂等（R5）：每次渲染按当前"空因"重算，而不是改写一次留着。
    $("#rows-empty").hidden = apps.length > 0;
    const filtering = !!(state.q || state.onlyHidden || state.onlyWin);
    const emptyBtn = $("#rows-empty .btn");
    emptyBtn.dataset.cmd = filtering ? "clear-filters" : "refresh";
    emptyBtn.textContent = filtering ? "清除筛选" : "刷新列表";
  }

  function rowHtml(a) {
    const expanded = state.expanded.has(a.key);
    const selected = state.selKey === a.key;
    const partial = a.hiddenCount > 0 && a.hiddenCount < a.count;
    const pending = a.pids.some((p) => state.pending.has(Number(p)));
    const observers = ((state.data && state.data.ruleSummary) || {}).observers || 0;
    const failure = (a.instances.map((i) => i.lastResult).filter(Boolean))[0];
    // 只有窗口类规则（采集/任务栏）才需要"注入目标进程"；纯隐藏靠查看程序过滤，
    // 目标没 DLL 是正常的，不能再显示"未注入"（那会让人以为隐藏没生效）。
    const needsTarget = !!(a.capture || a.taskbar);
    const retry = (!pending && needsTarget && a.injectedCurrent === 0)
      ? `<button class="btn ghost" data-retry-pids="${a.pids.join(',')}" title="重试注入">重试</button>`
      : "";
    // 行上保持干净：查看程序是否就绪只在顶部提示，不逐行重复。

    // 行状态统一成四类：无规则 / 已生效 / 待生效 / 做不到 —— 与顶部五段计数同一套词
    const configured = !!(a.hidden || a.taskbar || a.capture || a.nameRule);
    const status = (() => {
      if (!configured) return { kind: "", label: "无规则" };
      if (failure) return { kind: "bad", label: "做不到" };
      if (pending) return { kind: "warn", label: "处理中" };
      if (a.injectedStale > 0) return { kind: "warn", label: "待更新" };
      if (needsTarget && a.injectedCurrent === 0) return { kind: "warn", label: "待生效" };
      if (!needsTarget && a.hidden && observers < 1) return { kind: "warn", label: "待生效" };
      return { kind: "on", label: "已生效" };
    })();
    const injectTag = '<span class="tag ' + status.kind + '">' + status.label + '</span>';

    const instanceRows = expanded ? `
      <div class="instances">
        <div class="verdict">
          <div class="verdict-h">生效判定</div>
          <div class="verdict-r"><b>规则</b><span>${configured ? (a.nameRule ? "已按进程名配置（重启仍生效）" : "已按 PID 配置") : "未配置任何规则"}</span></div>
          <div class="verdict-r"><b>执行</b><span>${needsTarget ? (a.injectedCurrent > 0 ? `目标已注入 ${a.injectedCurrent}/${a.count}` : "目标进程还没注入") : "隐藏由任务管理器 / 资源管理器过滤，目标进程不需要注入"}</span></div>
          <div class="verdict-r"><b>边界</b><span>${failure ? esc(failure) : "无"}</span></div>
        </div>
        ${a.instances.map((i) => `
          <div class="inst">
            <div>
              <span class="ititle" title="${esc(i.title || "（无窗口标题）")}">${esc(i.title || "（无窗口标题）")}</span>
              ${i.injectState === "none" ? "" : `<span class="tag ${i.injectState === "stale" ? "warn" : "on"} u-ml-6">${i.injectState === "stale" ? "待更新" : "已生效"}</span>`}
            </div>
            <div class="num">${i.pid}</div>
            <div class="instsw">
              <label class="sw" title="只隐藏这个实例">
                <span class="lbl">隐藏这个实例</span>
                <input type="checkbox" data-hide-pid="${i.pid}" ${i.hidden ? "checked" : ""} aria-label="隐藏 PID ${i.pid}" />
                <span class="track"></span>
              </label>
            </div>
          </div>`).join("")}
      </div>` : "";

    return `
      <div class="rowgroup" data-app="${esc(a.key)}">
      <div class="row ${a.hidden ? "hidden-row" : ""}${selected ? " sel" : ""}" role="group" aria-label="${esc(a.display)}">
        <div class="cell">
          <button class="groupname" data-expand="${esc(a.key)}" aria-expanded="${expanded}">
            <svg class="chev" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" aria-hidden="true"><path d="m9 6 6 6-6 6"/></svg>
            <span class="names">
              <span class="name" title="${esc(a.name)}">${esc(a.display)}${a.count > 1 ? `<span class="count-badge">${a.count} 个进程</span>` : ""}</span>
              <span class="title">${esc(a.name)}${a.instances.find((i) => i.title) ? " · " + esc(a.instances.find((i) => i.title).title) : ""}</span>
            </span>
          </button>
        </div>
        <div class="cell pid-col"><span class="num">${a.count > 1 ? a.count + " pid" : a.pids[0]}</span>${injectTag}</div>
        <div class="cell win-col right"><span class="dim">${a.windows > 0 ? a.windows + " 个" : "—"}</span></div>
        <div class="cell swcell">
          <label class="sw" title="${a.count > 1 ? "切换整组（" + a.count + " 个进程）" : "隐藏这个进程"}">
            <span class="lbl">隐藏进程</span>
            <input type="checkbox" data-hide-group="${esc(a.key)}" ${a.hidden ? "checked" : ""} aria-label="隐藏 ${esc(a.display)}" />
            <span class="track"></span>${pending ? '<span class="st">处理中…</span>' : partial ? `<span class="st">部分 ${a.hiddenCount}/${a.count}</span>` : ""}
          </label>
        </div>
        <div class="cell swcell">
          <label class="sw" title="从任务栏与 Alt-Tab 中移除（窗口仍可用）">
            <span class="lbl">任务栏</span>
            <input type="checkbox" data-taskbar-group="${esc(a.key)}" ${a.taskbar ? "checked" : ""} aria-label="隐藏任务栏 ${esc(a.display)}" />
            <span class="track"></span>
          </label>
        </div>
        <div class="cell swcell">
          <label class="sw" title="${a.count === 1 && a.instances[0].captureOverride ? "逐进程覆盖" : "跟随全局模式"}">
            <span class="lbl">防截屏</span>
            <input type="checkbox" data-capture-group="${esc(a.key)}" ${a.capture ? "checked" : ""} aria-label="窗口防截屏 ${esc(a.display)}" />
            <span class="track"></span>
          </label>
        </div>
      </div>
      ${instanceRows}
      </div>`;
  }

  // 一 tab 一 panel（APG Tabs）：每个面板带自己的 aria-labelledby，不共用一块。
  function objPanel(g, selected) {
    const items = g.items || [];
    const list = items.map(function (o) {
      return '<li><time>' + esc(g.label) + '</time><span class="name">' + esc(o.name) + '</span>'
        + '<button class="btn ghost u-ml-auto" data-del-object="' + esc(g.kind) + '" data-del-value="' + esc(o.name) + '">删除</button></li>';
    }).join("");
    return '<div class="card panel" id="obj-panel-' + esc(g.kind) + '" role="tabpanel" aria-labelledby="tab-' + esc(g.kind) + '" tabindex="-1"' + (selected ? "" : " hidden") + '>'
      + '<div class="card-h"><h2>' + esc(g.label) + '</h2><span class="tag">' + items.length + ' 条</span></div>'
      + '<ul class="list">' + list + '</ul>'
      + '<div class="empty"' + (items.length ? " hidden" : "") + '><b>这一类还没有规则</b>在下面选类型、填值，加入隐藏。规则写在配置键里，重启仍在。</div>'
      + '</div>';
  }

  function renderObjects() {
    const d = state.data;
    setHtml("#obj-panels", $$("#tabs button").map(function (t) {
      const kind = t.dataset.tab;
      const g = d.objects.find(function (x) { return x.kind === kind; }) || { kind: kind, label: t.textContent.trim(), items: [] };
      return objPanel(g, kind === state.tab);
    }).join(""));
  }

  function renderVerify() {
    const d = state.data;
    const passed = d.selfcheck.filter((r) => r.verdict === "pass").length;
    $("#verify-count").textContent = `${passed} / ${d.selfcheck.length} 通过`;
    // 判据页做成表格：判据 / 预期 / 实测 / 结论——四列对齐才看得出哪条没过
    setHtml("#verify-list", d.selfcheck.map((r) => {
      const kind = r.verdict === "pass" ? "on" : r.verdict === "fail" ? "bad" : "off";
      const word = r.verdict === "pass" ? "通过" : r.verdict === "fail" ? "失败" : "未知";
      return '<div class="vr"><span class="vr-name">' + esc(r.name) + '</span>'
        + '<span>' + esc(r.expected) + '</span>'
        + '<span>' + esc(r.actual) + '</span>'
        + '<span class="tag ' + kind + ' vr-verdict">' + word + '</span></div>';
    }).join(""));
  }

  function renderSettings() {
    renderProfiles();
    const d = state.data;
    $("#log-path").textContent = d.paths.log;
    $("#hotkey-toggle").checked = !!d.config.hotkey;
    $("#tray-toggle").checked = d.config.closetotray !== 0;
    $("#autoupdate-toggle").checked = !!d.config.autoupdate;

    if (d.config.autoupdate && state.data.update && !state.data.update.checked && !state.autoChecked) {
      state.autoChecked = true;
      call("checkUpdate").then(() => load());
    }
    state.hotkey = !!d.config.hotkey;

    const update = d.update || null;
    const updateState = $("#update-state");
    if (updateState) {
      updateState.textContent = !update || !update.checked
        ? "尚未检查"
        : update.error
          ? `检查失败：${update.error}`
          : update.hasUpdate
            ? `发现新版本 ${update.latest}（当前 ${d.version.version}）`
            : `已是最新（${update.latest}）`;
    }

    $("#ver-version").textContent = d.version.version;
    $("#ver-build").textContent = String(d.version.build);
    $("#ver-payload").textContent = String(d.version.payloadBuild == null ? d.version.build : d.version.payloadBuild);
    $("#ver-time").textContent = d.version.time;
    $("#ver-config").textContent = d.paths.config;

    setHtml("#log-list", (d.log || []).map((l) => `<li><time>${esc(l.time)}</time><span>${esc(l.text)}</span></li>`).join(""));
    $("#log-empty").hidden = (d.log || []).length > 0;
  }

  /* ---------------- 预览模式数据（无 WebView2 时浏览器里也能看） ---------------- */
  const store = {
    config: { hidecapture: 0, hidetaskbar: 0, hotkey: 1, closetotray: 1, paused: 0 },
    hidden: new Set([8812]),
    capture: new Map([["notes.exe", true]]),
    taskbar: new Set(),
    log: [
      { time: "18:02:11", text: "接入 资源管理器（4120）：已接入" },
      { time: "18:02:09", text: "隐藏 2 个进程（按 PID）" },
      { time: "18:01:50", text: "新增规则 paths = C:\\tmp\\red.txt" }
    ]
  };

  const PROCS = [
    ["explorer.exe", 4120, 3, "Program Manager"],
    ["WeChat.exe", 6620, 2, "微信"],
    ["WeChat.exe", 6621, 1, "文件传输助手"],
    ["WeChat.exe", 6622, 0, ""],
    ["notepad.exe", 8812, 1, "无标题 - 记事本"],
    ["msedge.exe", 3311, 5, "新标签页"],
    ["Code.exe", 1290, 2, "index.html - Curtain"],
    ["pwsh.exe", 9104, 1, "Windows PowerShell"],
    ["Taskmgr.exe", 3188, 1, "任务管理器"]
  ];

  function mock(cmd, a) {
    if (cmd === "setHide") {
      const pids = a.pids || [];
      pids.forEach((pid) => a.desired ? store.hidden.add(pid) : store.hidden.delete(pid));
      store.log.unshift({ time: now(), text: `${a.desired ? "隐藏" : "恢复"} ${pids.length} 个进程` });
      return { ok: true, summary: a.desired ? `已隐藏 ${pids.length} 个进程` : "已恢复" };
    }
    if (cmd === "setHidePid") {
      if (a.desired) store.hidden.add(a.pid); else store.hidden.delete(a.pid);
      return { ok: true, summary: a.desired ? "已隐藏 1 个进程" : "已恢复" };
    }
    if (cmd === "setCapture") { store.capture.set(a.name, a.desired); return { ok: true }; }
    if (cmd === "setTaskbar") { if (a.desired) store.taskbar.add(a.name); else store.taskbar.delete(a.name); return { ok: true }; }
    if (cmd === "addRule") { store.log.unshift({ time: now(), text: `新增规则 ${a.kind} = ${a.value}` }); return { ok: true }; }
    if (cmd === "restoreAll") { store.hidden.clear(); store.capture.clear(); store.taskbar.clear(); return { ok: true }; }
    if (cmd === "detachAll") { return { ok: true, detached: 6, failed: 0 }; }
    if (cmd === "setHotkey") { store.config.hotkey = a.enabled ? 1 : 0; return { ok: true }; }
    if (cmd === "exportLog") { return { ok: true, path: "C:\\Users\\you\\Desktop\\curtain-20261129-180500.log" }; }
    if (cmd === "clearLog") { store.log = []; return { ok: true }; }
    return snapshot();
  }

  function now() { return new Date().toTimeString().slice(0, 8); }

  function snapshot() {
    const byName = new Map();
    PROCS.forEach(([name, pid, windows, title]) => {
      if (!byName.has(name)) byName.set(name, []);
      byName.get(name).push({ pid, windows, title });
    });

    const apps = [...byName.entries()].map(([name, list]) => {
      const instances = list.map((i) => {
        const hidden = store.hidden.has(i.pid);
        const override = store.capture.has(name) ? store.capture.get(name) : null;
        const capture = override !== null ? override : (store.config.hidecapture === 2 || (store.config.hidecapture === 1 && hidden));
        return {
          pid: i.pid, title: i.title, windows: i.windows, hidden, capture,
          taskbar: store.taskbar.has(name), captureOverride: override === null ? null : (override ? "on" : "off"),
          injectState: hidden ? "current" : "none", build: 1900, mask: 1
        };
      });

      const hiddenCount = instances.filter((i) => i.hidden).length;
      const captureCount = instances.filter((i) => i.capture).length;
      const current = instances.filter((i) => i.injectState === "current").length;

      return {
        key: name, name, display: name.replace(/\.exe$/i, ""), pids: instances.map((i) => i.pid),
        instances, count: instances.length, windows: instances.reduce((n, i) => n + i.windows, 0),
        hiddenCount, captureCount, taskbarCount: instances.filter((i) => i.taskbar).length,
        hidden: hiddenCount === instances.length && instances.length > 0,
        capture: captureCount === instances.length,
        taskbar: store.taskbar.has(name),
        injectedCurrent: current, injectedStale: 0,
        injectLabel: current === instances.length ? "已注入" : current > 0 ? `已注入 ${current}/${instances.length}` : "未注入"
      };
    });
    return {
      preview: true,
      version: { version: "1.9.0", build: 1904, payloadBuild: 1904, time: "2026-11-29 20:40", display: "1.9.0 · 构建 1904 · 2026-11-29 20:40" },
      config: { ...store.config },
      apps,
      injected: apps.filter((a) => a.injectedCurrent > 0).length,
      injectedStale: 0,
      pending: [],
      profiles: [],
      ruleSummary: { hiddenRules: 1, injected: 1, observers: 1, observerExplorer: true, observerTaskmgr: false, paused: 0 },
      update: { checked: false, hasUpdate: false, latest: "1.9.4" },
      elevated: true,
      objects: [
        { kind: "paths", label: "文件路径", items: [{ name: "C:\\tmp\\red.txt", meta: "文件路径" }] },
        { kind: "registry_paths", label: "注册表路径", items: [] },
        { kind: "service_names", label: "服务名", items: [] },
        { kind: "tcp_local", label: "TCP 本地端口", items: [] },
        { kind: "user_names", label: "用户名", items: [] }
      ],
      selfcheck: [
        { name: "载荷版本", expected: "构建 1900", actual: "1.9.0 · 2026-11-29 18:00", verdict: "pass" },
        { name: "注入模式", expected: "按需注入（无常驻服务）", actual: "已注入 4 个进程", verdict: "pass" },
        { name: "配置键可读", expected: "HKLM\\SOFTWARE\\$7cconfig", actual: "可读", verdict: "pass" },
        { name: "窗口亲和性 API 支持", expected: "build ≥ 19041", actual: "22631", verdict: "pass" },
        { name: "进程视图交叉验证", expected: "NtGetNextProcess ≥ 枚举结果", actual: "枚举 46 · NtGetNextProcess 52", verdict: "pass" },
        { name: "日志落盘", expected: "C:\\Temp\\curtain", actual: "已写入", verdict: "pass" },
        { name: "全局热键", expected: "Ctrl+Alt+H（可关）", actual: "已启用", verdict: "pass" }
      ],
      log: store.log,
      paths: {
        config: "HKLM\\SOFTWARE\\$7cconfig",
        log: "C:\\Users\\you\\AppData\\Local\\Temp\\curtain\\20261129.log",
        logFolder: "C:\\Users\\you\\AppData\\Local\\Temp\\curtain",
        profiles: "C:\\Users\\you\\AppData\\Roaming\\Curtain\\profiles.json"
      }
    };
  }

  async function load() {
    const data = await call("state");
    // state 失败时保留上一份数据，只提示，别让界面停在旧快照上还以为是最新。
    if (!data || data.ok === false) {
      toast("刷新失败：" + ((data && data.error) || "后台没有返回数据"), "bad");
      return;
    }
    state.data = data;

    // 服务端的 pending 才是准的：后台任务结束时它会被清空，这时才丢掉本地乐观覆盖。
    const serverPending = new Set(((state.data && state.data.pending) || []).map(Number));
    state.pending = serverPending;
    for (const pid of [...state.overrides.keys()]) {
      if (!serverPending.has(pid)) state.overrides.delete(pid);
    }

    render();
  }

  function boot() {
    renderSkeleton();
    syncChips();
    go("processes");
    load();
  }

  // 新启动的程序不会自动出现：进程页可见时每 5 秒重取一次快照。
  setInterval(() => {
    if (document.visibilityState !== "visible") return;
    if (state.page !== "processes" || state.busy) return;
    load();
  }, 5000);

  boot();
})();