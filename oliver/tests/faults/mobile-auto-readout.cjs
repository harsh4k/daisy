async (page) => {
  function assert(ok, message) { if (!ok) throw new Error(message); }
  const baseUrl = "http://localhost:19006";
  const host = "https://auto-readout.fixture.test";
  const output = ".expo/oliver-ui";
  const startedAt = new Date().toISOString();
  const consoleErrors = [];
  const failedRequests = [];
  const checks = [];
  const owner = "cfd75d49-6925-4a0c-b665-4422481e5ce7";
  const device = "5b44e3ce-2dd6-498e-b72f-06ec6efb426c";
  const executor = "ac4955f8-ec22-44d8-a2c3-c88b0769fa06";
  const credential = `${owner}.${device}.${"bb".repeat(32)}`;
  const invitation = { owner_id: owner, invitation_id: "7863d06c-2e73-48f3-a00e-1df45fd6c7a3",
    role: "owner_client", invitation_secret: "aa".repeat(32) };
  const tasks = new Map();
  const submissions = [];
  let dropReply = false;

  await page.addInitScript(() => {
    if (window.oliverAutoReadoutFixture) return;
    const fixture = window.oliverAutoReadoutFixture = { utterances: [], current: null, stops: 0 };
    Object.defineProperty(window, "speechSynthesis", { configurable: true, value: {
      speak(utterance) { fixture.utterances.push(utterance.text); fixture.current = utterance; },
      cancel() { fixture.stops++; const last = fixture.current; fixture.current = null; last?.onerror?.(new Event("error")); },
    } });
    Object.defineProperty(navigator.mediaDevices, "getUserMedia", { configurable: true,
      value: async () => ({ getTracks: () => [{ stop() {} }] }) });
    class FixtureRecorder extends EventTarget {
      static isTypeSupported() { return true; }
      state = "inactive";
      mimeType = "audio/webm";
      start() { this.state = "recording"; }
      stop() {
        this.state = "inactive";
        this.dispatchEvent(new BlobEvent("dataavailable", { data: new Blob(["fixture audio"]) }));
        this.dispatchEvent(new Event("stop"));
      }
    }
    window.MediaRecorder = FixtureRecorder;
  });
  page.on("pageerror", error => consoleErrors.push(error.message));
  page.on("console", message => { if (message.type() === "error") consoleErrors.push(message.text()); });
  page.on("response", response => {
    if (response.status() >= 400) failedRequests.push({ url: response.url(), status: response.status() });
  });

  const headers = { "access-control-allow-origin": baseUrl, "access-control-allow-headers": "authorization,content-type",
    "access-control-allow-methods": "GET,POST,OPTIONS" };
  await page.route(`${host}/v1/**`, async route => {
    const request = route.request();
    const method = request.method();
    const path = new URL(request.url()).pathname;
    const reply = (json, status = 200) => route.fulfill({ status, json, headers });
    if (method === "OPTIONS") return route.fulfill({ status: 204, headers });
    if (path === "/v1/pairing/claim") return reply({ confirmation_code: "a14cb041d9fe", invitation_id: invitation.invitation_id });
    if (path === "/v1/pairing/complete") return reply({ state: "paired", device_id: device, credential });
    assert(request.headers().authorization === `Bearer ${credential}`, "Host request was missing authorization.");
    if (path === "/v1/voice/transcribe") return reply({ text: "Please open Notepad." });
    if (path === "/v1/executors") return reply([executor]);
    if (path === "/v1/tasks" && method === "GET") return reply([...tasks.values()].reverse());
    if (path === "/v1/tasks" && method === "POST") {
      const payload = request.postDataJSON();
      assert(Object.keys(payload).sort().join(",") === "executor_id,kind,request_id", "Local consent metadata was sent to the host.");
      assert(payload.kind === "open_notepad" && payload.executor_id === executor, "Wrong task was submitted.");
      submissions.push(payload.request_id);
      let task = tasks.get(payload.request_id);
      if (!task) {
        const now = Date.now();
        task = { task_id: `a66d4eaf-ff84-464c-87f2-3315b7ac693${tasks.size}`, state: "waiting_for_device",
          accepted_unix_ms: now, expires_unix_ms: now + 3600000 };
        tasks.set(payload.request_id, task);
      }
      if (dropReply) { dropReply = false; return route.abort("connectionfailed"); }
      return reply(task);
    }
    throw new Error(`Unexpected endpoint ${path}.`);
  });

  const button = (name, root = page) => root.getByRole("button", { name, exact: true });
  const setting = page.getByRole("switch", { name: "Auto-read voice results" });
  const field = page.getByRole("textbox", { name: "Command" });
  const utterances = () => page.evaluate(() => [...window.oliverAutoReadoutFixture.utterances]);
  const stopCount = () => page.evaluate(() => window.oliverAutoReadoutFixture.stops);
  const latest = () => [...tasks.values()].at(-1);
  const taskRow = task => page.getByTestId(`task-${task.task_id}`);

  async function setEnabled(value) {
    await setting.click();
    await page.waitForFunction(value => document.querySelector('[role="switch"]').checked === value, value);
  }

  async function record() {
    await button("Record voice command").click();
    await button("Stop recording").waitFor();
  }

  async function draftVoice() {
    await record();
    await button("Stop recording").click();
    await button("Transcribe recording").click();
    await page.getByText("Review the transcript before sending.").waitFor();
    assert(await field.inputValue() === "Please open Notepad.", "Voice draft was not loaded.");
  }

  async function send() {
    await button("Send task").click();
    await page.getByText("Waiting for laptop", { exact: true }).first().waitFor();
    await page.waitForFunction(() => document.querySelector('input[aria-label="Command"]')?.value === "");
    return latest();
  }

  async function result(task, state, detail, result) {
    Object.assign(task, { state, result });
    await button("Refresh tasks").click();
    await taskRow(task).getByText(detail, { exact: true }).waitFor();
  }

  async function setHidden(hidden) {
    await page.evaluate(hidden => {
      if (hidden) Object.defineProperty(document, "visibilityState", { configurable: true, value: "hidden" });
      else Reflect.deleteProperty(document, "visibilityState");
      document.dispatchEvent(new Event("visibilitychange"));
    }, hidden);
  }

  async function speaking(task, text, count) {
    await button("Stop reading", taskRow(task)).waitFor();
    const spoken = await utterances();
    assert(spoken.length === count && spoken.at(-1) === text, "Unexpected automatic readout or duplicate playback.");
  }

  async function endSpeech() {
    await page.evaluate(() => {
      const fixture = window.oliverAutoReadoutFixture;
      const utterance = fixture.current;
      fixture.current = null;
      utterance?.onend?.(new Event("end"));
    });
    await page.getByRole("button", { name: "Stop reading", exact: true }).waitFor({ state: "detached" });
  }

  async function capture(viewport, state, name, control) {
    await control.waitFor({ state: "visible" });
    await page.getByTestId("oliver-scroll").evaluate(node => { node.scrollTop = 0; });
    await control.scrollIntoViewIfNeeded();
    const sizing = await page.evaluate(() => ({
      clientWidth: document.documentElement.clientWidth, scrollWidth: document.documentElement.scrollWidth,
    }));
    assert(sizing.clientWidth >= sizing.scrollWidth, "The task console overflows horizontally.");
    const screenshot = `auto-readout-${viewport}-${state}.png`;
    await page.screenshot({ path: `${output}/${screenshot}` });
    checks.push({ route: "/", viewport, state, settled: "networkidle+visible",
      consoleErrors: [...consoleErrors], failedRequests: [...failedRequests], screenshot,
      assertions: [{ kind: "visible", target: name, ok: true }, { kind: "noOverflow", actual: sizing, ok: true }] });
  }

  const opened = "Windows verified an open Notepad window.";
  const alreadyOpen = "Notepad was already open.";
  const unknown = "Windows couldn’t verify the outcome. Check the laptop before trying again.";
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(baseUrl, { waitUntil: "networkidle" });
  await page.getByRole("textbox", { name: "Host address" }).fill(host);
  await page.getByRole("textbox", { name: "Pairing invitation" }).fill(JSON.stringify(invitation));
  await button("Request pairing").click();
  await button("Check approval").click();
  await page.getByText("Host connected", { exact: true }).waitFor();
  assert(!await setting.isChecked(), "Automatic readout was enabled by default.");
  await capture("mobile", "off", "Auto-read voice results", setting);

  await draftVoice();
  await result(await send(), "succeeded", opened, "opened");
  await setEnabled(true);
  for (const size of [{ name: "mobile", width: 390, height: 844 },
    { name: "tablet", width: 768, height: 1024 }, { name: "desktop", width: 1440, height: 900 }]) {
    await page.setViewportSize({ width: size.width, height: size.height });
    await capture(size.name, "enabled", "Auto-read voice results", setting);
  }
  assert((await utterances()).length === 0, "Turning on readout played an older voice task.");
  await page.setViewportSize({ width: 390, height: 844 });

  await draftVoice();
  await button("Use Open Notepad").click();
  await result(await send(), "succeeded", alreadyOpen, "already_open");
  assert((await utterances()).length === 0, "Replacing a voice draft with the typed preset triggered playback.");

  await draftVoice();
  await field.fill("Open Notepad on my laptop");
  const voiceTask = await send();
  await record();
  await result(voiceTask, "succeeded", opened, "opened");
  assert((await utterances()).length === 0, "Voice readout interrupted an active recording.");
  await button("Discard recording").click();
  await speaking(voiceTask, opened, 1);
  await capture("mobile", "playing", "Stop reading", button("Stop reading", taskRow(voiceTask)));
  await endSpeech();
  await button("Refresh tasks").click();
  assert((await utterances()).length === 1, "Refreshing replayed a readout.");

  await draftVoice();
  dropReply = true;
  await button("Send task").click();
  await page.getByText("Submission unconfirmed.", { exact: false }).waitFor();
  const retried = latest();
  Object.assign(retried, { state: "succeeded", result: "already_open" });
  await button("Retry submission").click();
  await speaking(retried, alreadyOpen, 2);
  assert(submissions.at(-1) === submissions.at(-2) && tasks.size === 4, "Retry created a new task.");
  await endSpeech();

  await draftVoice();
  const hiddenTask = await send();
  await setHidden(true);
  Object.assign(hiddenTask, { state: "outcome_unknown" });
  await page.waitForTimeout(150);
  assert((await utterances()).length === 2, "Readout played while Oliver was in the background.");
  await setHidden(false);
  await speaking(hiddenTask, unknown, 3);
  await setEnabled(false);
  await button("Read aloud", taskRow(hiddenTask)).waitFor();
  assert(await stopCount() === 1, "Turning off the setting did not stop automatic playback.");

  await draftVoice();
  await result(await send(), "succeeded", opened, "opened");
  await setEnabled(true);
  assert((await utterances()).length === 3, "Turning readout back on played a task sent while disabled.");
  await button("Read aloud", taskRow(hiddenTask)).click();
  await speaking(hiddenTask, unknown, 4);
  await setEnabled(false);
  assert(await stopCount() === 1, "Turning off automatic readout interrupted a manually requested readout.");
  await endSpeech();

  await setEnabled(true);
  await draftVoice();
  dropReply = true;
  await button("Send task").click();
  await page.getByText("Submission unconfirmed.", { exact: false }).waitFor();
  Object.assign(latest(), { state: "succeeded", result: "opened" });
  await setEnabled(false);
  await setEnabled(true);
  await button("Retry submission").click();
  await field.waitFor();
  await button("Refresh tasks").click();
  assert((await utterances()).length === 4, "Opting out kept automatic readout attached to an unconfirmed submission.");
  assert(checks.every(check => !check.consoleErrors.length && !check.failedRequests.length), "Unexpected browser errors in the readout views.");

  return { evidence: { verdict: "PASS", producer: "playwright-mcp", baseUrl, startedAt,
    finishedAt: new Date().toISOString(), checks }, output, flows: [
    "default off and voice-only origin", "editable draft", "microphone exclusion",
    "lost acknowledgement and one readout", "fresh foreground results", "opt-out and manual readout",
  ] };
}
