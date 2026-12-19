// First vertical slice: live Factory binary, real isolated Git repository and browser.
// This is a prerequisite probe, NOT end-to-end product acceptance.
const { spawn, execFileSync } = require('node:child_process');
const { mkdirSync, mkdtempSync, writeFileSync, appendFileSync } = require('node:fs');
const { tmpdir } = require('node:os');
const path = require('node:path');
const {existsSync,readFileSync}=require('node:fs');
const {createHash}=require('node:crypto');
const {RemediationController,implementationClass,implementationFingerprint,reviewFingerprint}=require('./rust-todo-remediation.cjs');
// Clear provider variables before loading any browser dependencies or starting Git.
const provider={DEEPSEEK_API_KEY:process.env.DEEPSEEK_API_KEY,DEEPSEEK_BASE_URL:process.env.DEEPSEEK_BASE_URL};
delete process.env.DEEPSEEK_API_KEY;
delete process.env.DEEPSEEK_BASE_URL;

// The path originates in review detail; confine it to this trial's driver scratch
// and independently verify the frame and OCR digests before permitting rework.
function verifyNativeMismatch(match,scratch,contractDigest,report=()=>{}){
  const refuse=reason=>{report(reason);return false;};
  let phase='path';
  try{
    const fs=require('node:fs');
    const [,scenario,step,binary,frame,ocr,folder]=match;
    // Parent identity, not the path's DOS short-name spelling, establishes
    // confinement. The supplied location is used only for metadata checks;
    // all evidence bytes come from the immediate child of our trusted root.
    const root=fs.realpathSync.native(scratch);
    const name=path.basename(folder), parent=path.dirname(folder);
    if(!path.isAbsolute(folder)||!/^factory-gui-[a-z0-9.]+$/i.test(name)||
       folder.split(/[\\/]/).some(part=>part==='.'||part==='..'))
      return refuse('evidence-path-not-trial-child');
    const canonicalParent=fs.realpathSync.native(parent);
    if(path.relative(root,canonicalParent)!=='')return refuse('evidence-parent-not-trial-root');
    // A DOS short name is not a reparse point. Reject untrusted junctions
    // or symlinks anywhere in an otherwise unknown lexical parent spelling.
    const trustedSpelling=[path.resolve(scratch),root].some(base=>path.relative(base,parent)==='');
    if(!trustedSpelling){
      for(let cursor=parent;;cursor=path.dirname(cursor)){
        if(fs.lstatSync(cursor).isSymbolicLink())return refuse('evidence-foreign-reparse-alias');
        if(cursor===path.dirname(cursor))break;
      }
    }
    const absolute=path.join(root,name), canonicalChild=fs.realpathSync.native(absolute);
    if(path.relative(absolute,canonicalChild)!==''||
       path.relative(absolute,fs.realpathSync.native(folder))!==''||
       fs.lstatSync(folder).isSymbolicLink()||fs.lstatSync(absolute).isSymbolicLink()||
       !fs.lstatSync(absolute).isDirectory())
      return refuse('evidence-canonical-path-mismatch');
    const read=(name,max)=>{
      phase=name==='identity.json'?'identity':name==='driver.log'?'driver-log':name.endsWith('.png')?'frame':'ocr';
      const file=path.join(absolute,name),stat=fs.lstatSync(file);
      if(!stat.isFile()||stat.isSymbolicLink()||stat.size>max)throw new Error('invalid evidence');
      return fs.readFileSync(file);
    };
    const identity=JSON.parse(read('identity.json',8192).toString('utf8'));
    if(identity.contractDigest!==contractDigest)return refuse('evidence-contract-mismatch');
    if(identity.sha256!==binary)return refuse('evidence-binary-mismatch');
    if(identity.platform!=='Win32NT')return refuse('evidence-platform-mismatch');
    const log=read('driver.log',65536).toString('utf8').trimEnd().split(/\r?\n/).at(-1);
    const closing=match[0].includes(':cause=desktop-close-timeout;');
    if(log!==(closing?'RuntimeError: desktop-close-timeout':'RuntimeError: desktop-observation-mismatch'))return refuse('driver-mismatch-not-observed');
    const hash=b=>createHash('sha256').update(b).digest('hex');
    if(hash(read(scenario+'-'+step+'.png',16777216))!==frame)return refuse('frame-digest-mismatch');
    if(hash(read(scenario+'-'+step+'.txt',65536))!==ocr)return refuse('ocr-digest-mismatch');
    report('retained-observation-verified');return true;
  }catch{return refuse('evidence-'+phase+'-unreadable');}
}

