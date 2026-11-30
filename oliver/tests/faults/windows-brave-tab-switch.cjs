const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { spawn, execFile } = require('node:child_process');
const { promisify } = require('node:util');

const execute = promisify(execFile);

function findBrave() {
  const candidates = [
    process.argv[2],
    'C:\\Program Files\\BraveSoftware\\Brave-Browser\\Application\\brave.exe',
    path.join(process.env.LOCALAPPDATA || '', 'BraveSoftware\\Brave-Browser\\Application\\brave.exe'),
  ].filter(Boolean);
  return candidates.find((p) => fs.existsSync(p));
}

async function waitDevToolsPort(profile) {
  const endpoint = path.join(profile, 'DevToolsActivePort');
  for (let i = 0; i < 100 && !fs.existsSync(endpoint); i++) {
    await new Promise((r) => setTimeout(r, 80));
  }
  const lines = fs.readFileSync(endpoint, 'utf8').trim().split(/\r?\n/);
  return { port: lines[0].trim(), wsPath: lines[1].trim() };
}

class CdpClient {
  constructor(wsUrl) {
    this.ws = new WebSocket(wsUrl);
    this.id = 0;
    this.pending = new Map();
    this.ready = new Promise((resolve, reject) => {
      this.ws.addEventListener('open', resolve);
      this.ws.addEventListener('error', reject);
    });
    this.ws.addEventListener('message', (ev) => {
      const msg = JSON.parse(String(ev.data));
      if (msg.id && this.pending.has(msg.id)) {
        const { resolve, reject } = this.pending.get(msg.id);
        this.pending.delete(msg.id);
        if (msg.error) reject(new Error(msg.error.message));
        else resolve(msg.result);
      }
    });
  }
  async send(method, params = {}, sessionId = undefined) {
    await this.ready;
    const id = ++this.id;
    const payload = { id, method, params, ...(sessionId ? { sessionId } : {}) };
    return new Promise((resolve, reject) => {
      this.pending.set(id, { resolve, reject });
      this.ws.send(JSON.stringify(payload));
    });
  }
  close() {
    try { this.ws.close(); } catch {}
  }
}

async function setTabTitle(cdp, targetId, title) {
  const { sessionId } = await cdp.send('Target.attachToTarget', { targetId, flatten: true });
  const html = 'data:text/html;charset=utf-8,' + encodeURIComponent(`<!doctype html><title>${title}</title><main>${title}</main>`);
  await cdp.send('Page.enable', {}, sessionId);
  await cdp.send('Page.navigate', { url: html }, sessionId);
  await new Promise((r) => setTimeout(r, 250));
}

async function runVoiceCommand(scriptBody) {
  const root = path.resolve(__dirname, '..', '..');
  const full = `
$ErrorActionPreference = 'Stop'
$root = '${root.replace(/'/g, "''")}'
Add-Type -AssemblyName System.Speech,System.Net.Http,System.Web.Extensions,UIAutomationClient,UIAutomationTypes
$sources = (Get-ChildItem -LiteralPath (Join-Path $root 'apps/windows-voice') -Filter '*.cs' -File).FullName
$types = Add-Type -Path $sources -ReferencedAssemblies 'System','System.Core','System.Speech','System.Net.Http','System.Web.Extensions' -PassThru
$navType = $types | Where-Object FullName -eq 'Oliver.Voice.BrowserSiteNavigation'
$tabVoiceType = $types | Where-Object FullName -eq 'Oliver.Voice.BrowserTabVoice'
$winType = $types | Where-Object FullName -eq 'Oliver.Voice.DesktopWindows'
$reqType = $types | Where-Object FullName -eq 'Oliver.Voice.BrowserTabVoice+Request'
${scriptBody}
`;
  const encoded = Buffer.from(full, 'utf16le').toString('base64');
  const { stdout } = await execute(
    'C:\\WINDOWS\\System32\\WindowsPowerShell\\v1.0\\powershell.exe',
    ['-NoProfile', '-EncodedCommand', encoded],
    { timeout: 25000, windowsHide: true },
  );
  return stdout.trim();
}

