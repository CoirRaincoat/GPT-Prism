// Invoked by Probe.ps1 after checking the Store PID and local listener.
// The only expressions sent to the renderer are local, fixed appearance operations.
import { surfaceExpression } from "./surface.mjs";
import { threadExpression } from "./thread.mjs";
import { once } from "node:events";

async function measure({ port, browser, page, action, run }) {
  if (!Number.isInteger(port) || port < 1024 || port > 65535 ||
      ![browser, page].every(id => typeof id === "string" && /^[a-zA-Z0-9._-]{1,200}$/.test(id)))
    throw new Error();
  const origin = "127.0.0.1:" + port;
  const signal = AbortSignal.timeout(5000);
  const result = await fetch("http://" + origin + "/json/version", { redirect: "error", signal });
  if (!result.ok) throw new Error();
  let data = "";
  for await (const chunk of result.body) {
    data += Buffer.from(chunk).toString("utf8");
    if (data.length > 16384) throw new Error();
  }
  if (JSON.parse(data).webSocketDebuggerUrl !== "ws://" + origin + "/devtools/browser/" + browser)
    throw new Error();
  const expression = action === "thread" ? threadExpression() : surfaceExpression(action, run);
  const socket = new WebSocket("ws://" + origin + "/devtools/page/" + page);
  socket.addEventListener("error", () => socket.close());
  try {
    await once(socket, "open", { signal });
    const response = once(socket, "message", { signal });
    socket.send(JSON.stringify({ id: 1, method: "Runtime.evaluate",
      params: { expression, returnByValue: true, userGesture: false } }));
    const [{ data }] = await response;
    if (typeof data !== "string" || data.length > 32768) throw new Error();
    const reply = JSON.parse(data);
    if (reply.id !== 1 || reply.result?.exceptionDetails || !reply.result?.result?.value) throw new Error();
    const value = reply.result.result.value;
    if (action === "thread") {
      if (!value.ok || !value.samples?.message || !value.samples.input || !value.samples.thread) throw new Error();
      return value;
    }
    if (!value.ok || (action !== "restore" && (!value.samples?.home?.visible ||
        !value.samples.input?.visible || value.wallpaper))) throw new Error();
    return value;
  } finally { socket.close(); }
}

try {
  let input = "";
  for await (const chunk of process.stdin) {
    input += chunk;
    if (input.length > 1024) throw new Error();
  }
  console.log(JSON.stringify(await measure(JSON.parse(input))));
} catch {
  console.error("Surface probe unavailable or expected page not verified.");
  process.exitCode = 1;
}
