// Renderer-only experiment. The caller must first bind a verified Store
// window, loopback CDP browser and selected blank/synthetic app target.
// No connection, navigation, theme installation or native material lives here.
import contract from "../../assets/selectors.json" with { type: "json" };

const selectors = Object.fromEntries(contract.selectors.map(({ key, selector }) => [key, selector]));
const surfaces = {
  html: "html",
  body: "body",
  root: "#root",
  frame: "[data-app-shell-frame]",
  main: selectors["shell-main"],
  backing: "[data-app-shell-surface-backing]",
  home: selectors["home-route"],
  thread: selectors["thread-surface"],
  sidebar: selectors["left-panel"],
  header: selectors["header-tint"],
  titlebar: '[data-app-shell-titlebar="true"]',
  composer: selectors["composer-chrome"],
  composerBody: '[class*="ComposerLayoutBody"]',
  rightPanel: selectors["floating-dock"],
  paragraph: `${selectors.markdown} p`,
  code: "pre code",
  highlight: 'pre code :is(.token, [class*="hljs-"], span[style*="color"])',
  input: '[contenteditable="true"], textarea, [role="textbox"]',
};

// Do not clear arbitrary bg-surface classes in dialogs, controls or document
// content. The user can still inspect any residual native painting in samples.
const panelTargets = [
  surfaces.frame, surfaces.main, surfaces.home, surfaces.thread, surfaces.sidebar,
  surfaces.header, surfaces.titlebar, surfaces.composer, surfaces.composerBody,
  surfaces.rightPanel, selectors["main-content-top-fade"],
  "[data-app-shell-workspace-row]", '[class~="group/application-menu-top-bar"]',
  'nav[class*="sidebar-rail"]', '.messaging-root.messaging-embedded:not([data-floating])',
  ".messaging-embedded:not([data-floating]) .thread-pane",
  `${surfaces.main} :is(section, div, aside).bg-token-main-surface-primary`,
];
const exclude = ':is(dialog, [role="dialog"], [role="menu"], [role="listbox"], [popover], button, a, input, textarea, select)';
const root = 'html[data-codex-os="win32"]:not([data-dream-skin])';
const clear = "{ background-color: transparent !important; background-image: none !important; }";
const css = {
  root: `${root}, ${root} body, ${root} #root ${clear}`,
  panels: `${root} :is(${panelTargets.join(", ")}):not(${exclude}, ${exclude} *) ${clear}`,
  backing: `${root} [data-app-shell-workspace-row] ${surfaces.backing} ${clear}`,
};