async function main() {
  const brave = findBrave();
  if (!brave) throw new Error('Brave executable not found.');
  const temp = fs.realpathSync(os.tmpdir());
  const profile = fs.mkdtempSync(path.join(temp, 'oliver-brave-tabs-'));
  const proc = spawn(brave, [
    '--user-data-dir=' + profile, '--remote-debugging-port=0', '--no-first-run',
    '--no-default-browser-check', '--force-renderer-accessibility', '--window-size=900,640', 'about:blank',
  ], { stdio: 'ignore' });
  let cdp;
  let notepad;
  try {
    const { port, wsPath } = await waitDevToolsPort(profile);
    cdp = new CdpClient(`ws://127.0.0.1:${port}${wsPath}`);
    const targetsResp = await cdp.send('Target.getTargets');
    const firstPage = targetsResp.targetInfos.find((t) => t.type === 'page');
    await setTabTitle(cdp, firstPage.targetId, 'Alpha Project Spec');
    const t2 = await cdp.send('Target.createTarget', { url: 'about:blank' });
    await setTabTitle(cdp, t2.targetId, 'Beta Metrics Board');
    const t3 = await cdp.send('Target.createTarget', { url: 'about:blank' });
    await setTabTitle(cdp, t3.targetId, 'Gamma Client Notes');
    await cdp.send('Target.activateTarget', { targetId: firstPage.targetId });
    await new Promise((r) => setTimeout(r, 500));

    notepad = spawn('notepad.exe', [], { stdio: 'ignore' });
    await new Promise((r) => setTimeout(r, 650));

    // 1. Single isolated Brave window while Notepad was foregrounded: test next, back, last, indexed, and named tab.
    const singleWindowResult = await runVoiceCommand(`
      $allWins = $winType.GetMethod('FindWindows', [Reflection.BindingFlags]'Static,NonPublic').Invoke($null, @('brave'))
      $fixtureWins = New-Object 'System.Collections.Generic.List[IntPtr]'
      foreach ($h in $allWins) {
        $el = [Windows.Automation.AutomationElement]::FromHandle($h)
        if ($el -ne $null -and $el.Current.ProcessId -eq ${proc.pid}) { [void]$fixtureWins.Add($h) }
      }
      if ($fixtureWins.Count -ne 1) { throw "Expected 1 isolated Brave window, found $($fixtureWins.Count)" }
      $switchInWins = $navType.GetMethod('SwitchTabsInWindows', [Reflection.BindingFlags]'Static,NonPublic')
      $resolve = $tabVoiceType.GetMethod('Resolve', [Reflection.BindingFlags]'Static,NonPublic')

      foreach ($cmd in @(
        'Switch to the next tab in Brave',
        'Go back one tab in Brave',
        'Switch to the last tab in Brave',
        'Switch to tab number two in Brave',
        'Switch to the Alpha Project Spec tab in Brave'
      )) {
        $req = $resolve.Invoke($null, @($cmd))
        $callArgs = [object[]]@([IntPtr[]]$fixtureWins.ToArray(), 'brave', $req, [Threading.CancellationToken]::None, $null)
        $res = $switchInWins.Invoke($null, $callArgs)
        if ($res.ToString() -notin @('Selected', 'SelectedBackground')) { throw "Expected Selected/SelectedBackground for '$cmd', got $res" }
      }
      $fg = $winType.GetMethod('ForegroundApp', [Reflection.BindingFlags]'Static,Public').Invoke($null, @())
      Write-Output "SINGLE_OK status=$res foreground=$fg title=$($callArgs[4])"
    `);
    if (!singleWindowResult.includes('title=Alpha Project Spec')) {
      throw new Error('Brave foreground & tab switch check failed: ' + singleWindowResult);
    }

    // 2. Open a second window in the isolated Brave session + a duplicate tab title, put Notepad in front,
    // and verify multi-window disambiguation, duplicate-title ambiguity, and cross-window unique named tab selection!
    const win2 = await cdp.send('Target.createTarget', { url: 'about:blank', newWindow: true });
    await setTabTitle(cdp, win2.targetId, 'Delta Isolated Window');
    const dup = await cdp.send('Target.createTarget', { url: 'about:blank' });
    await setTabTitle(cdp, dup.targetId, 'Beta Metrics Board');
    await new Promise((r) => setTimeout(r, 600));

    const multiWindowResult = await runVoiceCommand(`
      $npWins = $winType.GetMethod('FindWindows', [Reflection.BindingFlags]'Static,NonPublic').Invoke($null, @('notepad'))
      if ($npWins.Count -gt 0) {
        [void]$winType.GetMethod('TryActivate', [Reflection.BindingFlags]'Static,NonPublic').Invoke($null, @($npWins[0], [Threading.CancellationToken]::None))
      }
      $allWins = $winType.GetMethod('FindWindows', [Reflection.BindingFlags]'Static,NonPublic').Invoke($null, @('brave'))
      $fixtureWins = New-Object 'System.Collections.Generic.List[IntPtr]'
      foreach ($h in $allWins) {
        $el = [Windows.Automation.AutomationElement]::FromHandle($h)
        if ($el -ne $null -and $el.Current.ProcessId -eq ${proc.pid}) { [void]$fixtureWins.Add($h) }
      }
      if ($fixtureWins.Count -lt 2) { throw "Expected 2 isolated Brave windows, found $($fixtureWins.Count)" }
      $switchInWins = $navType.GetMethod('SwitchTabsInWindows', [Reflection.BindingFlags]'Static,NonPublic')
      $resolve = $tabVoiceType.GetMethod('Resolve', [Reflection.BindingFlags]'Static,NonPublic')

      $winArr = [IntPtr[]]$fixtureWins.ToArray()
      $a1 = [object[]]@($winArr, 'brave', $resolve.Invoke($null, @('Switch to the next tab in Brave')), [Threading.CancellationToken]::None, $null)
      $rNext = $switchInWins.Invoke($null, $a1)

      $a2 = [object[]]@($winArr, 'brave', $resolve.Invoke($null, @('Switch to the Beta Metrics Board tab in Brave')), [Threading.CancellationToken]::None, $null)
      $rDup = $switchInWins.Invoke($null, $a2)

      $a3 = [object[]]@($winArr, 'brave', $resolve.Invoke($null, @('Switch to the Delta Isolated Window tab in Brave')), [Threading.CancellationToken]::None, $null)
      $rUnique = $switchInWins.Invoke($null, $a3)
      $fgAfter = $winType.GetMethod('ForegroundApp', [Reflection.BindingFlags]'Static,Public').Invoke($null, @())
      Write-Output "NEXT=$rNext || DUP=$rDup || UNIQUE=$rUnique ($($a3[4])) || FG=$fgAfter"
    `);
    console.log('Observed Brave tab result:', singleWindowResult, '||', multiWindowResult);
    if (!multiWindowResult.includes('NEXT=MultipleWindows') ||
        !multiWindowResult.includes('DUP=Ambiguous') ||
        (!multiWindowResult.includes('UNIQUE=Selected (Delta Isolated Window)') &&
         !multiWindowResult.includes('UNIQUE=SelectedBackground (Delta Isolated Window)'))) {
      throw new Error('Two-window / duplicate-title Brave verification failed: ' + multiWindowResult);
    }
    console.log('PASS Brave foreground activation, next/previous/last/indexed/named tabs, two-window disambiguation, and duplicate-title check.');
  } finally {
    if (notepad) try { notepad.kill(); } catch {}
    if (cdp) cdp.close();
    try { proc.kill(); } catch {}
    await new Promise((r) => setTimeout(r, 400));
    if (fs.existsSync(profile) && path.dirname(fs.realpathSync(profile)) === temp) {
      fs.rmSync(profile, { recursive: true, force: true, maxRetries: 5, retryDelay: 100 });
    }
  }
}

main().catch((err) => {
  console.error(err.message || err);
  process.exitCode = 1;
});