function repairMissingCargoRequirements({headSha,evidenceDigest,evidence},frozenContractDigest,plan,verifyObservation,report=()=>{}){
  const refuse=reason=>{report(reason);return false;};
  if(!/^[0-9a-f]{40}$/.test(headSha) || !/^sha256:[0-9a-f]{64}$/.test(evidenceDigest) ||
     evidence.length!==4 || evidence.some(e=>e.reviewedSha!==headSha))return refuse('review-revision-or-shape-mismatch');
  const [build,coverage,architecture,security]=evidence;
  if(!evidence.every((e,i)=>e.kind===i+1) || security.outcome!=='passed')return refuse('review-order-or-security-mismatch');
  if(build.outcome==='failed')return architecture.outcome==='passed' && coverage.outcome==='failed' &&
    coverage.detail==='validation-failed-before-coverage' &&
    /^cargo --release --locked --workspace;build=passed;regressions=no-tests;repository=(?:passed|not-applicable)$/.test(build.detail);
  if(build.outcome==='passed' && architecture.outcome==='passed' && coverage.outcome==='failed' &&
     /^scenarios=desktop=fail;platform=Win32NT;failures=desktop:desktop-driver-failed:candidate-exit=1;stderr=sha256:[0-9a-f]{64};cause=(?:opengl-2-unavailable|wgpu-adapter-unavailable);evidence=.+$/.test(coverage.detail))return true;
  if(build.outcome==='passed' && architecture.outcome==='passed' && coverage.outcome==='failed' &&
     (/^scenarios=desktop=fail;platform=Win32NT;failures=desktop:desktop-driver-failed:candidate-exit=0;stderr=sha256:e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855;cause=clean-exit-before-first-observation;evidence=.+$/.test(coverage.detail) ||
     /^scenarios=desktop=fail;platform=Win32NT;failures=desktop:desktop-driver-failed:candidate-exit=3221225477;stderr=sha256:e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855;cause=windows-access-violation;evidence=.+$/.test(coverage.detail) ||
     /^scenarios=desktop=fail;platform=Win32NT;failures=desktop:desktop-driver-failed:candidate-exit=3221225725;stderr=sha256:[0-9a-f]{64};cause=windows-startup-stack-overflow;evidence=.+$/.test(coverage.detail) ||
     /^scenarios=desktop=fail;platform=Win32NT;failures=desktop:desktop-driver-failed:candidate-exit=101;stderr=sha256:[0-9a-f]{64};cause=fltk-null-widget;evidence=.+$/.test(coverage.detail))){
    const sha=s=>'sha256:'+createHash('sha256').update(s).digest('hex');
    const kinds=['Validation','RequirementCoverage','ArchitecturalConformance','Security'];
    return /^sha256:[0-9a-f]{64}$/.test(frozenContractDigest||'') &&
      coverage.subjectDigest===frozenContractDigest &&
      /^cargo --release --locked --workspace;build=passed;regressions=passed;repository=(?:passed|not-applicable)$/.test(build.detail) &&
      evidence.every(e=>/^sha256:[0-9a-f]{64}$/.test(e.artifactDigest||'')) &&
      coverage.artifactDigest===sha(frozenContractDigest+'|'+coverage.detail+'|') &&
      evidenceDigest===sha('review-evidence|'+evidence.map((e,i)=>kinds[i]+':'+e.artifactDigest).join('|'));
  }

  const mismatch=coverage.detail.match(/^scenarios=desktop=fail;platform=Win32NT;failures=desktop:desktop-driver-failed:cause=(?:desktop-observation-mismatch|desktop-close-timeout);scenario=(AC-[1-9][0-9]*);step=(0|[1-9][0-9]*);binary=sha256:([0-9a-f]{64});frame=sha256:([0-9a-f]{64});ocr=sha256:([0-9a-f]{64});evidence=(.+)$/);
  if(mismatch && (build.outcome!=='passed' || architecture.outcome!=='passed' || coverage.outcome!=='failed'))
    return refuse('native-review-check-outcomes-mismatch');
  if(mismatch){
    const sha=s=>'sha256:'+createHash('sha256').update(s).digest('hex');
    const kinds=['Validation','RequirementCoverage','ArchitecturalConformance','Security'];
    const scenario=plan?.desktop?.find(s=>s.id===mismatch[1]);
    const index=Number(mismatch[2]), observed=s=>/^(?:see|absent):/.test(s||'');
    if(!scenario || !Number.isSafeInteger(index) || !observed(scenario.steps[index]) || observed(scenario.steps[index+1]))
      return refuse('contract-observation-step-mismatch');
    if(mismatch[0].includes(':cause=desktop-close-timeout;')){
      const next=plan.desktop[plan.desktop.indexOf(scenario)+1];
      if(index!==scenario.steps.length-1 || (next && next.steps[0]!=='restart'))return refuse('contract-close-boundary-mismatch');
    }
    if(!/^sha256:[0-9a-f]{64}$/.test(frozenContractDigest||'') || coverage.subjectDigest!==frozenContractDigest)
      return refuse('frozen-contract-digest-mismatch');
    if(!/^cargo --release --locked --workspace;build=passed;regressions=passed;repository=(?:passed|not-applicable)$/.test(build.detail))
      return refuse('locked-validation-mismatch');
    if(!evidence.every(e=>/^sha256:[0-9a-f]{64}$/.test(e.artifactDigest||'')) ||
       coverage.artifactDigest!==sha(frozenContractDigest+'|'+coverage.detail+'|') ||
       evidenceDigest!==sha('review-evidence|'+evidence.map((e,i)=>kinds[i]+':'+e.artifactDigest).join('|')))
      return refuse('review-evidence-digest-mismatch');
    if(typeof verifyObservation!=='function'||verifyObservation(mismatch)!==true)
      return refuse('retained-observation-refused');
    report('native-observation-rework-proved');return true;
  }
  return build.outcome==='passed' &&
    coverage.outcome==='failed' && coverage.detail.endsWith(';failures=desktop:expected-one-native-binary') &&
    architecture.outcome==='failed' &&
    architecture.detail.split(';').filter(rule=>!rule.endsWith('=pass')).join(';')==='cargo-binary-count=fail:0';
}

