import assert from "node:assert/strict";
import { execFile } from "node:child_process";
import { once } from "node:events";
import http from "node:http";
import test from "node:test";
import { fileURLToPath } from "node:url";
import { promisify } from "node:util";

const run = promisify(execFile);
const here = fileURLToPath(new URL(".", import.meta.url));
const host = "127.0.0.1";
const cases = [
  "normal", "exact", "exact-chunked", "over", "over-chunked", "wrong-root",
  "invalid-utf8", "wrong-port", "partial", "redirect", "stalled", "short-body", "truncated", "normal-after-errors",
];

function respond(response, resource, scenario, port) {
  if (scenario === "redirect") {
    response.writeHead(302, { Location: `http://${host}:${port}/must-not-follow` });
    response.end();
    return;
  }
  const list = resource === "list";
  const url = `ws://${host}:${scenario === "wrong-port" ? 1 : port}/devtools/`;
  const item = list
    ? { type: "page", id: "test-page", url: "app://-/index.html", webSocketDebuggerUrl: url + "page/test-page" }
    : { webSocketDebuggerUrl: url + "browser/test-browser" };
  item.fixture = "界";
  const arrayRoot = scenario === "wrong-root" ? !list : list;
  let body = Buffer.from(" \r\n" + JSON.stringify(arrayRoot ? [item] : item));
  if (scenario === "invalid-utf8") body[body.indexOf("界")] = 0xff;
  if (scenario === "truncated") body = body.subarray(0, -1);
  if (/^(exact|over)/.test(scenario)) {
    // Trailing JSON whitespace keeps the entire response valid. Rejection must
    // depend on byte count, even when Content-Length is absent.
    const bytes = (list ? 1024 * 1024 : 16 * 1024) + Number(scenario.startsWith("over"));
    body = Buffer.concat([body, Buffer.alloc(bytes - body.length, 0x20)]);
  }
  response.statusCode = scenario === "partial" ? 206 : 200;
  if (scenario === "stalled") {
    // Stall after headers. Both the read timeout and overall deadline have
    // expired by the time the otherwise valid body would arrive.
    response.write(" ");
    const timer = setTimeout(() => response.end(body), 4500);
    response.once("close", () => clearTimeout(timer));
  } else if (scenario.endsWith("-chunked")) {
    response.setHeader("Transfer-Encoding", "chunked");
    response.write(body.subarray(0, -1));
    response.end(body.subarray(-1));
  } else if (scenario === "short-body") {
    // A complete JSON value alone does not prove the HTTP body is complete.
    response.setHeader("Content-Length", body.length + 1);
    response.setHeader("Connection", "close");
    response.end(body);
  } else {
    response.setHeader("Content-Length", body.length);
    response.end(body);
  }
}

for (const [name, executable] of [
  ["Windows PowerShell 5.1", "powershell.exe"],
  ["PowerShell 7", process.env.PRISM_TEST_PWSH || "pwsh.exe"],
]) {
  test(`${name} validates bounded CDP version and page responses`, {
    skip: process.platform !== "win32" && "Windows PowerShell fixture",
  }, async (t) => {
    const requests = [];
    const server = http.createServer((request, response) => {
      const index = requests.length;
      requests.push(request.url);
      if (request.socket.remoteAddress !== host || request.method !== "GET" ||
          !["/json/version", "/json/list"].includes(request.url) || index >= cases.length * 2) {
        response.writeHead(400).end();
        return;
      }
      const resource = request.url === "/json/list" ? "list" : "version";
      respond(response, resource, cases[Math.floor(index / 2)], server.address().port);
    });
    server.listen(0, host);
    await once(server, "listening");
    try {
      const { port } = server.address();
      // Only the fixture's integer port and fixed sample count enter this command.
      const command = `
        $ErrorActionPreference = 'Stop'
        . '..\\scripts\\common-windows.ps1'
        Write-Output $PSVersionTable.PSVersion.Major
        for ($i = 0; $i -lt ${cases.length}; $i++) {
          $version = Get-DreamSkinCdpBrowserIdentity -Port ${port}
          $pages = @(Get-DreamSkinCdpTargets -Port ${port})
          Write-Output "$($version.BrowserId)|$($pages.Count)|$($pages[0].id)"
        }
      `;
      let result;
      try {
        result = await run(executable, [
          "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "RemoteSigned", "-Command", command,
        ], { cwd: here, windowsHide: true, timeout: 30000, maxBuffer: 65536,
          env: { ...process.env, POWERSHELL_TELEMETRY_OPTOUT: "1" } });
      } catch (error) {
        if (error.code === "ENOENT" && executable === "pwsh.exe" && !process.env.PRISM_TEST_PWSH) {
          t.skip("PowerShell 7 is not installed on PATH. Set PRISM_TEST_PWSH to its executable.");
          return;
        }
        throw error;
      }
      assert.equal(result.stderr, "");
      const output = result.stdout.trim().split(/\r?\n/);
      assert.equal(output.shift(), name === "PowerShell 7" ? "7" : "5");
      assert.deepEqual(requests, cases.flatMap(() => ["/json/version", "/json/list"]));
      assert.equal(output.length, cases.length);
      for (const [index, scenario] of cases.entries()) {
        const valid = /^(normal|exact)/.test(scenario);
        assert.equal(output[index], valid ? "test-browser|1|test-page" : "|0|", scenario);
      }
    } finally {
      server.closeAllConnections();
      await new Promise(resolve => server.close(resolve));
    }
  });
}
