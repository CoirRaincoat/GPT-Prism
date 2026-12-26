// Windows manager child. The manager binds the Store HWND, PID, listener and
// target before starting us. Never enumerate other pages or load a theme here.
import { randomUUID } from "node:crypto";
import { once } from "node:events";
import path from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { fileURLToPath } from "node:url";
import { browserIdFromVersion, selectorFor, validatedDebuggerUrl } from "./injector.mjs";

const main = selectorFor("shell-main");
const backing = "[data-app-shell-workspace-row] [data-app-shell-surface-backing]";
const shellPanels = [
  main, selectorFor("home-route"), selectorFor("thread-surface"),
  selectorFor("header-tint"), '[data-app-shell-titlebar="true"]',
  "[data-app-shell-workspace-row]", 'nav[class*="sidebar-rail"]',
  ".messaging-root.messaging-embedded:not([data-floating])",
  ".messaging-embedded:not([data-floating]) .thread-pane",
  `${main} :is(section, div, aside).bg-token-main-surface-primary`,
].join(", ");
const panels = [shellPanels, selectorFor("left-panel"), selectorFor("floating-dock")].join(", ");
const controls = ':is(dialog, [role="dialog"], [role="menu"], [role="listbox"], [popover], button, a, [role="button"], input, textarea, select)';
const outsideControls = `:not(${controls}, ${controls} *)`;
const exclude = `:is(${controls}, [contenteditable="true"], ${selectorFor("composer-chrome")}, [class*="ComposerLayoutBody"])`;
const scope = 'html[data-codex-os="win32"]:not([data-dream-skin])';
const mixScope = 'html[data-codex-os="win32"][data-dream-skin="active"][data-dream-ui="wallpaper-only"]';
// On 26.1218 the opaque plate is a full-size ::before, even when the
// backing itself reports transparent. Preserve the frame image and borders.
const thread = `${main} ${selectorFor("thread-surface")}`;
// Store 26.1218 puts the decorative fade beside the thread wrapper. Keep
// the same narrow target as windows-shell.css when glass runs on its own.
const threadTopFade = 'main[data-app-shell-main-surface] div[data-app-shell-fade="true"][aria-hidden="true"].pointer-events-none.absolute.inset-x-0.top-0:empty:has(~ div .thread-scroll-container)';
// Inline writing blocks have a separate outline above the editor. Only the
// empty first layer paints the card. Keep the sticky toolbar denser because
// the text scrolls underneath its buttons.
const writingBlock = `${thread} div[data-oai-writing-block-surface]`;
const writingPlate = `${writingBlock} > div.absolute.inset-0.pointer-events-none:first-child:empty`;
const writingHeader = `${writingBlock} > div.relative > header.sticky`;
// The editor paints fenced text on the pre, not the code child. Layer the
// original secondary surface over the card without fading text or selection.
const writingCode = `${writingBlock} .ProseMirror pre:has(> code)`;
// Standalone reply cards paint the same base and gradient on the shell,
// sticky toolbar and its upper extension. Leave inline and user code alone.
const replyCode = `${thread} div[data-code-block][data-markdown-copy="code-block"]:has(> [data-code-block-source]):not(:is([data-user-message-bubble], [data-oai-writing-block-surface], [contenteditable="true"]) *)${outsideControls}`;
const replyCodeHeader = `${replyCode} > div.sticky[data-markdown-copy="exclude"]`;
const composer = `${main} ${selectorFor("composer-chrome")}${outsideControls}`;
const footer = `${thread} > div:has(> [data-thread-scroll-footer])${outsideControls}`;
// After submitting a prompt the two-row layout can paint an opaque strip
// behind its buttons. Clear only the wrapper, leaving the controls intact.
const inputLayers = ':is([data-composer-body], [class*="ComposerLayoutBody"], [data-composer-input], [data-composer-markdown], div[data-composer-trailing-controls])';
const clearLayers = [
  `${composer} ${inputLayers}${outsideControls}`,
  `${thread} :is([data-thread-composer-backdrop], [data-thread-scroll-footer])${outsideControls}`,
];
const composerLayers = [composer, ...clearLayers].join(", ");
// The Store shell keeps previous conversations mounted, sometimes ahead
// of the selected one. Paint across a switch, but only verify the active UI.
const currentPage = ':not([data-app-shell-active-page="false"], [data-app-shell-active-page="false"] *)';
const surfaces = { main: main + currentPage, backing: backing + currentPage };
const sideTabs = `${main} aside [data-app-shell-tabs]`;
const sidePanel = `${sideTabs} [data-app-shell-tab-panel-controller]`;
const checks = { ...surfaces, composer, active: `#root [data-app-shell-active-page="true"]${currentPage}`,
  homeInput: `${main} [data-home-feed-composer] [data-composer-markdown]${currentPage}`,
  mainTimeline: `${main} [data-app-shell-focus-area="main"] .thread-scroll-container[data-app-action-timeline-scroll]${currentPage}`,
  pane: `${sidePanel} [data-app-shell-pane-content-viewport]${currentPage}`,
  composerLayers: `:is(${composerLayers})${currentPage}`, footer: footer + currentPage };

function appearanceRules(scope, mix) {
  const composerFill = mix
    ? "rgb(from var(--color-background-composer, var(--composer-reply-background, Canvas)) r g b / var(--ds-card-alpha))"
    : "color-mix(in oklab, var(--color-background-composer, var(--composer-reply-background, Canvas)) 32%, transparent)";
  const rules = [
    `${scope}, ${scope} body, ${scope} #root,
      ${scope} :is(${mix ? shellPanels : panels}):not([data-app-shell-frame], [data-app-shell-surface-backing], ${exclude}, ${exclude} *),
      ${clearLayers.map(layer => `${scope} ${layer}`).join(", ")}
      { background-color: transparent !important; }`,
    `${scope} ${backing}::before, ${scope} ${footer}::before, ${scope} ${footer}::after
      { background-color: transparent !important; background-image: none !important; }`,
    // Retain the host's color tokens, outline, text and controls. Only the
    // card fill is mixed, so text and the insertion caret stay fully opaque.
    `${scope} ${composer} { background-color: ${composerFill} !important; }`,
    // The wallpaper renderer already owns the sidebar, cards and bubble fills.
    ...mix ? [] : [`${scope} ${thread} div.bg-user-message${outsideControls} { background-color: color-mix(in oklab, var(--color-background-user-message, Canvas) 46%, transparent) !important; }`],
    `${scope} ${writingPlate}${outsideControls} { background-color: color-mix(in srgb, var(--oai-wb-surface-primary, Canvas) 68%, transparent) !important; }`,
    `${scope} ${writingHeader}${outsideControls} { background-color: color-mix(in srgb, var(--oai-wb-surface-primary, Canvas) 88%, transparent) !important; }`,
    `${scope} ${writingCode}${outsideControls} { background-color: color-mix(in oklab, var(--oai-wb-surface-secondary, var(--color-surface, Canvas)) 48%, transparent) !important; }`,
    `${scope} ${replyCode} { background-color: color-mix(in oklab, var(--color-surface-secondary, var(--color-surface, Canvas)) 48%, transparent) !important; background-image: none !important; }`,
    // 38% over the 48% base gives the controls about 68% total coverage.
    `${scope} ${replyCodeHeader}, ${scope} ${replyCodeHeader}::before { background-color: color-mix(in oklab, var(--color-surface, Canvas) 38%, transparent) !important; background-image: none !important; }`,
    `${scope} ${threadTopFade} { background-image: none !important; }`,
  ];
  if (mix) {
    // Paint the shell tint *under* the art. A 100% image must not be
    // darkened by the glass slider. The watcher owns the video element.
    rules.push(`${scope} body { isolation: isolate !important; background-image: none !important; }`);
  }
  if (mix === "image") {
    // Reuse the renderer's fixed reveal cover as the image plane instead
    // of fading the body or obscuring the desktop with a solid-color veil.
    // When a preset occupies ::before the renderer moves its cover to ::after.
    const art = `${scope}:not(:has(#codex-dream-skin-media))`;
    const animated = ':is([data-dream-animation="aurora"], [data-dream-animation="starfield"])';
    rules.push(`${art}:not(${animated}) body::before, ${art}${animated} body::after {
      background-color: transparent !important;
      background-image: var(--dream-skin-art) !important;
      background-size: var(--dream-wallpaper-image-size, cover) !important;
      background-position: var(--dream-wallpaper-position, center) !important;
      background-repeat: no-repeat !important;
      opacity: var(--dream-wallpaper-reveal) !important;
    }`);
  }
  return rules;
}

