import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import fs from "node:fs/promises";
import http from "node:http";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const injectorPath = path.resolve(here, "../scripts/injector.mjs");
let versionRequests = 0;
let port = 0;
let pages = [];

const server = http.createServer((request, response) => {
  response.setHeader("content-type", "application/json");
  if (request.url === "/json/list") {
    response.end(JSON.stringify(pages));
    return;
  }
  if (request.url === "/json/version") {
    versionRequests += 1;
    response.end(JSON.stringify({
      webSocketDebuggerUrl: `ws://127.0.0.1:${port}/devtools/browser/test-browser`,
    }));
    return;
  }
  response.statusCode = 404;
  response.end("{}");
});

await new Promise((resolve, reject) => {
  server.once("error", reject);
  server.listen(0, "127.0.0.1", resolve);
});
port = server.address().port;

// Record the CLI's actual CDP calls before and after a synthetic page reload.
// The DOM and playback checks themselves run in injector-window-readiness.
class FixtureSocket extends EventTarget {
  calls = [];
  constructor() {
    super();
    queueMicrotask(() => this.dispatchEvent(new Event("open")));
  }
  close() {}
  send(message) {
    const { id, method, params } = JSON.parse(message);
    let result = {};
    if (method === "Page.reload") this.calls.push("reload");
    if (method === "Runtime.evaluate") {
      const expression = params.expression;
      let value = true;
      if (typeof expression !== "string") throw new Error("Missing CDP script");
      if (expression.includes("const PAYLOAD_REVISION =")) this.calls.push("install");
      else if (expression.includes("excludedPetSurface")) value = { codex: true, markers: {} };
      else if (expression.includes("expectedThemeId")) {
        this.calls.push("sample");
        value = {
          pass: true, calls: this.calls, themeId: "video", revision: "r1", mediaStream: false,
          mediaReady: true, mediaTime: this.calls.length / 10, mediaFrames: this.calls.length,
        };
      }
      else if (expression.includes(".beginMedia(")) this.calls.push("begin");
      else if (expression.includes(".appendMedia(")) this.calls.push("append");
      else if (expression.includes(".commitMedia(")) this.calls.push("commit");
      else value = { visible: true };
      result = { result: { value } };
    }
    this.dispatchEvent(new MessageEvent("message", { data: JSON.stringify({ id, result }) }));
  }
}

const temporary = await fs.mkdtemp(path.join(os.tmpdir(), "prism-one-shot-"));
const runMode = (mode, ...args) => new Promise((resolve, reject) => {
  const preload = "globalThis.WebSocket = " + FixtureSocket.toString();
  const child = spawn(process.execPath, [
    "--import", "data:text/javascript," + encodeURIComponent(preload),
    injectorPath,
    mode, ...args,
    "--port", String(port),
    "--browser-id", "test-browser",
    "--timeout-ms", pages.length ? "1500" : "250",
  ], {
    stdio: ["ignore", "pipe", "pipe"],
    env: { ...process.env, LOCALAPPDATA: temporary, DREAMSKIN_COMPAT_PROFILE: "0", CODEX_DREAM_SKIN_POSTER: "0" },
  });
  let stdout = "";
  let stderr = "";
  child.stdout.setEncoding("utf8");
  child.stderr.setEncoding("utf8");
  child.stdout.on("data", (chunk) => { stdout += chunk; });
  child.stderr.on("data", (chunk) => { stderr += chunk; });
  child.once("error", reject);
  child.once("close", (code) => resolve({ code, stdout, stderr }));
});

try {
  for (const mode of ["--verify", "--once", "--remove"]) {
    const requestsBefore = versionRequests;
    const result = await runMode(mode);
    assert.notEqual(result.code, 0, `${mode} should time out because the fixture exposes no page targets.`);
    assert.ok(versionRequests > requestsBefore,
      `${mode} must pass its expected Browser ID into one-shot target discovery.`);
    assert.doesNotMatch(`${result.stdout}\n${result.stderr}`, /options is not defined/,
      `${mode} must not reference a CLI options binding outside its lexical scope.`);
  }
  pages = [{
    id: "main", type: "page", url: "app://codex/",
    webSocketDebuggerUrl: `ws://127.0.0.1:${port}/devtools/page/main`,
  }];
  await fs.writeFile(path.join(temporary, "theme.json"), JSON.stringify({
    schemaVersion: 1, id: "video", image: "test.mp4", media: { type: "video", opacity: 0.6 },
  }));
  const video = Buffer.alloc(24);
  video.writeUInt32BE(24);
  video.write("ftypisom", 4);
  await fs.writeFile(path.join(temporary, "test.mp4"), video);
  const applied = await runMode("--once", "--reload", "--theme-dir", temporary);
  assert.equal(applied.code, 0, applied.stderr + applied.stdout);
  const transfer = ["install", "begin", "append", "commit"];
  const verified = JSON.parse(applied.stdout).targets[0].result;
  assert.equal(verified.mediaPlaying, true);
  assert.deepEqual(verified.calls, [...transfer, "reload", ...transfer, "sample", "sample"]);
} finally {
  await new Promise((resolve) => server.close(resolve));
  await fs.rm(temporary, { recursive: true, force: true });
}

console.log("PASS: Windows one-shot discovery checks Browser ID and transfers video across reload.");
