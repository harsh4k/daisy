async page => {
  function check(ok, message) { if (!ok) throw new Error(message); }
  const baseUrl = "http://localhost:19006";
  const host = "https://alerts.fixture.test";
  const output = ".expo/oliver-ui";
  const startedAt = new Date().toISOString();
  const owner = "d2d6b975-2dcb-49a5-9941-75deaf4a251c";
  const device = "353476a2-9132-4b10-b263-b302cebeb5d4";
  const credential = `${owner}.${device}.${"b1".repeat(32)}`;
  const token = "ExpoPushToken[fixture_mobile_alert]";
  const invitation = { owner_id: owner, invitation_id: "4d49a1a5-c21b-4cc6-acd7-52e5c62cb028",
    role: "owner_client", invitation_secret: "ac".repeat(32) };
  const recent = { run_id: "36a20c68-67f9-4349-9e79-e526f44260ab", title: "Recent work",
    state: "completed", output: "The latest unrelated output.", turn: 1, can_reply: false };
  const alerted = { run_id: "b28a9c7e-39d9-41a9-963b-6b67fe8b31d8", title: "Earlier plan",
    state: "needs_input", output: "Which day should we launch?", turn: 2, can_reply: true };
  const errors = [];
  const failures = [];
  const checks = [];
  const updates = [];
  let enabled = false;
  let detail = 0;
  let bridge = 0;

  await page.addInitScript(() => {
    window.oliverAlertFixture = { permitted: false, permissionRequests: 0, listener: null };
  });
  await page.route(url => url.origin === baseUrl && url.pathname.endsWith("/index.ts.bundle"), async route => {
    const response = await route.fetch();
    let source = await response.text();
    const webAdapter = /const phonePush = undefined;\s+function watchRunAlerts\(_onOpen\) \{\s+return \(\) => \{\};\s+\}(?=\s+\},\d+,\[\],"src\/notifications\/pushPlatform.ts"\);)/;
    check(webAdapter.test(source), "Metro did not include the web notification adapter.");
    bridge += 1;
    source = source.replace(webAdapter, () => `
      const phonePush = {
        enabledInSystem: async () => window.oliverAlertFixture.permitted,
        requestToken: async () => {
          window.oliverAlertFixture.permissionRequests++;
          return window.oliverAlertFixture.permitted ? ${JSON.stringify(token)} : null;
        }
      };
      function watchRunAlerts(onOpen) {
        window.oliverAlertFixture.listener = onOpen;
        return () => { window.oliverAlertFixture.listener = null; };
      }
    `);
    const headers = { ...response.headers() };
    delete headers["content-length"];
    delete headers["content-encoding"];
    await route.fulfill({ response, headers, body: source });
  });

  page.on("pageerror", error => errors.push(error.message));
  page.on("console", message => { if (message.type() === "error") errors.push(message.text()); });
  page.on("response", response => { if (response.status() >= 400) failures.push(response.url()); });
  const headers = { "access-control-allow-origin": baseUrl, "access-control-allow-headers": "authorization,content-type",
    "access-control-allow-methods": "GET,POST,OPTIONS" };
  await page.route(`${host}/v1/**`, async route => {
    const req = route.request();
    const path = new URL(req.url()).pathname;
    const reply = json => route.fulfill({ status: 200, json, headers });
    if (req.method() === "OPTIONS") return route.fulfill({ status: 204, headers });
    if (path === "/v1/pairing/claim") return reply({ confirmation_code: "a14cb041d9fe", invitation_id: invitation.invitation_id });
    if (path === "/v1/pairing/complete") return reply({ state: "paired", device_id: device, credential });
    check(req.headers().authorization === `Bearer ${credential}`, "Request lacked paired authorization.");
    if (path === "/v1/tasks" || path === "/v1/executors") return reply([]);
    if (path === "/v1/claude/runs") return reply({ enabled: true, runs: [recent] });
    if (path === `/v1/claude/runs/${alerted.run_id}`) {
      detail += 1;
      return reply(alerted);
    }
    check(path === "/v1/claude/alerts", `Unexpected route ${path}`);
    if (req.method() === "POST") {
      const body = req.postDataJSON();
      if ("token" in body) check(body.token === token, "Wrong Expo token.");
      else check(body.enabled === "off", "Wrong opt-out request.");
      updates.push(body);
      enabled = "token" in body;
    }
    return reply({ available: true, enabled });
  });
  const button = name => page.getByRole("button", { name, exact: true });
  const field = name => page.getByRole("textbox", { name, exact: true });
  const tab = name => page.getByRole("tab", { name, exact: true });
  async function capture(viewport, state, target, locator) {
    await locator.waitFor({ state: "visible" });
    await locator.scrollIntoViewIfNeeded();
    const hasOverflow = await page.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth);
    check(!hasOverflow, "The phone alert view overflows.");
    const screenshot = `push-${viewport}-${state}.png`;
    await page.screenshot({ path: `${output}/${screenshot}` });
    checks.push({ route: "/", state, viewport, settled: "networkidle+visible", screenshot,
      consoleErrors: [...errors], failedRequests: [...failures],
      assertions: [{ kind: "visible", target, ok: true }, { kind: "noOverflow", ok: true }] });
  }

  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(baseUrl, { waitUntil: "networkidle" });
  await field("Host address").fill(host);
  await field("Pairing invitation").fill(JSON.stringify(invitation));
  await button("Request pairing").click();
  await button("Check approval").click();
  await tab("Claude").click();
  await button("Phone alerts").click();
  const off = page.getByText("Off for this phone", { exact: true });
  await off.waitFor();
  check(bridge === 1 && updates.length === 0 &&
    (await page.evaluate(() => window.oliverAlertFixture.permissionRequests)) === 0, "Opening settings prompted or opted in automatically.");
  await capture("mobile", "default", "Off for this phone", off);
  await button("Turn on alerts").click();
  await page.getByText("Allow Oliver notifications in your phone settings.").waitFor();
  check(updates.length === 0, "Denied permission registered a token.");
  await page.evaluate(() => { window.oliverAlertFixture.permitted = true; });
  await button("Turn on alerts").click();
  const on = page.getByText("On for this phone", { exact: true });
  await on.waitFor();
  check(enabled && updates.length === 1, "Enabling alerts did not register exactly one token.");

  for (const viewport of [{ name: "desktop", width: 1440, height: 900 }, { name: "tablet", width: 768, height: 1024 }]) {
    await page.setViewportSize({ width: viewport.width, height: viewport.height });
    await capture(viewport.name, "default", "On for this phone", on);
  }
  await page.setViewportSize({ width: 390, height: 844 });
  await tab("Windows").click();
  await page.getByRole("heading", { name: "Task console" }).waitFor();
  await page.evaluate(runId => window.oliverAlertFixture.listener({ runId }), alerted.run_id);
  const question = page.getByTestId(`claude-run-${alerted.run_id}`).getByText(alerted.output, { exact: true });
  await question.waitFor();
  check(detail >= 1, "Alert did not fetch its run.");
  const positions = await page.evaluate(() => {
    const headings = [...document.querySelectorAll('[role="heading"]')].map(node => node.textContent);
    return { history: headings.indexOf("Recent runs"), composer: headings.indexOf("New run") };
  });
  check(positions.history >= 0 && positions.history < positions.composer, "The tapped run did not take priority on phone.");
  await capture("mobile", "alert-open", alerted.output, question);
  await button("Turn off alerts").click();
  await off.waitFor();
  check(!enabled && updates.length === 2, "Opting out did not clear the host registration.");
  check(!errors.length && !failures.length, "Unexpected browser errors during alert flows.");
  return { evidence: { verdict: "PASS", producer: "playwright-mcp", baseUrl, startedAt,
    finishedAt: new Date().toISOString(), checks }, output,
    flows: ["opt-in is explicit", "permission denial", "enable on this phone", "notification opens a run outside recent history", "opt-out"] };
}
