import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import fs from "node:fs/promises";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const workflowPath = path.resolve(here, "../../.github/workflows/release.yml");
const workflow = await fs.readFile(workflowPath, "utf8");
const attributes = await fs.readFile(path.resolve(here, "../../.gitattributes"), "utf8");

assert.match(
  workflow,
  /^\s+ref: \$\{\{ github\.sha \}\}\s*$/m,
  "The release guard must check out the immutable event commit.",
);
assert.doesNotMatch(
  workflow,
  /^\s+ref: main\s*$/m,
  "The release guard must not check out moving main.",
);
assert.match(
  workflow,
  /^\s+event_sha="\$\(git rev-parse HEAD\)"\s*$/m,
  "The release candidate must derive from the checked-out event commit.",
);
assert.match(workflow, /^\s+release_sha="\$event_sha"\s*$/m);
assert.doesNotMatch(
  workflow,
  /main_sha="\$\(git rev-parse origin\/main\)"/,
  "The release candidate must not be rebound to a later origin/main tip.",
);

// Cross-platform version parity: the Linux packages published by release.yml
// must carry the same version as the macOS payload.
const macosVersion = (await fs.readFile(path.resolve(here, "../VERSION"), "utf8")).trim();
const linuxVersion = (await fs.readFile(path.resolve(here, "../../linux/VERSION"), "utf8")).trim();
assert.equal(linuxVersion, macosVersion, "linux/VERSION must match macos/VERSION");

for (const linuxGeneratedPath of [
  "linux/assets/** text eol=lf",
  "linux/scripts/image-metadata.mjs text eol=lf",
  "linux/scripts/validate-safe-css-file.mjs text eol=lf",
]) {
  assert.ok(
    attributes.includes(linuxGeneratedPath),
    `${linuxGeneratedPath} must stay LF so sync checks are stable on Windows`,
  );
}

assert.match(
  workflow,
  /REPOSITORY_URL="\$\{GITHUB_SERVER_URL\}\/\$\{GITHUB_REPOSITORY\}"/,
  "Generated release notes must link to the repository running the workflow.",
);
assert.match(workflow, /\$\{REPOSITORY_URL\}\/releases\/download/);
assert.doesNotMatch(
  workflow,
  /https:\/\/github\.com\/Fei-Away\/Codex-Dream-Skin\/(?:releases\/download|blob\/v\$\{VERSION\})/,
  "Generated release notes must not send fork releases to a hard-coded repository.",
);
// Exercise the actual bash steps offline, including a fork with no tags.
// The fixture never passes credentials to the shell or runs a real Git client.
function stepAfter(marker) {
  const parts = workflow.replaceAll("\r\n", "\n").split(marker);
  assert.equal(parts.length, 2, marker);
  const block = parts[1].match(/^        run: \|\n((?:(?: {10}.*)?\n)+)/m);
  assert.ok(block, marker);
  return block[1].replace(/^ {10}/gm, "");
}
const guard = stepAfter("- name: Match main versions and release state");
const createTag = stepAfter("- name: Create or verify tag");
const jobs = workflow.split(/^  (?=[\w-]+:\s*$)/m);
for (const name of ["regressions", "create-tag", "build-macos", "build-windows", "build-linux", "publish-release"]) {
  const job = jobs.find(s => s.startsWith(name + ":"));
  assert.ok(job?.includes("if: needs.guard.outputs.should_release == 'true'"), name);
}
const fixture = await fs.mkdtemp(path.join(os.tmpdir(), "prism-release-"));
const sha = "a".repeat(40);
const other = "b".repeat(40);
const version = "1.10.2";
const dispatch = { EVENT_NAME: "workflow_dispatch", BEFORE_SHA: "" };
const bash = process.platform === "win32"
  ? path.join(process.env.ProgramFiles, "Git", "bin", "bash.exe") : "bash";
const mocks = [
  'git() {',
  '  case "$1" in',
  '    rev-parse) echo "$RELEASE_SHA" ;;',
  '    merge-base) [[ "$2" == --is-ancestor ]] && {',
  '      [[ "$3" == "$PRIOR_SHA" && "$4" == "$RELEASE_SHA" ]] ||',
  '      [[ "$3" == "$RELEASE_SHA" && "$4" == refs/remotes/origin/main && "$OFF_MAIN" != 1 ]]',
  '    } ;;',
  '    show) [[ "$2" == "$PRIOR_SHA:macos/VERSION" ]] && echo "$OLD" ;;',
  '    ls-remote) echo lookup >&2; echo "$REMOTE_TAG" ;;',
  '    tag) echo "$LATEST" ;;',
  '    *) return 99 ;;',
  '  esac',
  '}',
  'gh() {',
  '  echo lookup >&2',
  '  [[ "$1" == api && "$2" == --paginate && "$DRAFT" != error ]] || return 98',
  '  echo "$DRAFT"',
  '}',
].join("\n");

