// First vertical slice: live Factory binary, real isolated Git repository and browser.
// This is a prerequisite probe, NOT end-to-end product acceptance.
const { spawn, execFileSync } = require('node:child_process');
const { mkdirSync, mkdtempSync, writeFileSync, appendFileSync } = require('node:fs');
const { tmpdir } = require('node:os');
const path = require('node:path');
const {existsSync,readFileSync}=require('node:fs');
const {createHash}=require('node:crypto');
// Clear provider variables before loading any browser dependencies or starting Git.
const provider={DEEPSEEK_API_KEY:process.env.DEEPSEEK_API_KEY,DEEPSEEK_BASE_URL:process.env.DEEPSEEK_BASE_URL};
delete process.env.DEEPSEEK_API_KEY;
delete process.env.DEEPSEEK_BASE_URL;

function repairMissingCargoRequirements({headSha,evidenceDigest,evidence}){
  if(!/^[0-9a-f]{40}$/.test(headSha) || !/^sha256:[0-9a-f]{64}$/.test(evidenceDigest) ||
     evidence.length!==4 || evidence.some(e=>e.reviewedSha!==headSha))return false;
  const [build,coverage,architecture,security]=evidence;
  if(!evidence.every((e,i)=>e.kind===i+1) || security.outcome!=='passed')return false;
  if(build.outcome==='failed')return architecture.outcome==='passed' && coverage.outcome==='failed' &&
    coverage.detail==='validation-failed-before-coverage' &&
    /^cargo --release --locked --workspace;build=passed;regressions=no-tests;repository=(?:passed|not-applicable)$/.test(build.detail);
  if(build.outcome==='passed' && architecture.outcome==='passed' && coverage.outcome==='failed' &&
     /^scenarios=desktop=fail;platform=Win32NT;failures=desktop:desktop-driver-failed:candidate-exit=1;stderr=sha256:[0-9a-f]{64};cause=(?:opengl-2-unavailable|wgpu-adapter-unavailable);evidence=.+$/.test(coverage.detail))return true;
  return build.outcome==='passed' &&
    coverage.outcome==='failed' && coverage.detail.endsWith(';failures=desktop:expected-one-native-binary') &&
    architecture.outcome==='failed' &&
    architecture.detail.split(';').filter(rule=>!rule.endsWith('=pass')).join(';')==='cargo-binary-count=fail:0';
}

function verifyDispatch(manifest) {
  const assert = require('node:assert/strict');
  for (const trace of manifest.dispatch) {
    if(trace.FailureCategory==='Failed')assert.match(trace.Summary||'',/reason=(tool-not-offered|verification-not-ready|model-[a-z0-9-]+)$/,'Factory lost the execution failure category');
  }
  if (manifest.trees.some(t=>t.files.includes('?? Cargo.toml'))) {
    assert.ok(manifest.dispatch.some(t=>t.ToolNames.length>0),'Product changes without an observed tool trace');
  }
}