function inspectAcceptedReview(payload, proposal, baseline, contract, plan, platform) {
  const assert=require('node:assert/strict');
  const sha=s=>'sha256:'+createHash('sha256').update(s).digest('hex');
  const digest=/^sha256:[0-9a-f]{64}$/;
  const {review,evidence}=payload;
  assert.ok(review && Array.isArray(evidence) && evidence.length===4);
  assert.match(review.headSha,/^[0-9a-f]{40}$/);
  assert.equal(review.reviewedSha,review.headSha);
  assert.equal(review.baseSha,baseline);
  assert.equal(review.requirementDigest,proposal.requirementDigest);
  assert.equal(review.contractDigest,sha(contract));
  assert.equal(review.acceptanceContractDigest,sha(contract));
  assert.match(review.reviewDigest,digest);
  assert.ok(evidence.every((check,i)=>check.kind===i+1 && check.outcome==='passed' &&
    check.reviewedSha===review.headSha && digest.test(check.artifactDigest)));
  const kinds=['Validation','RequirementCoverage','ArchitecturalConformance','Security'];
  assert.equal(review.evidenceDigest,sha('review-evidence|'+
    evidence.map((e,i)=>kinds[i]+':'+e.artifactDigest).join('|')));
  assert.match(evidence[0].detail,/^cargo --release --locked --workspace;build=passed;regressions=passed;repository=(?:passed|not-applicable)$/);
  const scenarios=plan.desktop.map(s=>s.id+'=pass').join(',');
  assert.equal(evidence[1].detail,'scenarios='+scenarios+';platform='+platform+';failures=');
  assert.equal(evidence[1].subjectDigest,sha(contract));
  assert.equal(review.scenarios,scenarios);
  return review;
}
function verifyDispatch(manifest) {
  const assert = require('node:assert/strict');
  for (const trace of manifest.dispatch) {
    if(trace.FailureCategory==='Failed')assert.match(trace.Summary||'',/reason=(tool-not-offered|verification-not-ready|path-outside-worktree|path-reparse-point|access-denied|permission-denied|no-worktree|model-[a-z0-9-]+)$/,'Factory lost the execution failure category');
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
  const assert=require('node:assert/strict');
  const repairKey=process.env.MODUS_REPAIR;
  let repair;
  const git = (...args) => execFileSync('git', args, { cwd: repo, stdio: 'pipe' });
  if(repairKey){
    const file=path.join(dir,'remediation.json');
    execFileSync('python',['research/phase2/govern.py',repairKey,path.resolve('rejected'),repo,
      path.join(workspace,'control'),file],{stdio:'inherit'});
    repair=JSON.parse(readFileSync(file,'utf8'));
    assert.equal(git('rev-parse','HEAD').toString().trim(),repair.baseline);
    assert.equal(git('rev-parse','HEAD^{tree}').toString().trim(),repair.tree);
    process.env.MODUS_DESIGN_KEY=repair.design.slice(7,71);
    process.env.MODUS_REPAIR_BASE=repair.baseline;
    process.env.MODUS_ASSET_PROFILE='historical-repair';
    process.env.MODUS_REPAIR_BRIEF=repair.brief;
    process.env.MODUS_REPAIR_FORMAT=repair.format;
    process.env.MODUS_REPAIR_CONTRACT='sha256:'+repair.contract;
    console.log('Verified independent findings',repair.product,repair.findings.map(r=>[r.code,r.route]));
  }else{
    mkdirSync(repo);
    git('init','-b','main');
    git('-c','user.name=Factory E2E','-c','user.email=factory-e2e@example.invalid',
      'commit','--allow-empty','-m','Empty delivery target');
  }
  const host = path.resolve('WIP/Wip.Factory.Host/bin/Debug/net10.0/Wip.Factory.Host.dll');
  const port = 18147;
  const url = 'http://127.0.0.1:' + port;
  const scratchPath=path.join(workspace,'runner-temp');
  mkdirSync(scratchPath);
  const scratch=require('node:fs').realpathSync.native(scratchPath);
  const corpus=path.join(dir,'corpus');
  const child = spawn('dotnet', [host, 'factory', 'ui', '--repo', repo,
    '--control-root', path.join(workspace,'control'), '--port', String(port)], { windowsHide: true, env:{...process.env,WIP_FACTORY_CORPUS:corpus,TEMP:scratch,TMP:scratch,TMPDIR:scratch,...provider} });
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
      [...create('orchard','garden','2031-04-22','high'),'see:orchard','see:garden','see:2031-04-22','see:high',
       'key:ctrl+e','key:ctrl+a','type:harvest','key:enter','absent:orchard','see:harvest','see:garden','see:2031-04-22','see:high',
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
    if(repair){
      assert.equal(baseline,repair.baseline);
      assert.equal(sha(contract),'sha256:'+repair.contract);
    }else assert.equal(git('ls-tree','-r',baseline).length,0);
    const row=page.getByRole('row').filter({hasText:submission.workItemId});
    // Leave room for the release deadline and upload inside a 55 minute repair job.
    const deadline=Date.now()+(repair?31:85)*60*1000;
    const remediation=new RemediationController();
    const recordDecision=(decision,reference)=>{
      appendFileSync(path.join(dir,'remediation.jsonl'),JSON.stringify({...decision,reference})+'\n');
      console.log('Remediation decision',JSON.stringify(decision),reference);
    };
    let output,visible;
    const seenFailures=new Set(), nativeRevisions=new Set();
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
        const visualMismatch=rejected.evidence.some(check=>check.kind===2&&/desktop-driver-failed:cause=desktop-(?:observation-mismatch|close-timeout);/.test(check.detail));
        const report=reason=>{if(visualMismatch)console.log('Native review repair decision',reason);};
        const permitted=visible[1]==='NeedsRework' && repairMissingCargoRequirements(rejected,sha(contract),plan,
          match=>verifyNativeMismatch(match,scratch,sha(contract),report),report);
        if(visualMismatch)console.log('Native review repair state',visible[1],'permitted',permitted,'remainingMs',deadline-Date.now());
        if(permitted && Date.now()<deadline){
          assert.ok(!seenFailures.has(rejected.evidenceDigest));
          seenFailures.add(rejected.evidenceDigest);
          const fingerprint=reviewFingerprint(rejected);
          if(visualMismatch){
            assert.ok(fingerprint,'Unclassified desktop mismatch');
            const key=fingerprint+'@'+rejected.headSha;
            assert.ok(!nativeRevisions.has(key),'Refusing replay of a previously rejected revision');
            nativeRevisions.add(key);
          }
          const decision=remediation.next('review',fingerprint,rejected.desktopRepair);
          recordDecision(decision,rejected.evidenceDigest);
          if(!decision.allowed)throw new Error('Review repair stopped: '+decision.reason);
          if(visualMismatch){
            assert.equal(rejected.desktopRepair?.occurrences,decision.streak,'Factory lost the native failure history');
            assert.equal(rejected.desktopRepair.strategy,decision.strategy,'Unexpected factory diagnostic');
            const flags=/before Enter \(input order, 1=recognized\): ([01]{1,128})\./.exec(rejected.desktopRepair.transition||'');
            if(flags)console.log('Submission recognition flags',flags[1]);
            console.log('Verified factory diagnostic',decision.strategy,rejected.desktopRepair.sameFrame);
          }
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
      // A failing readiness declaration after a passing isolated Cargo test and
      // a later successful source-write means the check is stale, not that the
      // candidate is ready. Permit another bounded implementation attempt only
      // after the inspected compiler failure and a fully classified safe history.
      // The full independent locked build, visual review and approval still run.
      const safePendingHistory=o=>{
        if(o.failureCategory==='validation-failed')
          return o.outcome==='Failed' && /^revision=[a-f0-9]{40}; Cargo locked build\/test failed; exit=101; isolated=True; wall=False; memory=False; codes=E\d{4}/.test(o.summary);
        if(!((o.outcome==='Completed'&&o.failureCategory===null)||
             (o.outcome==='Failed'&&['Failed','ToolFailureLimitReached'].includes(o.failureCategory)))||
           !/^Execution port returned; model identity is requested; steps=[1-9][0-9]*(?:;|$)/.test(o.summary)||
           /; refusal=/.test(o.summary))return false;
        const reason=o.summary.match(/; reason=([^;]+)$/);
        if(reason&&!['verification-not-ready','closed-inspections'].includes(reason[1]))return false;
        const count=o.summary.match(/; toolErrors=([0-3])(?:;|$)/);
        const errors=[...o.summary.matchAll(/; (factory\.tool\.[a-z-]+)=([a-z-]+)(?=;|$)/g)];
        // The trace caps error details at three; refuse unclassified or missing
        // errors, permission/path refusals, and every unrecognized operation.
        return !!count && errors.length===Number(count[1]) && errors.every(([,tool,category])=>
          tool==='factory.tool.apply-patch'&&category==='patch-context-not-found'||
          ['factory.tool.list-files','factory.tool.search-text'].includes(tool)&&category==='timeout');
      };
      const pendingCargoRecheck=compilerFailure &&
        fault.category==='implementation-agent-failed:verification-not-ready' &&
        lastObservation?.outcome==='Failed' && lastObservation.failureCategory==='Failed' &&
        /; pendingCargoRecheck=[1-9][0-9]*; toolErrors=0(?:; check=(?:101|wall-limit|no-tests|0))*; check=0; reason=verification-not-ready$/.test(lastObservation.summary) &&
        fault.observations.every(safePendingHistory);
      const closedAfterCompilerFailure=failedVerification;
      const closedAfterReviewedRuntimeFailure=reviewedRepairDigest &&
        fault.observations.length>0 && fault.observations.every(o=>o.outcome==='Failed' &&
          o.failureCategory==='ToolFailureLimitReached' && /; reason=closed-inspections$/.test(o.summary));
      const closedInspection=fault.category==='implementation-agent-failed:ToolFailureLimitReached' &&
        lastObservation?.outcome==='Failed' && lastObservation.failureCategory==='ToolFailureLimitReached' &&
        /; reason=closed-inspections$/.test(lastObservation.summary) &&
        (closedAfterCompilerFailure || closedAfterReviewedRuntimeFailure);
      const legacyPermitted=((fault.category==='validation-failed' && (compilerFailure || noTests || namedTestFailure)) || failedCheck || unresolved || patchConflict || stoppedAfterPatchConflict || timedOutAfterFailedVerification || pendingCargoRecheck || closedInspection);
      // Apply classified recovery outside the legacy evidence predicate; no retry is acceptance.
      const kind=implementationClass(fault,legacyPermitted);
      if(!kind || !fault.remaining || Date.now()>=deadline){
        recordDecision({allowed:false,reason:!kind?'unclassified-or-unsafe':!fault.remaining?'host-budget-exhausted':'deadline'},fault.failureId);
        break;
      }
      const decision=remediation.next(kind,implementationFingerprint(fault));
      recordDecision(decision,fault.failureId);
      if(!decision.allowed)break;
      if(decision.backoffMs)await page.waitForTimeout(Math.min(decision.backoffMs,Math.max(0,deadline-Date.now())));
      if(Date.now()>=deadline)break;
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
    await page.locator('#evidence').filter({hasText: /"(?:review|error)"\s*:/}).waitFor();
    const evidence=await page.locator('#evidence').innerText();
    writeFileSync(path.join(dir,'review.json'),evidence);
    const {readdirSync,lstatSync}=require('node:fs');
    const shaByte=buf=>createHash('sha256').update(buf).digest('hex');
    const review=inspectAcceptedReview(JSON.parse(evidence),proposal,baseline,contract,plan,'Win32NT');
    assert.equal(visible[1],'ReadyForDelivery','Merge must require explicit approval');
    assert.equal(git('rev-parse','HEAD').toString().trim(),baseline,'Target moved before approval');
    assert.ok(git('diff','--name-only',baseline,review.headSha).length>0,'No attributable candidate changes');
    const reviewedTree=git('rev-parse',review.headSha+'^{tree}').toString().trim();
    const beforeDrivers=new Set(readdirSync(scratch));
    stage='merge-approval';
    await page.getByLabel('Exact inspected digest').fill(review.reviewDigest);
    const approvalResponse=page.waitForResponse(r=>r.request().method()==='POST' && new URL(r.url()).pathname==='/api/review/approve');
    await page.getByRole('button',{name:'Approve merge',exact:true}).click();
    const mergeResponse=await approvalResponse;
    assert.equal(mergeResponse.status(),200);
    assert.equal((await mergeResponse.json()).ok,true);
    await row.getByRole('cell').nth(2).filter({hasText:new RegExp('^'+(Number(visible[2])+1)+'$')}).waitFor();
    const mergeReceipt=await approval.innerText();
    assert.equal(JSON.parse(mergeReceipt).ok,true,mergeReceipt);
    writeFileSync(path.join(dir,'merge-approval.json'),mergeReceipt);
    await page.screenshot({path:path.join(dir,'merge-approval.png'),fullPage:true});
    stage='release';
    await page.getByRole('button',{name:'Run until idle',exact:true}).click();
    const mergeDeadline=Date.now()+13*60*1000;
    let lastReleaseState='';
    while(Date.now()<mergeDeadline){
      const state=await row.innerText();
      if(state!==lastReleaseState){
        appendFileSync(path.join(dir,'states.jsonl'),JSON.stringify({at:new Date().toISOString(),state})+'\n');
        console.log('UI release state',state);
        lastReleaseState=state;
      }
      if(await page.locator('#run').isEnabled())break;
      await page.waitForTimeout(1000);
    }
    assert.ok(await page.locator('#run').isEnabled(),'Release observation deadline expired');
    await page.getByRole('button',{name:'Refresh status'}).click();
    const releaseOutput=await page.locator('#run-result').innerText();
    writeFileSync(path.join(dir,'release-run.json'),releaseOutput);
    const completedRun=JSON.parse(releaseOutput);
    assert.equal(completedRun.exitCode,0,releaseOutput);
    const finalItems=JSON.parse(completedRun.output).workItems.filter(item=>item.WorkItemId===submission.workItemId);
    assert.equal(finalItems.length,1,'Expected an unambiguous release result');
    const finalItem=finalItems[0];
    assert.ok(Number.isSafeInteger(finalItem.Version) && finalItem.Version>Number(visible[2]));
    await row.getByRole('cell').nth(2).filter({hasText:new RegExp('^'+finalItem.Version+'$')}).waitFor();
    const terminalState=await row.getByRole('cell').allTextContents();
    appendFileSync(path.join(dir,'states.jsonl'),JSON.stringify({at:new Date().toISOString(),state:terminalState.join('\t')})+'\n');
    assert.equal(terminalState[1],finalItem.State,'Terminal state inconsistent with completed run');
    assert.equal(terminalState[1],'Released',terminalState.join(' | '));
    const mergedSha=git('rev-parse','HEAD').toString().trim();
    const mergedTreeSha=git('rev-parse','HEAD^{tree}').toString().trim();
    assert.notEqual(mergedSha,baseline);
    git('merge-base','--is-ancestor',review.headSha,mergedSha);
    assert.equal(mergedTreeSha,reviewedTree,'Merged source differs from reviewed source');
    assert.equal(git('status','--porcelain').toString(),'');
    const verifyRoot=path.join(workspace,'control','verify');
    const journal=readFileSync(path.join(verifyRoot,'release-verifications.log'),'utf8');
    const records=journal.split('\n').filter(l=>l.trim()).map(l=>{
      const m=l.trim().match(/^\{"checksum":"(sha256:[0-9a-f]{64})","payload":(.*)\}$/);
      assert.ok(m,'Malformed release journal');
      assert.equal(m[1],sha(m[2]),'Release journal checksum mismatch');
      return JSON.parse(m[2]);
    });
    const release=records.at(-1);
    assert.equal(release.WorkItemId,submission.workItemId);
    assert.equal(release.Outcome,'verified');
    assert.equal(release.MergedSha,mergedSha);
    assert.equal(release.MergedTreeSha,mergedTreeSha);
    assert.equal(release.ApprovedHeadSha,review.headSha);
    assert.equal(release.BaseSha,baseline);
    assert.equal(release.ContractDigest,sha(contract));
    assert.equal(release.ScenarioSummary,plan.desktop.map(s=>s.id+'=pass').join(','));
    assert.equal(release.VerifierVersion,'post-merge-desktop-verifier@1');
    for(const field of ['BuildEvidenceDigest','RegressionEvidenceDigest','ContractEvidenceDigest','RecordDigest'])
      assert.match(release[field],/^sha256:[0-9a-f]{64}$/);
    writeFileSync(path.join(dir,'release-verifications.log'),journal);
    const releaseDirectory=path.join(verifyRoot,'merged-'+mergedSha.slice(0,12),'target','release');
    const exes=readdirSync(releaseDirectory,{withFileTypes:true}).filter(e=>e.isFile() && /\.exe$/i.test(e.name));
    assert.equal(exes.length,1);
    const exe=path.join(releaseDirectory,exes[0].name);
    assert.ok(lstatSync(exe).isFile() && !lstatSync(exe).isSymbolicLink());
    const binary=readFileSync(exe);
    assert.equal(binary.subarray(0,2).toString(),'MZ');
    const binarySha256=shaByte(binary);
    const matching=readdirSync(scratch,{withFileTypes:true}).filter(e=>e.isDirectory() && !beforeDrivers.has(e.name) &&
      /^factory-gui-[a-z0-9.]+$/i.test(e.name)).filter(e=>{
        const folder=path.join(scratch,e.name);
        if(!existsSync(path.join(folder,'identity.json')) || !existsSync(path.join(folder,'frames.log')))return false;
        const identity=JSON.parse(readFileSync(path.join(folder,'identity.json'),'utf8'));
        const frames=readFileSync(path.join(folder,'frames.log'),'utf8').trim().split(/\r?\n/);
        const visual=JSON.parse(readFileSync(path.join(folder,'visual.json'),'utf8'));
        return visual.phase==='release' && visual.passed===true && visual.pointer===true &&
          visual.binary===binarySha256 && visual.head===review.headSha && identity.binary===exes[0].name && identity.sha256===binarySha256 &&
          identity.contractDigest===sha(contract) && identity.platform==='Win32NT' &&
          frames.length===plan.desktop.length &&
          frames.every((line,i)=>line.startsWith(plan.desktop[i].id+' '+binarySha256+' '));
      });
    assert.equal(matching.length,1,'Missing post-merge native frame evidence');
    const folder=path.join(scratch,matching[0].name);
    const approved=JSON.parse(readFileSync(path.join(folder,'approved.json'),'utf8'));
    const visual=JSON.parse(readFileSync(path.join(folder,'visual.json'),'utf8'));
    const qa=JSON.parse(readFileSync(path.join(workspace,'control','delivery-qa',review.headSha+'.json'),'utf8'));
    assert.equal(approved.Digest,sha(approved.Design));
    assert.equal(approved.Contract,sha(contract));
    assert.equal(approved.Head,review.headSha);
    assert.equal(visual.design,approved.Digest);
    assert.equal(qa.Digest,approved.Digest);
    assert.equal(qa.head,review.headSha);
    assert.equal(qa.decision,'pass');
    assert.equal(qa.VisualEvidence.phase,'delivery');
    assert.equal(qa.VisualEvidence.pointer,true);
    assert.equal(qa.vision.Passed,true);
    assert.equal(qa.vision.Phase,'delivery');
    assert.equal(qa.vision.Head,review.headSha);
    assert.equal(qa.vision.Design,approved.Digest);
    assert.equal(qa.vision.Contract,approved.Contract);
    assert.equal(qa.vision.Binary,qa.VisualEvidence.binary);
    assert.equal(Object.keys(qa.vision.Images).length,9);
    for(const [state,digest] of Object.entries(qa.vision.Images))
      assert.equal(qa.VisualEvidence.captures['qa-'+state+'.png'],digest);
    const qaBytes=Buffer.from(JSON.stringify(qa,null,2));
    writeFileSync(path.join(dir,'delivery-qa.json'),qaBytes);
    const bundlePath=path.join(workspace,'delivered.bundle');
    git('bundle','create',bundlePath,'main');
    git('bundle','verify',bundlePath);
    const bundle=readFileSync(bundlePath);
    for(const bytes of [binary,bundle])if([provider.DEEPSEEK_API_KEY,provider.DEEPSEEK_BASE_URL].some(v=>v && bytes.includes(v)))
      throw Error('Refused sensitive delivery artifact');
    const windowsPath=path.join(dir,'native-executable','windows');
    mkdirSync(windowsPath,{recursive:true});
    writeFileSync(path.join(windowsPath,exes[0].name),binary);
    writeFileSync(path.join(dir,'delivered.bundle'),bundle);
    const delivery={factorySha:process.env.GITHUB_SHA,runId:process.env.GITHUB_RUN_ID,
      attempt:process.env.GITHUB_RUN_ATTEMPT,workItemId:submission.workItemId,baseSha:baseline,
      designDigest:approved.Digest,qaDigest:shaByte(qaBytes),visualDigest:shaByte(readFileSync(path.join(folder,'visual.json'))),
      reviewedSha:review.headSha,mergedSha,mergedTreeSha,contractDigest:sha(contract),
      reviewDigest:review.reviewDigest,bundleSha256:shaByte(bundle),windowsBinary:exes[0].name,
      windowsBinarySha256:binarySha256,releaseRecordDigest:release.RecordDigest,windowsEvidence:matching[0].name};
    writeFileSync(path.join(dir,'delivery.json'),JSON.stringify(delivery,null,2));
    stage='windows-release-verified';
    writeFileSync(path.join(dir,'result.json'),JSON.stringify({stage,status:'windows-release-verified'},null,2));
    await page.screenshot({path:path.join(dir,'released.png'),fullPage:true});
    console.log('Verified Windows release',JSON.stringify(delivery));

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
    const uses=path.join(control,'telemetry','lesson-use');
    if(existsSync(uses)){
      const fs=require('node:fs');
      const dest=path.join(dir,'lesson-use');
      mkdirSync(dest,{recursive:true});
      for(const file of fs.readdirSync(uses)){
        if(!/^[a-f0-9]{64}-[a-z]+\.json$/.test(file))continue;
        const src=path.join(uses,file),stat=fs.lstatSync(src);
        if(stat.isFile() && stat.size<=1024)fs.copyFileSync(src,path.join(dest,file));
      }
    }
    const ledger=path.join(control,'telemetry','session-traces.jsonl');
    if(existsSync(ledger)){
      for(const line of readFileSync(ledger,'utf8').split(/\r?\n/).filter(Boolean)){
        const {SessionId,WorkItemId,AgentDefinitionId,ModelId,InputTokens,OutputTokens,PromptCacheHitTokens,PromptCacheMissTokens,LedgerWindowTokens,Treatment,Requests,ModelRequests,ToolInvocations,ToolMilliseconds,LoopMilliseconds,Outcome,FailureCategory,ToolNames,Summary,RecordedAtUtc}=JSON.parse(line);
        manifest.dispatch.push({SessionId,WorkItemId,AgentDefinitionId,ModelId,InputTokens,OutputTokens,PromptCacheHitTokens,PromptCacheMissTokens,LedgerWindowTokens,Treatment,Requests,ModelRequests,ToolInvocations,ToolMilliseconds,LoopMilliseconds,Outcome,FailureCategory,ToolNames,Summary,RecordedAtUtc});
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
    const qaReports=path.join(control,'delivery-qa');
    if(existsSync(qaReports))for(const name of readdirSync(qaReports)){
      if(!/^[0-9a-f]{40}\.json$/.test(name))continue;
      const p=path.join(qaReports,name);
      if(lstatSync(p).isFile())retain('qa-review-'+name,readFileSync(p));
    }
    manifest.designReviews=[];
    const designs=path.join(control,'desktop-design');
    if(existsSync(designs) && !lstatSync(designs).isSymbolicLink()){
      for(const name of readdirSync(designs).sort()){
        if(!/^[a-f0-9]{64}-[1-4]\.json$/i.test(name))continue;
        const file=path.join(designs,name);
        if(!lstatSync(file).isFile())throw new Error('Invalid design receipt');
        const bytes=readFileSync(file);
        const {Number:round,Design,Digest,Votes}=JSON.parse(bytes);
        if('sha256:'+digest(Buffer.from(Design))!==Digest)throw new Error('Design digest mismatch');
        const approved=Votes.length===4 && new Set(Votes.map(v=>v.Session)).size===4 &&
          ['factory.tactical-architecture-analyst','factory.strategic-architecture-analyst','factory.deliver-manager','factory.release-manager']
          .every((role,i)=>Votes[i].Role===role && Votes[i].Digest===Digest && Votes[i].SystemDecision==='approve' && Votes[i].ScreenDecision==='approve');
        if(approved){
          const {designSystem}=JSON.parse(Design);
          if(!designSystem || typeof designSystem!=='object')throw new Error('Approved design system missing');
          if(manifest.designSystem)throw new Error('Ambiguous approved design');
          const system=Buffer.from(JSON.stringify({round,designDigest:Digest,designSystem},null,2));
          manifest.designSystem={round,Digest,hash:retain('design-system.json',system)};
        }
        manifest.designReviews.push({round,Digest,approved,hash:retain('design-'+name,bytes)});
      }
    }
    if(manifest.dispatch.some(t=>t.ToolNames.length) && !manifest.designReviews.some(d=>d.approved))
      throw new Error('Editor activity without a reviewed design');
    if(stage==='windows-release-verified'){
      const delivery=JSON.parse(readFileSync(path.join(dir,'delivery.json'),'utf8'));
      if(manifest.designSystem?.Digest!==delivery.designDigest ||
         manifest.dispatch.filter(t=>t.AgentDefinitionId.Value==='factory.delivery-qa' && t.Outcome==='Completed' && !t.ToolNames.length).length<2)
        throw new Error('Delivery missing approved design or independent QA dispatch');
    }
    manifest.desktop=[];
    for(const entry of readdirSync(scratch,{withFileTypes:true})){
      if(!entry.isDirectory() || !/^factory-gui-[a-z0-9.]+$/i.test(entry.name))continue;
      const from=path.join(scratch,entry.name);
      if(lstatSync(from).isSymbolicLink())throw new Error('Refused linked desktop evidence');
      const folder=path.join('windows',entry.name);
      mkdirSync(path.join(dir,folder),{recursive:true});
      for(const name of readdirSync(from)){
        if(!/^(?:driver\.log|frames\.log|identity\.json|visual\.json|approved\.json|qa-[a-z-]+\.png|candidate-(?:stdout|stderr)-\d+\.log|candidate-exit-\d+\.json|AC-\d+-\d+\.(?:png|txt|delta|before|space))$/.test(name))continue;
        const file=path.join(from,name);
        if(!lstatSync(file).isFile())throw new Error('Refused non-file desktop evidence');
        const hash=retain(path.join(folder,name),readFileSync(file));
        manifest.desktop.push({folder,name,hash});
      }
    }
    const base=repair?.baseline || git('rev-list','--max-parents=0','HEAD').toString().trim();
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
