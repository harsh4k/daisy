async (page) => {
  function assert(ok, message) { if (!ok) throw new Error(message); }
  const baseUrl = "http://localhost:19006";
  const output = ".expo/oliver-ui";
  const startedAt = new Date().toISOString();
  const consoleErrors = [];
  const failedRequests = [];
  const checks = [];
  const host = "https://readout.fixture.test";
  const owner = "c9a0e210-318c-44a5-a526-bba426f26d88";
  const device = "353476a2-9132-4b10-b263-b302cebeb5d4";
  const credential = `${owner}.${device}.${"bb".repeat(32)}`;
  const invitation = { owner_id: owner, invitation_id: "4d49a1a5-c21b-4cc6-acd7-52e5c62cb028",
    role: "owner_client", invitation_secret: "aa".repeat(32) };
  const target = "ac4955f8-ec22-44d8-a2c3-c88b0769fa06";
  const now = Date.now();
  const tasks = [
    ["succeeded", "opened"], ["waiting_for_device"], ["succeeded", "already_open"],
    ["outcome_unknown"], ["succeeded"], ["cancelled"],
  ].map(([state, result], i) => ({
    task_id: `1bbabdf2-7b98-41f6-bb60-095cea0d922${i}`,
    state, result, accepted_unix_ms: now - i * 500, expires_unix_ms: now + 3600000,
  }));

  await page.addInitScript(() => {
    if (window.oliverReadoutFixture) return;
    const fixture = window.oliverReadoutFixture = {
      spoken: [], active: null, cancelled: 0,
      end() {
        const utterance = this.active;
        this.active = null;
        utterance?.onend?.(new Event("end"));
      },
      fail() {
        const utterance = this.active;
        this.active = null;
        utterance?.onerror?.(new Event("error"));
      },
    };
    Object.defineProperty(window, "speechSynthesis", { configurable: true, value: {
      speak(utterance) { fixture.spoken.push(utterance.text); fixture.active = utterance; },
      cancel() {
        fixture.cancelled++;
        fixture.fail();
      },
    } });
    Object.defineProperty(navigator.mediaDevices, "getUserMedia", { configurable: true, value: async () => ({
      getTracks: () => [{ stop() {} }],
    }) });
    class FixtureRecorder extends EventTarget {
      static isTypeSupported() { return true; }
      state = "inactive";
      mimeType = "audio/webm";
      start() { this.state = "recording"; }
      stop() { this.state = "inactive"; this.dispatchEvent(new Event("stop")); }
    }
    window.MediaRecorder = FixtureRecorder;
  });

  page.on("pageerror", error => consoleErrors.push(error.message));
  page.on("console", message => { if (message.type() === "error") consoleErrors.push(message.text()); });
  page.on("response", response => {
    if (response.status() >= 400) failedRequests.push({ url: response.url(), status: response.status() });
  });

  let connection = "online";
  const headers = {
    "access-control-allow-origin": baseUrl,
    "access-control-allow-headers": "authorization,content-type",
    "access-control-allow-methods": "GET,POST,OPTIONS",
  };
  await page.route(`${host}/v1/**`, async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname;
    const reply = (json, status = 200) => route.fulfill({ status, json, headers });
    if (request.method() === "OPTIONS") return route.fulfill({ status: 204, headers });
    if (path === "/v1/pairing/claim") return reply({ confirmation_code: "a14cb041d9fe", invitation_id: invitation.invitation_id });
    if (path === "/v1/pairing/complete") return reply({ state: "paired", device_id: device, credential });
    assert(request.headers().authorization === `Bearer ${credential}`, "Host request lost its client authorization.");
    if (connection === "offline") return route.abort("connectionfailed");
    if (connection === "revoked") return reply({ error: "Access revoked." }, 401);
    if (path === "/v1/executors") return reply([target]);
    if (path === "/v1/tasks") return reply(tasks);
    throw new Error(`Unexpected fixture request ${path}`);
  });

  const button = (name, root = page) => root.getByRole("button", { name, exact: true });
  const row = index => page.getByTestId(`task-${tasks[index].task_id}`);
  const utterances = () => page.evaluate(() => [...window.oliverReadoutFixture.spoken]);
  async function start(index, expected) {
    await button("Read aloud", row(index)).click();
    await button("Stop reading", row(index)).waitFor();
    assert((await utterances()).at(-1) === expected, `Wrong readout for task ${index}.`);
  }
  async function end(index) {
    await page.evaluate(() => window.oliverReadoutFixture.end());
    await button("Read aloud", row(index)).waitFor();
  }
  async function hidePage(hidden) {
    await page.evaluate(hidden => {
      if (hidden) Object.defineProperty(document, "visibilityState", { configurable: true, value: "hidden" });
      else Reflect.deleteProperty(document, "visibilityState");
      document.dispatchEvent(new Event("visibilitychange"));
    }, hidden);
  }
  async function capture(viewport, state, label, target) {
    await target.waitFor({ state: "visible" });
    await page.getByTestId("oliver-scroll").evaluate(node => { node.scrollTop = 0; });
    await target.scrollIntoViewIfNeeded();
    const sizing = await page.evaluate(() => ({
      clientWidth: document.documentElement.clientWidth,
      scrollWidth: document.documentElement.scrollWidth,
    }));
    assert(sizing.clientWidth >= sizing.scrollWidth, "The task console overflows horizontally.");
    const screenshot = `readout-${viewport}-${state}.png`;
    await page.screenshot({ path: `${output}/${screenshot}` });
    checks.push({ route: "/", viewport, state, settled: "networkidle+visible",
      consoleErrors: [...consoleErrors], failedRequests: [...failedRequests], screenshot,
      assertions: [{ kind: "visible", target: label, ok: true }, { kind: "noOverflow", actual: sizing, ok: true }] });
  }

  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(baseUrl, { waitUntil: "networkidle" });
  await page.getByRole("textbox", { name: "Host address" }).fill(host);
  await page.getByRole("textbox", { name: "Pairing invitation" }).fill(JSON.stringify(invitation));
  await button("Request pairing").click();
  await button("Check approval").click();
  await page.getByText("Host connected", { exact: true }).waitFor();
  for (const size of [{ name: "mobile", width: 390, height: 844 },
    { name: "tablet", width: 768, height: 1024 }, { name: "desktop", width: 1440, height: 900 }]) {
    await page.setViewportSize({ width: size.width, height: size.height });
    await capture(size.name, "default", "Read aloud", button("Read aloud", row(0)));
  }
  assert((await utterances()).length === 0, "Task refresh started playback without a tap.");

  await page.setViewportSize({ width: 390, height: 844 });
  await start(0, "Windows verified an open Notepad window.");
  await capture("mobile", "reading", "Stop reading", button("Stop reading", row(0)));
  assert(await button("Record voice command").isDisabled(), "Microphone could start during readout.");
  assert(await button("Read aloud", row(1)).isDisabled(), "A second readout could be queued.");
  await button("Stop reading", row(0)).click();
  await button("Read aloud", row(0)).waitFor();
  assert(await page.evaluate(() => window.oliverReadoutFixture.cancelled === 1), "Stop did not reach the speech engine.");

  await start(1, "Oliver will wait for Windows to be ready.");
  await end(1);
  await start(2, "Notepad was already open.");
  await end(2);
  await start(3, "Windows couldn’t verify the outcome. Check the laptop before trying again.");
  await end(3);
  await start(4, "The host marked this task finished. Result details are unavailable.");
  await end(4);
  await start(5, "This task was stopped.");
  await page.evaluate(() => window.oliverReadoutFixture.fail());
  const failure = page.getByText("Couldn’t play the readout. The task status is still available below.");
  await capture("mobile", "speech-error", "Readout unavailable", failure);
  assert(await button("Read aloud", row(5)).isEnabled(), "Speech error left playback locked.");

  await button("Record voice command").click();
  await button("Stop recording").waitFor();
  assert(await button("Read aloud", row(0)).isDisabled(), "Readout could contaminate a recording.");
  await button("Discard recording").click();
  await button("Read aloud", row(0)).waitFor();

  await start(0, "Windows verified an open Notepad window.");
  await hidePage(true);
  await button("Read aloud", row(0)).waitFor();
  assert(await page.evaluate(() => window.oliverReadoutFixture.cancelled === 2), "Backgrounding did not stop speech.");
  await hidePage(false);

  connection = "offline";
  await button("Refresh tasks").click();
  await page.getByText("Host unreachable", { exact: true }).waitFor();
  await start(1, "Last known status. Oliver will wait for Windows to be ready.");
  await end(1);

  connection = "online";
  await button("Refresh tasks").click();
  await page.getByText("Host connected", { exact: true }).waitFor();
  await start(0, "Windows verified an open Notepad window.");
  connection = "revoked";
  await button("Refresh tasks").click();
  await page.getByText("Access revoked", { exact: true }).waitFor();
  await page.getByText("No recent tasks", { exact: true }).waitFor();
  assert(await row(0).count() === 0, "Revoked task history remained on screen.");
  assert(await page.evaluate(() => window.oliverReadoutFixture.cancelled === 3), "Revocation did not stop speech.");

  assert(checks.every(check => !check.consoleErrors.length && !check.failedRequests.length), "Unexpected browser errors in readout views.");
  return { evidence: { verdict: "PASS", producer: "playwright-mcp", baseUrl, startedAt,
    finishedAt: new Date().toISOString(), checks }, output,
    flows: ["explicit playback", "verified and pending results", "unknown and missing results",
      "stop and speech error recovery", "microphone exclusion", "background stop", "offline cache", "revocation"] };
}
