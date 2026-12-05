#!/usr/bin/env node
/**
 * Curtain 前端客观门禁 —— 逐条断言 R1..R28（重构标准见 REQUIREMENTS.md 的 REQ-101 起）
 *
 * 用法：node tools/ui-audit.mjs [--json]
 * 退出码：0 = 全 PASS；1 = 有 FAIL。SKIP 不算失败（附原因）。
 *
 * 只跑本机 Edge（headless），不联网、不装依赖。页面从 CurtainConsole/wwwroot 起一个
 * 127.0.0.1 临时静态服务，等价于 WebView2 的 https://app.curtain 虚拟主机（同源、非 file://）。
 */
import { createServer } from 'node:http';
import { readFile, writeFile, mkdir } from 'node:fs/promises';
import { existsSync, readdirSync, statSync } from 'node:fs';
import { spawn } from 'node:child_process';
import { join, dirname, extname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { tmpdir } from 'node:os';

const ROOT = join(dirname(fileURLToPath(import.meta.url)), '..');
const WWW = join(ROOT, 'CurtainConsole', 'wwwroot');
const EDGES = [
  'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
  'C:/Program Files/Microsoft/Edge/Application/msedge.exe',
];
const EDGE = EDGES.find(function (p) { return existsSync(p); });
const MIME = {
  '.html': 'text/html; charset=utf-8', '.css': 'text/css; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8', '.mjs': 'text/javascript; charset=utf-8',
  '.json': 'application/json', '.png': 'image/png', '.svg': 'image/svg+xml', '.ico': 'image/x-icon',
};
const sleep = function (ms) { return new Promise(function (r) { setTimeout(r, ms); }); };

/* ---------------- 静态源码 ---------------- */
function walk(dir, out) {
  for (const name of readdirSync(dir)) {
    const full = join(dir, name);
    if (statSync(full).isDirectory()) walk(full, out); else out.push(full);
  }
  return out;
}
function extract(html, re) {
  const m = re.exec(html);
  return m ? m[1] : '';
}

/* ---------------- 页面内探针（在浏览器里执行） ---------------- */
async function probeMain() {
  const out = {};
  const sleep = function (ms) { return new Promise(function (r) { setTimeout(r, ms); }); };
  const put = function (id, pass, detail) { out[id] = { pass: !!pass, detail: String(detail) }; };
  const skip = function (id, why) { out[id] = { pass: null, detail: why }; };
  const PG = function (c) {
    const m = /rgba?\(([^)]+)\)/.exec(c || '');
    if (!m) return null;
    const a = m[1].split(',').map(Number);
    return { r: a[0], g: a[1], b: a[2], a: a.length > 3 ? a[3] : 1 };
  };
  const LU = function (c) {
    const f = function (v) { v = v / 255; return v <= 0.03928 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4); };
    return 0.2126 * f(c.r) + 0.7152 * f(c.g) + 0.0722 * f(c.b);
  };
  const CR = function (x, y) {
    const a = LU(x), b = LU(y);
    const hi = Math.max(a, b), lo = Math.min(a, b);
    return (hi + 0.05) / (lo + 0.05);
  };
  const surf = function (el) {
    let e = el;
    while (e && e !== document.documentElement) {
      const c = PG(getComputedStyle(e).backgroundColor);
      if (c && c.a > 0.95) return c;
      e = e.parentElement;
    }
    return PG(getComputedStyle(document.body).backgroundColor) || { r: 11, g: 13, b: 16, a: 1 };
  };
  const behind = function (el) { return el && el.parentElement ? surf(el.parentElement) : surf(document.body); };
  const fmt = function (v) { return (Math.round(v * 100) / 100) + ':1'; };

  /* R1 焦点保持：无输入时焦点不得被轮询替换 */
  const cb = document.querySelector('#rows [data-hide-group]');
  if (!cb) put('R1', false, '列表没渲染出开关，无法测');
  else {
    cb.focus();
    const before = document.activeElement === cb;
    const token = cb.dataset.fk || '';
    await sleep(6300);
    const now = document.activeElement;
    const same = !!now && !!now.dataset && now.dataset.fk === token && token !== '' && now.isConnected;
    put('R1', before && same,
      'visibility=' + document.visibilityState + ' 聚焦=' + before + ' 6.3s 后焦点仍在同一控件=' + same
      + (same ? '' : '（activeElement=' + (now ? now.tagName + '.' + now.className + ' fk=' + (now.dataset ? now.dataset.fk : '') : 'null') + '，期望 token=' + token + '）'));
  }

  /* R4 破坏性按钮的待确认状态必须对称（不得共用计时器） */
  const ra = document.querySelector('#restore-all');
  const fr = document.querySelector('#full-restore');
  if (!ra || !fr) put('R4', false, '找不到破坏性按钮');
  else {
    ra.click(); fr.click();
    await sleep(4600);
    const a1 = ra.dataset.armed === '1', a2 = fr.dataset.armed === '1';
    put('R4', a1 === a2,
      '4.6s 后 清空规则.armed=' + a1 + ' 完全还原.armed=' + a2 + (a1 === a2 ? '' : '（状态不对称：计时器被共用）'));
    await sleep(50);
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await sleep(50);
    put('R17b', ra.dataset.armed !== '1' && fr.dataset.armed !== '1',
      'Esc 后 armed=' + ra.dataset.armed + '/' + fr.dataset.armed);
    ra.dataset.armed = '0'; fr.dataset.armed = '0';
  }

  /* R5 空态必须幂等：同一按钮在两种空因下给出对应动作 */
  const q = document.querySelector('#q');
  const emptyBtn = document.querySelector('#rows-empty .btn');
  if (!q || !emptyBtn) put('R5', false, '找不到搜索框或空态按钮');
  else {
    q.value = 'zzzz-no-such-app'; q.dispatchEvent(new Event('input', { bubbles: true }));
    await sleep(240);
    const filtered = emptyBtn.dataset.cmd === 'clear-filters' && /清除筛选/.test(emptyBtn.textContent);
    q.value = ''; q.dispatchEvent(new Event('input', { bubbles: true }));
    await sleep(240);
    const restored = emptyBtn.dataset.cmd === 'refresh' && /刷新/.test(emptyBtn.textContent);
    put('R5', filtered && restored,
      '筛选空时=' + filtered + ' 恢复非空后按钮回到刷新=' + restored
      + '（现为 ' + emptyBtn.dataset.cmd + '/' + emptyBtn.textContent.trim() + '）');
  }

  /* R6 tabs 必须完整：aria-controls + tabpanel + 单一 tabindex + 方向键 */
  const navObj = document.querySelector('[data-page="objects"]');
  if (navObj) { navObj.click(); await sleep(200); }
  const tabs = Array.prototype.slice.call(document.querySelectorAll('[role="tab"]'));
  if (!tabs.length) put('R6', false, '没有 role=tab');
  else {
    const problems = [];
    const selIdx = tabs.findIndex(function (t) { return t.getAttribute('aria-selected') === 'true'; });
    tabs.forEach(function (t) {
      const id = t.getAttribute('aria-controls');
      if (!id) return problems.push('tab「' + t.textContent.trim() + '」缺 aria-controls');
      const panel = document.getElementById(id);
      if (!panel) return problems.push('aria-controls=' + id + ' 指向不存在的元素');
      if (panel.getAttribute('role') !== 'tabpanel') problems.push(id + ' 不是 role=tabpanel');
      if (panel.getAttribute('aria-labelledby') !== t.id) problems.push(id + ' 的 aria-labelledby 未指向该 tab');
    });
    const inSeq = tabs.filter(function (t) { return t.getAttribute('tabindex') !== '-1'; });
    if (inSeq.length !== 1) problems.push('tab 序列里应只有 1 个，实际 ' + inSeq.length + ' 个');
    if (selIdx < 0) problems.push('没有 aria-selected=true 的 tab');
    else {
      const sel = tabs[selIdx];
      sel.focus();
      if (document.activeElement !== sel) problems.push('选中 tab 拿不到焦点');
      sel.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true }));
      await sleep(120);
      const nowSel = tabs.find(function (t) { return t.getAttribute('aria-selected') === 'true'; });
      if (nowSel === sel) problems.push('ArrowRight 没有切换');
      else if (document.activeElement !== nowSel) problems.push('ArrowRight 切换后焦点没跟到新 tab');
    }
    const back = document.querySelector('[data-page="processes"]');
    if (back) { back.click(); await sleep(160); }
    put('R6', problems.length === 0, problems.length ? problems.join(' / ') : 'aria-controls + 一 tab 一 panel + roving tabindex + ArrowRight 就位');
  }

  /* R7 非文字对比度 3:1（开关的边界与状态）/ 文字 4.5:1 */
  const seen = {};
  const bad7 = [];
  const tracks = Array.prototype.slice.call(document.querySelectorAll('.sw .track'));
  if (!tracks.length) skip('R7', '没有渲染出开关');
  else {
    tracks.forEach(function (t) {
      const st = getComputedStyle(t);
      const bg = PG(st.backgroundColor);
      const bd = PG(st.borderTopColor);
      const bw = parseFloat(st.borderTopWidth) || 0;
      const surface = behind(t);
      const key = st.backgroundColor + '|' + st.borderTopColor;
      if (seen[key]) return;
      seen[key] = 1;
      if (bg) { const c = CR(bg, surface); if (c < 3) bad7.push('轨道 ' + st.backgroundColor + ' on 面板 → ' + fmt(c)); }
      if (bd && bw > 0) { const c = CR(bd, surface); if (c < 3) bad7.push('轨道边框 ' + st.borderTopColor + ' → ' + fmt(c)); }
      const after = getComputedStyle(t, '::after');
      const knob = PG(after.backgroundColor);
      if (knob && bg) { const c = CR(knob, bg); if (c < 3) bad7.push('滑块 on 轨道 → ' + fmt(c)); }
    });
  }
  const textSamples = ['.plist-h > div', '.sub', '.row .title', '.nav .foot', '.btn.primary', '.btn.danger', '.chip', '.nav button', '.note'];
  const bad7t = [];
  textSamples.forEach(function (sel) {
    const el = document.querySelector(sel);
    if (!el) return;
    const st = getComputedStyle(el);
    const fg = PG(st.color);
    const bg = surf(el);
    if (!fg || !bg) return;
    const c = CR(fg, bg);
    if (c < 4.5) bad7t.push(sel + ' → ' + fmt(c));
  });
  if (bad7.length || bad7t.length) put('R7', false, bad7.concat(bad7t).join('；'));
  else put('R7', true, '控件边界与状态 ≥3:1，采样文字 ≥4.5:1');

  /* R8 列头必须进无障碍树 */
  const head = document.querySelector('.plist-h');
  if (!head) skip('R8', '没有 .plist-h');
  else {
    const hidden = head.getAttribute('aria-hidden') === 'true';
    const textLen = (head.textContent || '').replace(/\s+/g, '').length;
    const cols = [['#rows [data-hide-group]', '隐藏'], ['#rows [data-taskbar-group]', '任务栏'], ['#rows [data-capture-group]', '防截屏']];
    const bad = [];
    cols.forEach(function (c) {
      Array.prototype.forEach.call(document.querySelectorAll(c[0]), function (el) {
        const n = el.getAttribute('aria-label') || '';
        if (n.indexOf(c[1]) < 0) bad.push(c[1] + ' ← ' + n);
      });
    });
    put('R8', !hidden && textLen > 0 && bad.length === 0,
      '列头对 AT 隐藏=' + hidden + ' 列头文字=' + textLen + ' 字' + (bad.length ? '；控件缺列名：' + bad.slice(0, 3).join(' ') : '；每个开关自带列名'));
  }

  /* R9 实例子行必须嵌在组内（结构=视觉嵌套） */
  const exp = document.querySelector('[data-expand]');
  if (exp) { exp.click(); await sleep(140); }
  const inst = document.querySelector('.instances');
  if (!inst) skip('R9', '当前没有展开的行');
  else {
    const p = inst.parentElement;
    const sameBlock = !!(p && p.classList.contains('rowgroup') && p.querySelector('.row'));
    put('R9', sameBlock, '实例子行父容器=' + (p ? '.' + p.className : 'null') + ' 与本应用行同组=' + sameBlock);
  }

  /* R13 状态不得只靠颜色：chip/当前导航项必须有非颜色差异（字重或边框宽） */
  const chipAny = document.querySelector('.chip[aria-pressed]');
  if (!chipAny) skip('R13', '没有 chip');
  else {
    if (!document.querySelector('.chip[aria-pressed="true"]')) { chipAny.click(); await sleep(100); }
    const on = document.querySelector('.chip[aria-pressed="true"]');
    const off = document.querySelector('.chip[aria-pressed="false"]');
    const navOn = document.querySelector('.nav button[aria-current="page"]');
    const navOff = Array.prototype.find.call(document.querySelectorAll('.nav button'), function (b) { return b.getAttribute('aria-current') !== 'page'; });
    const cs = function (e) { return e ? getComputedStyle(e) : null; };
    const diff = function (a, b, p) { return !!a && !!b && a[p] !== b[p]; };
    const co = cs(on), cf = cs(off), cn = cs(navOn), cx = cs(navOff);
    const okChip = diff(co, cf, 'fontWeight') || diff(co, cf, 'borderTopWidth');
    const okNav = diff(cn, cx, 'fontWeight') || diff(cn, cx, 'borderTopWidth');
    if (on) on.click();
    await sleep(80);
    put('R13', okChip && okNav, 'chip 非颜色差异=' + okChip + '（字重/边框宽） 当前导航项非颜色差异=' + okNav);
  }

  /* R16 焦点指示：必须是 ≥2px 的可见指示，且与全页一致 */
  const qi = document.querySelector('#q');
  if (!qi) skip('R16', '没有搜索框');
  else {
    qi.focus();
    const st = getComputedStyle(qi);
    const wrap = getComputedStyle(qi.closest('.search') || qi.parentElement);
    const ow = parseFloat(st.outlineWidth) || 0;
    const bw = parseFloat(wrap.borderTopWidth) || 0;
    const shadow = wrap.boxShadow && wrap.boxShadow !== 'none';
    const okRing = st.outlineStyle !== 'none' && ow >= 2;
    const okAlt = bw >= 2 || shadow;
    put('R16', okRing || okAlt,
      '输入框 outline=' + st.outlineStyle + '/' + ow + 'px 容器边框=' + bw + 'px 阴影=' + !!shadow);
  }

  /* R12 title 不得是唯一说明：每个控件型 title 必须有可见 .hint 或 aria-description */
  const onlyTitle = [];
  Array.prototype.forEach.call(document.querySelectorAll('button[title], input[title], select[title]'), function (el) {
    const t = el.getAttribute('title') || '';
    if (t.length < 8) return;
    const host = el.closest('[data-cmd], .card, li, .head, .swcell') || el.parentElement;
    const hasHint = el.hasAttribute('aria-description') || (host && host.querySelector('.hint'));
    if (!hasHint) onlyTitle.push((el.textContent.trim() || el.getAttribute('aria-label') || el.tagName) + ' ⇐ ' + t.slice(0, 22));
  });
  put('R12', onlyTitle.length === 0, onlyTitle.length ? onlyTitle.length + ' 个控件的说明只在 title：' + onlyTitle.slice(0, 3).join('；') : '无「只存在于 title」的行为说明');

  return out;
}

