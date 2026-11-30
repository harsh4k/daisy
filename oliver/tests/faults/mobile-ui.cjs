async (page) => {
  function assert(ok, message = "UI assertion failed") { if (!ok) throw new Error(message); }
  assert.equal = (a, b) => assert(a === b, `Expected ${b}; got ${a}`);
  assert.match = (value, pattern) => assert(pattern.test(value), "Fixture request was malformed");
  assert.deepEqual = (a, b) => assert.equal(JSON.stringify(a), JSON.stringify(b));
  const baseUrl = "http://localhost:19006";
  const output = ".expo/oliver-ui";
  const startedAt = new Date().toISOString();
  const consoleErrors = [];
  const failedRequests = [];
  const checks = [];
  await page.addInitScript(() => {
    if (window.oliverAudioFixture) return;
    window.oliverAudioFixture = { closed: 0, deny: false };
    Object.defineProperty(navigator.mediaDevices, "getUserMedia", { value: async () => {
      if (window.oliverAudioFixture.deny) throw new DOMException("Microphone denied", "NotAllowedError");
      let closed = false;
      return { getTracks: () => [{ stop() {
        if (!closed) window.oliverAudioFixture.closed++;
        closed = true;
      } }] };
    } });
    class FixtureRecorder extends EventTarget {
      static isTypeSupported(type) { return type.startsWith("audio/webm"); }
      state = "inactive";
      mimeType = "audio/webm;codecs=opus";
      start() { this.state = "recording"; }
      stop() {
        this.state = "inactive";
        this.dispatchEvent(new BlobEvent("dataavailable", { data: new Blob(["fixture audio"], { type: this.mimeType }) }));
        this.dispatchEvent(new Event("stop"));
      }
    }
    window.MediaRecorder = FixtureRecorder;
  });
  const viewports = [
    { name: "mobile", width: 390, height: 844 },
    { name: "tablet", width: 768, height: 1024 },
    { name: "desktop", width: 1440, height: 900 },
  ];
  page.on("pageerror", error => consoleErrors.push(error.message));
  page.on("console", message => {
    if (message.type() === "error") consoleErrors.push(message.text());
  });
  page.on("response", response => {
    if (response.status() >= 400) failedRequests.push({ url: response.url(), status: response.status() });
  });

  async function capture(viewport, state, heading) {
    const target = page.getByRole("heading", { name: heading, exact: true });
    await target.waitFor({ state: "visible" });
    await page.getByTestId("oliver-scroll").evaluate(node => { node.scrollTop = 0; });
    const sizing = await page.evaluate(() => ({
      clientWidth: document.documentElement.clientWidth,
      scrollWidth: document.documentElement.scrollWidth,
      viewport: !!document.querySelector('meta[name="viewport"]'),
    }));
    assert(sizing.clientWidth >= sizing.scrollWidth);
    assert(sizing.viewport);
    const screenshot = `${viewport}-${state}.png`;
    await page.screenshot({ path: `${output}/${screenshot}`, fullPage: true });
    checks.push({
      route: "/", viewport, state, settled: "networkidle+visible",
      consoleErrors: [...consoleErrors], failedRequests: [...failedRequests],
      assertions: [
        { kind: "visible", target: heading, ok: true },
        { kind: "noOverflow", actual: sizing, ok: true },
      ],
      screenshot,
    });
  }

  for (const viewport of viewports) {
    await page.setViewportSize({ width: viewport.width, height: viewport.height });
    const response = await page.goto(baseUrl, { waitUntil: "networkidle" });
    assert.equal(response.status(), 200);
    await capture(viewport.name, "default", "Pair this device");
  }

  const host = "https://oliver.fixture.test";
  await page.unroute(`${host}/v1/**`);
  const owner = "1f4599e0-8173-42dc-8519-74d2818542ba";
  const device = "a0c3fb2d-6780-47bb-a581-5e5a94a1409f";
  const target = "ac4955f8-ec22-44d8-a2c3-c88b0769fa06";
  const invitation = {
    owner_id: owner, invitation_id: "d7cd41a5-c8e5-41c0-9e83-0bbf9f763f23",
    role: "owner_client", invitation_secret: "aa".repeat(32),
  };
  const auth = `${owner}.${device}.${"bb".repeat(32)}`;
  const commands = new Map();
  const submissions = [];
  let point = 0;
  let approved = false;
  let dropAcknowledgement = false;
  let revoked = false;
  let acknowledge;
  let received;
  const heldSubmission = new Promise(resolve => { received = resolve; });
  let voiceRequests = 0;
  let speechReply = "Please open Notepad.";
  const headers = {
    "access-control-allow-origin": baseUrl,
    "access-control-allow-headers": "authorization,content-type",
    "access-control-allow-methods": "GET,POST,OPTIONS",
  };
  await page.route(`${host}/v1/**`, async route => {
    const request = route.request();
    const endpoint = new URL(request.url()).pathname;
    const respond = (json, status = 200) => route.fulfill({ status, json, headers });
    if (request.method() === "OPTIONS") return route.fulfill({ status: 204, headers });
    if (endpoint === "/v1/pairing/claim") {
      assert.match(request.postDataJSON().claim_secret, /^[a-f0-9]{64}$/);
      return respond({ confirmation_code: "a14cb041d9fe", invitation_id: invitation.invitation_id });
    }
    if (endpoint === "/v1/pairing/complete") {
      return approved
        ? respond({ state: "paired", device_id: device, credential: auth })
        : respond({ state: "awaiting_host_confirmation" }, 202);
    }
    assert.equal(request.headers().authorization, `Bearer ${auth}`);
    if (revoked) return respond({}, 401);
    if (endpoint === "/v1/claude/runs") return respond({ enabled: false, runs: [] });
    if (endpoint === "/v1/voice/transcribe") {
      assert.equal(request.method(), "POST");
      assert.equal(request.headers()["content-type"], "audio/webm");
      assert.equal(request.postData(), "fixture audio");
      voiceRequests++;
      return respond({ text: speechReply });
    }
    if (endpoint === "/v1/executors") return respond([target]);
    if (endpoint === "/v1/tasks" && request.method() === "GET") return respond([...commands.values()].reverse());
    if (endpoint === "/v1/tasks") {
      const payload = request.postDataJSON();
      submissions.push(payload.request_id);
      assert.equal(payload.executor_id, target);
      assert.equal(payload.kind, "open_notepad");
      let task = commands.get(payload.request_id);
      if (!task) {
        const accepted = Date.now() + point;
        task = {
          task_id: `5b00b37e-2d67-4bb3-889f-0dc56790b25${point++}`,
          state: "waiting_for_device", accepted_unix_ms: accepted, expires_unix_ms: accepted + 3_600_000,
        };
        commands.set(payload.request_id, task);
      }
      if (dropAcknowledgement) {
        dropAcknowledgement = false;
        return route.abort("connectionfailed");
      }
      if (acknowledge === null) await new Promise(resolve => { acknowledge = resolve; received(); });
      return respond(task);
    }
    if (endpoint.endsWith("/cancel")) {
      const task = [...commands.values()].find(item => endpoint.includes(item.task_id));
      task.state = "cancelled";
      return respond(task);
    }
    throw new Error(`Unexpected fixture endpoint ${endpoint}`);
  });

  const button = name => page.getByRole("button", { name, exact: true });
  await page.setViewportSize({ width: 390, height: 844 });
  await page.getByRole("textbox", { name: "Host address" }).fill("https://unsafe.example/?token=no");
  await button("Request pairing").click();
  await page.getByRole("alert").getByText("Enter your Oliver host address, starting with https://.").waitFor();
  await page.getByRole("textbox", { name: "Host address" }).fill(host);
  await page.getByRole("textbox", { name: "Pairing invitation" }).fill(JSON.stringify(invitation));
  await button("Request pairing").click();
  await page.getByText("A14CB041D9FE", { exact: true }).waitFor();
  await button("Check approval").click();
  await page.getByText("Still waiting for the host to approve this code.").waitFor();
  await page.waitForLoadState("networkidle");
  await capture("mobile", "approval", "Approve on the host");
  approved = true;
  await button("Check approval").click();
  await page.getByText("Host connected", { exact: true }).waitFor();
  await page.getByText("No recent tasks", { exact: true }).waitFor();
  await button("Record voice command").click();
  await page.getByText("Recording · up to 10 seconds").waitFor();
  await capture("mobile", "recording", "Task console");
  await button("Discard recording").click();
  await button("Record voice command").waitFor();
  assert.equal(voiceRequests, 0);
  assert.equal(await page.evaluate(() => window.oliverAudioFixture.closed), 1);
  await button("Record voice command").click();
  await button("Stop recording").click();
  await button("Transcribe recording").waitFor();
  await capture("mobile", "recorded", "Task console");
  assert.equal(voiceRequests, 0);
  await button("Transcribe recording").click();
  await page.getByText("Review the transcript before sending.").waitFor();
  const command = page.getByRole("textbox", { name: "Command" });
  assert.equal(await command.inputValue(), "Please open Notepad.");
  assert.equal(voiceRequests, 1);
  assert.equal(commands.size, 0);
  for (const viewport of viewports) {
    await page.setViewportSize({ width: viewport.width, height: viewport.height });
    await capture(viewport.name, "transcript", "Task console");
  }
  await page.setViewportSize({ width: 390, height: 844 });
  await command.fill("Close Notepad");
  await button("Send task").click();
  await page.getByText("The available command is “Open Notepad.”").waitFor();
  assert.equal(commands.size, 0);
  await command.fill("Please open Notepad.");
  await button("Send task").click();
  await page.getByText("Waiting for laptop", { exact: true }).waitFor();
  await button("Cancel task").click();
  await page.getByText("Cancelled", { exact: true }).waitFor();
  await button("Use Open Notepad").click();
  await button("Send task").click();
  await page.getByText("Waiting for laptop", { exact: true }).waitFor();
  const completed = [...commands.values()].at(-1);
  completed.state = "succeeded";
  completed.result = "opened";
  await button("Refresh tasks").click();
  await page.getByText("Windows verified an open Notepad window.", { exact: true }).waitFor();
  for (const viewport of viewports) {
    await page.setViewportSize({ width: viewport.width, height: viewport.height });
    await page.waitForLoadState("networkidle");
    await capture(viewport.name, "tasks", "Task console");
  }

  await page.setViewportSize({ width: 390, height: 844 });
  await page.evaluate(() => { window.oliverAudioFixture.deny = true; });
  await button("Record voice command").click();
  await page.getByText("Allow microphone access in your browser or type your command.").waitFor();
  assert.equal(await command.isEditable(), true);
  await page.evaluate(() => { window.oliverAudioFixture.deny = false; });
  speechReply = "";
  await button("Record voice command").click();
  await button("Stop recording").click();
  await button("Transcribe recording").click();
  await page.getByText("Oliver couldn’t hear a short command. Try again or type it.").waitFor();
  assert.equal(await command.isEditable(), true);

  await button("Record voice command").click();
  await button("Transcribe recording").waitFor({ timeout: 12000 });
  await button("Discard recording").click();
  await button("Record voice command").waitFor();
  assert.equal(voiceRequests, 2);

  await button("Record voice command").click();
  await button("Stop recording").waitFor();
  await page.evaluate(() => {
    Object.defineProperty(document, "visibilityState", { configurable: true, value: "hidden" });
    document.dispatchEvent(new Event("visibilitychange"));
  });
  await button("Record voice command").waitFor();
  assert.equal(await page.evaluate(() => window.oliverAudioFixture.closed), 5);
  assert.equal(voiceRequests, 2);
  await page.evaluate(() => {
    Reflect.deleteProperty(document, "visibilityState");
    document.dispatchEvent(new Event("visibilitychange"));
  });
  dropAcknowledgement = true;
  await button("Use Open Notepad").click();
  await button("Send task").click();
  await page.getByText("Submission unconfirmed.", { exact: false }).waitFor();
  await button("Retry submission").click();
  await page.getByText("Waiting for laptop", { exact: true }).waitFor();
  assert.equal(commands.size, 3);
  assert.equal(submissions.at(-1), submissions.at(-2));

  revoked = true;
  await button("Refresh tasks").click();
  await page.getByText("Access revoked", { exact: true }).waitFor();
  await page.getByText("No recent tasks", { exact: true }).waitFor();
  assert.equal(await page.getByText("Target · Windows laptop").count(), 0);
  revoked = false;
  await button("Refresh tasks").click();
  await page.getByText("Host connected", { exact: true }).waitFor();
  acknowledge = null;
  await button("Use Open Notepad").click();
  await button("Send task").click();
  await heldSubmission;
  await page.getByRole("tab", { name: "Claude" }).click();
  await page.getByRole("tab", { name: "Windows" }).click();
  await button("Disconnect app").click();
  await button("Confirm disconnect").click();
  await button("Request pairing").waitFor();
  const lateResponse = page.waitForResponse(r => r.request().method() === "POST" && r.url().endsWith("/v1/tasks"));
  acknowledge();
  await (await lateResponse).finished();
  await page.waitForLoadState("networkidle");
  await button("Request pairing").waitFor();

  const finalErrors = checks.flatMap(check => check.consoleErrors);
  const finalFailures = checks.flatMap(check => check.failedRequests);
  const evidence = {
    verdict: finalErrors.length || finalFailures.length ? "FAIL" : "PASS",
    producer: "playwright-mcp", baseUrl, startedAt, finishedAt: new Date().toISOString(), checks,
  };
  assert.deepEqual(finalErrors, []);
  assert.deepEqual(finalFailures, []);
  return { evidence, flows: ["host approval", "voice review", "duration cap, discard and background cleanup",
    "permission and silence fallback", "task cancellation", "verified result", "same-ID retry"], output };
}
