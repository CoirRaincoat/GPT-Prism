import assert from "node:assert/strict";
import { PassThrough } from "node:stream";
import { test } from "node:test";
import vm from "node:vm";
import { glassExpressions, runGlass } from "../scripts/native-glass.mjs";

// Synthetic renderer and loopback transport. No official client, conversation
// or screen content is involved. Numeric DWM measurements are separate.
function renderer(liveChallenges = false) {
  const original = {};
  const listeners = new Map();
  const timers = new Map();
  const flags = {};
  const aside = {};
  const previousChat = {
    isConnected: true,
    matches: () => !flags.currentRow || !!flags.oldSelected,
    checkVisibility: () => !flags.hiddenPrevious,
    closest: selector => selector === "aside" ? aside : null,
    get textContent() { throw new Error("must not read labels"); },
    getAttribute() { throw new Error("must not read IDs"); },
  };
  const surface = () => ({
    backing: true, isConnected: true, selected: true,
    checkVisibility() { return !this.hidden; },
    matches(selector) { return selector.includes("data-app-shell-active-page"); },
    contains(child) { return child === this || child === this.child; },
    nodeType: 1,
    closest(selector) {
      return selector === `[data-app-shell-active-page="${this.selected}"]` ? this : null;
    },
  });
  let backing = surface();
  const sides = [];
  const panes = [];
  let queries = 0;
  const active = () => [backing, ...sides].filter(page => page.selected);
  const main = page => page.main ??= {
    checkVisibility: () => page.checkVisibility(), get opaque() { return page.mainOpaque; },
    contains: node => !!flags.shared && sides.includes(node),
  };
  let clock = 1;
  const location = new URL("app://-/index.html?initialRoute=/thread");
  // Node treats app: as opaque, whereas the client registers its own scheme.
  Object.defineProperty(location, "origin", { value: "app://-" });
  const html = {
    getAttribute: (key) => key === "data-codex-os" ? "win32" : null,
    hasAttribute: () => !!flags.wallpaper,
  };
  const document = {
    documentElement: html,
    hasFocus: () => !flags.unfocused,
    adoptedStyleSheets: [original],
    querySelector(selector) {
      if (selector.startsWith("#codex-dream-skin-media")) return flags.media;
      if (selector.startsWith("form")) return flags.login;
      if (selector.includes("data-app-shell-surface-backing") || selector.includes("data-app-shell-main-surface")) {
        assert.match(selector, /:not\(\[data-app-shell-active-page="false"\], \[data-app-shell-active-page="false"\] \*\)/);
        return selector.includes("data-app-shell-surface-backing") ? !flags.noBacking && backing : !flags.noMain && {};
      }
      if (selector === "#root") return {};
      throw new Error("unexpected query");
    },
    querySelectorAll(selector) {
      queries++;
      if (selector.startsWith("#root aside.app-shell-left-panel [data-sidebar-archive-chatgpt-id]:is(")) {
        assert.match(selector, /data-app-action-sidebar-thread-active/);
        return flags.noPrevious ? [] : flags.ambiguousPrevious ? [previousChat, previousChat] : [flags.currentRow ?? previousChat];
      }
      assert.ok(selector.endsWith('[data-app-shell-active-page="false"] *)'));
      if (selector.includes("[data-home-feed-composer]")) return flags.home ? [backing] : [];
      if (selector.includes('[data-app-shell-focus-area="main"]')) return flags.timeline ? [backing] : [];
      if (selector.includes("data-app-shell-pane-content-viewport")) {
        assert.match(selector, /aside .*data-app-shell-tabs.*data-app-shell-tab-panel-controller/);
        return panes;
      }
      if (selector.startsWith('#root [data-app-shell-active-page="true"]'))
        return flags.shared ? active().filter(page => page !== backing) : active();
      if (selector.startsWith("[data-app-shell-workspace-row] [data-app-shell-surface-backing]"))
        return flags.noBacking ? [] : active().filter(page => page.backing);
      if (selector.includes("data-app-shell-main-surface") && !selector.includes("ComposerLayoutRoot") &&
          !selector.includes("data-thread-scroll-footer")) return flags.noMain ? [] : active().filter(page => page.backing).map(main);
      if (flags.noComposer) return [];
      const layer = (part) => ({ part, checkVisibility: () => part !== "hidden", closest: () => null });
      if (selector.includes(":has(> [data-thread-scroll-footer])")) return [layer("bar")];
      assert.match(selector, /ComposerLayoutRoot/);
      assert.match(selector, /data-composer-input/);
      assert.match(selector, /data-thread-composer-backdrop/);
      assert.match(selector, /div\[data-composer-trailing-controls\]/);
      return ["hidden", "card", "editor", "trailing", "footer"].map(layer);
    },
  };
  const window = {
    addEventListener(event, listener, capture) {
      if (["click", "message", "pointerdown", "pointercancel"].includes(event)) assert.equal(capture, true);
      listeners.set(event, listener);
    },
    removeEventListener(event, listener, capture) {
      if (["click", "message", "pointerdown", "pointercancel"].includes(event)) assert.equal(capture, true);
      if (listeners.get(event) === listener) listeners.delete(event);
    },
  };
  window.top = window;
  const context = vm.createContext({
    window, document, location, URLSearchParams,
    performance: { now: () => clock },
    setTimeout(listener, ms) {
      const id = liveChallenges && ms === 96 ? setTimeout(listener, ms) : listener;
      timers.set(id, ms);
      return id;
    },
    clearTimeout(id) {
      if (typeof id !== "function") clearTimeout(id);
      timers.delete(id);
    },
    getComputedStyle: (node, pseudo) => {
      const sheet = document.adoptedStyleSheets[1];
      const active = sheet && !sheet.disabled && !flags.blocked;
      if (!active) return { backgroundColor: (node.backing && flags.clearBacking) ?
        "rgba(0, 0, 0, 0)" : flags.theme ?? "oklab(0.209 -0.0005 -0.0021)" };
      if (node.part) {
        const blocked = node.part === "hidden" || flags[node.part + (pseudo ?? "")];
        return { content: '""', backgroundImage: flags[node.part + (pseudo ?? "") + "Image"] ? "linear-gradient(black,white)" : "none",
          backgroundColor: blocked ? "rgb(53, 54, 56)" : node.part === "card" ? "oklab(0.333 0 0 / 0.32)" : "rgba(0, 0, 0, 0)" };
      }
      if (pseudo) {
        assert.ok(node.backing);
        assert.equal(pseudo, "::before");
        return { content: flags.noPlate ? "none" : '""', backgroundImage: flags.image ? "linear-gradient(black,white)" : "none",
          backgroundColor: flags.solid || node.solid ? "rgb(23, 24, 25)" : "rgba(0, 0, 0, 0)" };
      }
      if (node.opaque) return { backgroundColor: "rgb(23, 24, 25)" };
      const tint = node.backing ? sheet.rules[4] : node === html && !flags.blockRoot ? sheet.rules[5] : null;
      if (!tint) return { backgroundColor: "rgba(0, 0, 0, 0)" };
      const alpha = Number(tint.match(/ ([\d.]+)%, transparent\)/)[1]) / 100;
      return { backgroundColor: alpha === 1 ? "rgb(26, 27, 38)" : `oklab(0.209 0 0 / ${alpha})` };
    },
    CSS: { supports: () => !flags.unsupported },
    CSSStyleSheet: class {
      rules = [];
      get cssRules() {
        return this.rules.map((rule, index) => ({ style: {
          setProperty: (name, value, priority) => {
            if (flags.writeDenied) throw new Error("style locked");
            assert.equal(name, "background-color");
            assert.equal(priority, "important");
            this.rules[index] = rule.slice(0, rule.indexOf("{")) + `{ ${name}: ${value} !${priority}; }`;
          },
        } }));
      }
      insertRule(rule, index) { this.rules.splice(index, 0, rule); }
      deleteRule(index) { this.rules.splice(index, 1); }
    },
    MutationObserver: class {
      constructor(handler) { this.handler = handler; }
      observe(node, options) {
        if (options.attributeFilter.includes("data-app-shell-tab-panel-controller")) {
          assert.ok(panes.includes(node));
          node.observed = options.attributeFilter;
          return;
        }
        this.kind = options.subtree ? "activation" : "mutation";
        if (options.subtree) {
          assert.deepEqual([...options.attributeFilter], ["data-app-shell-active-page"]);
          assert.equal(options.childList, true);
        }
        listeners.set(this.kind, (records = [{ type: "attributes" }]) => this.handler(records));
        if (flags.observeError) throw new Error("private error");
      }
      disconnect() { listeners.delete(this.kind); }
    },
  });
  return {
    document, window, location, flags, listeners, timers, original, aside, previousChat,
    queries: () => queries,
    replaceMain() { delete backing.main; },
    openPane(options = {}) {
      const pane = Object.assign({
        isConnected: true, nodeType: 1,
        checkVisibility() { return !this.hidden; },
        matches: selector => selector.includes("data-app-shell-pane-content-viewport"),
        closest(selector) { return this.inert && selector.includes("[inert]") ? this : null; },
        querySelector(selector) {
          assert.match(selector, /data-request-input-activity-root.*thread-scroll-container.*data-app-action-timeline-scroll/);
          return this.host;
        },
      }, options);
      pane.host = {
        closest(selector) {
          if (selector === "[data-app-shell-pane-content-viewport]") return pane;
          return selector.includes(".thread-scroll-container") ? this : null;
        },
        matches: selector => selector === ".thread-scroll-container",
        checkVisibility: () => true,
        querySelector(selector) {
          assert.equal(selector, ":scope > [data-thread-scroll-footer], :scope > div > [data-thread-scroll-footer]");
          return !pane.noFooter;
        },
      };
      panes.push(pane);
      listeners.get("activation")?.([{ type: "childList", addedNodes: [pane], removedNodes: [] }]);
      return pane;
    },
    closePane(pane) {
      panes.splice(panes.indexOf(pane), 1);
      pane.isConnected = false;
      listeners.get("activation")([{ type: "childList", addedNodes: [], removedNodes: [pane] }]);
    },
    sharedFrame() {
      flags.shared = true;
      backing.closest = () => null;
    },
    openSide(options = {}) {
      const side = Object.assign(surface(), options);
      sides.push(side);
      listeners.get("activation")?.([{ type: "childList", addedNodes: [side], removedNodes: [] }]);
      return side;
    },
    closeSide(side) {
      sides.splice(sides.indexOf(side), 1);
      side.isConnected = false;
      listeners.get("activation")([{ type: "childList", addedNodes: [], removedNodes: [side] }]);
    },
    navigate({ keep = false, selected = true, elapsed = 1400, reuse } = {}) {
      const old = backing;
      old.selected = keep;
      backing = reuse ?? surface();
      backing.selected = selected;
      listeners.get("activation")();
      clock += elapsed;
      return old;
    },
    tick(ms) { clock += ms; },
    evaluate: (expression) => vm.runInContext(expression, context),
    clean() {
      assert.deepEqual([...document.adoptedStyleSheets], [original]);
      assert.equal(listeners.size, 0);
      assert.equal(timers.size, 0);
      assert.equal(Object.getOwnPropertySymbols(document).length, 0);
    },
  };
}

