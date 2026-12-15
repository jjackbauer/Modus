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
  let page;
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
    page = await context.newPage();
    await page.goto(url);
    await page.getByRole('textbox', { name: 'Requirement', exact: true }).waitFor();
    await page.getByRole('button', { name: 'Submit task', exact: true }).waitFor();
    await page.screenshot({ path: path.join(dir, 'operator.png'), fullPage: true });
    console.log('Operator UI startup and browser controls verified');
    stage = 'rust-requirement-intake';
    const requirement = "---\ntitle: Local Rust desktop task manager\nsupportedClass: rust-desktop\n---\n\nBuild a small visually distinct desktop task manager written in Rust for Windows and Linux. Local-only, no cloud sync.\n\n## Acceptance expectations\n- The app launches into a usable graphical desktop interface on Windows and Linux.\n- Users create, edit, complete, reopen and delete tasks from that interface.\n- Users group tasks into projects or lists, assign due dates and priorities, and filter active/completed tasks and by project.\n- Task data persists locally across application restarts.\n- Invalid input produces clear feedback without corrupting data.\n- Both native platform artifacts build and run, and the GUI behavior is independently verified on each OS.";
    writeFileSync(path.join(dir, 'requirement.md'), requirement);
    await page.getByRole('textbox', { name:'Requirement', exact:true }).fill(requirement);
    await page.getByRole('button', { name:'Submit task', exact:true }).click();
    // Wait through actual browser locators, not page-evaluated JavaScript (CSP must remain enforced).
    await page.locator('#submission-result').filter({hasText: /"accepted"|"error"|Error/}).waitFor();
    await page.locator('#submit:enabled').waitFor();
    const response=await page.locator('#submission-result').innerText();
    writeFileSync(path.join(dir, 'submission-result.txt'), response);
    await page.screenshot({path:path.join(dir,'intake.png'),fullPage:true});
    console.log('UI submission result: '+response);
    let submission;
    try { submission=JSON.parse(response); } catch { throw new Error('UI did not return a structured intake result: '+response); }
    if(!submission.accepted || !submission.workItemId)throw new Error('Rust requirement refused through actual operator UI: '+response);
    await page.getByRole('cell',{name:submission.workItemId,exact:true}).waitFor();
    console.log('Durable Rust work item visible: '+submission.workItemId);
    stage='desktop-contract-proposal';
    await page.getByRole('button',{name:'Run until idle',exact:true}).click();
    await page.locator('#run-result').filter({hasText: /"exitCode"/}).waitFor({timeout:120000});
    await page.locator('#run:enabled').waitFor();
    const runResult=await page.locator('#run-result').innerText();
    writeFileSync(path.join(dir,'proposal-run-result.txt'),runResult);
    const run=JSON.parse(runResult);
    if(run.exitCode!==0)throw new Error('Factory run refused: '+runResult);
    await page.getByRole('button',{name:'Show contract',exact:true}).click();
    await page.locator('#evidence').filter({hasText: /"proposalDigest"|"error"/}).waitFor();
    const proposalText=await page.locator('#evidence').innerText();
    writeFileSync(path.join(dir,'proposal.json'),proposalText);
    await page.screenshot({path:path.join(dir,'desktop-contract.png'),fullPage:true});
    console.log('Inspected desktop contract: '+proposalText);
    const proposal=JSON.parse(proposalText);
    if(!proposal.executable) throw new Error('Executable desktop contract absent; stopped before approval: '+proposalText);
    writeFileSync(path.join(dir,'result.json'),JSON.stringify({
      stage,status:'passed',workItemId:submission.workItemId,scope:'Executable proposal observed; no task completion or Rust product proven'
    },null,2));
  } catch(error) {
    writeFileSync(path.join(dir, 'result.json'), JSON.stringify({stage, status:'failed', error:String(error)}, null, 2));
    console.error(error);
    process.exitCode = 1;
  } finally {
    if (page && process.exitCode) await page.screenshot({path:path.join(dir,'failure.png'),fullPage:true}).catch(()=>{});
    if (context) await context.tracing.stop({ path: path.join(dir, 'browser-trace.zip') });
    if (browser) await browser.close();
    if (child.exitCode === null && child.signalCode === null) child.kill();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