(async () => {
  const dir = path.resolve('artifacts/factory-rust-todo-e2e');
  mkdirSync(dir, { recursive: true });
  if(!provider.DEEPSEEK_API_KEY || new URL(provider.DEEPSEEK_BASE_URL).href!=='https://api.deepseek.com/')
    throw new Error('Expected an authorized DeepSeek platform configuration');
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
  const scratch=path.join(workspace,'runner-temp');
  mkdirSync(scratch);
  const child = spawn('dotnet', [host, 'factory', 'ui', '--repo', repo,
    '--control-root', path.join(workspace,'control'), '--port', String(port)], { windowsHide: true, env:{...process.env,TEMP:scratch,TMP:scratch,TMPDIR:scratch,...provider} });
  const { chromium } = require('playwright');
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
    stage = 'operator-ui-repair-controls';
    await page.getByRole('button',{name:'Show implementation failure',exact:true}).waitFor();
    const retry=page.getByRole('button',{name:'Retry implementation',exact:true});
    await retry.waitFor();
    if(!await retry.isDisabled())throw new Error('Retry enabled without an inspected failure');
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
    const baseline=git('rev-parse','HEAD').toString().trim();
    assert.equal(git('ls-tree','-r',baseline).length,0);
    const row=page.getByRole('row').filter({hasText:submission.workItemId});
    const deadline=Date.now()+16*60*1000;
    let output,visible;
    const seenFailures=new Set();
    let reviewedRepairDigest=null;
    let previousRetryRemaining=null;
    for(let attempt=0;;attempt++){
      const label=attempt?'implementation-retry-'+attempt:'implementation';
      let last='',finished=false;
      await page.getByRole('button',{name:'Run until idle',exact:true}).click();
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
      output=await page.locator('#run-result').innerText();
      writeFileSync(path.join(dir,label+'.json'),output);
      await page.getByRole('button',{name:'Refresh status'}).click();
      await page.screenshot({path:path.join(dir,label+'.png'),fullPage:true});
      assert.doesNotMatch(output,/implementation-runner-unavailable/);
      visible=await row.getByRole('cell').allTextContents();
      if(visible[1]==='NeedsRework' || visible[1]==='Failed'){
        stage='rejected-review';
        await page.getByRole('button',{name:'Show review',exact:true}).click();
        const pane=page.locator('#evidence');
        await pane.filter({hasText: /"rejected"|"error"/}).waitFor();
        const body=await pane.innerText();
        writeFileSync(path.join(dir,label+'-review-rejected.json'),body);
        await page.screenshot({path:path.join(dir,label+'-review-rejected.png'),fullPage:true});
        const rejected=JSON.parse(body);
        assert.equal(rejected.rejected,true);
        assert.ok(rejected.reason && rejected.evidence.length);
        assert.ok(rejected.evidence.every(check=>check.reviewedSha===rejected.headSha));
        for(const check of rejected.evidence)console.log('Review result',check.kind,check.outcome,check.detail?.slice(0,320));
        if(visible[1]==='NeedsRework' && repairMissingCargoRequirements(rejected) && Date.now()<deadline){
          assert.ok(!seenFailures.has(rejected.evidenceDigest));
          seenFailures.add(rejected.evidenceDigest);
          reviewedRepairDigest=rejected.evidenceDigest;
          console.log('UI resuming reviewed Cargo repair',rejected.headSha,rejected.evidenceDigest);
          stage='rust-implementation';
          continue;
        }
        throw new Error('Review rejected '+rejected.headSha+' '+rejected.reason.slice(0,500));
      }
      if(visible[1]!=='InImplementation' || !visible[3])break;
      await page.getByRole('button',{name:'Show implementation failure',exact:true}).click();
      const pane=page.locator('#failure');
      await pane.filter({hasText: /"failureId"|"error"/}).waitFor();
      const body=await pane.innerText();
      writeFileSync(path.join(dir,label+'-failure.json'),body);
      await page.screenshot({path:path.join(dir,label+'-failure.png'),fullPage:true});
      const fault=JSON.parse(body);
      assert.equal(fault.workItemId,submission.workItemId);
      assert.equal(fault.contractDigest,proposal.proposalDigest);
      assert.equal(fault.category,visible[3]);
      assert.ok(fault.failureId && !seenFailures.has(fault.failureId));
      if(previousRetryRemaining!==null)assert.equal(fault.remaining,previousRetryRemaining-1,'Implementation retry budget did not decrement after an accepted retry');
      seenFailures.add(fault.failureId);
      const compilerFailure=fault.observations.some(o=>o.failureCategory==='validation-failed' &&
        /^revision=[a-f0-9]{40}; Cargo locked build\/test failed; exit=101; isolated=True; wall=False; memory=False; codes=E\d{4}/.test(o.summary));
      const namedTestFailure=fault.observations.some(o=>o.failureCategory==='validation-failed' &&
        /^revision=[a-f0-9]{40}; Cargo locked build\/test failed; exit=101; isolated=True; wall=False; memory=False; codes=; sites=; failedTests=[A-Za-z0-9_:]{1,120}(?:,[A-Za-z0-9_:]{1,120})*$/.test(o.summary));
      console.log('Inspected failure',fault.failureId,fault.category,'remaining',fault.remaining);
      const lastObservation=fault.observations.at(-1);
      const noTests=lastObservation?.outcome==='Failed' && lastObservation.failureCategory==='validation-failed' &&
        /^revision=[a-f0-9]{40}; Cargo locked build\/test failed; exit=0; isolated=True; wall=False; memory=False; no-tests$/.test(lastObservation.summary);
      const failedCheck=fault.category==='implementation-agent-failed:verification-not-ready' &&
        lastObservation?.outcome==='Failed' && lastObservation.failureCategory==='Failed' &&
        /; check=101; reason=verification-not-ready$/.test(lastObservation.summary);
      const unresolved=compilerFailure && fault.category==='implementation-agent-failed:verification-not-ready' &&
        lastObservation?.outcome==='Failed' && !fault.observations.some(o=>/; check=0(?:;|$)/.test(o.summary));
      const failedVerification=fault.observations.some(o=>o.outcome==='Failed' && o.failureCategory==='Failed' &&
        /; check=101(?:;|$)/.test(o.summary) && /; reason=verification-not-ready$/.test(o.summary)) &&
        !fault.observations.some(o=>/; check=0(?:;|$)/.test(o.summary));
      // A patch conflict is recoverable only after a failed Cargo verification, and only when
      // every later tool-limit observation consists exclusively of counted patch-context misses.
      // Permission refusals and mixed tool failures remain stopped for inspection.
      const patchFailures=fault.observations.filter(o=>o.failureCategory==='ToolFailureLimitReached');
      const patchContextOnly=o=>{
        if(o.outcome!=='Failed')return false;
        const match=o.summary.match(/; toolErrors=([1-3])((?:; factory\.tool\.apply-patch=patch-context-not-found){1,3})(?:; check=101)?$/);
        return !!match && (match[2].match(/factory\.tool\.apply-patch=patch-context-not-found/g)||[]).length===Number(match[1]);
      };
      const patchConflict=fault.category==='implementation-agent-failed:ToolFailureLimitReached' &&
        (compilerFailure || failedVerification) && patchFailures.length>0 && patchFailures.every(patchContextOnly);
      // A final dispatch may never reach cargo because exact patch context was lost.
      // Retry only with earlier failed verification in the same inspected attempt and
      // a last dispatch containing solely counted context misses, not other tool errors.
      const stoppedAfterPatchConflict=fault.category==='implementation-agent-failed:verification-not-ready' &&
        failedVerification && lastObservation?.outcome==='Failed' && lastObservation.failureCategory==='Failed' &&
        /; reason=verification-not-ready$/.test(lastObservation.summary) &&
        patchContextOnly({...lastObservation,summary:lastObservation.summary.replace(/; reason=verification-not-ready$/,'')});
      // A verified compiler/test failure can be followed by incremental build timeouts.
      // A timeout is not success: only accept the bounded, inspected retry when all
      // observations have zero tool errors and there is no terminating permission refusal.
      const timedOutAfterFailedVerification=reviewedRepairDigest &&
        fault.category==='implementation-agent-failed:verification-not-ready' &&
        failedVerification && lastObservation?.outcome==='Failed' &&
        lastObservation.failureCategory==='Failed' &&
        /; toolErrors=0(?:; check=101)+; check=wall-limit(?:; check=wall-limit)*; reason=verification-not-ready$/.test(lastObservation.summary) &&
        fault.observations.every(o=>o.outcome==='Failed' && (
          o.failureCategory==='ToolFailureLimitReached' && /; toolErrors=0; reason=closed-inspections$/.test(o.summary) ||
          o.failureCategory==='Failed' && /; toolErrors=0(?:; check=(?:101|wall-limit))+; reason=verification-not-ready$/.test(o.summary)));
      const closedAfterCompilerFailure=failedVerification;
      const closedAfterReviewedRuntimeFailure=reviewedRepairDigest &&
        fault.observations.length>0 && fault.observations.every(o=>o.outcome==='Failed' &&
          o.failureCategory==='ToolFailureLimitReached' && /; reason=closed-inspections$/.test(o.summary));
      const closedInspection=fault.category==='implementation-agent-failed:ToolFailureLimitReached' &&
        lastObservation?.outcome==='Failed' && lastObservation.failureCategory==='ToolFailureLimitReached' &&
        /; reason=closed-inspections$/.test(lastObservation.summary) &&
        (closedAfterCompilerFailure || closedAfterReviewedRuntimeFailure);
      if(!((fault.category==='validation-failed' && (compilerFailure || noTests || namedTestFailure)) || failedCheck || unresolved || patchConflict || stoppedAfterPatchConflict || timedOutAfterFailedVerification || closedInspection) ||
          !fault.remaining || Date.now()>=deadline)break;
      await retry.click();
      const receipt=page.locator('#retry-result');
      await receipt.filter({hasText: /"ok"|"error"/}).waitFor();
      const response=await receipt.innerText();
      writeFileSync(path.join(dir,label+'-retry.json'),response);
      const accepted=JSON.parse(response);
      assert.equal(accepted.ok,true,response);
      assert.equal(accepted.failureId,fault.failureId);
      previousRetryRemaining=fault.remaining;
      await row.getByRole('cell').nth(3).filter({hasText:/^$/}).waitFor();
      console.log('UI requested implementation repair',fault.failureId);
    }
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
    const control=path.join(workspace,'control');
    const manifest={factory:process.env.GITHUB_SHA,attempt:process.env.GITHUB_RUN_ATTEMPT,
      run:process.env.GITHUB_RUN_ID,platform:process.platform,stage,dispatch:[],trees:[]};
    const ledger=path.join(control,'telemetry','session-traces.jsonl');
    if(existsSync(ledger)){
      for(const line of readFileSync(ledger,'utf8').split(/\r?\n/).filter(Boolean)){
        const {SessionId,WorkItemId,ModelId,InputTokens,OutputTokens,Outcome,FailureCategory,ToolNames,Summary,RecordedAtUtc}=JSON.parse(line);
        manifest.dispatch.push({SessionId,WorkItemId,ModelId,InputTokens,OutputTokens,Outcome,FailureCategory,ToolNames,Summary,RecordedAtUtc});
      }
    }
    const digest=buf=>createHash('sha256').update(buf).digest('hex');
    function retain(name,bytes){
      if([provider.DEEPSEEK_API_KEY,provider.DEEPSEEK_BASE_URL].some(v=>v && bytes.includes(v)))throw new Error('Refused sensitive evidence');
      writeFileSync(path.join(dir,name),bytes);
      return digest(bytes);
    }
    // Retain the driver's own evidence from this run only, including failed observations.
    const {readdirSync,lstatSync}=require('node:fs');
    manifest.desktop=[];
    for(const entry of readdirSync(scratch,{withFileTypes:true})){
      if(!entry.isDirectory() || !/^factory-gui-[a-z0-9.]+$/i.test(entry.name))continue;
      const from=path.join(scratch,entry.name);
      if(lstatSync(from).isSymbolicLink())throw new Error('Refused linked desktop evidence');
      const folder=path.join('windows',entry.name);
      mkdirSync(path.join(dir,folder),{recursive:true});
      for(const name of readdirSync(from)){
        if(!/^(?:driver\.log|frames\.log|identity\.json|candidate-(?:stdout|stderr)-\d+\.log|candidate-exit-\d+\.json|AC-\d+-\d+\.(?:png|txt))$/.test(name))continue;
        const file=path.join(from,name);
        if(!lstatSync(file).isFile())throw new Error('Refused non-file desktop evidence');
        const hash=retain(path.join(folder,name),readFileSync(file));
        manifest.desktop.push({folder,name,hash});
      }
    }
    const base=git('rev-list','--max-parents=0','HEAD').toString().trim();
    const worktrees=git('worktree','list','--porcelain','-z').toString().split('\0').filter(s=>s.startsWith('worktree '));
    for(const entry of worktrees){
      const tree=entry.slice(9),index=manifest.trees.length;
      const head=git('-C',tree,'rev-parse','HEAD').toString().trim();
      const files=git('-C',tree,'status','--porcelain').toString();
      const delta=git('-C',tree,'diff','--no-ext-diff','--no-textconv',base,head);
      const deltaHash=retain('tree-'+index+'.patch',delta);
      // Read uncommitted Rust edits using a throwaway Git index. Never stage in the candidate.
      const snapshot=(...args)=>execFileSync('git',args,{cwd:tree,stdio:'pipe',
        env:{...process.env,GIT_INDEX_FILE:path.join(workspace,'diagnostics-'+index+'.index')}});
      snapshot('read-tree',head);
      const staged=git('-C',tree,'diff','--cached','--no-ext-diff','--no-textconv',head);
      const stagedHash=retain('tree-'+index+'-staged.patch',staged);
      const paths=Buffer.concat([git('-C',tree,'diff','--name-only','-z',head),
        git('-C',tree,'ls-files','--others','--exclude-standard','-z')]).toString()
        .split('\0').filter(f=>/^(?!.*(?:^|\/)(?:target|\.git)\/)(?:[\w-]+\/)*(?:Cargo\.(?:toml|lock)|\.gitignore|[\w.-]+\.rs)$/i.test(f));
      if(paths.length)snapshot('add','--',...paths);
      const pending=snapshot('diff','--cached','--no-ext-diff','--no-textconv',head);
      const pendingHash=retain('tree-'+index+'-uncommitted.patch',pending);
      const revisions=git('-C',tree,'rev-list','--reverse',base+'..'+head).toString().trim().split(/\s+/).filter(Boolean);
      const commits=revisions.map(sha=>({sha,patchHash:retain('tree-'+index+'-'+sha+'.patch',
        git('-C',tree,'show','--no-ext-diff','--no-textconv','--format=',sha))}));
      const sourceHash=head===base?null:retain('tree-'+index+'-'+head+'.tar',
        git('-C',tree,'archive','--format=tar',head));
      manifest.trees.push({base,head,files,deltaHash,stagedHash,pendingHash,commits,sourceHash});
    }
    const metadata=JSON.stringify(manifest,null,2);
    retain('trial.json',metadata);
    console.log('Trial metadata',metadata);
    verifyDispatch(manifest);
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