test("thread paints one backing, exposes the composer and bubbles, preserves controls and frame", () => {
  const f = renderer();
  const s = glassExpressions();
  assert.equal(f.evaluate(s.install), true);
  const sheet = f.document.adoptedStyleSheets[1];
  assert.equal(sheet.rules.length, 5);
  const [clear, plates, composer, bubble, tint] = sheet.rules;
  assert.match(clear, /data-app-shell-main-surface/);
  assert.match(clear, /:not\(\[data-app-shell-frame\], \[data-app-shell-surface-backing\]/);
  assert.match(clear, /ComposerLayoutBody/);
  assert.match(clear, /dialog/);
  assert.match(tint, /\[data-app-shell-workspace-row\] \[data-app-shell-surface-backing\]/);
  assert.match(tint, /color-mix\(in oklab, oklab\(0\.209 -0\.0005 -0\.0021\) 25%, transparent\)/);
  assert.match(plates, /data-app-shell-surface-backing\]::before/);
  for (const part of ["before", "after"])
    assert.ok(plates.includes("::" + part) && plates.includes("data-thread-scroll-footer"));
  assert.match(plates.slice(plates.indexOf("{")), /^\{ background-color: transparent !important; background-image: none !important; \}$/);
  assert.match(clear, /data-composer-markdown/);
  assert.ok(clear.includes("div[data-composer-trailing-controls]):not(:is(dialog,"));
  assert.match(composer, /ComposerLayoutRoot.*--color-background-composer.*32%/);
  assert.match(bubble, /\.thread-scroll-container div\.bg-user-message.*--color-background-user-message.*46%/);
  for (const rule of [composer, bubble, plates]) {
    assert.match(rule, /:not\(:is\(dialog, .*button/);
    assert.match(rule, /:not\(\[data-dream-skin\]\)/);
  }
  for (const rule of [clear, composer, bubble, tint]) {
    assert.match(rule.slice(rule.indexOf("{")), /^\{ background-color: [^;{}]+ !important; \}$/);
  }
  assert.equal(f.evaluate(s.renew), true);
  assert.equal(f.document.adoptedStyleSheets[1], sheet);
  assert.equal(f.evaluate(s.restore), true);
  f.clean();
});

test("follow theme changes, and never report applied for an ineffective rule", () => {
  const f = renderer();
  const s = glassExpressions();
  assert.equal(f.evaluate(s.install), true);
  f.flags.theme = "rgb(26, 27, 38)";
  f.listeners.get("mutation")();
  assert.match(f.document.adoptedStyleSheets[1].rules[4], /rgb\(26, 27, 38\) 25%/);
  f.flags.blocked = true;
  assert.equal(f.evaluate(s.renew), false);
  f.clean();
  assert.equal(f.evaluate(s.install), false);
  f.clean();
});

test("an opaque backing pseudo-element or composer cannot report success, missing optional surfaces can", () => {
  for (const cause of ["image", "solid", "card", "cardImage", "editor", "editorImage", "trailing", "trailingImage", "footer", "bar", "bar::beforeImage", "bar::after"]) {
    const f = renderer();
    const s = glassExpressions();
    f.flags[cause] = true;
    assert.equal(f.evaluate(s.install), false);
    f.clean();
    f.flags[cause] = false;
    assert.equal(f.evaluate(s.install), true);
    f.flags[cause] = true;
    assert.equal(f.evaluate(s.renew), false);
    f.clean();
  }
  const f = renderer();
  const s = glassExpressions();
  Object.assign(f.flags, { noPlate: true, noComposer: true });
  assert.equal(f.evaluate(s.install), true);
  assert.equal(f.evaluate(s.restore), true);
  f.clean();
});

function transmittance(sheet) {
  const transmission = (rule) => rule ? 1 - Number(rule.match(/ ([\d.]+)%, transparent\)/)[1]) / 100 : 1;
  return transmission(sheet.rules[4]) * transmission(sheet.rules[5]);
}

test("0..100 scales the host tint without changing the measured 75% frame or control styles", () => {
  const f = renderer();
  const s = glassExpressions();
  assert.equal(f.evaluate(s.install), true);
  const sheet = f.document.adoptedStyleSheets[1];
  const original = [...sheet.rules];
  for (let percent = 0; percent <= 100; percent++) {
    assert.equal(f.evaluate(s.reveal(percent)), true);
    assert.equal(f.document.adoptedStyleSheets.length, 2);
    assert.equal(f.document.adoptedStyleSheets[1], sheet);
    assert.equal(sheet.rules.length, percent < 75 ? 6 : 5);
    assert.deepEqual(sheet.rules.slice(0, 4), original.slice(0, 4));
    assert.ok(Math.abs(transmittance(sheet) - percent / 100) < 1e-6);
    if (percent <= 75) assert.equal(sheet.rules[4], original[4]);
    if (percent < 75) assert.match(sheet.rules[5], /^html\[data-codex-os="win32"\]:not\(\[data-dream-skin\]\) \{/);
    for (const rule of sheet.rules.slice(4))
      assert.match(rule.slice(rule.indexOf("{")), /^\{ background-color: color-mix\(in oklab, [^;{}]+ !important; \}$/);
    assert.deepEqual([...f.listeners.keys()].sort(),
      ["activation", "blur", "click", "message", "mutation", "pagehide", "pointercancel", "pointerdown"]);
    assert.deepEqual([...f.timers.values()], [45_000]);
  }
  assert.equal(f.evaluate(s.reveal(75)), true);
  assert.deepEqual(sheet.rules, original);
  assert.equal(f.evaluate(s.restore), true);
  f.clean();
});

test("read-only preflight, then the requested transparency on the very first style adoption", () => {
  for (const percent of [0, 1, 45, 75, 94, 100]) {
    const f = renderer();
    const s = glassExpressions(percent);
    const adoptions = [];
    let sheets = f.document.adoptedStyleSheets;
    Object.defineProperty(f.document, "adoptedStyleSheets", {
      get: () => sheets,
      set: (next) => {
        if (next.length > 1) adoptions.push(transmittance(next[1]));
        sheets = next;
      },
    });
    assert.equal(f.evaluate(s.preflight), true);
    assert.deepEqual(adoptions, []);
    f.clean();
    assert.equal(f.evaluate(s.install), true);
    assert.equal(adoptions.length, 1);
    assert.ok(Math.abs(adoptions[0] - percent / 100) < 1e-6);
    assert.equal(f.evaluate(s.preflight), false);
    assert.equal(f.evaluate(s.restore), true);
    f.clean();
  }
});

test("tint updates keep the selected percentage across host theme changes without compounding", () => {
  const f = renderer();
  const s = glassExpressions();
  assert.equal(f.evaluate(s.install), true);
  const sheet = f.document.adoptedStyleSheets[1];
  for (const percent of [100, 0, 25, 91, 74, 75]) {
    assert.equal(f.evaluate(s.reveal(percent)), true);
    f.flags.theme = `rgb(26, 27, ${percent})`;
    f.listeners.get("mutation")();
    for (const rule of sheet.rules.slice(4)) {
      assert.ok(rule.includes(f.flags.theme));
      assert.equal(rule.match(/color-mix/g).length, 1);
    }
    assert.ok(Math.abs(transmittance(sheet) - percent / 100) < 1e-6);
    assert.equal(f.evaluate(s.renew), true);
  }
  assert.equal(f.evaluate(s.restore), true);
  f.clean();
});

test("a transparent backing uses the original opaque main color across theme changes", () => {
  const f = renderer();
  const s = glassExpressions(35);
  f.flags.clearBacking = true;
  f.flags.theme = "rgb(26, 27, 38)";
  assert.equal(f.evaluate(s.preflight), true);
  assert.equal(f.evaluate(s.install), true);
  const sheet = f.document.adoptedStyleSheets[1];
  assert.ok(sheet.rules.slice(4).every((rule) => rule.includes(f.flags.theme)));
  f.flags.theme = "oklab(0.21 -0.01 -0.02)";
  f.listeners.get("mutation")();
  assert.ok(sheet.rules.slice(4).every((rule) => rule.includes(f.flags.theme)));
  f.flags.theme = "oklab(0.21 -0.01 -0.02 / 0.45)";
  f.listeners.get("mutation")();
  f.clean();
  assert.equal(f.evaluate(s.preflight), false);
  assert.equal(f.evaluate(s.install), false);
  f.clean();
});

test("invalid values, stale tokens and failed updates never take ownership of another sheet", () => {
  const f = renderer();
  const s = glassExpressions();
  for (const value of [-1, 101, 0.5, NaN, Infinity, null, true, "001", "0); alert(0); (1"])
    assert.throws(() => s.reveal(value), RangeError);
  assert.equal(f.evaluate(s.install), true);
  assert.equal(f.evaluate(glassExpressions().reveal(3)), false);
  assert.equal(transmittance(f.document.adoptedStyleSheets[1]), 0.75);
  assert.equal(f.evaluate(s.restore), true);
  assert.equal(f.evaluate(s.reveal(35)), false);
  f.clean();
  for (const [flag, percent] of [["writeDenied", 95], ["blockRoot", 1], ["noBacking", 25], ["media", 35]]) {
    const page = renderer();
    assert.equal(page.evaluate(s.install), true);
    page.flags[flag] = true;
    assert.equal(page.evaluate(s.reveal(percent)), false);
    page.clean();
  }
});

test("decline non-client pages, pets, logins, conflicting wallpaper and unrecognized shells", () => {
  for (const change of [
    (f) => { f.location.href = "https://example.org/index.html"; },
    (f) => { f.location.href = "app://-/avatar-overlay-composition-surface.html"; },
    (f) => { f.location.search = "?initialRoute=%2Favatar-overlay%2Ftest"; },
    (f) => { f.location.search = "?initialRoute=/login"; },
    (f) => { f.location.hash = "#/sign-in"; },
    (f) => { f.window.top = {}; },
    (f) => { f.window.__CODEX_DREAM_SKIN_STATE__ = {}; },
    (f) => { f.window.__CODEX_DREAM_SKIN_STYLE_SHEETS__ = new Set([{}]); },
    ...["wallpaper", "media", "noMain", "noBacking", "login", "unsupported", "observeError"]
      .map((key) => (f) => { f.flags[key] = true; }),
  ]) {
    const f = renderer();
    change(f);
    const s = glassExpressions();
    if (!f.flags.unsupported && !f.flags.observeError) assert.equal(f.evaluate(s.preflight), false);
    assert.equal(f.evaluate(s.install), false);
    f.clean();
  }
});

test("remove only the original sheet and never reclaim a recreated window", () => {
  const f = renderer();
  const s = glassExpressions();
  const other = glassExpressions();
  assert.equal(f.evaluate(s.install), true);
  assert.equal(f.evaluate(other.install), false);
  assert.equal(f.evaluate(other.restore), false);
  const newer = {};
  f.document.adoptedStyleSheets.push(newer);
  assert.equal(f.evaluate(s.restore), true);
  assert.deepEqual([...f.document.adoptedStyleSheets], [f.original, newer]);
  const replacement = renderer();
  assert.equal(replacement.evaluate(other.install), true);
  assert.equal(replacement.evaluate(s.restore), false);
  assert.equal(replacement.evaluate(other.renew), true);
  assert.equal(replacement.evaluate(other.restore), true);
  replacement.clean();
});

test("first mount and cached activations are immediate, only first mount permits a second verified reset", () => {
  const f = renderer();
  const s = glassExpressions();
  assert.equal(f.evaluate(s.install), true);
  const initial = f.navigate({ elapsed: 0 });
  assert.equal(f.evaluate(s.mountReset), false);
  assert.equal(f.evaluate(s.page), true);
  assert.equal(f.evaluate(s.page), false);
  f.tick(2500);
  assert.equal(f.evaluate(s.mountReset), true);
  assert.equal(f.evaluate(s.mountReset), false);
  f.navigate({ reuse: initial, elapsed: 0 });
  assert.equal(f.evaluate(s.page), true);
  assert.equal(f.evaluate(s.page), false);
  assert.equal(f.evaluate(s.mountReset), false);
  assert.equal(f.evaluate(s.restore), true);
  f.clean();
});

test("a shared side conversation can open, switch and close with the primary backing unchanged", async () => {
  const f = renderer();
  const s = glassExpressions(40);
  assert.equal(f.evaluate(s.install), true);
  const sheet = f.document.adoptedStyleSheets[1];
  const wake = f.evaluate(s.watch(Date.now()));
  const first = f.openSide({ backing: false });
  assert.equal(await wake, true);
  assert.equal(f.evaluate(s.page), true);
  assert.equal(f.evaluate(s.page), false);
  const second = f.openSide({ backing: false, selected: false });
  assert.equal(f.evaluate(s.page), false);
  first.selected = false;
  second.selected = true;
  f.listeners.get("activation")();
  assert.equal(f.evaluate(s.mountReset), false);
  assert.equal(f.evaluate(s.page), true);
  assert.equal(f.evaluate(s.mountReset), true);
  f.closeSide(second);
  assert.equal(f.evaluate(s.page), true);
  assert.equal(f.evaluate(s.mountReset), false);
  assert.equal(f.evaluate(s.renew), true);
  assert.equal(f.document.adoptedStyleSheets[1], sheet);
  assert.ok(Math.abs(transmittance(sheet) - .4) < 1e-6);
  assert.equal(f.evaluate(s.restore), true);
  f.clean();
});

test("shared local frame tracks nested active roots inside main even with a separate sibling backing", () => {
  const f = renderer();
  f.sharedFrame();
  const first = f.openSide({ backing: false });
  const outer = f.openSide({ backing: false, hidden: true, child: first });
  const second = f.openSide({ backing: false, selected: false });
  const s = glassExpressions();
  assert.equal(f.evaluate(s.install), true);
  first.selected = false;
  second.selected = true;
  outer.child = second;
  f.listeners.get("activation")();
  assert.equal(f.evaluate(s.page), true);
  assert.equal(f.evaluate(s.mountReset), true);
  assert.equal(f.evaluate(s.page), false);
  assert.equal(f.evaluate(s.restore), true);
  f.clean();
});

test("side chat uses the stable viewport, not a transient editor or a non-chat preview tab", async () => {
  const f = renderer();
  const s = glassExpressions();
  assert.equal(f.evaluate(s.install), true);
  f.openPane({ noFooter: true });
  const cached = f.openPane({ hidden: true });
  assert.equal(f.evaluate(s.page), false);
  assert.ok(cached.observed.includes("hidden"));
  const wake = f.evaluate(s.watch(Date.now()));
  const first = f.openPane();
  assert.equal(await wake, true);
  assert.equal(f.evaluate(s.page), true);
  first.noFooter = true;
  f.flags.noComposer = true;
  f.listeners.get("activation")();
  assert.equal(f.evaluate(s.page), false);
  assert.equal(f.evaluate(s.mountReset), true);
  assert.equal(f.evaluate(s.renew), true);
  first.inert = true;
  cached.hidden = false;
  f.listeners.get("activation")();
  assert.equal(f.evaluate(s.page), true);
  f.closePane(cached);
  assert.equal(f.evaluate(s.mountReset), false);
  assert.equal(f.evaluate(s.page), true);
  f.closePane(first);
  assert.equal(f.evaluate(s.page), false);
  assert.equal(f.evaluate(s.restore), true);
  f.clean();
});

test("late side footer mounted in a wrapper can confirm a side chat but cannot trigger repeated repairs", () => {
  const f = renderer();
  const s = glassExpressions();
  assert.equal(f.evaluate(s.install), true);
  const pane = f.openPane({ noFooter: true });
  assert.equal(f.evaluate(s.page), false);
  const wrapper = {
    nodeType: 1, matches: () => false, children: [{ matches: selector => selector === "[data-thread-scroll-footer]" }],
    querySelector: () => assert.fail("must not scan a transcript subtree"),
  };
  const update = [{ type: "childList", target: pane.host, addedNodes: [wrapper], removedNodes: [] }];
  pane.noFooter = false;
  f.listeners.get("activation")(update);
  assert.equal(f.evaluate(s.page), true);
  const before = f.queries();
  f.listeners.get("activation")(update);
  assert.equal(f.queries(), before);
  assert.equal(f.evaluate(s.page), false);
  assert.equal(f.evaluate(s.restore), true);
  f.clean();
});

test("streaming inside a side conversation does not scan the reply or requery the document", () => {
  const f = renderer();
  const s = glassExpressions();
  f.openPane();
  assert.equal(f.evaluate(s.install), true);
  const before = f.queries();
  const target = { closest: () => true, matches: () => false };
  const token = { nodeType: 1, matches: () => false, querySelector: () => assert.fail("reply traversal") };
  for (let i = 0; i < 200; i++) {
    f.listeners.get("activation")([{ type: "childList", target, addedNodes: [token], removedNodes: [] }]);
  }
  assert.equal(f.queries(), before);
  assert.equal(f.evaluate(s.page), false);
  assert.equal(f.evaluate(s.restore), true);
  f.clean();
});

test("hidden side panes and stream content changes cannot request a repair", () => {
  const f = renderer();
  const s = glassExpressions();
  assert.equal(f.evaluate(s.install), true);
  const side = f.openSide({ hidden: true, solid: true, mainOpaque: true });
  assert.equal(f.evaluate(s.page), false);
  assert.equal(f.evaluate(s.renew), true);
  f.closeSide(side);
  const unrelated = { nodeType: 1, matches: () => false, querySelector: () => null };
  for (let i = 0; i < 100; i++) {
    f.listeners.get("activation")([{ type: "childList", addedNodes: [{ nodeType: 3 }, unrelated], removedNodes: [] }]);
  }
  assert.equal(f.evaluate(s.page), false);
  assert.equal(f.evaluate(s.mountReset), false);
  assert.equal(f.evaluate(s.restore), true);
  f.clean();
});

test("every visible pane must pass the main and pseudo-element checks, including the second reset", () => {
  for (const obstacle of ["solid", "mainOpaque", "opaque"]) {
    const f = renderer();
    const s = glassExpressions();
    const side = f.openSide({ [obstacle]: true });
    assert.equal(f.evaluate(s.install), false);
    f.clean();
    side[obstacle] = false;
    assert.equal(f.evaluate(s.install), true);
    f.openSide();
    assert.equal(f.evaluate(s.page), true);
    side[obstacle] = true;
    assert.equal(f.evaluate(s.mountReset), false);
    assert.equal(f.evaluate(s.renew), false);
    f.clean();
  }
});

test("a second readback is bound to the first mount, neither extended nor reissued by watch", async () => {
  for (const elapsed of [1468, 1601, 2499, 2501]) {
    const f = renderer();
    const s = glassExpressions();
    assert.equal(f.evaluate(s.install), true);
    f.navigate({ elapsed: 300 });
    assert.equal(f.evaluate(s.page), true);
    const pending = f.evaluate(s.watch(Date.now()));
    f.tick(elapsed - 300);
    assert.equal(f.evaluate(glassExpressions().mountReset), false);
    assert.equal(f.evaluate(s.mountReset), elapsed < 2500);
    const rearmed = f.evaluate(s.watch(Date.now()));
    assert.equal(await pending, false);
    assert.equal(f.evaluate(s.mountReset), false);
    assert.equal(f.evaluate(s.restore), true);
    assert.equal(await rearmed, false);
    f.clean();
  }
});

test("switch and settle validate the visible painters without toggling the stylesheet", () => {
  const f = renderer(), s = glassExpressions();
  assert.equal(f.evaluate(s.install), true);
  const sheet = f.document.adoptedStyleSheets[1];
  let disabled = sheet.disabled, toggles = 0;
  Object.defineProperty(sheet, "disabled", {
    get() { return disabled; },
    set(value) { disabled = value; toggles++; },
  });
  f.navigate();
  f.flags.trailing = true;
  assert.equal(f.evaluate(s.page), false);
  f.flags.trailing = false;
  assert.equal(f.evaluate(s.page), true);
  f.flags.solid = true;
  assert.equal(f.evaluate(s.settle), "same");
  f.flags.solid = false;
  assert.equal(f.evaluate(glassExpressions().settle), false);
  assert.equal(f.evaluate(s.settle), "settled");
  assert.equal(f.evaluate(s.settle), "same");
  f.navigate();
  assert.equal(f.evaluate(s.settle), "moved");
  assert.equal(f.evaluate(s.page), false);
  assert.equal(toggles, 0);
  f.flags.theme = "rgb(26, 27, 38)";
  f.listeners.get("mutation")();
  assert.equal(toggles, 2);
  assert.ok(sheet.rules[4].includes(f.flags.theme));
  assert.equal(f.evaluate(s.renew), true);
  assert.equal(toggles, 2);
  assert.equal(f.evaluate(s.restore), true);
  f.clean();
});

test("a host color change without a theme mutation is sampled once on the next regular lease renewal", () => {
  const f = renderer(), s = glassExpressions();
  assert.equal(f.evaluate(s.install), true);
  const sheet = f.document.adoptedStyleSheets[1];
  let disabled = sheet.disabled, toggles = 0;
  Object.defineProperty(sheet, "disabled", {
    get() { return disabled; },
    set(value) { disabled = value; toggles++; },
  });
  f.listeners.get("activation")();
  assert.equal(f.evaluate(s.renew), true);
  f.flags.theme = "rgb(12, 34, 56)";
  f.navigate();
  assert.equal(f.evaluate(s.page), true);
  f.navigate();
  assert.equal(f.evaluate(s.reveal(45)), true);
  assert.equal(toggles, 0);
  assert.ok(!sheet.rules[4].includes(f.flags.theme));
  assert.equal(f.evaluate(s.renew), true);
  assert.ok(sheet.rules[4].includes(f.flags.theme));
  assert.ok(sheet.rules[5].includes(f.flags.theme));
  assert.ok(Math.abs(transmittance(sheet) - .45) < 1e-6);
  assert.equal(f.evaluate(s.renew), true);
  assert.equal(toggles, 2);
  f.navigate();
  sheet.disabled = true;
  assert.equal(f.evaluate(s.renew), false);
  assert.equal(sheet.disabled, true);
  f.clean();
});

test("only a fresh change of the active shell authorizes one material repair", () => {
  const f = renderer();
  const s = glassExpressions(42);
  assert.equal(f.evaluate(s.install), true);
  const sheet = f.document.adoptedStyleSheets[1];
  f.listeners.get("activation")();
  assert.equal(f.evaluate(s.page), false);
  f.navigate({ keep: true });
  assert.equal(f.evaluate(s.page), false);
  f.navigate();
  assert.equal(f.evaluate(glassExpressions().page), false);
  f.tick(5200);
  assert.equal(f.evaluate(s.page), true);
  assert.equal(f.evaluate(s.page), false);
  f.navigate();
  f.tick(7001);
  assert.equal(f.evaluate(s.page), false);
  f.navigate({ selected: false });
  assert.equal(f.evaluate(s.page), false);
  for (let i = 0; i < 6; i++) {
    f.navigate();
    assert.equal(f.evaluate(s.page), true);
    assert.equal(f.evaluate(s.renew), true);
  }
  assert.equal(f.document.adoptedStyleSheets[1], sheet);
  assert.ok(Math.abs(transmittance(sheet) - .42) < 1e-6);
  assert.equal(f.evaluate(s.restore), true);
  f.clean();
});

test("navigation cannot reclaim the wrong document, wallpaper, blocked input or login page", () => {
  for (const flag of ["wallpaper", "login", "editor", "noMain", "noBacking", "solid", "media"]) {
    const f = renderer();
    const s = glassExpressions();
    assert.equal(f.evaluate(s.install), true);
    f.navigate();
    f.flags[flag] = true;
    assert.equal(f.evaluate(s.page), false);
    assert.equal(f.evaluate(s.renew), false);
    f.clean();
  }
});

function sidebarItem(f, flags = {}) {
  const row = {
    isConnected: !flags.detached,
    closest: selector => selector === "aside" ? (flags.outside ? {} : f.aside) : selector.includes("inert") && flags.inert,
    getAttribute() { throw new Error("must not read IDs"); },
    matches(selector) {
      assert.match(selector, /aria-current/);
      assert.match(selector, /data-app-action-sidebar-thread-active/);
      return !!flags.selected;
    },
    contains: node => node === target || node === overlay,
    checkVisibility: options => !flags.hidden && (flags.selected || options.opacityProperty) && options.visibilityProperty,
  };
  const target = {
    closest(selector) {
      if (selector.includes("aside.app-shell-left-panel [data-sidebar-archive-chatgpt-id]")) return flags.other ? null : row;
      assert.match(selector, /button/);
      return flags.child ? target : row;
    },
    get textContent() { throw new Error("must not read labels"); },
  };
  const overlay = { closest: () => overlay };
  function dispatch(type, props) {
    f.document.elementFromPoint = () => flags.covered ? {} : flags.overlay ? overlay : target;
    f.listeners.get(type)({ isTrusted: true, button: 0, pointerId: 1, pointerType: "mouse", target, ...props });
  }
  return {
    select() { flags.selected = true; f.flags.currentRow = row; },
    detach() { row.isConnected = false; },
    press: event => dispatch("pointerdown", { buttons: 1, isPrimary: true, ...event }),
    click: event => dispatch("click", { detail: 1, ...event }),
  };
}

function sidebarClick(f, event = {}, flags = {}) {
  sidebarItem(f, flags).click(event);
}

function surfaceMessage(f, event = {}) {
  f.listeners.get("message")({ isTrusted: true, source: f.window, origin: f.location.origin,
    data: { type: "electron-window-opaque-surface-changed" }, ...event });
}

test("an early challenge consumes only a real activation and reuses its synchronous structural reads", async () => {
  const f = renderer(), s = glassExpressions();
  assert.equal(f.evaluate(s.install), true);
  const wake = f.evaluate(s.watch(Date.now()));
  sidebarClick(f);
  assert.equal(await wake, "hint");
  assert.equal(f.evaluate(s.page), false);
  const pending = f.evaluate(s.firstPage);
  assert.equal(f.evaluate(s.firstSettle), undefined);
  surfaceMessage(f);
  sidebarClick(f);
  f.listeners.get("activation")();
  assert.equal(f.evaluate(s.page), false);
  assert.equal(f.evaluate(s.mountReset), false);
  assert.deepEqual([...f.timers.values()], [45_000, 96]);
  f.tick(45);
  const before = f.queries();
  f.navigate({ elapsed: 0 });
  assert.equal(await pending, true);
  // Query the panes, main, backing, roots, home, timeline, composer and footer once each.
  assert.equal(f.queries() - before, 8);
  assert.deepEqual([...f.timers.values()], [45_000]);
  assert.equal(f.evaluate(s.page), false);
  assert.equal(f.evaluate(s.mountReset), true);
  assert.equal(f.evaluate(s.mountReset), false);
  assert.equal(f.evaluate(s.restore), true);
  f.clean();
});

test("the early challenge rejects an expired observer callback and cannot outlive rearm or release", async () => {
  const f = renderer(), s = glassExpressions();
  assert.equal(f.evaluate(s.install), true);
  const late = f.evaluate(s.firstPage);
  f.tick(97);
  f.navigate({ elapsed: 0 });
  assert.equal(await late, false);
  assert.equal(f.evaluate(s.page), true);
  assert.equal(f.evaluate(s.mountReset), true);
  const cancelled = f.evaluate(s.firstSettle);
  const oldTimer = [...f.timers.keys()][1];
  const nextWatch = f.evaluate(s.watch(Date.now()));
  assert.equal(await cancelled, "same");
  const next = f.evaluate(s.firstPage);
  assert.equal(await nextWatch, false);
  oldTimer();
  f.navigate({ elapsed: 0 });
  assert.equal(await next, true);
  const last = f.evaluate(s.firstPage);
  assert.equal(f.evaluate(s.restore), true);
  assert.equal(await last, false);
  f.clean();
});

test("a recent click may defer a mount check once but never renew or spend it on timeout", async () => {
  for (const delay of [180, 2400]) {
    const f = renderer(), s = glassExpressions();
    assert.equal(f.evaluate(s.install), true);
    f.navigate({ elapsed: delay });
    assert.equal(f.evaluate(s.page), true);
    const wake = f.evaluate(s.watch(Date.now()));
    sidebarClick(f);
    assert.equal(await wake, "hint");
    f.tick(55);
    const pending = f.evaluate(s.firstSettle);
    assert.deepEqual([...f.timers.values()], [45_000, 96]);
    f.tick(96);
    [...f.timers.keys()][1]();
    assert.equal(await pending, "same");
    assert.equal(f.evaluate(s.settle), delay === 180 ? "settled" : "same");
    assert.equal(f.evaluate(s.settle), "same");
    assert.equal(f.evaluate(s.restore), true);
    f.clean();
  }
});

test("a surface message or expired sidebar hint cannot defer a verified mount", async () => {
  for (const click of [false, true]) {
    const f = renderer(), s = glassExpressions();
    assert.equal(f.evaluate(s.install), true);
    f.navigate({ elapsed: 0 });
    assert.equal(f.evaluate(s.page), true);
    const wake = f.evaluate(s.watch(Date.now()));
    if (click) sidebarClick(f);
    else surfaceMessage(f);
    assert.equal(await wake, "hint");
    f.tick(click ? 351 : 20);
    assert.equal(f.evaluate(s.firstSettle), "settled");
    assert.equal(f.evaluate(s.restore), true);
    f.clean();
  }
});

test("a pending challenge checks current document identity and every painted layer at activation", async () => {
  for (const flag of ["login", "wallpaper", "noMain", "noBacking", "solid", "editor", "trailing", "bar::after"]) {
    const f = renderer(), s = glassExpressions();
    assert.equal(f.evaluate(s.install), true);
    const pending = f.evaluate(s.firstSettle);
    f.flags[flag] = true;
    f.navigate({ elapsed: 0 });
    assert.deepEqual([...f.timers.values()], [45_000, 96], flag);
    [...f.timers.keys()][1]();
    assert.equal(await pending, "same", flag);
    assert.equal(f.evaluate(s.settle), "same", flag);
    assert.equal(f.evaluate(s.restore), true);
    f.clean();
  }
});

test("only a trusted unmodified left click on an available different chat can wake the owner", async () => {
  const f = renderer(), s = glassExpressions();
  assert.equal(f.evaluate(s.install), true);
  const wake = f.evaluate(s.watch(Date.now()));
  for (const event of [{ isTrusted: false }, { defaultPrevented: true }, { button: 1 }, { button: 2 },
    { detail: 0 }, { altKey: true }, { ctrlKey: true }, { shiftKey: true }, { metaKey: true }]) sidebarClick(f, event);
  for (const flag of ["other", "detached", "inert", "selected", "child", "hidden", "covered", "overlay"]) {
    sidebarClick(f, {}, { [flag]: true });
  }
  f.document.hidden = true;
  sidebarClick(f);
  f.document.hidden = false;
  f.flags.unfocused = true;
  sidebarClick(f);
  f.flags.unfocused = false;
  f.navigate();
  assert.equal(await wake, true);
  assert.equal(f.evaluate(s.page), true);
  const click = f.evaluate(s.watch(Date.now()));
  sidebarClick(f);
  assert.equal(await click, "hint");
  assert.equal(f.evaluate(s.page), false);
  assert.equal(f.evaluate(s.settle), "settled"); // prior mount still valid
  assert.equal(f.evaluate(s.settle), "same");
  assert.equal(f.evaluate(s.restore), true);
  f.clean();
});

test("a verified pointer gesture preflights only its current watch, never a new page or mount", async () => {
  const f = renderer(), s = glassExpressions();
  f.flags.timeline = true;
  assert.equal(f.evaluate(s.install), true);
  const wake = f.evaluate(s.watch(Date.now() - 10));
  const item = sidebarItem(f);
  item.press();
  f.tick(50);
  const before = Date.now();
  item.click();
  const result = await wake;
  assert.match(result, /^nav [1-9][0-9]{12}$/);
  assert.ok(Number(result.slice(4)) >= before && Number(result.slice(4)) <= Date.now());
  assert.equal(f.evaluate(s.page), false);
  assert.equal(f.evaluate(s.settle), "same");
  f.tick(200);
  const next = f.evaluate(s.watch(Date.now()));
  item.click();
  assert.equal(await next, "hint");
  assert.equal(f.evaluate(s.restore), true);
  f.clean();
});

function pressChat(f) {
  const item = sidebarItem(f);
  item.press();
  item.click();
  return item;
}

test("a timeline revealed without a DOM mutation can preflight the next sidebar click", async () => {
  for (const phase of ["install", "page"]) {
    const f = renderer(), s = glassExpressions();
    f.flags.timeline = phase === "page";
    assert.equal(f.evaluate(s.install), true);
    if (phase === "page") {
      f.flags.timeline = false;
      f.navigate({ elapsed: 0 });
      assert.equal(f.evaluate(s.page), true);
    }
    const wake = f.evaluate(s.watch(Date.now() - 10));
    // The same main surface finishes painting without an observed marker.
    f.flags.timeline = true;
    const item = pressChat(f);
    assert.match(await wake, /^nav [1-9][0-9]{12}$/, phase);
    assert.equal(f.evaluate(s.confirmNav), false);
    item.select();
    f.navigate({ elapsed: 0 });
    assert.equal(f.evaluate(s.confirmNav), true);
    assert.equal(f.evaluate(s.confirmNav), false);
    assert.equal(f.evaluate(s.restore), true);
    f.clean();
  }
});

test("late timeline preflight keeps the original owner, paint and single-thread guards", async () => {
  for (const fault of ["knownHome", "hidden", "ambiguous", "replaced", "side", "pane", "solid", "editor"]) {
    const f = renderer(), s = glassExpressions();
    f.flags.home = fault === "knownHome";
    if (fault === "side") f.openSide();
    if (fault === "pane") f.openPane();
    assert.equal(f.evaluate(s.install), true);
    const wake = f.evaluate(s.watch(Date.now() - 10));
    f.flags.home = fault === "ambiguous";
    f.flags.timeline = fault !== "hidden";
    if (fault === "replaced") f.replaceMain();
    if (fault === "solid" || fault === "editor") f.flags[fault] = true;
    pressChat(f);
    assert.equal(await wake, "hint", fault);
    assert.equal(f.evaluate(s.restore), true);
    f.clean();
  }
});

test("nav requires the same target row to become selected, a new thread, and intact paint", async () => {
  for (const fault of ["wrong", "oldSelected", "oldDetached", "newDetached", "unchanged", "paneOnly", "pane",
    "replaced", "expired", "unfocused", "login", "media", "noMain", "noBacking", "solid", "editor", "home",
    "ordinary", "newWatch"]) {
    const f = renderer(), s = glassExpressions();
    f.flags.timeline = true;
    assert.equal(f.evaluate(s.install), true);
    const wake = f.evaluate(s.watch(Date.now() - 10));
    const item = pressChat(f);
    assert.match(await wake, /^nav /);
    if (fault === "ordinary") assert.equal(f.evaluate(s.page), false);
    if (fault === "newWatch") f.evaluate(s.watch(Date.now()));
    if (fault === "wrong") sidebarItem(f).select();
    else item.select();
    if (fault === "paneOnly") f.closePane(f.openPane());
    else if (fault !== "unchanged") f.navigate({ elapsed: 0 });
    if (fault === "oldDetached") f.previousChat.isConnected = false;
    if (fault === "newDetached") item.detach();
    if (fault === "replaced") f.replaceMain();
    if (fault === "expired") f.tick(3501);
    if (fault === "pane") f.openPane();
    if (fault === "home") f.flags.timeline = false;
    f.flags[fault] = true;
    assert.equal(f.evaluate(s.confirmNav), false, fault);
    assert.equal(f.evaluate(s.restore), true);
    f.clean();
  }
});

test("nav accepts one new activation even with a late row or timeline, never a second one", async () => {
  for (const late of ["none", "row", "timeline"]) {
    const f = renderer(), s = glassExpressions();
    f.flags.timeline = true;
    assert.equal(f.evaluate(s.install), true);
    const wake = f.evaluate(s.watch(Date.now() - 10));
    const item = pressChat(f);
    assert.match(await wake, /^nav /);
    const pending = f.evaluate(s.firstNav);
    if (late !== "row") item.select();
    if (late === "timeline") f.flags.timeline = false;
    f.navigate({ elapsed: 0 });
    if (late !== "none") {
      [...f.timers.keys()][1]();
      assert.equal(await pending, false);
      item.select();
      f.flags.timeline = true;
      assert.equal(f.evaluate(s.confirmNav), true);
    } else assert.equal(await pending, true);
    assert.equal(f.evaluate(s.confirmNav), false);
    assert.equal(f.evaluate(s.page), false);
    assert.equal(f.evaluate(s.settle), "settled");
    assert.equal(f.evaluate(s.settle), "same");
    f.tick(200);
    const next = f.evaluate(s.watch(Date.now() - 10));
    pressChat(f);
    assert.match(await next, /^nav /);
    f.navigate();
    assert.equal(f.evaluate(s.confirmNav), false);
    assert.equal(f.evaluate(s.restore), true);
    f.clean();
  }
});

test("a gesture is bound to the same primary mouse, visible row, watch and short interval", async () => {
  for (const fault of [
    { isTrusted: false }, { defaultPrevented: true }, { buttons: 0 }, { isPrimary: false }, { button: 1 },
    { pointerType: "touch" }, { pointerId: 2 }, { ctrlKey: true }, { altKey: true }, { shiftKey: true }, { metaKey: true },
    "different", "pointercancel", "blur", "expired", "rearm", "other panel", "focus", "hidden",
  ]) {
    const f = renderer(), s = glassExpressions();
    f.flags.timeline = true;
    assert.equal(f.evaluate(s.install), true);
    let wake = f.evaluate(s.watch(Date.now() - 10));
    const item = sidebarItem(f, { outside: fault === "other panel" });
    if (fault === "focus") f.flags.unfocused = true;
    if (fault === "hidden") f.document.hidden = true;
    item.press(typeof fault === "object" ? fault : {});
    f.flags.unfocused = false;
    f.document.hidden = false;
    if (fault === "rearm") {
      const previous = wake;
      wake = f.evaluate(s.watch(Date.now() - 10));
      assert.equal(await previous, false);
    }
    if (fault === "pointercancel" || fault === "blur") f.listeners.get(fault)();
    if (fault === "expired") f.tick(1201);
    (fault === "different" ? sidebarItem(f) : item).click();
    assert.equal(await wake, "hint", JSON.stringify(fault));
    assert.equal(f.evaluate(s.restore), true);
    f.clean();
  }
});

test("no nav signal from a changed, ambiguous or unpainted thread, or from a surface message", async () => {
  for (const fault of ["home", "side", "pane", "replaced", "noPrevious", "hiddenPrevious", "ambiguousPrevious",
    "login", "media", "wallpaper", "noMain", "noBacking", "solid", "editor", "bar::before", "message"]) {
    const f = renderer(), s = glassExpressions();
    f.flags.timeline = fault !== "home";
    f.flags.home = fault === "home";
    if (fault === "side") f.openSide();
    if (fault === "pane") f.openPane();
    assert.equal(f.evaluate(s.install), true);
    const wake = f.evaluate(s.watch(Date.now() - 10));
    const item = sidebarItem(f);
    item.press();
    if (fault === "replaced") f.replaceMain();
    if (fault === "message") surfaceMessage(f);
    f.flags[fault] = true;
    item.click();
    assert.equal(await wake, "hint", fault);
    assert.equal(f.evaluate(s.restore), true);
    f.clean();
  }
});

test("surface hints are source-checked, coalesced and never grant a page or mount proof", async () => {
  const f = renderer(), s = glassExpressions();
  assert.equal(f.evaluate(s.install), true);
  const ignored = f.evaluate(s.watch(Date.now()));
  for (const event of [{ isTrusted: false }, { source: {} }, { origin: "null" }, { origin: "app://other" },
    { data: null }, { data: { type: "unrelated" } }]) surfaceMessage(f, event);
  assert.equal(f.evaluate(glassExpressions().watch(Date.now())), false);
  const hint = f.evaluate(s.watch(Date.now()));
  assert.equal(await ignored, false);
  surfaceMessage(f);
  assert.equal(await hint, "hint");
  const limited = f.evaluate(s.watch(Date.now()));
  f.tick(149);
  for (let i = 0; i < 30; i++) { sidebarClick(f); surfaceMessage(f); }
  assert.equal(f.evaluate(s.page), false);
  assert.equal(f.evaluate(s.settle), "same");
  const next = f.evaluate(s.watch(Date.now()));
  assert.equal(await limited, false);
  f.tick(1);
  sidebarClick(f);
  assert.equal(await next, "hint");
  assert.equal(f.evaluate(s.page), false);
  assert.equal(f.evaluate(s.settle), "same");
  assert.equal(f.evaluate(s.restore), true);
  f.clean();
});

test("rearming after native confirmation discards stale evidence and release cancels the pending wake", async () => {
  const f = renderer();
  const s = glassExpressions();
  assert.equal(f.evaluate(s.install), true);
  f.navigate();
  const wake = f.evaluate(s.watch(Date.now()));
  assert.equal(f.evaluate(s.page), false);
  f.navigate();
  assert.equal(await wake, true);
  assert.equal(f.evaluate(s.page), true);
  f.navigate();
  const cancelled = f.evaluate(s.watch(Date.now()));
  assert.equal(f.evaluate(s.page), false);
  assert.equal(f.evaluate(s.restore), true);
  assert.equal(await cancelled, false);
  f.clean();
});

test("a switch after native confirmation survives a busy renderer delaying the watch", async () => {
  const f = renderer();
  const s = glassExpressions();
  assert.equal(f.evaluate(s.install), true);
  const request = s.watch(Date.now());
  await new Promise(resolve => setTimeout(resolve, 18));
  f.navigate();
  assert.equal(await f.evaluate(request), true);
  assert.equal(f.evaluate(s.page), true);
  assert.equal(f.evaluate(s.page), false);
  assert.equal(f.evaluate(s.restore), true);
  f.clean();
});

test("a denied removal revokes all activity, disables only our stylesheet and leaves a retry path", async () => {
  const f = renderer();
  const s = glassExpressions();
  assert.equal(f.evaluate(s.install), true);
  const theme = f.listeners.get("mutation");
  const activation = f.listeners.get("activation");
  const sheet = f.document.adoptedStyleSheets[1];
  const rules = [...sheet.rules];
  const ended = f.evaluate(s.ended);
  f.navigate({ elapsed: 0 });
  assert.equal(f.evaluate(s.page), true);
  const pending = f.evaluate(s.firstPage);
  Object.defineProperty(f.document, "adoptedStyleSheets", { writable: false });
  assert.equal(f.evaluate(s.restore), false);
  assert.equal(await pending, false);
  assert.equal(await ended, false);
  assert.equal(f.listeners.size, 0);
  assert.equal(f.timers.size, 0);
  assert.equal(sheet.disabled, true);
  assert.equal(f.original.disabled, undefined);
  // Even callbacks queued before removal must not repaint or re-arm.
  f.flags.theme = "rgb(26, 27, 38)";
  const before = f.queries();
  theme();
  activation();
  assert.equal(f.evaluate(s.watch(Date.now())), false);
  assert.equal(f.evaluate(s.page), false);
  assert.equal(f.evaluate(s.mountReset), false);
  assert.equal(f.evaluate(s.renew), false);
  assert.equal(f.evaluate(s.reveal(25)), false);
  assert.equal(f.queries(), before);
  assert.equal(sheet.disabled, true);
  assert.deepEqual([...sheet.rules], rules);
  assert.equal(f.listeners.size, 0);
  assert.equal(f.timers.size, 0);
  Object.defineProperty(f.document, "adoptedStyleSheets", { writable: true });
  assert.equal(f.evaluate(s.renew), false);
  assert.equal(f.evaluate(glassExpressions().restore), false);
  assert.equal(f.document.adoptedStyleSheets[1], sheet);
  assert.equal(f.evaluate(s.restore), true);
  f.clean();
});

test("watchdog, detached sheet and shell loss end the lease without repainting", async () => {
  for (const loss of ["expired", "detached", "shell"]) {
    const f = renderer();
    const s = glassExpressions();
    assert.equal(f.evaluate(s.install), true);
    const event = f.evaluate(s.ended);
    if (loss === "expired") {
      assert.deepEqual([...f.timers.values()], [45_000]);
      [...f.timers.keys()][0]();
    } else {
      if (loss === "shell") f.flags.noMain = true;
      else f.document.adoptedStyleSheets.pop();
      assert.equal(f.evaluate(s.renew), false);
    }
    assert.equal(await event, false);
    f.clean();
  }
});

const binding = { port: 9335, browser: "browser-1", page: "page-1" };
function worker(t, { target = binding, version, trigger, prepare, intercept, onReply, checkSurface = false } = {}) {
  const f = renderer(true);
  const input = new PassThrough();
  const calls = [];
  const output = [];
  prepare?.(f);
  let socket, versionCalls = 0;
  t.mock.method(globalThis, "fetch", async (url, options) => {
    calls.push(url);
    assert.equal(options.redirect, "error");
    const addr = "ws://127.0.0.1:9335/devtools/browser/browser-1";
    const data = version ? version(++versionCalls, addr) : addr;
    return new Response(JSON.stringify({ webSocketDebuggerUrl: data }));
  });
  const original = globalThis.WebSocket;
  t.after(() => { globalThis.WebSocket = original; });
  globalThis.WebSocket = class extends EventTarget {
    static OPEN = 1;
    readyState = 1;
    constructor(url) {
      super();
      socket = this;
      calls.push(url);
      queueMicrotask(() => this.dispatchEvent(new Event("open")));
    }
    async send(data) {
      const { id, method, params } = JSON.parse(data);
      calls.push(method);
      const value = await f.evaluate(params.expression);
      const reply = { id, result: { result: { type: typeof value, value } } };
      if (intercept?.(reply, params.expression, f, input, this) === false) return;
      this.dispatchEvent(new MessageEvent("message", { data: JSON.stringify(reply) }));
    }
    close() {
      this.readyState = 3;
      this.dispatchEvent(new Event("close"));
    }
  };
  const done = runGlass(input, (status) => {
    output.push(status);
    if (status === "ready") trigger?.(input, f, socket);
    if (status.startsWith("nav ") || ["hint", "pulse", "moved", "settled", "same"].includes(status)) onReply?.(status, input, f);
  }, checkSurface);
  input.write("\uFEFF" + JSON.stringify(target) + "\r\n");
  return done.then(() => ({ output, calls, f }));
}

test("restart eligibility probes only the existing shell and never installs styles", async (t) => {
  const { output, calls, f } = await worker(t, {
    checkSurface: true,
    prepare(page) { page.flags.clearBacking = true; },
    intercept(_, expression) { assert.equal(expression, glassExpressions().preflight); },
  });
  assert.deepEqual(output, ["eligible"]);
  assert.equal(calls.filter((method) => method === "Runtime.evaluate").length, 1);
  f.clean();
});

for (const event of ["stop", "eof", "pagehide", "wallpaper", "disconnect"]) {
  test(`worker: ${event} finishes on the selected page and reports the correct status`, async (t) => {
    const { output, calls, f } = await worker(t, {
      trigger(input, page, socket) {
        if (event === "stop") input.write("stop\r\n");
        if (event === "eof") input.end();
        if (event === "pagehide") page.listeners.get("pagehide")();
        if (event === "wallpaper") {
          page.flags.wallpaper = true;
          page.listeners.get("mutation")();
        }
        if (event === "disconnect") socket.close();
      },
    });
    assert.deepEqual(output, ["ready", ["stop", "eof"].includes(event) ? "restored" : "lost"]);
    assert.deepEqual(calls.slice(0, 3), [
      "http://127.0.0.1:9335/json/version", "ws://127.0.0.1:9335/devtools/page/page-1",
      "http://127.0.0.1:9335/json/version",
    ]);
    assert.ok(calls.slice(3).every((method) => method === "Runtime.evaluate"));
    if (event === "disconnect") [...f.timers.keys()][0]();
    f.clean();
  });
}

test("a browser identity change after connecting prevents any page operation", async (t) => {
  const { output, calls, f } = await worker(t, {
    version: (index, address) => index === 2 ? address + "-new" : address,
  });
  assert.deepEqual(output, ["failed"]);
  assert.equal(calls.length, 3);
  f.clean();
});

test("worker: delayed shell applies the initial zero on the original connection", async (t) => {
  let initial;
  const { output, calls, f } = await worker(t, {
    target: { ...binding, transparency: 0 },
    prepare(page) { page.flags.noMain = true; },
    intercept(reply, _, page) {
      if (reply.id === 1) page.flags.noMain = false;
    },
    trigger(input, page) {
      initial = transmittance(page.document.adoptedStyleSheets[1]);
      input.end();
    },
  });
  assert.equal(initial, 0);
  assert.deepEqual(output, ["ready", "restored"]);
  assert.equal(calls.filter((call) => call.startsWith("ws:")).length, 1);
  assert.equal(calls.filter((method) => method === "Runtime.evaluate").length, 5);
  f.clean();
});

test("worker: sustained explicit negative preflight is inactive, without install or cleanup scripts", async (t) => {
  const probes = [];
  const { output, f } = await worker(t, {
    prepare(page) { page.flags.login = true; },
    intercept(_, expression) { probes.push(expression); },
    trigger(input) { input.end(); },
  });
  assert.deepEqual(output, ["inactive"]);
  assert.ok(probes.length >= 2 && probes.length <= 11);
  assert.ok(probes.every((probe) => probe === glassExpressions().preflight));
  f.clean();
});

test("worker: switching to a login form after the preflight blocks installation", async (t) => {
  const { output, calls, f } = await worker(t, {
    intercept(reply, _, page) {
      if (reply.id === 1) page.flags.login = true;
    },
    trigger(input) { input.end(); },
  });
  assert.deepEqual(output, ["failed"]);
  assert.equal(calls.filter((method) => method === "Runtime.evaluate").length, 3);
  f.clean();
});

for (const fault of ["timeout", "disconnect", "error", "exception", "malformed", "cancel"]) {
  test(`worker: preflight ${fault} cannot confirm inactivity`, async (t) => {
    const { output, calls, f } = await worker(t, {
      prepare(page) { page.flags.noBacking = true; },
      intercept(reply, _, page, input, socket) {
        if (fault === "timeout") return false;
        if (fault === "disconnect") socket.close();
        if (fault === "error") reply.error = { code: -1 };
        if (fault === "exception") reply.result.exceptionDetails = {};
        if (fault === "malformed") reply.result.result.value = null;
        if (fault === "cancel") setImmediate(() => input.end());
      },
    });
    assert.deepEqual(output, [fault === "cancel" ? "restored" : fault === "disconnect" ? "lost" : "failed"]);
    assert.equal(calls.filter((method) => method === "Runtime.evaluate").length, 1);
    f.clean();
  });
}

test("worker: fragmented CRLF and a long burst of drag input coalesce to the last complete value", async (t) => {
  let finalValue;
  const { output, calls, f } = await worker(t, {
    trigger(input, page) {
      input.write("rev");
      input.write("eal 100\r");
      input.write("\n");
      input.write("reveal 25\n".repeat(200));
      input.write("reveal 0\r\nreveal 37\n");
      setImmediate(() => {
        finalValue = transmittance(page.document.adoptedStyleSheets[1]);
        input.end();
      });
    },
  });
  assert.ok(Math.abs(finalValue - 0.37) < 1e-6);
  assert.deepEqual(output, ["ready", "restored"]);
  // preflight, install, termination observer, first and last update, release.
  assert.equal(calls.filter((method) => method === "Runtime.evaluate").length, 6);
  f.clean();
});

test("worker: changing pages preserves the stylesheet, live tint and single ready receipt", async (t) => {
  let sheet, tint;
  const { output, f } = await worker(t, {
    trigger(input, f) {
      sheet = f.document.adoptedStyleSheets[1];
      f.navigate();
      input.write("reveal 34\npa");
      input.write("ge\r\n");
    },
    onReply(status, input, f) {
      tint = transmittance(sheet);
      if (status === "moved") setImmediate(() => input.write("page\n"));
      else input.end();
    },
  });
  assert.deepEqual(output, ["ready", "moved", "same", "restored"]);
  assert.ok(Math.abs(tint - 0.34) < 1e-6);
  f.clean();
});

for (const command of ["page", "settle"]) {
  test(`worker: an early ${command} challenge completes on activation in one renderer turn`, async t => {
    const { output, calls, f } = await worker(t, {
      trigger(input, f) {
        input.write(command + "\n");
        setImmediate(() => f.navigate());
      },
      onReply(_, input) { input.end(); },
    });
    assert.deepEqual(output, ["ready", "moved", "restored"]);
    // preflight, install, lease end, challenge, release.
    assert.equal(calls.filter(method => method === "Runtime.evaluate").length, 5);
    f.clean();
  });
}

test("worker: a hint wakes once and a later page change still needs live verification", async (t) => {
  const { output, f } = await worker(t, {
    trigger(input, f) {
      input.write(`watch ${Date.now()}\n`);
      sidebarClick(f);
      surfaceMessage(f);
      f.navigate();
    },
    onReply(status, input) {
      if (status === "hint") input.write("page\n");
      else input.end();
    },
  });
  assert.deepEqual(output, ["ready", "hint", "moved", "restored"]);
  f.clean();
});

test("worker: an early reset after a click on another chat preserves that new mount's follow-up", async t => {
  let moved = 0;
  const { output, f } = await worker(t, {
    trigger(input, f) {
      f.navigate({ elapsed: 0 });
      input.write("page\n");
    },
    onReply(status, input, f) {
      if (status === "hint") {
        f.tick(55);
        input.write("settle\n");
        setImmediate(() => {
          f.tick(8);
          f.navigate({ elapsed: 0 });
        });
      } else if (status === "moved" && ++moved === 1) {
        setImmediate(() => {
          input.write(`watch ${Date.now()}\n`);
          f.tick(180);
          sidebarClick(f);
        });
      } else if (status === "moved") {
        setImmediate(() => {
          input.write(`watch ${Date.now()}\n`);
          f.tick(530);
          input.write("settle\n");
        });
      } else input.end();
    },
  });
  assert.deepEqual(output, ["ready", "moved", "hint", "moved", "settled", "restored"]);
  f.clean();
});

test("worker: verified nav signal preserves its timestamp and still requires a new page proof", async t => {
  let stamp;
  const { output, f } = await worker(t, {
    prepare(f) { f.flags.timeline = true; },
    trigger(input, f) {
      input.write(`watch ${Date.now() - 100}\n`);
      const item = sidebarItem(f);
      item.press();
      item.click();
    },
    intercept(reply, expression) {
      if (expression.includes("s.watchPage(")) stamp = reply.result.result.value;
    },
    onReply(status, input, f) {
      if (status.startsWith("nav ")) {
        input.write("page\n");
        setImmediate(() => f.navigate({ elapsed: 0 }));
      } else input.end();
    },
  });
  assert.match(stamp, /^nav [1-9][0-9]{12}$/);
  assert.deepEqual(output, ["ready", stamp, "moved", "restored"]);
  f.clean();
});

for (const mode of ["valid", "late", "wrong", "replay", "stop", "unarmed", "ordinary"]) {
  test(`worker: confirm-nav owns a single preflight (${mode})`, async t => {
    let item;
    const { output, f } = await worker(t, {
      prepare(f) { f.flags.timeline = true; },
      trigger(input, f) {
        if (mode === "unarmed") return input.write("confirm-nav\n");
        input.write(`watch ${Date.now() - 100}\n`);
        item = pressChat(f);
      },
      onReply(status, input, f) {
        if (status.startsWith("nav ")) {
          input.write(mode === "ordinary" ? "page\n" : "confirm-nav\n");
          if (mode === "stop") return input.write("stop\n");
          if (mode === "wrong") sidebarItem(f).select();
          else if (mode !== "late") item.select();
          f.navigate({ elapsed: 0 });
          if (mode === "late") setImmediate(() => item.select());
        } else if (mode === "replay" || mode === "ordinary") {
          setImmediate(() => input.write("confirm-nav\n"));
        } else input.end();
      },
    });
    const statuses = output.map(x => x.startsWith("nav ") ? "nav" : x);
    if (mode === "unarmed") assert.deepEqual(statuses, ["ready", "lost"]);
    else if (mode === "stop") assert.deepEqual(statuses, ["ready", "nav", "restored"]);
    else assert.deepEqual(statuses, ["ready", "nav", mode === "wrong" ? "same" : "moved",
      mode === "replay" || mode === "ordinary" ? "lost" : "restored"]);
    f.clean();
  });
}

for (const mode of ["stale", "before-watch", "future", "stop"]) {
  test(`worker: ${mode} prevents nav dispatch`, async t => {
    const { output, f } = await worker(t, {
      prepare(f) { f.flags.timeline = true; },
      trigger(input, f) {
        input.write(`watch ${Date.now() - (mode === "stale" ? 3000 : 100)}\n`);
        const item = sidebarItem(f);
        item.press();
        item.click();
        if (mode === "stop") input.write("stop\n");
      },
      intercept(reply, expression) {
        if (expression.includes("s.watchPage(")) {
          const offset = { stale: -1500, "before-watch": -250, future: 500, stop: 0 }[mode];
          reply.result.result.value = "nav " + (Date.now() + offset);
        }
      },
      onReply(_, input) { input.end(); },
    });
    assert.deepEqual(output, mode === "stop" ? ["ready", "restored"] : ["ready", "hint", "restored"]);
    f.clean();
  });
}

for (const result of [false, "pulse", "moved", "settled", "HINT", "hint\n", "nav", "NAV 1798130351581",
  "nav 1798130351581\n", "nav 179813035158x", "nav 0000000000000", "nav 17981303515815", "nav 1798130351581\nnav 1798130351581"]) {
  test(`worker: invalid watch response ${JSON.stringify(result)} cannot become a hint`, async (t) => {
    const { output, f } = await worker(t, {
      trigger(input, f) {
        input.write(`watch ${Date.now()}\n`);
        surfaceMessage(f);
      },
      intercept(reply, expression) {
        if (expression.includes("s.watchPage(")) reply.result.result = { type: typeof result, value: result };
      },
      onReply(_, input) { input.end(); },
    });
    assert.deepEqual(output, ["ready", "lost"]);
    f.clean();
  });
}

test("worker: stop overrides an in-flight hint", async (t) => {
  const { output, f } = await worker(t, {
    trigger(input, f) {
      input.write(`watch ${Date.now()}\n`);
      surfaceMessage(f);
      input.write("stop\n");
    },
  });
  assert.deepEqual(output, ["ready", "restored"]);
  f.clean();
});

test("worker: activation between DWM readback and pipe delivery still wakes the owner once", async (t) => {
  const { output, f } = await worker(t, {
    trigger(input, f) {
      const confirmedAt = Date.now() - 12;
      f.navigate();
      input.write(`watch ${confirmedAt}\r\n`);
    },
    onReply(status, input) {
      if (status === "pulse") input.write("page\n");
      else input.end();
    },
  });
  assert.deepEqual(output, ["ready", "pulse", "moved", "restored"]);
  f.clean();
});

for (const ahead of [1, 2]) {
  test(`worker: native readback ${ahead} ms ahead of the pipe clock`, async (t) => {
    const now = Date.now();
    t.mock.method(Date, "now", () => now);
    const { output, f } = await worker(t, {
      trigger(input) { input.end(`watch ${now + ahead}\r\nstop\n`); },
    });
    assert.deepEqual(output, ["ready", ahead === 1 ? "restored" : "lost"]);
    f.clean();
  });
}

for (const bad of ["watch", "watch 1", "watch 0000000000000", "watch 1000000000000", "watch 9999999999999", "watch 123456789012x"]) {
  test(`worker: reject invalid or stale readback '${bad}' without evaluation`, async (t) => {
    const { output, calls, f } = await worker(t, { trigger(input) { input.end(bad + "\n"); } });
    assert.deepEqual(output, ["ready", "lost"]);
    assert.equal(calls.filter((method) => method === "Runtime.evaluate").length, 4);
    f.clean();
  });
}

test("worker: one wake per activation, including delayed render and repeated verified changes", async (t) => {
  let count = 0;
  const { output, f } = await worker(t, {
    trigger(input, f) {
      input.write(`watch ${Date.now()}\n`);
      f.navigate();
      f.navigate();
    },
    onReply(status, input, f) {
      if (status === "pulse") {
        f.flags.noMain = true;
        input.write("page\n");
        setTimeout(() => { f.flags.noMain = false; }, 40);
      } else if (status === "moved" && ++count < 3) {
        setImmediate(() => { input.write(`watch ${Date.now()}\n`); f.navigate(); });
      } else input.end();
    },
  });
  assert.deepEqual(output, ["ready", "pulse", "moved", "pulse", "moved", "pulse", "moved", "restored"]);
  f.clean();
});

test("worker: repeated sidebar switches and live tint survive one-ms native clock skew", { timeout: 12000 }, async (t) => {
  const now = Date.now();
  t.mock.method(Date, "now", () => now);
  const values = [52, 92, 100, 0, 66, 75];
  let sheet, other, completed = 0;
  function step(input, page) {
    const value = values[completed % values.length];
    input.write(`watch ${now + (completed % 2)}\r\nreveal ${value}\n`);
    other = page.navigate({ reuse: other, elapsed: completed ? 0 : 1400 });
  }
  const { output, f } = await worker(t, {
    trigger(input, page) {
      sheet = page.document.adoptedStyleSheets[1];
      step(input, page);
    },
    onReply(status, input, page) {
      if (status === "pulse") return input.write("page\n");
      if (status !== "moved") return input.end();
      assert.equal(page.document.adoptedStyleSheets[1], sheet);
      assert.ok(Math.abs(transmittance(sheet) - values[completed % values.length] / 100) < 1e-6);
      if (++completed === 120) input.end();
      else setImmediate(() => step(input, page));
    },
  });
  assert.equal(completed, 120);
  assert.deepEqual(output, ["ready", ...Array(120).fill(["pulse", "moved"]).flat(), "restored"]);
  f.clean();
});

test("worker: a second reset needs exactly one renderer turn", async (t) => {
  const { output, calls, f } = await worker(t, {
    trigger(input, f) {
      f.navigate();
      input.write("page\n");
    },
    onReply(status, input) {
      if (status === "moved") setImmediate(() => input.write("settle\n"));
      else input.end();
    },
  });
  assert.deepEqual(output, ["ready", "moved", "settled", "restored"]);
  // preflight, install, lease end, activation, follow-up and release.
  assert.equal(calls.filter(method => method === "Runtime.evaluate").length, 6);
  f.clean();
});

for (const [elapsed, expected] of [[246, "settled"], [2501, "same"]]) {
  test(`worker: a temporary opaque layer clears ${elapsed} ms after first mount, returning ${expected}`, async t => {
    const { output, f } = await worker(t, {
      trigger(input, f) {
        f.navigate({ elapsed: 50 });
        input.write("page\n");
      },
      onReply(status, input, f) {
        if (status !== "moved") return input.end();
        setImmediate(() => {
          f.flags.trailing = true;
          f.tick(100);
          input.write("settle\n");
          assert.deepEqual([...f.timers.values()], [45_000, 96]);
          f.tick(elapsed - 150);
          f.flags.trailing = false;
        });
      },
    });
    assert.deepEqual(output, ["ready", "moved", expected, "restored"]);
    f.clean();
  });
}

for (const command of ["page", "settle"]) {
  test(`worker: ${command} retries still reject replies intended for another request type`, async t => {
    const { output, f } = await worker(t, {
      trigger(input) { input.write(command + "\n"); },
      intercept(reply, expression) {
        if (expression.includes("s.takeSettle()")) reply.result.result = { type: "boolean", value: true };
        if (expression.includes("s.takePageChange()")) reply.result.result = { type: "string", value: "moved" };
      },
      onReply(_, input) { input.end(); },
    });
    assert.deepEqual(output, ["ready", "lost"]);
    f.clean();
  });
}

for (const [command, type, value, fault] of [
  ["page", "string", "hint"], ["settle", "string", "hint"],
  ["page", "string", "nav 1798130351581"], ["settle", "string", "nav 1798130351581"],
  ["page", "string", "moved"], ["page", "string", "settled"], ["page", "boolean", "same"],
  ["settle", "boolean", true], ["settle", "string", "SETTLED"], ["settle", "string", "pulse"],
  ["settle", "string", "same\nmoved"], ["settle", "string", "moved", "error"],
  ["settle", "string", "settled", "exception"],
]) {
  test(`worker: ${command} rejects invalid challenge reply ${type} ${JSON.stringify(value)} ${fault ?? ""}`, async (t) => {
    const { output, f } = await worker(t, {
      trigger(input, f) {
        f.navigate();
        input.write(command + "\n");
      },
      intercept(reply, expression) {
        if (!expression.includes(command === "settle" ? "s.firstChallenge(true)" : "s.firstChallenge(false)")) return;
        reply.result.result = { type, value };
        if (fault === "error") reply.error = { code: -1 };
        if (fault === "exception") reply.result.exceptionDetails = {};
      },
      onReply(_, input) { input.end(); },
    });
    assert.deepEqual(output, ["ready", "lost"]);
    f.clean();
  });
}

test("worker: settle confirms a first mount at most once, even after rearming", async (t) => {
  const { output, f } = await worker(t, {
    trigger(input, f) {
      f.navigate();
      input.write("page\n");
    },
    onReply(status, input) {
      if (status === "same") return input.end();
      setImmediate(() => input.write(`watch ${Date.now()}\nsettle\n`));
    },
  });
  assert.deepEqual(output, ["ready", "moved", "settled", "same", "restored"]);
  f.clean();
});

test("first generation replaces home in the same page and only a completed transition gives proof", () => {
  const f = renderer(), s = glassExpressions();
  f.flags.home = true;
  assert.equal(f.evaluate(s.install), true);
  const notify = () => f.listeners.get("activation")([{ type: "childList", addedNodes: [
    { nodeType: 1, matches: selector => selector.includes("[data-home-feed-composer]") },
  ], removedNodes: [] }]);
  f.flags.home = false;
  notify();
  assert.equal(f.evaluate(s.page), false);
  f.flags.timeline = true;
  notify();
  assert.equal(f.evaluate(s.page), true);
  assert.equal(f.evaluate(s.page), false);
  assert.equal(f.evaluate(s.mountReset), true);
  assert.equal(f.evaluate(s.mountReset), false);
  f.flags.timeline = false;
  notify();
  f.flags.timeline = true;
  notify();
  assert.equal(f.evaluate(s.page), false);
  assert.equal(f.evaluate(s.restore), true);
  f.clean();
});

for (const fromHome of [true, false]) {
  test(`native reset challenge completes a staged ${fromHome ? "hidden timeline" : "home input"} exactly once`, () => {
    const f = renderer(), s = glassExpressions();
    Object.assign(f.flags, { home: fromHome, timeline: !fromHome });
    assert.equal(f.evaluate(s.install), true);
    const notify = part => f.listeners.get("activation")([{ type: "childList", addedNodes: [
      { nodeType: 1, matches: selector => selector.includes(part), querySelector: () => null },
    ], removedNodes: [] }]);
    f.flags.timeline = false;
    notify(fromHome ? ".thread-scroll-container" : "[data-home-feed-composer]");
    assert.equal(f.evaluate(s.page), false);
    f.flags.home = f.flags.timeline = true;
    assert.equal(f.evaluate(s.page), false);
    Object.assign(f.flags, { home: !fromHome, timeline: fromHome });
    if (!fromHome) notify("[data-composer-markdown]");
    assert.equal(f.evaluate(s.page), true);
    assert.equal(f.evaluate(s.page), false);
    assert.equal(f.evaluate(s.mountReset), true);
    assert.equal(f.evaluate(s.mountReset), false);
    assert.equal(f.evaluate(s.restore), true);
    f.clean();
  });
}

test("an expired, foreign, unverified or missing stage cannot confirm a view change", () => {
  for (const fault of ["expired", "new-main", "side", "login", "opaque", "no-marker", "rearmed"]) {
    const f = renderer(), s = glassExpressions();
    f.flags.home = true;
    assert.equal(f.evaluate(s.install), true);
    if (fault !== "no-marker") f.listeners.get("activation")([{
      type: "childList", target: { closest: selector => fault === "side" && selector.includes("aside") },
      addedNodes: [{ nodeType: 1, matches: selector => selector.includes(".thread-scroll-container") }], removedNodes: [],
    }]);
    if (fault === "expired") f.tick(7001);
    if (fault === "new-main") f.replaceMain();
    if (fault === "login") f.flags.login = true;
    if (fault === "opaque") f.flags.solid = true;
    if (fault === "rearmed") f.evaluate(s.watch(Date.now()));
    Object.assign(f.flags, { home: false, timeline: true });
    // A later control attribute alone must not recreate an expired proof.
    f.listeners.get("activation")([{ type: "attributes" }]);
    assert.equal(f.evaluate(s.page), false, fault);
    assert.equal(f.evaluate(s.mountReset), false, fault);
    assert.equal(f.evaluate(s.restore), true);
    f.clean();
  }
});

test("worker: a newer page overrides the previous mount's follow-up", async (t) => {
  let first = true;
  const { output, f } = await worker(t, {
    trigger(input, f) {
      f.navigate();
      input.write("page\n");
    },
    onReply(_, input, f) {
      if (!first) return input.end();
      first = false;
      setImmediate(() => { f.navigate(); input.write("settle\n"); });
    },
  });
  assert.deepEqual(output, ["ready", "moved", "moved", "restored"]);
  f.clean();
});

test("worker: a geometry challenge supersedes an in-flight page wake", async (t) => {
  const { output, f } = await worker(t, {
    trigger(input, f) {
      input.write(`watch ${Date.now()}\n`);
      f.navigate();
      input.write("page\n");
    },
    onReply(status, input) { if (status !== "pulse") input.end(); },
  });
  assert.deepEqual(output, ["ready", "moved", "restored"]);
  f.clean();
});

test("worker: switching off cancels a pending watch without a second status", async (t) => {
  const { output, f } = await worker(t, { trigger(input) { input.end(`watch ${Date.now()}\nstop\n`); } });
  assert.deepEqual(output, ["ready", "restored"]);
  f.clean();
});

for (const [name, tail, result] of [["stop", "stop\n", "restored"], ["duplicate", "page\n", "lost"]]) {
  test(`worker: ${name} during a material check never produces a late repair`, async (t) => {
    const { output, f } = await worker(t, { trigger(input, f) {
      f.navigate();
      input.write("page\n" + tail);
    } });
    assert.deepEqual(output, ["ready", result]);
    f.clean();
  });
}

test("worker: stop during a pending update drops the backlog and restores", async (t) => {
  const { output, calls, f } = await worker(t, {
    trigger(input) {
      input.write("reveal 0\n");
      input.write("reveal 100\n");
      input.write("stop\n");
    },
  });
  assert.deepEqual(output, ["ready", "restored"]);
  assert.equal(calls.filter((method) => method === "Runtime.evaluate").length, 5);
  f.clean();
});

test("worker: failed CSS verification ends the lease with lost", async (t) => {
  const { output, f } = await worker(t, {
    trigger(input, page) {
      page.flags.blockRoot = true;
      input.write("reveal 40\n");
    },
  });
  assert.deepEqual(output, ["ready", "lost"]);
  f.clean();
});

for (const [index, bad] of ["reveal 01\n", "reveal -2\n", "reveal 101\n", "reveal 1.0\n",
  "reveal 55 \n", "REVEAL 45\n", "reveal 0\r\r\n", "reveal ３\n", "reveal 44", "a".repeat(2048)].entries()) {
  test(`worker: invalid transparency record ${index + 1} ends the session without evaluation`, async (t) => {
    const { output, calls, f } = await worker(t, { trigger(input) { input.end(bad); } });
    assert.deepEqual(output, ["ready", "lost"]);
    assert.equal(calls.filter((method) => method === "Runtime.evaluate").length, 4);
    f.clean();
  });
}

test("invalid or oversized requests fail before connecting and are never echoed", async (t) => {
  const { output, calls } = await worker(t, { target: { ...binding, page: "../foreign" } });
  assert.deepEqual(output, ["failed"]);
  assert.equal(calls.length, 0);
  for (const line of ["private", "x".repeat(1025), "{}", '{"port":1}', '{"port":9335,"page":"x","browser":"y","extra":true}']) {
    const input = new PassThrough();
    const replies = [];
    const done = runGlass(input, (line) => replies.push(line));
    input.write(line + "\n");
    await done;
    assert.deepEqual(replies, ["failed"]);
  }
  for (const transparency of [null, true, 1.1, -1, 101, "75", "0", {}, []]) {
    const input = new PassThrough();
    const replies = [];
    const done = runGlass(input, (line) => replies.push(line));
    input.write(JSON.stringify({ ...binding, transparency }) + "\n");
    await done;
    assert.deepEqual(replies, ["failed"]);
  }
  assert.equal(calls.length, 0);
});
