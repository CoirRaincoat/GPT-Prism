import assert from "node:assert/strict";
import { test } from "node:test";
import vm from "node:vm";
import { threadExpression } from "./thread.mjs";

// Only supply structural markers, bounded computed styles and rectangles.
function measure(missing) {
  const window = {};
  window.top = window;
  const visible = {
    get innerText() { throw new Error("no content"); },
    get textContent() { throw new Error("no content"); },
    get value() { throw new Error("no input"); },
    getBoundingClientRect: () => ({ x: 10, y: 10, width: 100, height: 80, left: 10, right: 110, top: 10, bottom: 90 }),
    checkVisibility: () => true,
    querySelectorAll(selector) {
      if (selector.startsWith("aside.") || selector.includes("pre code") ||
          (missing && selector.includes(missing))) return [];
      return [{ checkVisibility: () => false }, visible];
    },
    querySelector: () => null,
  };
  const document = {
    querySelector: visible.querySelector,
    querySelectorAll: visible.querySelectorAll,
    documentElement: { getAttribute: () => "win32", hasAttribute: () => missing === "wallpaper" },
    hasFocus: () => missing !== "focus",
    hidden: missing === "hidden",
  };
  const style = { backgroundImage: "url(private)", color: "rgb(5, 6, 7)", fontSize: "15px", fontFamily: "Segoe UI",
    fontWeight: "400", lineHeight: "20px", letterSpacing: "normal", caretColor: "auto", backgroundColor: "transparent" };
  return vm.runInNewContext(threadExpression(), { document, window, URLSearchParams, innerWidth: 480,
    innerHeight: 600, devicePixelRatio: 2, location: new URL("app://-/index.html" + (missing === "login" ? "#/login" : "")),
    getComputedStyle: () => style });
}

test("real-thread measurement allows compact layout and returns only appearance data", () => {
  const report = measure();
  assert.equal(report.ok, true);
  assert.equal(report.samples.sidebar, null);
  assert.equal(report.samples.input.fontSize, "15px");
  assert.equal(report.samples.message.image, true);
  assert.doesNotMatch(JSON.stringify(report), /private|url\(/);
});

test("a blank page, hidden app or missing input cannot pass the conversation probe", () => {
  for (const reason of ["focus", "hidden", "wallpaper", "login", "data-message-author-role",
    "thread-scroll-container", "contenteditable", "ComposerLayoutRoot", "data-app-shell-surface-backing"]) {
    assert.equal(measure(reason), null, reason);
  }
});
