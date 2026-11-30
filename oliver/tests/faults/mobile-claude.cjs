async page => {
  function assert(ok, message) { if (!ok) throw new Error(message); }
  const baseUrl = "http://localhost:19006";
  const output = ".expo/oliver-ui";
  const host = "https://claude.fixture.test";
  const startedAt = new Date().toISOString();
  const owner = "d2d6b975-2dcb-49a5-9941-75deaf4a251c";
  const device = "353476a2-9132-4b10-b263-b302cebeb5d4";
  const credential = `${owner}.${device}.${"bb".repeat(32)}`;
  const invitation = { owner_id: owner, invitation_id: "4d49a1a5-c21b-4cc6-acd7-52e5c62cb028",
    role: "owner_client", invitation_secret: "aa".repeat(32) };
  const runs = new Map();
  const submissions = [];
  const replies = new Map();
  const replyAttempts = [];
  const failures = [];
  const errors = [];
  const checks = [];
  let enabled = true;
  let dropReply = false;
  const longPrompt = "Write a friendly project update for the launch team, explaining the new schedule and asking everyone to confirm that they can attend.";
  let transcript = longPrompt;

  await page.addInitScript(() => {
    if (window.oliverClaudeAudio) return;
    const fixture = window.oliverClaudeAudio = { spoken: [], utterance: null };
    Object.defineProperty(window, "speechSynthesis", { configurable: true, value: {
      speak(utterance) { fixture.spoken.push(utterance.text); fixture.utterance = utterance; },
      cancel() { fixture.utterance?.onerror?.(new Event("error")); fixture.utterance = null; },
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
  page.on("pageerror", error => errors.push(error.message));
  page.on("console", message => { if (message.type() === "error") errors.push(message.text()); });
  page.on("response", response => { if (response.status() >= 400) failures.push(response.url()); });

  const headers = { "access-control-allow-origin": baseUrl, "access-control-allow-headers": "authorization,content-type",
    "access-control-allow-methods": "GET,POST,OPTIONS" };
  await page.route(`${host}/v1/**`, async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname;
    const reply = (json, status = 200) => route.fulfill({ status, json, headers });
    if (request.method() === "OPTIONS") return route.fulfill({ status: 204, headers });
    if (path === "/v1/pairing/claim") return reply({ confirmation_code: "a14cb041d9fe", invitation_id: invitation.invitation_id });
    if (path === "/v1/pairing/complete") return reply({ state: "paired", device_id: device, credential });
    assert(request.headers().authorization === `Bearer ${credential}`, "Request was missing paired authorization.");
    if (path === "/v1/tasks") return reply([]);
    if (path === "/v1/executors") return reply([]);
    if (path === "/v1/voice/transcribe") {
      assert(request.postData() === "fixture audio", "Claude did not send the recorded clip for transcription.");
      return reply({ text: transcript });
    }
    if (path.endsWith("/reply")) {
      const id = path.split("/").at(-2);
      const run = [...runs.values()].find(run => run.run_id === id);
      const answer = request.postDataJSON();
      replyAttempts.push(answer);
      assert(run && answer.turn === 1 && answer.answer === "The audience is the launch team.", "Reply targeted the wrong question.");
      const replayed = replies.has(answer.request_id);
      if (!replayed) {
        assert(run.can_reply && run.state === "needs_input", "Reply attempted on a finished question.");
        replies.set(answer.request_id, answer);
        Object.assign(run, { state: "running", can_reply: false, turn: 2, output: undefined });
      }
      if (dropReply) { dropReply = false; return route.abort("connectionfailed"); }
      return reply(run, replayed ? 200 : 202);
    }
    assert(path === "/v1/claude/runs", `Unexpected request ${path}.`);
    if (request.method() === "GET") return reply({ enabled, runs: [...runs.values()].reverse() });
    const draft = request.postDataJSON();
    submissions.push(draft);
    const existing = runs.get(draft.request_id);
    const run = existing ?? { run_id: `a66d4eaf-ff84-464c-87f2-3315b7ac693${runs.size}`,
      title: draft.title, state: "running", turn: 1, can_reply: false };
    runs.set(draft.request_id, run);
    if (dropReply) { dropReply = false; return route.abort("connectionfailed"); }
    return reply(run, existing ? 200 : 202);
  });

  const button = name => page.getByRole("button", { name, exact: true });
  const tab = name => page.getByRole("tab", { name, exact: true });
  const field = name => page.getByRole("textbox", { name, exact: true });
  const newest = () => [...runs.values()].at(-1);
  const row = run => page.getByTestId(`claude-run-${run.run_id}`);
  async function speak(label, input, text) {
    await button(label).click();
    await button("Stop recording").click();
    await button("Transcribe recording").click();
    await page.getByText("Review the transcript before sending.").waitFor();
    assert(await field(input).inputValue() === text, "The transcript did not reach its target field.");
  }

  async function capture(viewport, state, selector, label) {
    await selector.waitFor({ state: "visible" });
    await page.getByTestId("oliver-scroll").evaluate(node => { node.scrollTop = 0; });
    await selector.scrollIntoViewIfNeeded();
    const bounds = await page.evaluate(() => ({
      clientWidth: document.documentElement.clientWidth, scrollWidth: document.documentElement.scrollWidth,
    }));
    assert(bounds.clientWidth >= bounds.scrollWidth, "Claude screen overflows horizontally.");
    const screenshot = `claude-${viewport}-${state}.png`;
    await page.screenshot({ path: `${output}/${screenshot}` });
    checks.push({ route: "/", state, viewport, settled: "networkidle+visible", screenshot,
      consoleErrors: [...errors], failedRequests: [...failures],
      assertions: [{ kind: "visible", target: label, ok: true }, { kind: "noOverflow", actual: bounds, ok: true }] });
  }

  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(baseUrl, { waitUntil: "networkidle" });
  await field("Host address").fill(host);
  await field("Pairing invitation").fill(JSON.stringify(invitation));
  await button("Request pairing").click();
  await button("Check approval").click();
  await tab("Claude").click();
  await page.getByText("No recent runs.", { exact: true }).waitFor();
  assert(await button("Send to Claude").isDisabled(), "An empty run was allowed.");
  await capture("mobile", "new", page.getByRole("heading", { name: "New run" }), "New run");

  await field("Run name").fill("Draft the launch note");
  await speak("Record prompt", "Prompt", longPrompt);
  assert(submissions.length === 0, "Recording a prompt sent it to Claude.");
  await field("Prompt").fill("Write a short update with the launch date.");
  await field("Required phrase (optional)").fill("launch date");
  await button("Send to Claude").click();
  await page.getByText("Running", { exact: true }).waitFor();
  const completed = newest();
  const answer = "Your draft includes the launch date.";
  assert(runs.size === 1 && submissions[0].required_text === "launch date", "The request was not submitted once.");
  Object.assign(completed, { state: "completed", output: answer, assessment: true });
  await button("Refresh runs").click();
  await row(completed).getByText(answer, { exact: true }).waitFor();
  await row(completed).getByText("Required phrase found.", { exact: true }).waitFor();
  for (const viewport of [{ name: "mobile", width: 390, height: 844 },
    { name: "tablet", width: 768, height: 1024 }, { name: "desktop", width: 1440, height: 900 }]) {
    await page.setViewportSize({ width: viewport.width, height: viewport.height });
    await capture(viewport.name, "result", row(completed).getByText(answer, { exact: true }), "Claude answer");
  }
  await button("Read summary").click();
  assert(await page.evaluate(() => window.oliverClaudeAudio.spoken.at(-1)) ===
    "Answer received. Required phrase found. Your draft includes the launch date.", "The readout did not include the outcome and excerpt.");
  await button("Stop reading").click();

  await page.setViewportSize({ width: 390, height: 844 });
  await field("Run name").fill("Audience question");
  await field("Prompt").fill("Draft a message for the audience.");
  await button("Send to Claude").click();
  await page.getByText("Running", { exact: true }).waitFor();
  const clarified = newest();
  Object.assign(clarified, { state: "needs_input", output: "Who is the audience?", can_reply: true });
  await button("Refresh runs").click();
  await row(clarified).getByText("Needs input", { exact: true }).waitFor();
  await row(clarified).getByText("Who is the audience?", { exact: true }).waitFor();
  await capture("mobile", "clarification", field("Reply to Claude"), "Reply to Claude");
  transcript = "The audience is the release team.";
  await speak("Record reply", "Reply to Claude", transcript);
  assert(await field("Prompt").inputValue() === "" && replyAttempts.length === 0, "Dictating an answer submitted it or changed the prompt.");
  await field("Reply to Claude").fill("The audience is the launch team.");
  dropReply = true;
  await button("Send reply").click();
  await page.getByText("Submission unconfirmed.", { exact: false }).waitFor();
  await tab("Windows").click();
  await page.getByRole("heading", { name: "Task console" }).waitFor();
  await tab("Claude").click();
  await button("Retry reply").click();
  await row(clarified).getByText("Running", { exact: true }).waitFor();
  assert(runs.size === 2 && replies.size === 1 && JSON.stringify(replyAttempts.at(-2)) === JSON.stringify(replyAttempts.at(-1)),
    "Retry changed the reply or created another run.");
  Object.assign(clarified, { state: "completed", output: "Here is a draft for the launch team." });
  await button("Refresh runs").click();
  await row(clarified).getByText(clarified.output, { exact: true }).waitFor();

  Object.assign(clarified, { state: "incomplete", output: undefined, reason: "generation_limit" });
  enabled = false;
  await button("Refresh runs").click();
  await row(clarified).getByText("Claude reached a generation limit before finishing.", { exact: true }).waitFor();
  await page.getByText("Claude is unavailable on this host. You can review previous runs.", { exact: true }).waitFor();
  assert(await button("Send to Claude").isDisabled(), "A disabled provider could still start a run.");
  assert(checks.every(check => !check.consoleErrors.length && !check.failedRequests.length), "Unexpected errors in Claude views.");
  return { evidence: { verdict: "PASS", producer: "playwright-mcp", baseUrl, startedAt,
    finishedAt: new Date().toISOString(), checks }, output,
    flows: ["voice prompt and review", "named run", "completion and phrase check", "spoken summary",
      "voice clarification reply", "same-ID reply retry across tabs", "incomplete response", "disabled provider"] };
}