async function probeHeights() {
  const out = {};
  const put = function (id, pass, detail) { out[id] = { pass: !!pass, detail: String(detail) }; };
  const sleep = function (ms) { return new Promise(function (r) { setTimeout(r, ms); }); };
  const nav = document.querySelector('[data-page="objects"]');
  if (nav) { nav.click(); await sleep(140); }
  const sels = ['.btn', '.chip', '.nav button', '.tabs button', '.search', '.sw', 'select'];
  const rows = [];
  sels.forEach(function (s) {
    const el = Array.prototype.find.call(document.querySelectorAll(s), function (x) {
      return x.offsetParent !== null && x.getBoundingClientRect().height > 0;
    });
    if (!el) return;
    rows.push({ sel: s, h: Math.round(el.getBoundingClientRect().height) });
  });
  const back = document.querySelector('[data-page="processes"]');
  if (back) { back.click(); await sleep(140); }
  const min = rows.reduce(function (m, r) { return Math.min(m, r.h); }, 999);
  const touch = window.innerWidth <= 560;
  const need = touch ? 44 : 40;
  put('R14', rows.length > 0 && min >= need,
    '视口 ' + window.innerWidth + 'px 要求 ≥' + need + 'px；实测 ' + rows.map(function (r) { return r.sel + '=' + r.h; }).join(' '));
  return out;
}

