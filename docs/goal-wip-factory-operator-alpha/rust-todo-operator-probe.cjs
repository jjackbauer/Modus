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
    const original = "---\ntitle: Local Rust desktop task manager\nsupportedClass: rust-desktop\n---\n\nBuild a small visually distinct desktop task manager written in Rust for Windows and Linux. Local-only, no cloud sync.\n\n## Acceptance expectations\n- The app launches into a usable graphical desktop interface on Windows and Linux.\n- Users create, edit, complete, reopen and delete tasks from that interface.\n- Users group tasks into projects or lists, assign due dates and priorities, and filter active/completed tasks and by project.\n- Task data persists locally across application restarts.\n- Invalid input produces clear feedback without corrupting data.\n- Both native platform artifacts build and run, and the GUI behavior is independently verified on each OS.";
    const requirement = original + '\n\nKeyboard access for automated native GUI verification, alongside ordinary visible controls: ' +
      'Show the heading Tasks. Ctrl+N opens a blank task. Ctrl+E edits the selected task. ' +
      'Focus title, then Tab through project, ISO date and priority (high or low), Enter saves, Esc cancels. ' +
      'Show title, project, date and priority in list rows. Select the first visible row by default, or the newly saved row. ' +
      'Space toggles, Delete removes the selection. Ctrl+1/2/3 show all/active/completed. ' +
      'Ctrl+F focuses a project filter field, Enter applies, empty resets. ' +
      'Show Required for empty title. Use readable, high contrast text. Start with no sample data. ' +
      'Build one native Cargo executable for each OS.';
    const create=(title,project,date,priority)=>['key:ctrl+n','type:'+title,'key:tab','type:'+project,
      'key:tab','type:'+date,'key:tab','type:'+priority,'key:enter'];
    const plan={schemaVersion:1,supportedClass:'rust-desktop',desktop:[
      ['see:Tasks'],
      [...create('orchard','garden','2031-04-22','high'),'see:orchard',
       'key:ctrl+e','key:ctrl+a','type:harvest','key:enter','absent:orchard','see:harvest',
       'key:space','key:ctrl+3','see:harvest','key:ctrl+2','absent:harvest','see:Tasks',
       'key:ctrl+3','key:space','key:ctrl+2','see:harvest','key:delete','key:ctrl+1','absent:harvest','see:Tasks'],
      [...create('apples','garden','2031-04-22','high'),'see:apples','see:garden','see:2031-04-22','see:high',
       ...create('ledger','office','2032-05-23','low'),'see:ledger','see:office','see:2032-05-23','see:low',
       'key:ctrl+f','type:garden','key:enter','absent:ledger','see:apples',
       'key:ctrl+f','key:ctrl+a','type:office','key:enter','absent:apples','see:ledger',
       'key:space','key:ctrl+2','absent:ledger','see:Tasks','key:ctrl+3','see:ledger',
       'key:ctrl+f','key:ctrl+a','key:delete','key:enter','key:ctrl+1','see:apples','see:ledger'],
      ['restart','key:ctrl+1','absent:harvest','see:apples','see:ledger','see:2031-04-22','see:high',
       'key:ctrl+3','absent:apples','see:ledger','see:office','see:2032-05-23','see:low',
       'key:ctrl+2','absent:ledger','see:apples','see:garden'],
      ['key:ctrl+n','key:enter','see:Required','key:esc','key:ctrl+1','see:apples','see:ledger'],
      ['restart','key:ctrl+1','absent:harvest','see:apples','see:ledger','see:Tasks']
    ].map((steps,i)=>({id:'AC-'+(i+1),steps}))};
    // System.Text.Json's default encoder escapes plus signs in keyboard chords.
    const contract=JSON.stringify(plan).replaceAll('+','\\u002B');
    writeFileSync(path.join(dir,'contract.json'),contract);
    writeFileSync(path.join(dir, 'requirement.md'), requirement);
    await page.getByRole('textbox', { name:'Requirement', exact:true }).fill(requirement);
    await page.getByLabel('Acceptance contract JSON (when applicable)',{exact:true}).fill(contract);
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
    const assert=require('node:assert/strict');
    const sha=s=>'sha256:'+require('node:crypto').createHash('sha256').update(s).digest('hex');
    const expectations=requirement.split('\n').filter(l=>l.startsWith('- ')).map(l=>l.slice(2));
    assert.equal(submission.state,'Proposed');
    assert.equal(proposal.supportedClassId,'rust-desktop');
    assert.equal(proposal.requirementDigest,submission.requirementDigest);
    assert.deepEqual(proposal.unresolvedQuestions,[]);
    assert.deepEqual(proposal.desktop,plan.desktop);
    assert.deepEqual(proposal.scenarios,expectations.map((expectation,i)=>({id:'AC-'+(i+1),kind:'desktop-gui',path:'',expectation})));
    assert.equal(proposal.executableContractDigest,sha(contract));
    assert.equal(proposal.proposalDigest,sha(['schema:1','class:rust-desktop','requirement:'+submission.requirementDigest,
        proposal.scenarios.map(s=>s.id+':'+s.expectation).join('|'),'desktop:'+sha(contract)].join('\n')));
    stage='desktop-contract-approval';
    await page.getByLabel('Exact inspected digest').fill(proposal.proposalDigest);
    await page.getByRole('button',{name:'Approve contract',exact:true}).click();
    const approval=page.locator('#approval-result');
    await approval.filter({hasText: /"ok"|"error"/}).waitFor();
    const inspected=await approval.innerText();
    writeFileSync(path.join(dir,'approval.json'),inspected);
    assert.equal(JSON.parse(inspected).ok,true,inspected);
    console.log('Desktop contract approved through UI',submission.workItemId,proposal.proposalDigest);
    stage='implementation';
    await page.getByRole('button',{name:'Run until idle',exact:true}).click();
    const row=page.getByRole('row').filter({hasText:submission.workItemId});
    let last='',finished=false;
    const deadline=Date.now()+16*60*1000;
    while(Date.now()<deadline){
      const state=await row.innerText();
      if(state!==last){
        appendFileSync(path.join(dir,'states.jsonl'),JSON.stringify({at:new Date().toISOString(),state})+'\n');
        console.log('UI state',state);
        last=state;
      }
      if(await page.locator('#run').isEnabled()){
        finished=true;
        break;
      }
      await page.waitForTimeout(1000);
    }
    if(!finished)throw new Error('Factory still running at observation deadline: '+last);
    const output=await page.locator('#run-result').innerText();
    writeFileSync(path.join(dir,'implementation.json'),output);
    await page.getByRole('button',{name:'Refresh status'}).click();
    await page.screenshot({path:path.join(dir,'implementation.png'),fullPage:true});
    const visible=await row.getByRole('cell').allTextContents();
    if(visible[3] || !['ReadyForDelivery','Delivered'].includes(visible[1]))
      throw new Error('Implementation stopped: '+visible.join(' | ')+' '+output);
    stage='review';
    await page.getByRole('button',{name:'Show review',exact:true}).click();
    await page.locator('#evidence').filter({hasText: /"review"|"error"/}).waitFor();
    const evidence=await page.locator('#evidence').innerText();
    writeFileSync(path.join(dir,'review.json'),evidence);
    if(visible[1]!=='Delivered')throw new Error('Merge requires review of the generated candidate: '+visible.join(' | '));
    assert.fail('Delivery without inspected merge approval');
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