// Serialized into the selected document only. No text, application data,
// external CSS, permanent early script or cross-navigation state.
function surface(selectors) {
  const html = document.documentElement;
  if (!html || !document.adoptedStyleSheets?.includes || window !== window.top || location.protocol !== "app:" ||
      location.host !== "-" || location.pathname !== "/index.html" ||
      [...new URLSearchParams(location.search).getAll("initialRoute"), location.hash.slice(1)]
        .some((route) => /^\/?(?:avatar-overlay|log-?in|auth|sign-?in|onboarding)(?:[/?#]|$)/i.test(route))) return false;
  if (html.getAttribute("data-codex-os") !== "win32" ||
      document.querySelector('form[action*="login" i], form[action*="sign-in" i], form[action*="signin" i], input[type="password"]') ||
      !document.querySelector("#root")) return false;
  const wallpaper = window.__CODEX_DREAM_SKIN_STATE__;
  const registry = window.__CODEX_DREAM_SKIN_STYLE_SHEETS__;
  let media;
  if (selectors.mix) {
    // The native owner authorizes exactly one active watcher and media type.
    // Never adopt an old renderer without reversible previews, a full theme,
    // a remote stream or an unrelated media element.
    if (html.getAttribute("data-dream-skin") !== "active" || html.getAttribute("data-dream-ui") !== "wallpaper-only" ||
        wallpaper?.ui !== "wallpaper-only" || wallpaper.config?.mediaType !== selectors.mix ||
        !wallpaper.installToken || (!selectors.scenePort && wallpaper.config.streamUrl) || window.__CODEX_DREAM_SKIN_DISABLED__ ||
        typeof wallpaper.previewWallpaperReveal !== "function" || typeof wallpaper.previewPanelTransparency !== "function" ||
        document.getElementById("codex-dream-skin-chrome")) return false;
    const style = document.getElementById("codex-dream-skin-style");
    if (wallpaper.styleMode === "adopted") {
      if (style || registry?.size !== 1 || !registry.has(wallpaper.styleSheet) ||
          !document.adoptedStyleSheets.includes(wallpaper.styleSheet) || wallpaper.styleSheet.disabled) return false;
    } else if (wallpaper.styleMode !== "style" || !style || style !== wallpaper.styleNode || registry?.size) return false;
    media = document.getElementById("codex-dream-skin-media");
    if (selectors.mix === "image") {
      if (media || !wallpaper.artUrl?.startsWith("blob:") ||
          html.style.getPropertyValue("--dream-skin-art").trim() !== `url("${wallpaper.artUrl}")`) return false;
    } else {
      if (wallpaper.config.transport !== "video" || media?.tagName !== "VIDEO" ||
          media.parentElement !== document.body || media.error) return false;
      if (selectors.scenePort) {
        // The manager authorizes its exclusive loopback listener by port.
        // Compare the secret URL inside the document only. The watcher
        // owns both the MediaSource blob and its native video fallback.
        const { streamUrl, mediaMime, wallpaperReveal } = wallpaper.config;
        const endpoint = typeof streamUrl === "string" &&
          /^http:\/\/127\.0\.0\.1:([1-9]\d{3,4})\/[0-9a-f]{48}\/stream\.mp4$/.exec(streamUrl);
        if (!endpoint || Number(endpoint[1]) !== selectors.scenePort || mediaMime !== "video/mp4") return false;
        const owner = window.__CODEX_DREAM_SKIN_STREAM_OWNER__;
        if (wallpaper.mediaUrl === null) {
          // Hiding the window or dragging to zero releases the transport,
          // but retains the watcher's video element and its preview state.
          if ((!document.hidden && wallpaperReveal !== 0) || owner || media.src !== "") return false;
        } else {
          const mode = wallpaper.streamStats?.status;
          if (owner?.token !== wallpaper.installToken || media.src !== wallpaper.mediaUrl ||
              (mode === "direct" ? media.src !== streamUrl :
                !["connecting", "streaming"].includes(mode) || !media.src.startsWith("blob:"))) return false;
        }
      } else if (!wallpaper.mediaUrl?.startsWith("blob:") || media.src !== wallpaper.mediaUrl) return false;
    }
  } else if (html.hasAttribute("data-dream-skin") || wallpaper || registry?.size ||
      document.querySelector("#codex-dream-skin-media, #codex-dream-skin-style, #codex-dream-skin-chrome")) return false;
  const visible = (selector) => [...document.querySelectorAll(selector)]
    .filter(node => node.checkVisibility({ visibilityProperty: true }));
  const main = visible(selectors.main);
  const backings = visible(selectors.backing);
  return main.length && backings.length ? { main, backings, wallpaper, media } : false;
}

// Some Store builds keep the backing transparent and paint the main surface
// instead. Mixing an already transparent color would erase the requested tint.
// Only resolve colors from the shell layers we actually clear.
function shellColor(surface) {
  if (!surface) return null;
  // A managed wallpaper has already cleared the shell. Resolve the same
  // native surface token its static cover uses, without lifting its sheet.
  if (surface.wallpaper) return "rgb(from var(--codex-base-surface, var(--color-surface, Canvas)) r g b / 1)";
  const backing = surface.backings[0];
  for (const [node, pseudo] of [[backing], [surface.main[0]], [backing, "::before"]]) {
    if (!node) continue;
    const color = getComputedStyle(node, pseudo).backgroundColor;
    if (/^(?:rgb|oklab|oklch|lab|lch|color)\([^/]+\)$/.test(color)) return color;
  }
  return null;
}

function install(key, token, selectors, reveal, findSurface, resolveColor) {
  if (key in document) return false;
  let active = true;
  const html = document.documentElement;
  const base = findSurface(selectors);
  if (!base) return false;
  const { wallpaper } = base;
  const owner = wallpaper?.installToken;
  const streamUrl = wallpaper?.config.streamUrl;
  const sameInstall = () => wallpaper?.installToken === owner && wallpaper?.config?.streamUrl === streamUrl;
  const current = () => {
    if (!active || html !== document.documentElement) return false;
    const node = findSurface(selectors);
    return node && node.wallpaper === wallpaper && sameInstall() && node;
  };
  const sheet = new CSSStyleSheet();
  for (const rule of selectors.rules) sheet.insertRule(rule, sheet.cssRules.length);
  const tintIndex = sheet.cssRules.length;
  // At 75% keep the measured 25% backing and the original frame gradient.
  // Below that point dim the entire shell behind the gradient. Transmittance
  // through both layers is 0.75 * (percent / 75). Above it only the content
  // backing changes, leaving the title bar and sidebar readable.
  let originalColor, tintPending = false;
  const backingOpacity = (percent) => wallpaper ? 0 : 100 - Math.max(percent, 75);
  const rootOpacity = (percent) => wallpaper ? 100 - percent : Math.max(0, 100 - percent * 100 / 75);
  function setTint(index, selector, color, opacity) {
    const tint = `color-mix(in oklab, ${color} ${opacity}%, transparent)`;
    if (!CSS.supports("background-color", tint)) return false;
    const rule = sheet.cssRules[index];
    if (rule) rule.style.setProperty("background-color", tint, "important");
    else sheet.insertRule(`${selector} { background-color: ${tint} !important; }`, index);
    return true;
  }
  function paint(color, percent) {
    if (originalColor !== color || backingOpacity(reveal) !== backingOpacity(percent)) {
      if (!setTint(tintIndex, `${selectors.scope} ${selectors.backing}`, color, backingOpacity(percent))) return false;
    }
    if (rootOpacity(percent) > 0) {
      if (!setTint(tintIndex + 1, selectors.scope, color, rootOpacity(percent))) return false;
    } else if (sheet.cssRules[tintIndex + 1]) {
      sheet.deleteRule(tintIndex + 1);
    }
    originalColor = color;
    reveal = percent;
    return true;
  }
  function refreshTint(surface) {
    // A synchronous CSSOM read with our sheet disabled sees the current host
    // theme. Slider events reuse this color without toggling the sheet.
    if (!active || sheet.disabled) return false;
    sheet.disabled = true;
    const color = resolveColor(surface);
    if (!active) return false;
    sheet.disabled = false;
    if (!color || (originalColor !== color && !paint(color, reveal))) return false;
    tintPending = false;
    return true;
  }
  if (!refreshTint(base)) return false;
  const concealed = '[hidden], [inert], [aria-hidden="true"], [data-app-shell-tab-panel-controller][data-state="inactive"]';
  const visible = node => node.checkVisibility({ visibilityProperty: true }) && !node.closest(concealed);
  let art = null, panel = null;
  function preview(nextArt, nextPanel) {
    if (nextArt === undefined && nextPanel === undefined) return true;
    const valid = value => value === null || (Number.isInteger(value) && value >= 0 && value <= 100);
    if (!wallpaper || !valid(nextArt) || !valid(nextPanel)) return false;
    // Keep the renderer's own playback policy (including stopping at 0%).
    // Clearing a preview reveals the latest committed value, not a snapshot.
    if (nextArt !== art) {
      art = nextArt;
      const value = art === null ? null : art / 100;
      if (wallpaper.previewWallpaperReveal(value) !== value) return false;
    }
    if (nextPanel !== panel) {
      panel = nextPanel;
      const value = panel === null ? null : panel / 100;
      if (wallpaper.previewPanelTransparency(value) !== value) return false;
    }
    return true;
  }

  function applied(surface, checkPanels = true) {
    const alpha = (color) => {
      if (!color.startsWith("rgba(") && !color.includes("/")) return 1;
      return Number(color.match(/(?:,|\/)\s*([\d.]+)\)$/)?.[1]);
    };
    const matches = (element, expected) =>
      Math.abs(alpha(getComputedStyle(element).backgroundColor) - expected / 100) < 0.004;
    if (!surface.main.every(node => matches(node, 0)) ||
        !surface.backings.every(node => matches(node, backingOpacity(reveal))) ||
        !matches(html, rootOpacity(reveal))) return false;
    if (wallpaper) {
      const animated = ["aurora", "starfield"].includes(html.getAttribute("data-dream-animation"));
      const layer = surface.media ? getComputedStyle(surface.media) :
        getComputedStyle(document.body, animated ? "::after" : "::before");
      const expected = art === null ? Number(html.style.getPropertyValue("--dream-wallpaper-reveal")) : art / 100;
      if (!(expected >= 0 && expected <= 1 && Math.abs(Number(layer.opacity) - expected) < 0.004) ||
          layer.position !== "fixed" || layer.pointerEvents !== "none") return false;
      if (checkPanels) {
        const body = getComputedStyle(document.body);
        if (alpha(body.backgroundColor) !== 0 || body.backgroundImage !== "none" ||
            (!surface.media && (layer.content === "none" || alpha(layer.backgroundColor) !== 0 ||
              layer.backgroundImage !== `url("${wallpaper.artUrl}")`))) return false;
      }
    }
    // Inspect secondary painters on adoption, theme changes and periodic
    // renewals. A slider tick only changes the two tint rules.
    if (!checkPanels) return true;
    const exposed = (element, pseudo = null) => {
      const style = getComputedStyle(element, pseudo);
      return (pseudo && style.content === "none") ||
        (alpha(style.backgroundColor) < 1 && style.backgroundImage === "none");
    };
    if (!surface.backings.every(node => exposed(node, "::before"))) return false;
    for (const layer of document.querySelectorAll(selectors.composerLayers)) {
      if (!visible(layer) || exposed(layer)) continue;
      // The panel slider can explicitly request a solid input card. This
      // exception never applies to the footer, its fade or the inner editor.
      if (!wallpaper || !layer.matches(selectors.composer) ||
          Number(getComputedStyle(html).getPropertyValue("--ds-card-alpha")) !== 1 ||
          getComputedStyle(layer).backgroundImage !== "none") return false;
    }
    for (const bar of document.querySelectorAll(selectors.footer)) {
      if (visible(bar) && (!exposed(bar) || !exposed(bar, "::before") || !exposed(bar, "::after"))) return false;
    }
    return true;
  }

  // A side conversation can have an active root but share the main backing.
  // Track identities only, never route strings, titles or conversation IDs.
  const activePage = '[data-app-shell-active-page="true"]';
  const inactivePage = '[data-app-shell-active-page="false"]';
  // Side chats may share *both* the page and its backing. A tab alone
  // (preview, files, etc.) is not a conversation. The input itself may be
  // detached during generation, so remember the verified scroll host.
  const hosts = new WeakMap();
  const panelMarkers = '[data-app-shell-tabs], [data-app-shell-tab-panel-controller], [data-app-shell-pane-content-viewport]';
  const panelAttributes = ["style", "class", "hidden", "inert", "aria-hidden", "data-state", "data-app-shell-tab-panel-controller"];
  function chatPane(pane) {
    if (!visible(pane)) return false;
    const host = pane.querySelector(':scope [data-request-input-activity-root] .thread-scroll-container[data-app-action-timeline-scroll]');
    if (!host || !visible(host)) return false;
    if (hosts.get(pane)?.deref() === host) return true;
    if (!host.querySelector(':scope > [data-thread-scroll-footer], :scope > div > [data-thread-scroll-footer]')) return false;
    hosts.set(pane, new WeakRef(host));
    return true;
  }
  function members(surface, panes = document.querySelectorAll(selectors.pane)) {
    // In a shared local frame the active root can live inside the main
    // surface, next to the backing. Its outer page may use display:contents.
    const roots = [...document.querySelectorAll(selectors.active)];
    const live = roots.filter(visible);
    const nodes = new Set(surface.backings);
    for (const root of roots) {
      if (live.some(child => root.contains(child)) ||
          surface.backings.some(node => node.closest(activePage) === root)) nodes.add(root);
    }
    for (const pane of panes) {
      if (chatPane(pane)) nodes.add(pane);
    }
    return nodes;
  }
  const anchored = (surface, nodes) => surface.backings.some(node => nodes.has(node.closest(activePage))) ||
    surface.main.some(main => [...nodes].some(node => node.matches(activePage) && main.contains(node)));
  const remember = nodes => [...nodes].map(node => new WeakRef(node));
  // The first prompt replaces the home composer with a timeline *inside*
  // the same mounted shell. Neither the backing nor the page count changes.
  // Ignore an incomplete mount and changes inside an existing transcript.
  function mainView() {
    const inMain = node => visible(node) && !node.closest("aside");
    const home = [...document.querySelectorAll(selectors.homeInput)].some(inMain);
    const thread = [...document.querySelectorAll(selectors.mainTimeline)].some(inMain);
    return home === thread ? null : home ? "home" : "thread";
  }
  let view = mainView();
  let viewOwner = base.main.length === 1 ? new WeakRef(base.main[0]) : null;
  let stagedView = null;
  const initial = members(base);
  const seen = new WeakSet(initial);
  let previous = remember(initial);
  const unchanged = nodes => nodes.size === previous.length && previous.every(ref => nodes.has(ref.deref()));
  // The Store client reset a second time 1,468 ms after navigating away
  // from a side chat. Bound the one follow-up from activation, not receipt.
  const mountWindowMs = 2500;
  let newMount = false, resetUntil = -1;
  let changedAt = null, activationTime = 0, wake, pendingChallenge;
  let activationCount = 0, navigation = null;
  function watchPage(confirmedAt) {
    if (!active) return false;
    navigation = null;
    // The native owner has just written or confirmed Acrylic. Discard any
    // change that predates that confirmation. One pending wake-up at most.
    pendingChallenge?.();
    wake?.resolve(false);
    if (stagedView && stagedView.time <= confirmedAt) stagedView = null;
    // The renderer's main thread can spend the entire next page switch
    // processing a click before it runs this command. Preserve an activation
    // observed *after* the native confirmation, even if this call was queued.
    if (changedAt !== null && activationTime > confirmedAt) {
      wake = null;
      return true;
    }
    changedAt = null;
    wake = Promise.withResolvers();
    return wake.promise;
  }
  // General hints only request an early read. A separate, single-use nav
  // preflight is tied to this watch and a verified gesture on a painted
  // thread. Neither signal proves a new page or spends a mount reset.
  let lastHint = -Infinity, clickHintAt = -Infinity;
  function hint(click = false, preflight = null) {
    const now = performance.now();
    if (!wake || now - lastHint < 150 || document[key] !== state ||
        html !== document.documentElement || !document.adoptedStyleSheets.includes(sheet) ||
        sheet.disabled || document.hidden || !document.hasFocus()) return;
    lastHint = now;
    clickHintAt = click ? now : -Infinity;
    navigation = preflight || null;
    wake.resolve(navigation ? "nav " + navigation.time : "hint");
    wake = null;
  }
  const chatRow = "#root aside.app-shell-left-panel [data-sidebar-archive-chatgpt-id]";
  const selectedChat = '[aria-current]:not([aria-current="false"]), [aria-selected="true"], [data-active="true"], [data-app-action-sidebar-thread-active="true"]';
  const selectedRows = () => [...document.querySelectorAll(chatRow + ":is(" + selectedChat + ")")].filter(visible);
  function singleThreadRoot() {
    if (document.hidden || !document.hasFocus() || !viewOwner) return null;
    const roots = document.querySelectorAll(selectors.active);
    return roots.length === 1 && ![...document.querySelectorAll(selectors.pane)].some(visible) ? roots[0] : null;
  }
  function targetChat(event) {
    if (!wake || event.isTrusted !== true || event.defaultPrevented || event.button !== 0 ||
        event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
    const target = event.target;
    const row = target?.closest?.(chatRow);
    if (!row?.isConnected || row.closest(concealed) || row.closest(inactivePage) ||
        row.matches('[disabled], [aria-disabled="true"], ' + selectedChat)) return;
    const control = 'button, a, input, textarea, select, [role="button"], [role="menuitem"], [contenteditable="true"]';
    const action = target.closest(control);
    if ((action && action !== row) || !row.checkVisibility({ visibilityProperty: true, opacityProperty: true })) return;
    const hit = document.elementFromPoint(event.clientX, event.clientY);
    if (!row.contains(hit)) return;
    const overlay = hit.closest(control);
    if (overlay && overlay !== row) return;
    return row;
  }
  let press;
  function cancelPress() { press = null; }
  function sidebarPress(event) {
    cancelPress();
    if (!wake || !event.isPrimary || event.pointerType !== "mouse" || event.buttons !== 1 ||
        !Number.isInteger(event.pointerId) || event.pointerId < 0 || document.hidden || !document.hasFocus()) return;
    const row = targetChat(event);
    if (row) press = { row: new WeakRef(row), watch: wake, id: event.pointerId, at: performance.now() };
  }
  function preflightChat(row, down, event, time) {
    if (!down || down.watch !== wake || down.row.deref() !== row || event.pointerId !== down.id ||
        event.pointerType !== "mouse" || event.detail !== 1 || performance.now() - down.at > 1200 ||
        changedAt !== null || pendingChallenge) return null;
    // A timeline hidden at mount can become visible without a marker mutation.
    // Resolve an unknown view with the live thread and owner check below.
    if (view !== null && view !== "thread") return null;
    const root = singleThreadRoot();
    if (!root) return null;
    const selected = selectedRows();
    if (selected.length !== 1 || selected[0] === row || selected[0].closest("aside") !== row.closest("aside") ||
        !verifiedPages("thread", viewOwner)) return null;
    // Only node identity travels across the switch. Never inspect row IDs or labels.
    return { time, at: performance.now(), generation: activationCount,
      from: new WeakRef(selected[0]), to: down.row, root: new WeakRef(root) };
  }
  function sidebarClick(event) {
    const down = press;
    cancelPress();
    if (!(event.detail > 0)) return;
    const row = targetChat(event);
    if (!row) return;
    hint(true, preflightChat(row, down, event, Date.now()));
  }
  function surfaceMessage(event) {
    if (wake && event.isTrusted === true && event.source === window && event.origin !== "null" &&
        event.origin === location.origin && event.data?.type === "electron-window-opaque-surface-changed") hint();
  }
  // Creation and removal may arrive as whole subtrees without an attribute
  // mutation. Ordinary streaming updates must not recheck styles or wake DWM.
  const marker = `[data-app-shell-active-page], [data-app-shell-surface-backing], ${panelMarkers},
    [data-home-feed-composer], [data-request-input-activity-root], .thread-scroll-container[data-app-action-timeline-scroll]`;
  const viewMarker = '[data-home-feed-composer], .thread-scroll-container[data-app-action-timeline-scroll]';
  function startsView(record) {
    if (record.type !== "childList" ||
        record.target?.closest("aside, .thread-scroll-container, [contenteditable], [data-composer-body]")) return false;
    return [...record.addedNodes, ...record.removedNodes].some(node =>
      node.nodeType === 1 && (node.matches(viewMarker) || node.querySelector(viewMarker)));
  }
  function touchesPage(record) {
    if (record.type === "attributes") return true;
    // Never traverse additions to a transcript or composer. When the scroll
    // container itself changes only the mounting of its footer is relevant.
    const target = record.target;
    const inside = target?.closest('.thread-scroll-container, [contenteditable], [data-composer-body]');
    if (inside) {
      if (inside !== target && inside !== target.parentElement) return false;
      if (!inside.matches(".thread-scroll-container")) return false;
      const pane = inside.closest("[data-app-shell-pane-content-viewport]");
      if (!pane || hosts.get(pane)?.deref() === inside) return false;
      const footer = node => node.matches("[data-thread-scroll-footer]");
      return [...record.addedNodes].some(node => node.nodeType === 1 &&
        (footer(node) || (inside === target && [...node.children].some(footer))));
    }
    return [...record.addedNodes, ...record.removedNodes].some(node =>
      node.nodeType === 1 && (node.matches(marker) || node.querySelector(marker)));
  }
  function observePanes(panes = document.querySelectorAll(selectors.pane)) {
    // Observe display changes on pane controls only. Attribute watches on
    // every class/style in the transcript would run on each streamed token.
    for (const pane of panes) {
      for (let node = pane; node && !node.matches("aside"); node = node.parentElement) {
        if (node.matches(panelMarkers)) pages.observe(node, { attributes: true, attributeFilter: panelAttributes });
      }
    }
  }
  const pages = new MutationObserver(records => {
    if (!active || !records.some(touchesPage)) return;
    const panes = document.querySelectorAll(selectors.pane);
    observePanes(panes);
    const surface = current();
    if (!surface) {
      resetUntil = -1;
      changedAt = null;
      stagedView = null;
      return;
    }
    const nodes = members(surface, panes);
    const currentView = mainView();
    const sameNodes = unchanged(nodes);
    const switched = !!(currentView && view && currentView !== view);
    if (sameNodes) {
      if (!view) {
        if (currentView) {
          view = currentView;
          viewOwner = surface.main.length === 1 ? new WeakRef(surface.main[0]) : null;
        }
        return;
      }
      // Do not let an unrelated tab attribute wake a stale home transition
      // or convert a newly replaced main element into a same-shell change.
      if (surface.main.length !== 1 || surface.main[0] !== viewOwner?.deref()) {
        stagedView = null;
        return;
      }
      if (!records.some(startsView)) return;
      if (!switched) {
        // The timeline may still be hidden or the home input mounted later.
        // A candidate alone never wakes the owner or permits a material write.
        stagedView = { at: performance.now(), time: Date.now() };
        return;
      }
    }
    stagedView = null;
    view = currentView;
    viewOwner = surface.main.length === 1 ? new WeakRef(surface.main[0]) : null;
    resetUntil = -1;
    changedAt = null;
    // A disappearing root must have been hidden or removed. An unrelated
    // change in selector matching is not evidence of a page transition.
    const valid = previous.every(ref => {
      const old = ref.deref();
      return !old?.isConnected || nodes.has(old) || old.closest(inactivePage) || !visible(old);
    });
    previous = remember(nodes);
    if (!valid || !anchored(surface, nodes)) return;
    tintPending = true;
    newMount = (sameNodes && switched) || [...nodes].some(node => !seen.has(node));
    for (const node of nodes) seen.add(node);
    changedAt = performance.now();
    ++activationCount;
    activationTime = Date.now();
    wake?.resolve(true);
    wake = null;
    // Only a challenge already received from the owner may use these reads,
    // synchronously, before returning control to the app. Never cache them.
    pendingChallenge?.({ surface, nodes, currentView });
  });
  function verifiedPages(expected = view, owner = null, activation = null) {
    const surface = activation ? activation.surface : current();
    if (!surface) return false;
    if (owner && (surface.main.length !== 1 || surface.main[0] !== owner.deref())) return false;
    const nodes = activation ? activation.nodes : members(surface);
    // Re-read every visible layer with the sheet in place. Lifting it to
    // sample the original host color on each switch invalidates styles
    // across the entire conversation twice.
    return (!expected || (activation ? activation.currentView : mainView()) === expected) &&
      unchanged(nodes) && anchored(surface, nodes) && document[key] === state &&
      document.adoptedStyleSheets.includes(sheet) && !sheet.disabled && applied(surface);
  }
  function takePageChange() {
    navigation = null;
    // Only a native reset challenge can complete a staged transition. Do
    // not watch arbitrary visibility changes or poll while a reply streams.
    if (stagedView && performance.now() - stagedView.at <= 7000) {
      const next = mainView();
      if (view && next && next !== view && viewOwner && verifiedPages(next, viewOwner) &&
          performance.now() - stagedView.at <= 7000) {
        view = next;
        tintPending = true;
        changedAt = null;
        resetUntil = stagedView.at + mountWindowMs;
        stagedView = null;
        return true;
      }
    }
    return takeObservedPage();
  }
  function matchesNavigation() {
    if (!navigation || activationCount <= navigation.generation || performance.now() - navigation.at > 3500) return false;
    const root = singleThreadRoot();
    if (!root || root === navigation.root.deref()) return false;
    const from = navigation.from.deref(), to = navigation.to.deref();
    if (!from?.isConnected || !to?.isConnected || from.matches(selectedChat) || !to.matches(selectedChat) ||
        from.closest("aside") !== to.closest("aside")) return false;
    const selected = selectedRows();
    return selected.length === 1 && selected[0] === to;
  }
  function takeObservedPage(activation, confirmNav = false) {
    // Spend the proof only after all visible layers are ready. A failed
    // check may be retried within the native owner's bounded challenge.
    if (changedAt === null || performance.now() - changedAt > 7000 || (confirmNav && !matchesNavigation()) ||
        !verifiedPages(confirmNav ? "thread" : view, confirmNav ? viewOwner : null, activation) ||
        performance.now() - changedAt > 7000) return false;
    if (confirmNav) {
      // The timeline may have become visible only during a retry.
      view = "thread";
      stagedView = null;
    }
    navigation = null;
    // First mounts can produce a second reset. Never delay the first repair
    // or extend the second opportunity on subsequent confirmations.
    resetUntil = newMount ? changedAt + mountWindowMs : -1;
    changedAt = null;
    return true;
  }
  function takeMountReset() {
    if (performance.now() > resetUntil || !verifiedPages() || performance.now() > resetUntil) return false;
    resetUntil = -1;
    return true;
  }
  function takeSettle(deferMount = false) {
    // A new page wins over the prior mount. Check both possibilities in one
    // renderer turn so an intervening navigation cannot split this decision.
    if (takePageChange()) return "moved";
    return !deferMount && takeMountReset() ? "settled" : "same";
  }
  function firstChallenge(settle, confirmNav = false) {
    if (!active || pendingChallenge) return;
    // Geometry can supersede a still-armed watch. Do not leave a second
    // delivery channel live while waiting for a verified activation.
    wake?.resolve(false);
    wake = null;
    // During the owner's 350 ms click probe the prior mount may still be
    // eligible, but consuming it just before the next page activates loses
    // that activation at readback. Defer only the first mount check.
    const deferMount = performance.now() - clickHintAt <= 350;
    clickHintAt = -Infinity;
    const result = confirmNav ? takeObservedPage(null, true) : settle ? takeSettle(deferMount) : takePageChange();
    if (result !== (settle ? "same" : false) || document.hidden || !document.hasFocus()) return result;
    // DWM can reset just before the app commits the new page. Wait inside
    // this one CDP request instead of sleeping across the activation in Node.
    // The timer can only return a negative result. Hints never enter here.
    const budget = 96;
    const until = performance.now() + budget;
    return new Promise(resolve => {
      const finish = value => {
        if (pendingChallenge !== notify) return;
        pendingChallenge = null;
        clearTimeout(timer);
        resolve(value);
      };
      const notify = activation => {
        if (!activation || performance.now() >= until) return finish(result);
        try {
          if (takeObservedPage(activation, confirmNav)) finish(settle ? "moved" : true);
        } catch { finish(); }
      };
      const timer = setTimeout(() => finish(result), budget);
      pendingChallenge = notify;
    });
  }

  let expiry;
  const ended = Promise.withResolvers();
  const observer = new MutationObserver(() => {
    if (!active) return;
    try {
      const node = current();
      if (!node || !refreshTint(node) || !applied(node)) release();
    } catch { release(); }
  });
  function release() {
    // Revoke the lease before any fallible CSSOM operation. If removal is
    // denied, the token remains valid only for retrying cleanup.
    active = false;
    navigation = null;
    changedAt = stagedView = null;
    resetUntil = -1;
    try {
      // Even if the list was made read-only after adoption, stop painting.
      sheet.disabled = true;
      if (wallpaper && wallpaper === window.__CODEX_DREAM_SKIN_STATE__ && sameInstall()) {
        preview(null, null);
      }
      if (document.adoptedStyleSheets.includes(sheet)) {
        document.adoptedStyleSheets = document.adoptedStyleSheets.filter((other) => other !== sheet);
        if (document.adoptedStyleSheets.includes(sheet)) return false;
      }
      if (document[key] === state) delete document[key];
      return true;
    } catch {
      return false;
    } finally {
      observer.disconnect();
      pages.disconnect();
      window.removeEventListener("pagehide", release);
      window.removeEventListener("pointerdown", sidebarPress, true);
      window.removeEventListener("pointercancel", cancelPress, true);
      window.removeEventListener("blur", cancelPress);
      cancelPress();
      window.removeEventListener("click", sidebarClick, true);
      window.removeEventListener("message", surfaceMessage, true);
      clearTimeout(expiry);
      pendingChallenge?.();
      wake?.resolve(false);
      wake = null;
      ended.resolve(false);
    }
  }
  function renew(requested, nextArt, nextPanel) {
    if (!active) return false;
    try {
      const percent = requested === undefined ? reveal : requested;
      const node = current();
      // A new page can change the host color without an html theme mutation.
      // Coalesce these samples into the next normal lease renewal, never a drag.
      if (document[key] === state && document.adoptedStyleSheets.includes(sheet) && !sheet.disabled && node &&
          Number.isInteger(percent) && percent >= 0 && percent <= 100 &&
          (requested !== undefined || !tintPending || refreshTint(node)) &&
          preview(nextArt, nextPanel) &&
          (percent === reveal || paint(originalColor, percent)) && applied(node, requested === undefined)) {
        // A killed worker cannot run finally. Expire the CSS without reapplying
        // it, even when the renderer survives the lost connection.
        clearTimeout(expiry);
        expiry = setTimeout(release, 45_000);
        return true;
      }
    } catch { /* A detached sheet or failed CSSOM update also ends the lease. */ }
    release();
    return false;
  }
  const state = Object.freeze({ token, release, renew, watchPage, firstChallenge, takePageChange,
    confirmNavigation: () => takeObservedPage(null, true), takeMountReset, takeSettle, ended: ended.promise });
  try {
    Object.defineProperty(document, key, { value: state, configurable: true });
    window.addEventListener("pagehide", release);
    window.addEventListener("pointerdown", sidebarPress, true);
    window.addEventListener("pointercancel", cancelPress, true);
    window.addEventListener("blur", cancelPress);
    window.addEventListener("click", sidebarClick, true);
    window.addEventListener("message", surfaceMessage, true);
    observer.observe(html, { attributes: true,
      attributeFilter: ["data-dream-skin", "data-dream-ui", "data-codex-os", "class", "data-theme", "data-color-theme"] });
    pages.observe(html, { attributes: true, childList: true, subtree: true, attributeFilter: ["data-app-shell-active-page"] });
    observePanes();
    document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
    return renew();
  } catch {
    release();
    return false;
  }
}

function checkedPercent(percent) {
  if (!Number.isInteger(percent) || percent < 0 || percent > 100) throw new RangeError("Invalid transparency");
  return percent;
}

// The watcher's load fallback can replace an early scene installation with
// the same revision 250 ms after load. Do not bind a lease to the first
// installToken. Keep the entire identity comparison in this document.
async function stableScene(eligible) {
  if (document.readyState !== "complete" || !eligible()) return false;
  const state = window.__CODEX_DREAM_SKIN_STATE__;
  const { installToken, revision, config: { streamUrl } } = state;
  await new Promise(resolve => setTimeout(resolve, 450));
  return state === window.__CODEX_DREAM_SKIN_STATE__ && state.installToken === installToken &&
    state.revision === revision && state.config?.streamUrl === streamUrl && eligible();
}

export function glassExpressions(transparency = 75, mix = undefined) {
  let scenePort;
  if (typeof mix === "string" && /^scene:[1-9]\d{3,4}$/.test(mix)) {
    scenePort = Number(mix.slice(6));
    if (scenePort < 1024 || scenePort > 65535) throw new RangeError("Invalid scene port");
    mix = "video";
  }
  if (mix !== undefined && mix !== "image" && mix !== "video") throw new RangeError("Invalid wallpaper");
  const root = mix ? mixScope : scope;
  const options = { ...checks, mix, scenePort, scope: root, rules: appearanceRules(root, mix) };
  const key = 'Symbol.for("gpt-prism.native-glass.v1")';
  const id = JSON.stringify(randomUUID());
  const invoke = (operation) => `(() => { const s = document[${key}];
    return s?.token === ${id} && s.${operation}; })()`;
  const preflight = `!(${key} in document) && !!(${shellColor})((${surface})(${JSON.stringify({ ...surfaces, mix, scenePort })}))`;
  return {
    preflight,
    startup: scenePort ? `(${stableScene})(() => ${preflight})` : preflight,
    install: `(${install})(${key}, ${id}, ${JSON.stringify(options)}, ${checkedPercent(transparency)}, ${surface}, ${shellColor})`,
    // The monotonic timeout stays in the renderer. Use the common local wall
    // clock only for ordering the owner's confirmation and DOM activation.
    watch(confirmedAt) {
      if (!Number.isSafeInteger(confirmedAt) || confirmedAt <= 0) throw new RangeError("Invalid readback time");
      return invoke(`watchPage(${confirmedAt})`);
    },
    page: invoke("takePageChange()"),
    mountReset: invoke("takeMountReset()"),
    settle: invoke("takeSettle()"),
    firstPage: invoke("firstChallenge(false)"),
    firstNav: invoke("firstChallenge(false,true)"),
    confirmNav: invoke("confirmNavigation()"),
    firstSettle: invoke("firstChallenge(true)"),
    renew: invoke("renew()"),
    reveal(percent, art, panel) {
      const value = checkedPercent(percent);
      if (art === undefined && panel === undefined) return invoke(`renew(${value})`);
      if (!mix) throw new RangeError("No wallpaper");
      const optional = n => n === null ? null : checkedPercent(n);
      return invoke(`renew(${value},${optional(art)},${optional(panel)})`);
    },
    ended: invoke("ended"),
    restore: invoke("release()"),
  };
}

function binding(line) {
  const value = JSON.parse(line);
  if (!value || !["browser,page,port", "browser,page,port,transparency", "browser,mix,page,port",
      "browser,mix,page,port,transparency"].includes(Object.keys(value).sort().join(",")) ||
      !Number.isInteger(value.port) || value.port < 1024 || value.port > 65535 ||
      ![value.browser, value.page].every((id) => typeof id === "string" &&
        /^[A-Za-z0-9_-][A-Za-z0-9._-]{0,199}$/.test(id))) throw new Error();
  return value;
}

async function verifyBrowser({ port, browser }) {
  const response = await fetch(`http://127.0.0.1:${port}/json/version`, {
    redirect: "error", signal: AbortSignal.timeout(3000),
  });
  if (!response.ok) throw new Error();
  const bytes = [];
  let size = 0;
  for await (const chunk of response.body) {
    if ((size += chunk.byteLength) > 16384) throw new Error();
    bytes.push(chunk);
  }
  const version = JSON.parse(Buffer.concat(bytes).toString("utf8"));
  if (browserIdFromVersion(version, port) !== browser ||
      version.webSocketDebuggerUrl !== `ws://127.0.0.1:${port}/devtools/browser/${browser}`) throw new Error();
}

// Each request accepts only its own fixed result type. Avoid Runtime.enable,
// which would also forward unrelated console messages.
async function openPage(target, lost, script) {
  await verifyBrowser(target);
  const { port, page } = target;
  const webSocketDebuggerUrl = `ws://127.0.0.1:${port}/devtools/page/${page}`;
  const socket = new WebSocket(validatedDebuggerUrl({ webSocketDebuggerUrl }, port));
  const pending = new Map();
  let id = 0;
  const fail = () => {
    for (const resolve of pending.values()) resolve();
    lost();
  };
  socket.addEventListener("close", fail);
  socket.addEventListener("error", fail);
  socket.addEventListener("message", ({ data }) => {
    try {
      if (typeof data !== "string" || data.length > 16384) throw new Error();
      const reply = JSON.parse(data);
      const finish = pending.get(reply.id);
      if (!finish) throw new Error();
      const value = reply.result?.result;
      // Only an explicit false is a negative preflight. Transport and
      // evaluation failures are unknown, even if they carry a false value.
      finish(!reply.error && !reply.result?.exceptionDetails ? value : undefined);
    } catch { fail(); }
  });
  try {
    await once(socket, "open", { signal: AbortSignal.timeout(3000) });
    await verifyBrowser(target);
  } catch (error) {
    socket.close();
    throw error;
  }
  function send(expression, timeout, accepts) {
    if (socket.readyState !== WebSocket.OPEN) return Promise.resolve();
    return new Promise((resolve) => {
      const request = ++id;
      const finish = (value) => {
        clearTimeout(timer);
        pending.delete(request);
        resolve(accepts(value) ? value.value : undefined);
      };
      const timer = timeout === null ? null : setTimeout(finish, timeout);
      pending.set(request, finish);
      try {
        socket.send(JSON.stringify({ id: request, method: "Runtime.evaluate",
          params: { expression, returnByValue: true, awaitPromise: true, userGesture: false } }));
      } catch { finish(); }
    });
  }
  const boolean = value => value?.type === "boolean" && typeof value.value === "boolean";
  const wake = value => boolean(value) || (value?.type === "string" &&
    (value.value === "hint" || isNavigation(value.value)));
  const settle = value => value?.type === "string" && ["moved", "settled", "same"].includes(value.value);
  return {
    close: () => socket.close(),
    watch: confirmedAt => send(script.watch(confirmedAt), null, wake),
    evaluate(expression, waitForEvent = false, timeout = 4000) {
      return send(expression, waitForEvent ? null : timeout,
        expression === script.firstSettle || expression === script.settle ? settle : boolean);
    },
  };
}

// The Store shell can paint after its window appears. Recheck only the
// bound page. No stylesheet, observer or other page state exists yet.
async function waitForSurface(page, probe, cancelled, mix) {
  const timeout = mix ? 10000 : 5000;
  const deadline = performance.now() + timeout;
  for (let attempt = 0; attempt <= timeout / 500; attempt++) {
    const left = deadline - performance.now();
    if (left <= 0) return;
    const ready = await Promise.race([page.evaluate(probe, false, Math.min(left, 4000)), cancelled]);
    if (ready !== false || deadline - performance.now() <= 500) return ready;
    if (await Promise.race([delay(500), cancelled])) return;
  }
}

function isNavigation(value) {
  return typeof value === "string" && value.length === 17 && /^nav [1-9][0-9]{12}$/.test(value);
}

export async function runGlass(input, emit, checkSurface = false) {
  const first = Promise.withResolvers();
  const end = Promise.withResolvers();
  let script, page, renew, mix, attempted = false, installed = false;
  let buffer = "";
  let received = false, stopped;
  let queued, updating = false;
  const close = (reason) => {
    stopped ??= reason;
    first.resolve(null);
    end.resolve(reason);
  };
  // A busy renderer is allowed one outstanding update and one latest value.
  // Updating the tint also renews the lease, so ordinary renewals can share
  // this writer. Never queue another write after stop, EOF or target loss.
  const update = async () => {
    if (updating || stopped) return;
    updating = true;
    try {
      do {
        const request = queued;
        queued = undefined;
        const expression = request === undefined ? script.renew : script.reveal(...request);
        if (!await page.evaluate(expression)) return close("lost");
      } while (!stopped && queued !== undefined);
    } catch { close("lost"); }
    finally { updating = false; }
  };
  const invalid = () => close(installed ? "lost" : "failed");
  // An internal one-shot challenge from the native owner, never a manager
  // command. A window notification can precede the DOM activation slightly.
  let checkingPage = false, watch, canConfirmNav = false;
  const armPage = async (confirmedAt) => {
    canConfirmNav = false;
    const current = watch = {};
    const changed = await page.watch(confirmedAt);
    if (stopped || watch !== current) return;
    watch = null;
    if (changed === "hint") return emit("hint");
    if (isNavigation(changed)) {
      const timestamp = Number(changed.slice(4));
      const age = Date.now() - timestamp;
      // A delayed renderer may still need the existing read-only probe.
      // Never grant it a new fast interval based on the delivery time.
      canConfirmNav = timestamp > confirmedAt && age >= -1 && age <= 1200;
      return emit(canConfirmNav ? changed : "hint");
    }
    if (changed !== true) return close("lost");
    // A wake-up is never authority to write a material. The native worker
    // must read a reset and ask this same renderer for live confirmation.
    emit("pulse");
  };
  const checkPage = async (allowMountReset, confirmNav) => {
    canConfirmNav = false;
    watch = null;
    checkingPage = true;
    try {
      const until = performance.now() + 900;
      let first = true;
      while (!stopped) {
        const expression = confirmNav ? (first ? script.firstNav : script.confirmNav) : allowMountReset
          ? (first ? script.firstSettle : script.settle)
          : (first ? script.firstPage : script.page);
        const changed = await page.evaluate(expression, false, 1000);
        if (stopped) return;
        if (changed === undefined) return close("lost");
        if (allowMountReset) {
          if (changed !== "same") return emit(changed);
          // A transient opaque layer can clear without another activation.
          // Retry the same unspent mount under its original renderer deadline.
        } else if (changed) return emit("moved");
        if (performance.now() >= until) return emit("same");
        if (first) first = false; // the first request already waited in the renderer
        else await Promise.race([delay(50), end.promise]);
      }
    } catch { close("lost"); }
    finally { checkingPage = false; }
  };
  const read = (chunk) => {
    for (let start = 0; !stopped && start < chunk.length;) {
      const newline = chunk.indexOf("\n", start);
      const until = newline === -1 ? chunk.length : newline;
      // Bound each record, even if many valid drag events share one chunk.
      if (buffer.length + until - start > (received ? 20 : 1024)) return invalid();
      buffer += chunk.slice(start, until);
      if (newline === -1) break;
      const line = buffer.replace(/\r$/, "");
      buffer = "";
      start = newline + 1;
      if (!received) {
        received = true;
        first.resolve(line.replace(/^\uFEFF/, ""));
        continue;
      }
      if (line === "stop") return close("restored");
      const arm = /^watch ([1-9][0-9]{12})$/.exec(line);
      if (arm) {
        const confirmedAt = Number(arm[1]);
        const age = Date.now() - confirmedAt;
        // Windows and V8 can round the same local instant to adjacent
        // milliseconds. Keep the actual readback as the lower bound in the
        // renderer, even when this pipe receives it one tick ahead.
        if (!installed || checkingPage || watch || age < -1 || age > 7000) return invalid();
        void armPage(confirmedAt);
        continue;
      }
      if (line === "page" || line === "settle" || line === "confirm-nav") {
        if (!installed || checkingPage || (line === "confirm-nav" && !canConfirmNav)) return invalid();
        void checkPage(line === "settle", line === "confirm-nav");
        continue;
      }
      const match = /^reveal (0|[1-9][0-9]?|100)(?: (-|0|[1-9][0-9]?|100) (-|0|[1-9][0-9]?|100))?$/.exec(line);
      if (!installed || !match || (!mix && match[2] !== undefined)) return invalid();
      queued = match[2] === undefined ? [Number(match[1])] :
        match.slice(1).map(value => value === "-" ? null : Number(value));
    }
    if (queued !== undefined) void update();
  };
  const eof = () => buffer.length ? invalid() : close("restored");
  input.setEncoding("utf8");
  input.on("data", read);
  input.once("end", eof);
  input.once("close", eof);
  input.once("error", invalid);
  let result = "failed";
  try {
    const target = binding(await first.promise);
    mix = target.mix;
    script = glassExpressions(target.transparency, mix);
    if (!stopped) page = await openPage(target, () => close("lost"), script);
    if (!stopped) {
      const ready = await waitForSurface(page, script.startup, end.promise, mix);
      if (!stopped && checkSurface && ready === true) {
        result = "eligible";
      } else if (!stopped && ready === true) {
        attempted = true;
        installed = await page.evaluate(script.install);
      } else if (!stopped && ready === false) result = "inactive";
    }
    if (stopped) {
      result = stopped;
    } else if (installed) {
      // A pending evaluation resolves on wallpaper takeover, pagehide or
      // context destruction. The slow lease renewal does not repaint.
      void page.evaluate(script.ended, true).then(() => close("lost"));
      renew = setInterval(update, 15_000);
      emit("ready");
      result = await end.promise;
    }
  } catch {
    result = installed ? "lost" : "failed";
  } finally {
    clearInterval(renew);
    input.off("data", read);
    input.pause();
    if (page) {
      if (attempted) {
        const removed = await page.evaluate(script.restore);
        if (installed && !removed) result = "lost";
      }
      page.close();
    }
  }
  emit(result);
}

if (path.resolve(process.argv[1] || "") === fileURLToPath(import.meta.url)) {
  process.stdout.on("error", () => process.stdin.destroy());
  await runGlass(process.stdin, (status) => console.log(status), process.argv[2] === "--check-surface");
  process.stdin.destroy();
}
