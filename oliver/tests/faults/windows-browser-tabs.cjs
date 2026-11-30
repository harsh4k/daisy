const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { spawn, execFile } = require('node:child_process');
const { promisify } = require('node:util');
const { chromium } = require(process.env.OLIVER_PLAYWRIGHT_MODULE || 'playwright');

const execute = promisify(execFile);

async function run(brave) {
    if (!brave) throw new Error('Pass the absolute path to brave.exe.');
    const temp = fs.realpathSync(os.tmpdir());
    const profile = fs.mkdtempSync(path.join(temp, 'oliver-brave-fixture-'));
    const processHandle = spawn(brave, [
        '--user-data-dir=' + profile, '--remote-debugging-port=0', '--no-first-run',
        '--no-default-browser-check', '--force-renderer-accessibility', '--window-size=820,600', 'about:blank',
    ], { stdio: 'ignore' });
    let browser;
    try {
        const endpoint = path.join(profile, 'DevToolsActivePort');
        for (let i = 0; i < 100 && !fs.existsSync(endpoint); i++) {
            await new Promise(resolve => setTimeout(resolve, 80));
        }
        const port = fs.readFileSync(endpoint, 'utf8').split('\n')[0];
        browser = await chromium.connectOverCDP('http://127.0.0.1:' + port);
        const context = browser.contexts()[0];
        const page = context.pages()[0];
        await context.route(/https:\/\/www\.(?:youtube|netflix)\.com\//, route => route.fulfill({
            contentType: 'text/html', body: '<main>Signed-out browser fixture</main>',
        }));
        const session = await context.newCDPSession(page);
        const before = await session.send('Target.getTargetInfo');
        for (const [start, target] of [
            ['https://www.youtube.com/', 'https://www.youtube.com/results?search_query=Veritasium%20channel'],
            ['https://www.netflix.com/', 'https://www.netflix.com/search?q=Stranger%20Things'],
        ]) {
            await page.goto(start, { waitUntil: 'domcontentloaded' });
            await page.bringToFront();
            await session.send('Accessibility.enable');
            await session.send('Accessibility.getFullAXTree');
            await new Promise(resolve => setTimeout(resolve, 400));
            await execute('powershell.exe', ['-NoProfile', '-File', path.join(__dirname, 'windows-browser-tab.ps1'),
                '-BrowserPid', String(processHandle.pid), '-Target', target], { timeout: 20000, windowsHide: true });
            await page.waitForURL(target, { timeout: 4000 });
            const after = await session.send('Target.getTargetInfo');
            if (context.pages().length !== 1 || before.targetInfo.targetId !== after.targetInfo.targetId) {
                throw new Error('The browser created or replaced the tab.');
            }
            console.log('PASS selected Brave tab kept its target ID for ' + new URL(start).hostname);
        }
    } finally {
        if (browser) await browser.close();
        processHandle.kill();
        if (fs.existsSync(profile) && path.dirname(fs.realpathSync(profile)) === temp) {
            fs.rmSync(profile, { recursive: true, force: true, maxRetries: 5, retryDelay: 100 });
        }
    }
}

run(process.argv[2]).catch(error => {
    console.error(error.message);
    process.exitCode = 1;
});