function simulate(env, script = guard) {
  const result = spawnSync(bash, ["--noprofile", "--norc", "-s"], {
    cwd: fixture, encoding: "utf8", timeout: 15000,
    input: mocks + "\n" + script,
    env: {
      PATH: process.env.PATH, SystemRoot: process.env.SystemRoot || "",
      GITHUB_REF: "refs/heads/main", GITHUB_REPOSITORY: "fixture/prism", GITHUB_OUTPUT: "result",
      EVENT_NAME: "push", BEFORE_SHA: other, PRIOR_SHA: other, OLD: "1.10.1",
      RELEASE_SHA: sha, TAG: "v" + version, REMOTE_TAG: "", LATEST: "", DRAFT: "", OFF_MAIN: "0", ...env,
    },
  });
  assert.ifError(result.error);
  return result;
}
async function check(env, expected) {
  await fs.writeFile(path.join(fixture, "result"), "");
  const { status, stderr } = simulate(env);
  const output = await fs.readFile(path.join(fixture, "result"), "utf8");
  if (expected === "reject") {
    assert.notEqual(status, 0, JSON.stringify(env));
    assert.ok(!output.includes("should_release=true"));
  } else {
    assert.equal(status, 0, stderr);
    assert.deepEqual(output.trim().split(/\r?\n/), [
      "version=" + version, "tag=v" + version, "release_sha=" + sha, "should_release=" + expected,
    ]);
    if (env.OLD === version) assert.doesNotMatch(stderr, /lookup/);
  }
}
try {
  const files = {
    "macos/package.json": JSON.stringify({ version }),
    "windows/app/CodexDreamSkin.Manager/CodexDreamSkin.Manager.csproj": "<Version>" + version + "</Version>",
  };
  for (const platform of ["macos", "windows", "linux"]) {
    files[platform + "/VERSION"] = version;
    files[platform + "/scripts/injector.mjs"] = 'const SKIN_VERSION = "' + version + '";';
    if (platform !== "windows") files[platform + "/scripts/common-" + platform + ".sh"] = 'SKIN_VERSION="' + version + '"';
  }
  for (const [file, value] of Object.entries(files)) {
    const out = path.join(fixture, file);
    await fs.mkdir(path.dirname(out), { recursive: true });
    await fs.writeFile(out, value + "\n");
  }
  await check({ OLD: version }, false);
  await check({ OLD: version, REMOTE_TAG: other, DRAFT: "true" }, false);
  await check({ OLD: version, REMOTE_TAG: sha, DRAFT: "false" }, false);
  await check({ BEFORE_SHA: "0".repeat(40) }, "reject");
  await check({ OLD: "1.10.3" }, "reject");
  await check({ LATEST: "v1.10.3" }, "reject");
  await check({ GITHUB_REF: "refs/heads/feature" }, "reject");
  await check({ REMOTE_TAG: other }, "reject");
  await check({ DRAFT: "error" }, "reject");
  await check({}, true);
  await check(dispatch, "reject");
  await check({ ...dispatch, REMOTE_TAG: sha, OFF_MAIN: "1" }, "reject");
  await check({ ...dispatch, REMOTE_TAG: other }, "reject");
  await check({ ...dispatch, REMOTE_TAG: sha, DRAFT: "false" }, false);
  await check({ ...dispatch, REMOTE_TAG: sha, DRAFT: "true" }, true);
  await check({ ...dispatch, GITHUB_REF: "refs/tags/v" + version, REMOTE_TAG: sha }, true);
  const missing = simulate({ GITHUB_EVENT_NAME: "workflow_dispatch" }, createTag);
  assert.notEqual(missing.status, 0);
  assert.match(missing.stderr, /Refusing to recreate/);
  await fs.writeFile(path.join(fixture, "windows/VERSION"), "1.10.0\n");
  await check({ OLD: version }, "reject");
} finally {
  await fs.rm(fixture, { recursive: true, force: true });
}
assert.match(workflow, /cat "docs\/releases\/v\${VERSION}\.md" > release-notes\.md/,
  "Version-specific changes and contributor credits must reach the public release notes.");

console.log("PASS: Release workflow binds assets and tag to the exact event commit.");
