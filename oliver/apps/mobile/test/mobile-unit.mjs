import assert from "node:assert/strict";
import { readdirSync, readFileSync } from "node:fs";
import { createRequire } from "node:module";
import { dirname, join, resolve } from "node:path";
import test from "node:test";
import vm from "node:vm";

const require = createRequire(import.meta.url);
const ts = require("typescript");

const SRC_ROOT = resolve(import.meta.dirname, "../src");
const moduleCache = new Map();

function loadTs(relPath, mocks = {}) {
  const fullPath = resolve(SRC_ROOT, relPath);
  const cacheKey = fullPath + "::" + Object.keys(mocks).join(",");
  if (moduleCache.has(cacheKey)) return moduleCache.get(cacheKey);
  const source = readFileSync(fullPath, "utf8");
  const { outputText } = ts.transpileModule(source, {
    compilerOptions: {
      module: ts.ModuleKind.CommonJS,
      target: ts.ScriptTarget.ES2022,
      esModuleInterop: true,
    },
    fileName: fullPath,
  });
  const exports = {};
  const mod = { exports };
  moduleCache.set(cacheKey, exports);
  const localRequire = specifier => {
    if (Object.hasOwn(mocks, specifier)) return mocks[specifier];
    if (specifier.startsWith(".")) {
      const candidate = resolve(dirname(fullPath), specifier);
      for (const ext of [".ts", ".tsx"]) {
        try {
          readFileSync(candidate + ext);
          return loadTs(candidate + ext, mocks);
        } catch {}
      }
    }
    return require(specifier);
  };
  const fn = vm.runInThisContext(
    `(function(exports, require, module, __filename, __dirname) { ${outputText}\n})`,
    { filename: fullPath },
  );
  fn(mod.exports, localRequire, mod, fullPath, dirname(fullPath));
  moduleCache.set(cacheKey, mod.exports);
  return mod.exports;
}

const model = loadTs("model.ts");
const clip = loadTs("voice/clip.ts");
const taskStatus = loadTs("taskStatus.ts");
const pushTypes = loadTs("notifications/types.ts");
const claudeRuns = loadTs("claude/claudeRuns.ts", { "../api": { request: async () => ({}) } });

function collectSourceFiles(dir) {
  const out = [];
  for (const entry of readdirSync(dir, { withFileTypes: true })) {
    const full = join(dir, entry.name);
    if (entry.isDirectory()) out.push(...collectSourceFiles(full));
    else if (/\.(ts|tsx)$/.test(entry.name)) out.push(full);
  }
  return out;
}

test("hostOrigin enforces strict HTTPS host and port normalization", () => {
  assert.equal(model.hostOrigin("  https://Oliver.Example.TS.NET/ "), "https://oliver.example.ts.net");
  assert.equal(model.hostOrigin("https://127.0.0.1:8443"), "https://127.0.0.1:8443");
  assert.equal(model.hostOrigin("https://127.0.0.1:443/"), "https://127.0.0.1");
  assert.throws(() => model.hostOrigin("http://oliver.example.ts.net"));
  assert.throws(() => model.hostOrigin("https://user@oliver.example.ts.net"));
  assert.throws(() => model.hostOrigin("https://oliver.example.ts.net/path"));
  assert.throws(() => model.hostOrigin("https://oliver.example.ts.net:70000"));
});

test("parseInvitation and credential validators reject malformed or wrong-role tokens", () => {
  const owner = "11111111-2222-3333-4444-555555555555";
  const invite = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
  const secret = "a1".repeat(32);

  const parsed = model.parseInvitation(JSON.stringify({
    owner_id: owner,
    invitation_id: invite,
    role: "owner_client",
    invitation_secret: secret,
  }));
  assert.equal(parsed.owner_id, owner);
  assert.equal(parsed.invitation_id, invite);

  assert.throws(() => model.parseInvitation(JSON.stringify({
    owner_id: owner,
    invitation_id: invite,
    role: "windows_executor",
    invitation_secret: secret,
  })));

  const credential = `${owner}.${invite}.${secret}`;
  assert.equal(model.isCredential(credential, owner.toUpperCase()), true);
  assert.equal(model.isCredential(credential, invite), false);
  assert.equal(model.isId(owner), true);
  assert.equal(model.isConfirmation("abcdef012345"), true);
  assert.equal(model.isConfirmation("abcdef01234"), false);
});

test("taskStatus and claudeRuns format terminal, stale, and assessment states accurately", () => {
  assert.equal(taskStatus.isFinishedTask("succeeded"), true);
  assert.equal(taskStatus.isFinishedTask("outcome_unknown"), true);
  assert.equal(taskStatus.isFinishedTask("executing"), false);

  assert.equal(
    taskStatus.taskDetail({
      task_id: "11111111-2222-3333-4444-555555555555",
      state: "succeeded",
      accepted_unix_ms: 100,
      expires_unix_ms: 200,
      result: "opened",
    }),
    "Windows verified an open Notepad window.",
  );

  const run = {
    run_id: "11111111-2222-3333-4444-555555555555",
    title: "Status update",
    state: "completed",
    output: "Launch date confirmed for Friday.",
    assessment: true,
    turn: 1,
    can_reply: false,
  };
  assert.equal(claudeRuns.claudeStatus(run), "Claude returned an answer.");
  assert.equal(claudeRuns.assessmentText(run), "Required phrase found.");
  assert.match(claudeRuns.claudeReadout(run, true), /^Last known status\. Answer received\. Required phrase found\./);
});

test("voice clip size bounds and push alert payload validation hold", () => {
  assert.throws(() => clip.checkRecordingSize(0));
  assert.throws(() => clip.checkRecordingSize(clip.voiceLimitBytes + 1));
  clip.checkRecordingSize(1024);

  const id = "11111111-2222-3333-4444-555555555555";
  assert.deepEqual(pushTypes.parseRunAlert({ kind: "claude_run", run_id: id }), { runId: id });
  assert.equal(pushTypes.parseRunAlert({ kind: "other", run_id: id }), null);
  assert.equal(pushTypes.parseRunAlert({ kind: "claude_run", run_id: "not-a-uuid" }), null);
});

test("design token and accessibility guardrails hold across mobile source files", () => {
  const files = collectSourceFiles(SRC_ROOT);
  assert.ok(files.length >= 20);
  for (const file of files) {
    const content = readFileSync(file, "utf8");
    const lines = content.split(/\r?\n/);
    assert.ok(lines.length < 300, `${file} exceeds 300-line limit (${lines.length})`);
    if (!file.endsWith("theme.ts")) {
      assert.equal(/#[0-9a-fA-F]{3,8}\b/.test(content), false, `Raw hex color found outside theme.ts in ${file}`);
    }
  }
  const ui = readFileSync(join(SRC_ROOT, "ui.tsx"), "utf8");
  assert.match(ui, /primaryFocus:\s*\{\s*borderColor:\s*color\.ink/);
  const voiceHook = readFileSync(join(SRC_ROOT, "voice", "useVoiceInput.ts"), "utf8");
  assert.match(voiceHook, /const discard = useCallback\(/);
});
