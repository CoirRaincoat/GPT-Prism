import assert from "node:assert/strict";
import { randomUUID } from "node:crypto";
import { test } from "node:test";
import vm from "node:vm";
import { surfaceExpression } from "./surface.mjs";

// Exercise the exact expression given to CDP. This fixture records CSSOM
// operations and supplied computed values. It is not a browser or DWM test.
function fixture() {
  const id = randomUUID();
  const appSheet = {};
  const attrs = new Map([["data-codex-os", "win32"]]);
  const timers = new Map();
  const listeners = new Map();
  const faults = {};
  const events = {
    addEventListener(type, listener) { listeners.set(type, listener); },
    removeEventListener(type, listener) {
      if (listener === listeners.get(type)) listeners.delete(type);
    },
  };
  const window = { ...events, navigation: events };
  window.top = window;
  const location = new URL("app://-/index.html");
  const style = {
    color: "rgb(192, 202, 245)", backgroundColor: "rgb(26, 27, 38)",
    visibility: "visible", fontFamily: "Cascadia Code", fontSize: "15px",
    fontWeight: "400", lineHeight: "20px", letterSpacing: "normal",
    backgroundImage: "url(private-image)", backdropFilter: "none",
  };
  const document = {
    documentElement: {
      hasAttribute: (name) => attrs.has(name),
      getAttribute: (name) => attrs.get(name),
      classList: { contains: (name) => name === "electron-opaque" },
    },
    adoptedStyleSheets: [appSheet],
    hasFocus: () => true,
    querySelector(selector) {
      if (selector.startsWith("#codex-dream-skin-")) return faults.wallpaper ? {} : null;
      if (selector.includes("app-shell-panel-background")) return null;
      if (faults.sidebarGone && selector.startsWith("aside.")) return null;
      if (faults.inputGone && selector.includes("contenteditable")) return null;
      return {
        selector, getClientRects: () => [{}],
        get innerText() { throw new Error("private-text"); },
        get textContent() { throw new Error("private-text"); },
        get value() { throw new Error("private-text"); },
      };
    },
  };
  const context = vm.createContext({
    document, window, location, URLSearchParams,
    CSSStyleSheet: class {
      cssRules = [];
      insertRule(rule, index) {
        if (faults.insert) throw new Error("private-value");
        this.cssRules.splice(index, 0, rule);
      }
    },
    MutationObserver: class {
      constructor(listener) { this.listener = listener; }
      observe() { listeners.set("mutation", this.listener); }
      disconnect() { listeners.delete("mutation"); }
    },
    setTimeout(callback, timeout) { timers.set(callback, timeout); return callback; },
    clearTimeout(callback) { timers.delete(callback); },
    getComputedStyle(node) {
      if (faults.measure) throw new Error("private-value");
      return node.selector.includes(".token") ? { ...style, color: "rgb(187, 154, 247)" } : style;
    },
  });
  return {
    document, window, location, attrs, listeners, timers, style, faults, appSheet, id,
    run(step, token = id) {
      return structuredClone(vm.runInContext(surfaceExpression(step, token), context));
    },
    clean() {
      assert.deepEqual(Array.from(document.adoptedStyleSheets), [appSheet]);
      assert.equal(timers.size, 0);
      assert.equal(listeners.size, 0);
      assert.equal(Object.getOwnPropertySymbols(document).length, 0);
    },
  };
}

test("measurement is read-only and reports only named appearance metrics", () => {
  const f = fixture();
  const report = f.run("measure");
  assert.equal(report.ok, true);
  assert.equal(report.phase, "off");
  assert.equal(report.electronOpaque, true);
  assert.equal(report.samples.rightPanel, null);
  assert.equal(report.samples.highlight.color, "rgb(187, 154, 247)");
  assert.deepEqual(report.samples.code, {
    visible: true, hasBackgroundImage: true, hasBackdropFilter: false,
    color: "rgb(192, 202, 245)", backgroundColor: "rgb(26, 27, 38)",
    fontFamily: "Cascadia Code", fontSize: "15px", fontWeight: "400",
    lineHeight: "20px", letterSpacing: "normal",
  });
  assert.doesNotMatch(JSON.stringify(report), /private|app:\/\/|index\.html/);
  f.clean();
});

