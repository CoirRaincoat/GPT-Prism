import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { fileURLToPath } from "node:url";

import { runRendererRuntimeTest } from "../../tools/renderer-runtime.test.mjs";

await runRendererRuntimeTest(fileURLToPath(new URL("../assets", import.meta.url)));

const css = await readFile(new URL("../assets/dream-skin.css", import.meta.url), "utf8");
assert.match(css, /html\[data-dream-skin="active"\]\[data-codex-os="win32"\]\s+\[data-app-shell-workspace-row\] \[data-app-shell-surface-backing\]::before \{\s*background-color: transparent !important;\s*background-image: none !important;\s*\}/);