// This function is serialized and runs in the page. Return only a fixed set
// of computed properties. Never serialize text, HTML, URLs or image data.
function probe(action, runId, targets, rule) {
  const key = Symbol.for("gpt-prism.native-glass.experiment.v1");
  const html = document.documentElement;
  const active = () => document[key];
  const wallpaper = () => Boolean(html.hasAttribute("data-dream-skin") ||
    window.__CODEX_DREAM_SKIN_STATE__ || window.__CODEX_DREAM_SKIN_STYLE_SHEETS__?.size ||
    document.querySelector("#codex-dream-skin-media, #codex-dream-skin-style, #codex-dream-skin-chrome"));
  const report = (reason, samples = {}) => ({
    ok: !reason,
    reason,
    phase: active()?.phase ?? "off",
    wallpaper: wallpaper(),
    electronOpaque: html.classList.contains("electron-opaque"),
    samples,
  });
  const measure = () => Object.fromEntries(Object.entries(targets).map(([name, selector]) => {
    const node = document.querySelector(selector);
    if (!node) return [name, null];
    const style = getComputedStyle(node);
    const sample = {
      visible: node.getClientRects().length > 0 && style.visibility === "visible",
      hasBackgroundImage: style.backgroundImage !== "none",
      hasBackdropFilter: style.backdropFilter !== "none",
    };
    for (const prop of ["backgroundColor", "color", "fontFamily", "fontSize",
      "fontWeight", "lineHeight", "letterSpacing"]) {
      sample[prop] = style[prop].slice(0, 256);
    }
    return [name, sample];
  }));

  const prior = active();
  const owns = prior && prior.runId === runId;
  const rollback = (reason) => {
    if (active()?.runId === runId && active()?.release() !== true) return report("restore-failed");
    return report(reason);
  };
  try {
    // Always permit removal of our own sheet after a SPA route/focus change.
    if (action !== "measure" && prior && !owns) return report("another-run");
    if (action === "restore" && owns && !prior.release()) return report("restore-failed");
    const valid = window === window.top && location.protocol === "app:" && location.host === "-" &&
      location.pathname === "/index.html" &&
      !new URLSearchParams(location.search).getAll("initialRoute").some((v) => /^\/avatar-overlay(?:\/|$)/.test(v)) &&
      html.getAttribute("data-codex-os") === "win32" &&
      document.querySelector(targets.root) && document.querySelector(targets.main) &&
      document.querySelector(targets.sidebar);
    if (!valid) {
      if (action === "restore") return report(null);
      if (action === "measure") return report("wrong-surface");
      return rollback("wrong-surface");
    }
    if (action === "measure" || action === "restore") return report(null, measure());
    if (document.hidden || !document.hasFocus()) return rollback("not-foreground");
    if (wallpaper()) return rollback("wallpaper-active");
    const visible = (selector) => {
      const node = document.querySelector(selector);
      return node?.getClientRects().length > 0 && getComputedStyle(node).visibility === "visible";
    };
    if (!visible(targets.home) || !visible(targets.input)) return rollback("not-blank-home");
    if (action === "panels" && !prior) return report("root-required");
    if (typeof CSSStyleSheet !== "function" || !document.adoptedStyleSheets?.includes ||
        !document.adoptedStyleSheets.filter) return rollback("cssom-unavailable");
    if (prior && !document.adoptedStyleSheets.includes(prior.sheet)) return rollback("sheet-detached");
    if (prior?.phase === action) return report(null, measure());
    if (action === "backing" && prior?.phase !== "panels") return rollback("panels-required");
    if (action === "panels" && prior?.phase !== "root") return rollback("root-required");
    if (prior && action === "root") return rollback("restore-first");

    if (!prior) {
      const sheet = new CSSStyleSheet();
      const state = { runId, sheet, phase: "off", release };
      const observer = new MutationObserver(() => { if (wallpaper()) release(); });
      let timeout;
      function release() {
        try {
          if (document.adoptedStyleSheets.includes(sheet)) {
            document.adoptedStyleSheets = document.adoptedStyleSheets.filter((other) => other !== sheet);
            if (document.adoptedStyleSheets.includes(sheet)) return false;
          }
          observer.disconnect();
          window.removeEventListener("pagehide", release);
          window.navigation?.removeEventListener("navigate", release);
          clearTimeout(timeout);
          if (active() === state) delete document[key];
          return true;
        } catch { return false; }
      }
      Object.defineProperty(document, key, { value: state, configurable: true });
      observer.observe(html, { attributes: true, attributeFilter: ["data-dream-skin"] });
      window.addEventListener("pagehide", release);
      window.navigation?.addEventListener("navigate", release);
      timeout = setTimeout(release, 120_000);
      document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
      if (!document.adoptedStyleSheets.includes(sheet)) return rollback("sheet-detached");
    }
    const state = active();
    state.sheet.insertRule(rule, state.sheet.cssRules.length);
    state.phase = action;
    return report(null, measure());
  } catch {
    if (action === "measure") return report("measurement-failed");
    return rollback("probe-failed");
  }
}

// Use one fresh crypto.randomUUID() per experiment and restore in finally.
// An ok result describes the DOM operation only, never a DWM/visual verdict.
export function surfaceExpression(action, runId = null) {
  if (!["measure", "root", "panels", "backing", "restore"].includes(action)) throw new TypeError("Invalid surface step");
  if (action !== "measure" && (typeof runId !== "string" ||
      !/^[a-f0-9]{8}-[a-f0-9]{4}-4[a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}$/i.test(runId))) {
    throw new TypeError("A per-run UUID v4 is required");
  }
  const args = [action, action === "measure" ? null : runId, surfaces, css[action] ?? null];
  return `(${probe})(...${JSON.stringify(args)})`;
}