test("ordered, idempotent steps install only background rules and restore by identity", () => {
  const f = fixture();
  const before = f.run("measure");
  assert.equal(f.run("panels").reason, "root-required");
  assert.equal(f.run("root").phase, "root");
  assert.equal(f.run("root").phase, "root");
  const sheet = f.document.adoptedStyleSheets[1];
  assert.equal(sheet.cssRules.length, 1);
  assert.match(sheet.cssRules[0], /#root/);
  assert.doesNotMatch(sheet.cssRules[0], /aside|main|header/i);
  assert.equal(f.run("panels").phase, "panels");
  assert.equal(f.run("panels").phase, "panels");
  assert.equal(sheet.cssRules.length, 2);
  for (const rule of sheet.cssRules) {
    assert.equal(rule.slice(rule.indexOf("{")),
      "{ background-color: transparent !important; background-image: none !important; }");
    assert.match(rule, /:not\(\[data-dream-skin\]\)/);
  }
  for (const marker of ["data-app-shell-main-surface", "app-shell-left-panel", "header",
    "ComposerLayoutRoot", "app-shell-panel-background", "dialog", "menu"]) {
    assert.ok(sheet.cssRules[1].includes(marker), marker);
  }
  assert.deepEqual(f.run("restore"), before);
  assert.deepEqual(f.run("restore"), before);
  f.clean();
});

test("subsequent user CSS remains intact and other runs cannot remove this experiment", () => {
  const f = fixture();
  f.run("root");
  const newer = {};
  f.document.adoptedStyleSheets.push(newer);
  f.style.fontSize = "19px";
  assert.equal(f.run("restore", randomUUID()).reason, "another-run");
  assert.equal(f.run("panels", randomUUID()).reason, "another-run");
  assert.equal(f.run("measure").phase, "root");
  assert.equal(f.run("restore").samples.input.fontSize, "19px");
  assert.deepEqual(Array.from(f.document.adoptedStyleSheets), [f.appSheet, newer]);
});

test("backing can only follow panels and removes just its own experiment on exit", () => {
  const f = fixture();
  assert.equal(f.run("backing").reason, "panels-required");
  f.run("root");
  f.run("panels");
  const sheet = f.document.adoptedStyleSheets[1];
  assert.equal(f.run("backing").phase, "backing");
  assert.equal(f.run("backing").phase, "backing");
  assert.equal(sheet.cssRules.length, 3);
  assert.match(sheet.cssRules[2], /data-app-shell-surface-backing/);
  assert.doesNotMatch(sheet.cssRules[2], /font|opacity|backdrop-filter|\.bg-surface/);
  f.run("restore");
  f.clean();
});

test("missing editor blocks initial write and releases an existing sheet", () => {
  const f = fixture();
  f.faults.inputGone = true;
  assert.equal(f.run("root").reason, "not-blank-home");
  f.clean();
  f.faults.inputGone = false;
  f.run("root");
  f.faults.inputGone = true;
  assert.equal(f.run("panels").reason, "not-blank-home");
  f.clean();
});

test("reject unrelated, unfocused, incomplete and wallpaper-active targets before writing", () => {
  for (const [mutate, reason] of [
    [(f) => { f.window.top = {}; }, "wrong-surface"],
    [(f) => { f.location.href = "https://example.org"; }, "wrong-surface"],
    [(f) => { f.location.search = "?initialRoute=%2Favatar-overlay%2Ffoo"; }, "wrong-surface"],
    [(f) => { f.faults.sidebarGone = true; }, "wrong-surface"],
    [(f) => { f.attrs.set("data-codex-os", "linux"); }, "wrong-surface"],
    [(f) => { f.document.hasFocus = () => false; }, "not-foreground"],
    [(f) => { f.document.hidden = true; }, "not-foreground"],
    [(f) => { f.window.__CODEX_DREAM_SKIN_STATE__ = {}; }, "wallpaper-active"],
    [(f) => { f.window.__CODEX_DREAM_SKIN_STYLE_SHEETS__ = new Set([{}]); }, "wallpaper-active"],
    [(f) => { f.faults.wallpaper = true; }, "wallpaper-active"],
    [(f) => { f.attrs.set("data-dream-skin", "active"); }, "wallpaper-active"],
  ]) {
    const f = fixture();
    mutate(f);
    assert.equal(f.run("root").reason, reason);
    f.clean();
  }
});

test("unavailable or read-only adopted stylesheet list leaves no experiment state", () => {
  const f = fixture();
  delete f.document.adoptedStyleSheets;
  assert.equal(f.run("root").reason, "cssom-unavailable");
  assert.ok(!("adoptedStyleSheets" in f.document));
  Object.defineProperty(f.document, "adoptedStyleSheets", { value: [f.appSheet], writable: false });
  f.clean();
  assert.equal(f.run("root").ok, false);
  f.clean();
});

test("CSSOM failure, missing sheet or a wallpaper race removes previous steps", () => {
  for (const fault of ["insert", "measure", "wallpaper", "detached", "sidebarGone"]) {
    const f = fixture();
    assert.equal(f.run("root").ok, true);
    f.faults[fault] = true;
    if (fault === "detached") f.document.adoptedStyleSheets.pop();
    const report = f.run("panels");
    assert.equal(report.ok, false);
    assert.doesNotMatch(JSON.stringify(report), /private/);
    f.clean();
  }
});

test("failed restore stays recoverable and is not reported as success", () => {
  const f = fixture();
  f.run("root");
  Object.defineProperty(f.document, "adoptedStyleSheets", { writable: false });
  assert.equal(f.run("restore").reason, "restore-failed");
  Object.defineProperty(f.document, "adoptedStyleSheets", { writable: true });
  f.faults.sidebarGone = true;
  assert.equal(f.run("restore").phase, "off");
  f.clean();
});

test("navigation, wallpaper return and watchdog clean up even without the caller", () => {
  for (const trigger of ["pagehide", "navigate", "mutation", "timeout"]) {
    const f = fixture();
    f.run("root");
    f.run("panels");
    if (trigger === "mutation") f.attrs.set("data-dream-skin", "active");
    if (trigger === "timeout") {
      assert.deepEqual([...f.timers.values()], [120_000]);
      [...f.timers.keys()][0]();
    } else {
      f.listeners.get(trigger)();
    }
    f.clean();
    const replacement = fixture();
    assert.equal(replacement.run("panels", f.id).reason, "root-required");
    replacement.clean();
  }
});

test("only fixed steps and UUIDs can reach the renderer", () => {
  assert.throws(() => surfaceExpression("other", randomUUID()), TypeError);
  for (const id of [undefined, "", "'); alert(1)", {}, "0".repeat(36)]) {
    assert.throws(() => surfaceExpression("root", id), TypeError);
  }
  assert.equal(surfaceExpression("measure", randomUUID()), surfaceExpression("measure"));
});
