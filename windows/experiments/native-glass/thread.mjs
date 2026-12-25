// Read-only counterpart to the blank-page experiment. The outer harness must
// bind the Store window, process, listener, browser and target first.
import contract from "../../assets/selectors.json" with { type: "json" };

const selectors = Object.fromEntries(contract.selectors.map(({ key, selector }) => [key, selector]));
function readThread(targets) {
  const html = document.documentElement;
  if (window !== window.top || location.protocol !== "app:" || location.host !== "-" ||
      location.pathname !== "/index.html" || html.getAttribute("data-codex-os") !== "win32" ||
      [...new URLSearchParams(location.search).getAll("initialRoute"), location.hash.slice(1)]
        .some(route => /^\/?(?:avatar-overlay|log-?in|auth|sign-?in|onboarding)(?:[/?#]|$)/i.test(route)) ||
      html.hasAttribute("data-dream-skin") || window.__CODEX_DREAM_SKIN_STATE__ ||
      window.__CODEX_DREAM_SKIN_STYLE_SHEETS__?.size || document.hidden || !document.hasFocus() ||
      document.querySelector('#codex-dream-skin-media, #codex-dream-skin-style, #codex-dream-skin-chrome, input[type="password"], form[action*="login" i]')) return null;

  // A background route can remain mounted. Only use a visible, populated
  // transcript with its own live editor. Compact layouts can omit the rail.
  function visible(node) {
    if (!node?.checkVisibility({ visibilityProperty: true, opacityProperty: true })) return false;
    const rect = node.getBoundingClientRect();
    return rect.width > 0 && rect.height > 0 && rect.bottom > 0 && rect.top < innerHeight &&
      rect.right > 0 && rect.left < innerWidth;
  }
  const find = (root, selector) => Array.from(root.querySelectorAll(selector)).find(visible);
  const owner = find(document, targets.main);
  const thread = owner && find(owner, targets.thread);
  const composer = thread && find(thread, targets.composer);
  const input = composer && find(composer, '[contenteditable="true"], textarea:not([disabled]):not([readonly])');
  const message = thread && find(thread, targets.message);
  const backing = find(document, "[data-app-shell-workspace-row] [data-app-shell-surface-backing]");
  if (!backing || !input || !message) return null;
  const base = thread.querySelector("[data-thread-scroll-footer]")?.parentElement;
  const sample = (node, pseudo = null) => {
    if (!node) return null;
    const s = getComputedStyle(node, pseudo);
    const r = node.getBoundingClientRect();
    const result = { box: [r.x, r.y, r.width, r.height], image: s.backgroundImage !== "none" };
    for (const prop of ["color", "fontFamily", "fontSize", "fontWeight", "lineHeight",
      "letterSpacing", "caretColor", "backgroundColor"]) result[prop] = s[prop].slice(0, 256);
    return result;
  };
  return { ok: true, viewport: [innerWidth, innerHeight, devicePixelRatio], samples: {
    main: sample(owner), backing: sample(backing), plate: sample(backing, "::before"),
    thread: sample(thread), message: sample(message), paragraph: sample(find(thread, "p")),
    bubble: sample(find(thread, "div.bg-user-message")), composer: sample(composer), input: sample(input),
    before: sample(base, "::before"), after: sample(base, "::after"),
    sidebar: sample(find(document, targets.sidebar)), code: sample(find(thread, "pre code")),
    highlight: sample(find(thread, 'pre code :is(.token, [class*="hljs-"], span[style*="color"])')),
  } };
}

export function threadExpression() {
  const targets = { main: selectors["shell-main"], thread: selectors["thread-surface"],
    composer: selectors["composer-chrome"], message: selectors.message, sidebar: selectors["left-panel"] };
  return `(${readThread})(${JSON.stringify(targets)})`;
}