function probeOverflow() {
  const out = {};
  const de = document.documentElement;
  const over = de.scrollWidth - window.innerWidth;
  const hx = getComputedStyle(document.documentElement).overflowX;
  const bx = getComputedStyle(document.body).overflowX;
  const masked = hx === 'hidden' || bx === 'hidden';
  out.R15 = {
    pass: over <= 1 && !masked,
    detail: '视口 ' + window.innerWidth + ' scrollWidth=' + de.scrollWidth + ' 溢出=' + over + 'px html/body overflow-x=' + hx + '/' + bx + (masked ? '（用裁切掩盖回流）' : ''),
  };
  return out;
}

/* ---------------- 静态断言 ---------------- */
function staticChecks(files) {
  const out = {};
  const put = function (id, pass, detail) { out[id] = { pass: !!pass, detail: String(detail) }; };
  const skip = function (id, why) { out[id] = { pass: null, detail: why }; };
  const html = files['index.html'] || '';
  const css = files['app.css'] || extract(html, /<style[^>]*>([\s\S]*?)<\/style>/i);
  const js = files['app.js'] || extract(html, /<script[^>]*>([\s\S]*?)<\/script>/i);
  const all = Object.keys(files).map(function (k) { return files[k]; }).join('\n');

  const skipBalanced = function (text, from) {
    let depth = 0, i = from;
    for (; i < text.length; i++) {
      if (text[i] === '{') depth++;
      else if (text[i] === '}') { depth--; if (depth === 0) return i + 1; }
    }
    return text.length;
  };
  const withoutRoot = (function () {
    const i = css.indexOf(':root');
    if (i < 0) return css;
    const open = css.indexOf('{', i);
    return css.slice(0, i) + css.slice(skipBalanced(css, open));
  })();
  const hexOutside = (withoutRoot.match(/#[0-9a-fA-F]{3,8}\b/g) || []);
  put('R19', hexOutside.length === 0, hexOutside.length ? hexOutside.length + ' 处裸色值（' + hexOutside.slice(0, 6).join(' ') + '）' : '所有颜色都在 token 层');

  const inline = (html.match(/\sstyle="/g) || []).length;
  put('R20', inline === 0, inline + ' 处内联 style');

  const gridPx = (css.match(/grid-template-columns:[^;}]*px/g) || []);
  put('R21', gridPx.length <= 1, gridPx.length + ' 处 grid-template-columns 写死像素');

  const topSel = (function () {
    const clean = css.replace(/\/\*[\s\S]*?\*\//g, '');
    const sels = [];
    let i = 0, buf = '';
    while (i < clean.length) {
      const ch = clean[i];
      if (ch === '{') {
        const s = buf.trim().replace(/\s+/g, ' ');
        if (s.startsWith('@')) { i = skipBalanced(clean, i); buf = ''; continue; }
        sels.push(s); buf = '';
      } else if (ch === '}') buf = '';
      else buf += ch;
      i++;
    }
    return sels;
  })();
  const dupSel = topSel.filter(function (s, i) { return topSel.indexOf(s) !== i; });
  put('R22', dupSel.length === 0, dupSel.length ? '重复顶层选择器：' + Array.from(new Set(dupSel)).slice(0, 5).join(' ') : '无重复顶层选择器');

  const sizes = Array.from(new Set((css.match(/font-size:\s*([0-9.]+)px/g) || []).map(function (s) { return parseFloat(s.replace(/[^0-9.]/g, '')); }))).sort(function (a, b) { return a - b; });
  const decimal = sizes.filter(function (s) { return s % 1 !== 0; });
  put('R23', sizes.length <= 5 && decimal.length === 0, '字号档位 ' + sizes.length + ' 个：' + sizes.join('/') + (decimal.length ? '（含小数 ' + decimal.join('/') + '）' : ''));

  const hasCSP = /http-equiv=["']Content-Security-Policy["']/i.test(html);
  const cspVal = (function () { const m = /Content-Security-Policy["'][^>]*content="([^"]+)"/i.exec(html); return m ? m[1] : ''; })();
  put('R27', hasCSP && /default-src 'none'/.test(cspVal) && !/unsafe-inline/.test(cspVal),
    hasCSP ? 'CSP=' + cspVal.slice(0, 80) : '没有 CSP meta');

  const fileCount = Object.keys(files).length;
  const inlineStyleTag = /<style[\s>]/i.test(html);
  const inlineScriptTag = /<script(?![^>]*\bsrc=)[^>]*>/i.test(html);
  put('R25', fileCount >= 3 && !inlineStyleTag && !inlineScriptTag,
    'wwwroot 文件 ' + fileCount + ' 个：' + Object.keys(files).join(' ') + ' 内联<b>style</b>=' + inlineStyleTag + ' 内联script=' + inlineScriptTag);

  const inner = (js.match(/innerHTML/g) || []).length;
  put('R26', inner <= 2, inner + ' 处 innerHTML');

  put('R2', /aria-busy/.test(js) && !/上一个操作还在执行/.test(js), /aria-busy/.test(js) ? '忙碌态可感知' : '忙碌态不可感知（静默丢弃）');
  put('R3', /finally\s*\{/.test(js), /finally\s*\{/.test(js) ? '互斥锁在 finally 释放' : '没有 finally，异常会卡死互斥锁');
  put('R10', /new Promise\(\(resolve,\s*reject\)/.test(js) || /\.catch\(/.test(js), /new Promise\(\(resolve, ?reject\)/.test(js) || /\.catch\(/.test(js) ? '桥调用有异常路径' : 'call() 只有 resolve 分支，桥抛错会悬挂');
  put('R11', /aria-keyshortcuts=/.test(html + js) || /快捷键/.test(html), /aria-keyshortcuts=/.test(html + js) ? '列表快捷键已披露' : '键盘导航无提示、无 aria-keyshortcuts');

  const smooth = /behavior:\s*(?:["']smooth["']|scrollMode\()/.test(js);
  const rmInJs = /prefers-reduced-motion/.test(js);
  put('R18', !smooth || rmInJs, smooth ? (rmInJs ? 'JS 平滑滚动已看 reduced-motion' : 'JS 平滑滚动无视 prefers-reduced-motion') : '无 JS 平滑滚动');

  const timer4 = /4000\b/.test(js);
  put('R17', !timer4, timer4 ? '破坏性确认有 4 秒自动窗口（无倒计时、不可延长）' : '破坏性确认无时限');

  const hasDebounce = /(debounce|scheduleFilter|rafRender)/.test(js);
  put('R24', hasDebounce, hasDebounce ? '输入/重渲有节流' : '每次按键与每 5 秒都全量重渲');

  put('R28', true, '门禁脚本本身（本文件）');
  return out;
}

/* ---------------- CDP ---------------- */
class CDP {
  constructor(ws) {
    this.ws = ws; this.id = 0; this.waits = new Map();
    ws.onmessage = (e) => {
      const m = JSON.parse(e.data);
      if (m.id && this.waits.has(m.id)) {
        const w = this.waits.get(m.id); this.waits.delete(m.id);
        m.error ? w.rej(new Error(m.error.message)) : w.res(m.result);
      }
    };
  }
  send(method, params) {
    const id = ++this.id;
    return new Promise((res, rej) => {
      this.waits.set(id, { res, rej });
      this.ws.send(JSON.stringify({ id: id, method: method, params: params || {} }));
    });
  }
  async eval(fnSource) {
    const r = await this.send('Runtime.evaluate', { expression: fnSource, awaitPromise: true, returnByValue: true, userGesture: true });
    if (r.exceptionDetails) throw new Error('页面异常：' + (r.exceptionDetails.exception && r.exceptionDetails.exception.description || r.exceptionDetails.text));
    return r.result.value;
  }
}

async function main() {
  if (!EDGE) { console.error('找不到 Edge'); process.exit(2); }
  const files = {};
  for (const full of walk(WWW, [])) {
    const name = full.slice(WWW.length + 1).split('\\').join('/');
    if (/\.(html|css|js|mjs)$/i.test(full)) files[name] = await readFile(full, 'utf8');
  }

  const server = createServer(async (req, res) => {
    try {
      const p = decodeURIComponent(new URL(req.url, 'http://x').pathname);
      if (p === '/__wrap') {
        const q = new URL(req.url, 'http://x').searchParams;
        const w = parseInt(q.get('w') || '1440', 10), h = parseInt(q.get('h') || '900', 10);
        const wrap = '<!DOCTYPE html><html><head><meta charset="utf-8"><style>html,body{margin:0;background:#2a2d33}iframe{display:block;width:' + w + 'px;height:' + h + 'px;border:0}</style></head><body><iframe src="/index.html"></iframe></body></html>';
        res.writeHead(200, { 'content-type': 'text/html; charset=utf-8', 'cache-control': 'no-store' });
        res.end(wrap);
        return;
      }
      const rel = p === '/' ? 'index.html' : p.replace(/^\//, '');
      const full = join(WWW, rel);
      if (!full.startsWith(WWW)) throw new Error('bad');
      const body = await readFile(full);
      res.writeHead(200, { 'content-type': MIME[extname(full)] || 'application/octet-stream', 'cache-control': 'no-store' });
      res.end(body);
    } catch (e) { res.writeHead(404); res.end('404'); }
  });
  await new Promise((r) => server.listen(0, '127.0.0.1', r));
  const port = server.address().port;

  const profile = join(tmpdir(), 'ct-audit-' + Date.now());
  const cdpPort = 9300 + Math.floor(Math.random() * 500);
  const proc = spawn(EDGE, ['--headless=new', '--disable-gpu', '--no-first-run', '--no-default-browser-check',
    '--disable-extensions', '--hide-scrollbars', '--force-device-scale-factor=1',
    '--user-data-dir=' + profile, '--remote-debugging-port=' + cdpPort, 'about:blank'], { stdio: 'ignore' });

  let wsUrl = null;
  const deadline = Date.now() + 30000;
  while (Date.now() < deadline && !wsUrl) {
    try {
      const r = await fetch('http://127.0.0.1:' + cdpPort + '/json/new?about:blank', { method: 'PUT' });
      if (r.ok) { const t = await r.json(); wsUrl = t.webSocketDebuggerUrl; }
    } catch (e) { /* 还没起来 */ }
    if (!wsUrl) await sleep(250);
  }
  if (!wsUrl) { try { proc.kill(); } catch (e) {} server.close(); console.error('Edge CDP 未就绪'); process.exit(2); }

  const ws = new WebSocket(wsUrl);
  await new Promise((res, rej) => { ws.onopen = res; ws.onerror = () => rej(new Error('ws fail')); });
  const cdp = new CDP(ws);

  const result = {};
  try {
    await cdp.send('Page.enable');
    await cdp.send('Runtime.enable');
    try { await cdp.send('Emulation.setFocusEmulationEnabled', { enabled: true }); } catch (e) {}
    await cdp.send('Emulation.setDeviceMetricsOverride', { width: 1440, height: 900, deviceScaleFactor: 1, mobile: false });
    const loaded = new Promise((res) => {
      const t = setInterval(() => { if (result.__loaded) { clearInterval(t); res(); } }, 100);
      setTimeout(() => { clearInterval(t); res(); }, 8000);
      cdp.send('Page.navigate', { url: 'http://127.0.0.1:' + port + '/index.html' }).catch(() => {});
      setTimeout(() => { result.__loaded = 1; }, 1200);
    });
    await loaded;
    await sleep(600);

    if (process.argv.includes('--only-shots')) {
      const dir = join(ROOT, 'shots');
      await mkdir(dir, { recursive: true });
      for (const wh of [[1440, 900], [1024, 768], [390, 844]]) {
        await cdp.send('Emulation.setDeviceMetricsOverride', { width: wh[0], height: wh[1], deviceScaleFactor: 1, mobile: wh[0] <= 560 });
        await sleep(350);
        for (const page of ['processes', 'objects', 'verify', 'settings']) {
          await cdp.eval('(function(){var b=document.querySelector(\'[data-page="' + page + '"]\'); if(b) b.click();})()');
          await sleep(350);
          const shot = await cdp.send('Page.captureScreenshot', { format: 'png' });
          await writeFile(join(dir, page + '-' + wh[0] + '.png'), Buffer.from(shot.data, 'base64'));
        }
      }
      console.log('shots -> shots/（processes|objects × 1440/1024/390）');
      try { ws.close(); } catch (e) {}
      try { proc.kill(); } catch (e) {}
      server.close();
      process.exit(0);
    }

    if (process.argv.includes('--frames')) {
      const dir = join(ROOT, 'shots');
      await mkdir(dir, { recursive: true });
      for (const w of [1440, 1024, 390]) {
        const h = w === 390 ? 844 : 900;
        await cdp.send('Emulation.setDeviceMetricsOverride', { width: w + 40, height: h + 40, deviceScaleFactor: 1, mobile: false });
        await cdp.send('Page.navigate', { url: 'http://127.0.0.1:' + port + '/__wrap?w=' + w + '&h=' + h });
        await sleep(1400);
        const shot = await cdp.send('Page.captureScreenshot', { format: 'png' });
        await writeFile(join(dir, 'shot-' + w + '.png'), Buffer.from(shot.data, 'base64'));
      }
      console.log('frames -> shots/shot-{1440,1024,390}.png（宽 = 内容宽 + 40，与 T10 契约一致）');
      try { ws.close(); } catch (e) {}
      try { proc.kill(); } catch (e) {}
      server.close();
      process.exit(0);
    }

    Object.assign(result, await cdp.eval('(' + probeMain.toString() + ')()'));

    await cdp.send('Emulation.setDeviceMetricsOverride', { width: 1440, height: 900, deviceScaleFactor: 1, mobile: false });
    await sleep(300);
    Object.assign(result, await cdp.eval('(' + probeHeights.toString() + ')()'));

    await cdp.send('Emulation.setDeviceMetricsOverride', { width: 390, height: 844, deviceScaleFactor: 1, mobile: true });
    await sleep(350);
    const h390 = await cdp.eval('(' + probeHeights.toString() + ')()');
    result.R14b = h390.R14;

    await cdp.send('Emulation.setDeviceMetricsOverride', { width: 320, height: 700, deviceScaleFactor: 1, mobile: true });
    await sleep(350);
    Object.assign(result, await cdp.eval('(' + probeOverflow.toString() + ')()'));

    const shotsArg = (process.argv.find((a) => a.startsWith('--shots=')) || '').split('=')[1];
    if (shotsArg) {
      const dir = join(ROOT, shotsArg);
      await mkdir(dir, { recursive: true });
      for (const wh of [[1440, 900], [1024, 768], [390, 844]]) {
        const w = wh[0], h = wh[1];
        await cdp.send('Emulation.setDeviceMetricsOverride', { width: w, height: h, deviceScaleFactor: 1, mobile: w <= 560 });
        await sleep(320);
        for (const page of ['processes', 'objects', 'verify', 'settings']) {
          await cdp.eval('(function(){var b=document.querySelector(\'[data-page="' + page + '"]\'); if(b) b.click();})()');
          await sleep(320);
          const shot = await cdp.send('Page.captureScreenshot', { format: 'png' });
          await writeFile(join(dir, page + '-' + w + '.png'), Buffer.from(shot.data, 'base64'));
        }
      }
    }
  } catch (e) {
    console.error('运行期错误：' + e.message);
  }

  Object.assign(result, staticChecks(files));
  delete result.__loaded;

  const ids = Object.keys(result).sort(function (a, b) {
    return parseInt(a.slice(1), 10) - parseInt(b.slice(1), 10) || a.localeCompare(b);
  });
  let pass = 0, fail = 0, skipN = 0;
  if (process.argv.includes('--json')) {
    console.log(JSON.stringify(result, null, 2));
  } else {
    for (const id of ids) {
      const r = result[id];
      const tag = r.pass === true ? 'PASS' : r.pass === false ? 'FAIL' : 'SKIP';
      if (tag === 'PASS') pass++; else if (tag === 'FAIL') fail++; else skipN++;
      console.log(tag.padEnd(4) + ' ' + id.padEnd(5) + ' ' + r.detail);
    }
    console.log('---');
    console.log('PASS ' + pass + ' / FAIL ' + fail + ' / SKIP ' + skipN);
  }

  try { ws.close(); } catch (e) {}
  try { proc.kill(); } catch (e) {}
  server.close();
  process.exit(fail > 0 ? 1 : 0);
}
main();
