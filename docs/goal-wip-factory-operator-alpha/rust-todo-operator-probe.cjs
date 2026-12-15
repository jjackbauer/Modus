// First vertical slice: live Factory binary, real isolated Git repository and browser.
// This is a prerequisite probe, NOT end-to-end product acceptance.
const { spawn, execFileSync } = require('node:child_process');
const { mkdirSync, mkdtempSync, writeFileSync, appendFileSync } = require('node:fs');
const { tmpdir } = require('node:os');
const path = require('node:path');
const { chromium } = require('playwright');

(async () => {
  const dir = path.resolve('artifacts/factory-rust-todo-e2e');
  mkdirSync(dir, { recursive: true });
  const workspace = mkdtempSync(path.join(tmpdir(), 'factory-operator-'));
  const repo = path.join(workspace, 'candidate');
  mkdirSync(repo);
  const git = (...args) => execFileSync('git', args, { cwd: repo, stdio: 'pipe' });
  git('init', '-b', 'main');
  git('-c', 'user.name=Factory E2E','-c','user.email=factory-e2e@example.invalid',
      'commit', '--allow-empty', '-m', 'Empty delivery target');
  const host = path.resolve('WIP/Wip.Factory.Host/bin/Debug/net10.0/Wip.Factory.Host.dll');
  const port = 18147;
  const url = 'http://127.0.0.1:' + port;
  const child = spawn('dotnet', [host, 'factory', 'ui', '--repo', repo,
    '--control-root', path.join(workspace,'control'), '--port', String(port)], { windowsHide: true });
  const record = (stream, data) => appendFileSync(path.join(dir, 'host-' + stream + '.log'), data);
  child.stdout.on('data', data => record('stdout', data));
  child.stderr.on('data', data => record('stderr', data));
  let terminal = null;
  child.once('error', error => { terminal = String(error); });
  child.once('exit', (code, signal) => { terminal = 'exit=' + code + ' signal=' + signal; });
  let browser;
  let context;
  let stage = 'operator-ui-startup';
  try {
    let ready = false;
    for (let i = 0; i < 60; i++) {
      if (terminal !== null) throw new Error('Actual factory UI process exited: ' + terminal);
      try {
        const response = await fetch(url, { signal: AbortSignal.timeout(1000) });
        if (response.ok) { ready = true; break; }
      } catch {}
      await new Promise(resolve => setTimeout(resolve, 500));
    }
    if (!ready) throw new Error('Factory UI did not become ready');
    stage = 'operator-ui-browser';
    browser = await chromium.launch({ headless: true });
    context = await browser.newContext();
    await context.tracing.start({ screenshots: true, snapshots: true });
    const page = await context.newPage();
    await page.goto(url);
    await page.getByRole('textbox', { name: 'Requirement', exact: true }).waitFor();
    await page.getByRole('button', { name: 'Submit task', exact: true }).waitFor();
    await page.screenshot({ path: path.join(dir, 'operator.png'), fullPage: true });
    writeFileSync(path.join(dir, 'result.json'), JSON.stringify({
      stage, status:'passed', scope:'UI prerequisite only; no task completion or Rust product proven'
    }, null, 2));
  } catch(error) {
    writeFileSync(path.join(dir, 'result.json'), JSON.stringify({stage, status:'failed', error:String(error)}, null, 2));
    console.error(error);
    process.exitCode = 1;
  } finally {
    if (context) await context.tracing.stop({ path: path.join(dir, 'browser-trace.zip') });
    if (browser) await browser.close();
    if (child.exitCode === null && child.signalCode === null) child.kill();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
