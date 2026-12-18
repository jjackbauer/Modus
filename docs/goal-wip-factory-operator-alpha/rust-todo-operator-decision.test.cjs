const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const path = require('node:path');

const source = readFileSync(path.join(__dirname, 'rust-todo-operator-probe.cjs'), 'utf8');
const start = source.indexOf('      const compilerFailure=');
const end = source.indexOf('      // Apply classified recovery outside', start);
assert.ok(start >= 0 && end > start, 'retry decision fragment not found');
const decide = new Function('fault', 'deadline', 'reviewedRepairDigest',
  source.slice(start, end) + ' return !!legacyPermitted && !!fault.remaining && Date.now()<deadline;');

const fault = {
  category: 'implementation-agent-failed:ToolFailureLimitReached',
  remaining: 1,
  observations: [
    {
      outcome: 'Failed',
      failureCategory: 'ToolFailureLimitReached',
      summary: 'Execution port returned; model identity is requested; steps=7; toolErrors=0; reason=closed-inspections'
    },
    {
      outcome: 'Failed',
      failureCategory: 'Failed',
      summary: 'Execution port returned; model identity is requested; steps=22; toolErrors=0; check=101; check=101; check=101; reason=verification-not-ready'
    },
    {
      outcome: 'Failed',
      failureCategory: 'ToolFailureLimitReached',
      summary: 'Execution port returned; model identity is requested; steps=7; toolErrors=0; reason=closed-inspections'
    }
  ]
};
const accepts = (value, reviewedRepairDigest = null) =>
  decide(value, Date.now() + 10000, reviewedRepairDigest);
assert.equal(accepts(fault), true);
assert.equal(accepts({ ...fault, remaining: 0 }), false);
assert.equal(accepts({ ...fault, observations: fault.observations.filter((_, index) => index !== 1) }), false);
const green = structuredClone(fault);
green.observations[1].summary = green.observations[1].summary.replace('check=101', 'check=0');
assert.equal(accepts(green), false);
const unrelated = structuredClone(fault);
unrelated.observations[2].summary = unrelated.observations[2].summary.replace('closed-inspections', 'permission-denied');
assert.equal(accepts(unrelated), false);


 // Trial 49834788005 had a locked compiler failure, then a successful test
 // check followed by further attributable tool writes. Readiness was refused.
 // Retrying the pending recheck is not accepting the candidate. The earlier
 // unclassified list error from that trial must still fail closed.
const recheckAfterGreen={
  category:'implementation-agent-failed:verification-not-ready',remaining:2,
  observations:[
    {outcome:'Completed',failureCategory:null,summary:'Execution port returned; model identity is requested; steps=20; toolErrors=0; check=wall-limit'},
    {outcome:'Failed',failureCategory:'validation-failed',summary:'revision=1bd5500c7e0b249ef082394ebf4751c074cb1784; Cargo locked build/test failed; exit=101; isolated=True; wall=False; memory=False; codes=E0425; sites=src/ui.rs:6:24 E0425; failedTests='},
    {outcome:'Failed',failureCategory:'ToolFailureLimitReached',summary:'Execution port returned; model identity is requested; steps=8; toolErrors=3; factory.tool.list-files=timeout; factory.tool.apply-patch=patch-context-not-found; factory.tool.apply-patch=patch-context-not-found; check=0'},
    {outcome:'Failed',failureCategory:'Failed',summary:'Execution port returned; model identity is requested; steps=20; pendingCargoRecheck=1; toolErrors=0; check=0; reason=verification-not-ready'}
  ]
};
assert.equal(accepts(recheckAfterGreen),true,'a clean observed passing test followed by a successful write requires bounded recheck');
assert.equal(accepts({...recheckAfterGreen,remaining:0}),false);
assert.equal(decide(recheckAfterGreen,Date.now()-1,null),false);
for(const category of ['tool-error','permission-denied','path-outside-worktree','path-reparse-point','access-denied']){
  const denied=structuredClone(recheckAfterGreen);
  denied.observations[2].summary=denied.observations[2].summary.replace('list-files=timeout','list-files='+category);
  assert.equal(accepts(denied),false);
}
for(const suffix of ['pendingCargoRecheck=0; ','','pendingCargoRecheck=1; toolErrors=1; factory.tool.list-files=timeout; ']){
  const denied=structuredClone(recheckAfterGreen);
  denied.observations[3].summary=denied.observations[3].summary.replace('pendingCargoRecheck=1; toolErrors=0; ',suffix+'toolErrors=0; ');
  assert.equal(accepts(denied),false);
}
const noCompiler=structuredClone(recheckAfterGreen);noCompiler.observations.splice(1,1);assert.equal(accepts(noCompiler),false);

const patchContextAfterFailedVerification = {
  category: 'implementation-agent-failed:ToolFailureLimitReached',
  remaining: 2,
  observations: [
    {
      outcome: 'Failed',
      failureCategory: 'Failed',
      summary: 'Execution port returned; model identity is requested; steps=25; toolErrors=0; check=wall-limit; check=101; reason=verification-not-ready'
    },
    {
      outcome: 'Failed',
      failureCategory: 'ToolFailureLimitReached',
      summary: 'Execution port returned; model identity is requested; steps=5; toolErrors=3; factory.tool.apply-patch=patch-context-not-found; factory.tool.apply-patch=patch-context-not-found; factory.tool.apply-patch=patch-context-not-found'
    },
    {
      outcome: 'Failed',
      failureCategory: 'ToolFailureLimitReached',
      summary: 'Execution port returned; model identity is requested; steps=11; toolErrors=1; factory.tool.apply-patch=patch-context-not-found'
    }
  ]
};
assert.equal(accepts(patchContextAfterFailedVerification), true);
const patchAfterGreen = structuredClone(patchContextAfterFailedVerification);
patchAfterGreen.observations[0].summary = patchAfterGreen.observations[0].summary.replace('check=101', 'check=0');
assert.equal(accepts(patchAfterGreen), false);
const unrelatedToolFailure = structuredClone(patchContextAfterFailedVerification);
unrelatedToolFailure.observations[2].summary = unrelatedToolFailure.observations[2].summary.replace(
  'patch-context-not-found', 'permission-denied');
assert.equal(accepts(unrelatedToolFailure), false);

// Observed in trial 49681516139 from the second implementation failure. The latest
// dispatch hit patch conflicts and never reached Cargo, after earlier failed checks.
const verificationAfterPatchConflicts = {
  category: 'implementation-agent-failed:verification-not-ready',
  remaining: 1,
  observations: [
    {
      outcome: 'Failed', failureCategory: 'Failed',
      summary: 'Execution port returned; model identity is requested; steps=20; toolErrors=4; factory.tool.read-file=tool-error; factory.tool.apply-patch=patch-context-not-found; factory.tool.apply-patch=patch-context-not-found; check=101; check=101; reason=verification-not-ready'
    },
    {
      outcome: 'Failed', failureCategory: 'Failed',
      summary: 'Execution port returned; model identity is requested; steps=18; toolErrors=0; check=101; reason=verification-not-ready'
    },
    {
      outcome: 'Failed', failureCategory: 'Failed',
      summary: 'Execution port returned; model identity is requested; steps=17; toolErrors=2; factory.tool.apply-patch=patch-context-not-found; factory.tool.apply-patch=patch-context-not-found; reason=verification-not-ready'
    }
  ]
};
assert.equal(accepts(verificationAfterPatchConflicts), true);
assert.equal(accepts({ ...verificationAfterPatchConflicts, remaining: 0 }), false);
const unverifiedPatchConflicts = structuredClone(verificationAfterPatchConflicts);
unverifiedPatchConflicts.observations = unverifiedPatchConflicts.observations.slice(-1);
assert.equal(accepts(unverifiedPatchConflicts), false);
const verifiedPatchConflicts = structuredClone(verificationAfterPatchConflicts);
verifiedPatchConflicts.observations[1].summary = verifiedPatchConflicts.observations[1].summary.replace('check=101', 'check=0');
assert.equal(accepts(verifiedPatchConflicts), false);
const deniedPatchConflicts = structuredClone(verificationAfterPatchConflicts);
deniedPatchConflicts.observations[2].summary = deniedPatchConflicts.observations[2].summary.replace('patch-context-not-found', 'permission-denied');
assert.equal(accepts(deniedPatchConflicts), false);
const miscountedPatchConflicts = structuredClone(verificationAfterPatchConflicts);
miscountedPatchConflicts.observations[2].summary = miscountedPatchConflicts.observations[2].summary.replace('toolErrors=2', 'toolErrors=3');
assert.equal(accepts(miscountedPatchConflicts), false);

const failedNamedRegression = {
  category: 'validation-failed',
  remaining: 2,
  observations: [
    {
      outcome: 'Completed',
      failureCategory: null,
      summary: 'Execution port returned; model identity is requested; steps=28; toolErrors=0; check=101'
    },
    {
      outcome: 'Failed',
      failureCategory: 'validation-failed',
      summary: 'revision=43c8cce0e13f9d72f2e684f2dd8c5b4222554cd9; Cargo locked build/test failed; exit=101; isolated=True; wall=False; memory=False; codes=; sites=; failedTests=rejects_corrupt_file_instead_of_returning_partial_data'
    }
  ]
};
assert.equal(accepts(failedNamedRegression), true);
const unnamedRegression = structuredClone(failedNamedRegression);
unnamedRegression.observations[1].summary = unnamedRegression.observations[1].summary.replace(
  'rejects_corrupt_file_instead_of_returning_partial_data', '');
assert.equal(accepts(unnamedRegression), false);

const reviewedRuntimeRepair = {
  category: 'implementation-agent-failed:ToolFailureLimitReached',
  remaining: 1,
  observations: [
    {
      outcome: 'Failed',
      failureCategory: 'ToolFailureLimitReached',
      summary: 'Execution port returned; model identity is requested; steps=6; toolErrors=0; reason=closed-inspections'
    },
    {
      outcome: 'Failed',
      failureCategory: 'ToolFailureLimitReached',
      summary: 'Execution port returned; model identity is requested; steps=7; toolErrors=0; reason=closed-inspections'
    },
    {
      outcome: 'Failed',
      failureCategory: 'ToolFailureLimitReached',
      summary: 'Execution port returned; model identity is requested; steps=10; toolErrors=0; reason=closed-inspections'
    }
  ]
};
const reviewedDigest = 'sha256:febd65959d9d2e7498fbb4d38a5107273e9138693ed5c2d6d6ded7b7751df23e';
assert.equal(accepts(reviewedRuntimeRepair, reviewedDigest), true);
assert.equal(accepts(reviewedRuntimeRepair), false);
const mixedRuntimeRepair = structuredClone(reviewedRuntimeRepair);
mixedRuntimeRepair.observations[2].summary = mixedRuntimeRepair.observations[2].summary.replace(
  'closed-inspections', 'permission-denied');
assert.equal(accepts(mixedRuntimeRepair, reviewedDigest), false);

const reviewStart = source.indexOf('function repairMissingCargoRequirements(');
const reviewEnd = source.indexOf('function verifyDispatch(', reviewStart);
assert.ok(reviewStart >= 0 && reviewEnd > reviewStart, 'review repair decision not found');
const repairReview = new Function('createHash', source.slice(reviewStart, reviewEnd) + ';return repairMissingCargoRequirements;')(require('node:crypto').createHash);
const headSha = 'af01e952574472397d1a38221ce4bcb57c0ac178';
const review = {
  headSha,
  evidenceDigest: 'sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef',
  evidence: [
    { kind: 1, outcome: 'passed', reviewedSha: headSha,
      detail: 'cargo --release --locked --workspace;build=passed;regressions=passed;repository=not-applicable' },
    { kind: 2, outcome: 'failed', reviewedSha: headSha,
      detail: 'scenarios=desktop=fail;platform=Win32NT;failures=desktop:desktop-driver-failed:candidate-exit=1;stderr=sha256:bdc665fe8fd8bc7db2a577f304a448096f48086b18819ea6fbd58ed91afda180;cause=opengl-2-unavailable;evidence=C:\\\\runner\\\\factory-gui' },
    { kind: 3, outcome: 'passed', reviewedSha: headSha,
      detail: 'no-reparse-escape=pass;cargo-metadata=pass;single-repository=pass;project-inside-worktree=pass;cargo-binary-count=pass' },
    { kind: 4, outcome: 'passed', reviewedSha: headSha,
      detail: 'no-reparse-escape=pass;no-executable-payload=pass;no-secret-material=pass' }
  ]
};
assert.equal(repairReview(review), true);
const wgpuReview = structuredClone(review);
wgpuReview.evidence[1].detail = wgpuReview.evidence[1].detail.replace(
  'opengl-2-unavailable', 'wgpu-adapter-unavailable');
assert.equal(repairReview(wgpuReview), true);
for (const mutate of [
  value => { value.evidence[1].detail = value.evidence[1].detail.replace('opengl-2-unavailable', 'unknown'); },
  value => { value.evidence[3].outcome = 'failed'; },
  value => { value.evidence[1].reviewedSha = '0000000000000000000000000000000000000000'; },
  value => { value.evidence[0].outcome = 'failed'; }
]) {
  const refused = structuredClone(review);
  mutate(refused);
  assert.equal(repairReview(refused), false);
}

// Observed in trial 49686534913 attempt 2: a known review rejection was followed by
// failed Cargo checks and bounded timeouts without tool errors. Never mistake a timeout for readiness.
const timedOutReviewRepair = {
  "category": "implementation-agent-failed:verification-not-ready",
  "remaining": 2,
  "observations": [
    {
      "outcome": "Failed",
      "failureCategory": "ToolFailureLimitReached",
      "summary": "Execution port returned; model identity is requested; steps=22; toolErrors=0; reason=closed-inspections"
    },
    {
      "outcome": "Failed",
      "failureCategory": "Failed",
      "summary": "Execution port returned; model identity is requested; steps=23; toolErrors=0; check=101; check=101; reason=verification-not-ready"
    },
    {
      "outcome": "Failed",
      "failureCategory": "Failed",
      "summary": "Execution port returned; model identity is requested; steps=26; toolErrors=0; check=101; check=101; check=101; check=wall-limit; check=wall-limit; reason=verification-not-ready"
    }
  ]
};
assert.equal(accepts(timedOutReviewRepair, reviewedDigest), true);
assert.equal(accepts(timedOutReviewRepair), false);
assert.equal(accepts({...timedOutReviewRepair, remaining:0},reviewedDigest), false);
const wallAfterGreen=structuredClone(timedOutReviewRepair);
wallAfterGreen.observations[1].summary=wallAfterGreen.observations[1].summary.replace('check=101','check=0');
assert.equal(accepts(wallAfterGreen,reviewedDigest),false);
const wallAfterPermission=structuredClone(timedOutReviewRepair);
wallAfterPermission.observations[0].summary=wallAfterPermission.observations[0].summary.replace('reason=closed-inspections','reason=tool-not-offered');
assert.equal(accepts(wallAfterPermission,reviewedDigest),false);
const wallOnly=structuredClone(timedOutReviewRepair);
wallOnly.observations=wallOnly.observations.slice(-1);
wallOnly.observations[0].summary=wallOnly.observations[0].summary.replaceAll('check=101; ','');
assert.equal(accepts(wallOnly,reviewedDigest),false);

// This is a policy-unit test only: live approval still comes from observed UI evidence.
{
const {createHash}=require('node:crypto');
const start=source.indexOf('function inspectAcceptedReview(');
const end=source.indexOf('function verifyDispatch(',start);
assert.ok(start>=0&&end>start);
const inspectAcceptedReview=new Function('createHash','require',source.slice(start,end)+'\nreturn inspectAcceptedReview;')(createHash,require);
const sha=s=>'sha256:'+createHash('sha256').update(s).digest('hex');
const baseline='a'.repeat(40), head='b'.repeat(40), contract='frozen bytes', plan={desktop:[{id:'AC-1'},{id:'AC-2'}]};
const proposal={requirementDigest:sha("requirement")};
const kinds=['Validation','RequirementCoverage','ArchitecturalConformance','Security'];
const evidence=kinds.map((k,i)=>({kind:i+1,outcome:'passed',reviewedSha:head,artifactDigest:sha(k)}));
evidence[0].detail='cargo --release --locked --workspace;build=passed;regressions=passed;repository=not-applicable';
evidence[1].detail='scenarios=AC-1=pass,AC-2=pass;platform=Win32NT;failures=';
evidence[1].subjectDigest=sha(contract);
const review={headSha:head,reviewedSha:head,baseSha:baseline,requirementDigest:proposal.requirementDigest,contractDigest:sha(contract),
acceptanceContractDigest:sha(contract),reviewDigest:sha('review'),scenarios:'AC-1=pass,AC-2=pass',
evidenceDigest:sha('review-evidence|'+evidence.map((e,i)=>kinds[i]+':'+e.artifactDigest).join('|'))};
// Run the actual pane filter against the loading state captured in run 49965610251.
const wait=source.slice(source.indexOf("stage='review';")).match(/filter\(\{hasText: (\/[^\n]+?\/)\}\)\.waitFor/);
assert.ok(wait);
const ready=new RegExp(wait[1].slice(1,-1));
assert.equal(ready.test(JSON.stringify({loading:true,kind:'review'},null,2)),false);
assert.ok(ready.test(JSON.stringify({review,evidence},null,2)));
assert.ok(ready.test(JSON.stringify({error:'missing'})));
const check=p=>inspectAcceptedReview(p,proposal,baseline,contract,plan,'Win32NT');
assert.equal(check({review,evidence}),review);
for(const mutate of [
p=>p.evidence[1].outcome='failed',
p=>p.evidence[0].reviewedSha=baseline,
p=>p.review.evidenceDigest=sha('change'),
p=>p.review.contractDigest=sha('other'),
p=>p.evidence[1].detail=p.evidence[1].detail.replace('AC-2=pass','AC-2=fail'),
p=>p.evidence[1].detail=p.evidence[1].detail.replace('Win32NT','Unix'),
p=>p.evidence.splice(2,1),
]){
 const p=structuredClone({review,evidence});mutate(p);assert.throws(()=>check(p));
}
console.log('review proof negative checks pass');

}

 // Actual trial 49696841856 rejected the exit-0 candidate before retaining a desktop frame.
 // Only the new host-classified evidence may authorize a bounded review repair, not an unclassified exit code.
 {
 const {createHash}=require('node:crypto');
 const sha=s=>'sha256:'+createHash('sha256').update(s).digest('hex');
 const kinds=['Validation','RequirementCoverage','ArchitecturalConformance','Security'];
 const aggregate=e=>sha('review-evidence|'+e.map((check,i)=>kinds[i]+':'+check.artifactDigest).join('|'));
 const observed={
  "headSha": "ebd1e52dfc6325c2d9e275338ce82aa2503e1fd6",
  "evidenceDigest": "sha256:483a2c2c56b3b3a1b7eebca041b9b6e28f0d3679f1b96845edd24898b9a5b088",
  "evidence": [
    {
      "kind": 1,
      "outcome": "passed",
      "reviewedSha": "ebd1e52dfc6325c2d9e275338ce82aa2503e1fd6",
      "artifactDigest": "sha256:05211d2109c94fb9502203827dec3b725a8bd11ff6a068bddca0a5ff361c0d78",
      "subjectDigest": "sha256:0183c44dd6f8931cdb8a6580df65c5fab5e9eb3f462f65d4450a697b1b0730f6",
      "detail": "cargo --release --locked --workspace;build=passed;regressions=passed;repository=not-applicable"
    },
    {
      "kind": 2,
      "outcome": "failed",
      "reviewedSha": "ebd1e52dfc6325c2d9e275338ce82aa2503e1fd6",
      "artifactDigest": "sha256:971dea962905f224c02e9d01494ed821705195f3236759bb6d6f8b063bd794d1",
      "subjectDigest": "sha256:f71d6f6475d85bf1627a4edf157649cf7365ed4f099f76a237fb8b031a576904",
      "detail": "scenarios=desktop=fail;platform=Win32NT;failures=desktop:desktop-driver-failed:candidate-exit=0;stderr=sha256:e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855;evidence=C:\\runner\\factory-gui"
    },
    {
      "kind": 3,
      "outcome": "passed",
      "reviewedSha": "ebd1e52dfc6325c2d9e275338ce82aa2503e1fd6",
      "artifactDigest": "sha256:8c794830954cb3f51d95877fa5ad90973f9810981b2ec535a870be73ef5c45dc",
      "subjectDigest": "sha256:fed00efff58c94ace65a4b37edf793e59ff1cb398b5f5deb0385d982efc56d9e",
      "detail": "no-reparse-escape=pass;cargo-metadata=pass;single-repository=pass;project-inside-worktree=pass;cargo-binary-count=pass"
    },
    {
      "kind": 4,
      "outcome": "passed",
      "reviewedSha": "ebd1e52dfc6325c2d9e275338ce82aa2503e1fd6",
      "artifactDigest": "sha256:045d5ba002148c8e820b07975db437504778a4dece7688329e11348a1149e1ba",
      "subjectDigest": "sha256:eb03778db6da68a7dea28deb7ab4cc13d29c731fd612a98313c4c0a37a5e20f3",
      "detail": "no-reparse-escape=pass;no-executable-payload=pass;no-secret-material=pass;pinned-tool-surface=pass;closed-dotnet-subcommands=pass;closed-cargo-subcommands=pass;child-output-redaction=pass"
    }
  ]
};
 const frozen=observed.evidence[1].subjectDigest;
 assert.equal(aggregate(observed.evidence),observed.evidenceDigest);
 assert.equal(repairReview(observed,frozen),false);
 const crash=structuredClone(observed);
 const failed=crash.evidence[1];
 failed.detail=failed.detail.replace('candidate-exit=0','candidate-exit=3221225477')
   .replace(';evidence=',';cause=windows-access-violation;evidence=');
 failed.artifactDigest=sha(frozen+'|'+failed.detail+'|');
 crash.evidenceDigest=aggregate(crash.evidence);
 assert.equal(repairReview(crash,frozen),true);
 assert.equal(repairReview(crash,sha('wrong')),false);
 crash.evidence[3].outcome='failed';
 assert.equal(repairReview(crash,frozen),false);
 const overflow=structuredClone(observed);
 const crashed=overflow.evidence[1];
 crashed.detail=crashed.detail.replace('candidate-exit=0','candidate-exit=3221225725')
   .replace(/stderr=sha256:[0-9a-f]{64}/,'stderr=sha256:772f0cd887d9250c20f8197714bc2db441571cdc0778e98785e4c4c3d6ce774e')
   .replace(';evidence=',';cause=windows-startup-stack-overflow;evidence=');
 crashed.artifactDigest=sha(frozen+'|'+crashed.detail+'|');
 overflow.evidenceDigest=aggregate(overflow.evidence);
 assert.equal(repairReview(overflow,frozen),true);
 assert.equal(repairReview(overflow,sha('wrong')),false);
 crashed.detail=crashed.detail.replace('3221225725','101');
 crashed.artifactDigest=sha(frozen+'|'+crashed.detail+'|');
 overflow.evidenceDigest=aggregate(overflow.evidence);
 assert.equal(repairReview(overflow,frozen),false);
 const panic=structuredClone(observed);
 const p=panic.evidence[1];
 p.detail=p.detail.replace('candidate-exit=0','candidate-exit=101').replace(';evidence=',';cause=fltk-null-widget;evidence=');
 p.artifactDigest=sha(frozen+'|'+p.detail+'|');
 panic.evidenceDigest=aggregate(panic.evidence);
 assert.equal(repairReview(panic,frozen),true);
 p.detail=p.detail.replace('fltk-null-widget','unknown');
 p.artifactDigest=sha(frozen+'|'+p.detail+'|');
 panic.evidenceDigest=aggregate(panic.evidence);
 assert.equal(repairReview(panic,frozen),false);
 const cleanExit=structuredClone(observed);
 const coverage=cleanExit.evidence[1];
 coverage.detail=coverage.detail.replace(';evidence=',';cause=clean-exit-before-first-observation;evidence=');
 coverage.artifactDigest=sha(frozen+'|'+coverage.detail+'|');
 cleanExit.evidenceDigest=aggregate(cleanExit.evidence);
 assert.equal(repairReview(cleanExit,frozen),true,'First unobserved clean exit must permit a real bounded rework');
 for (const mutate of [
   x=>x.evidence[3].outcome='failed',
   x=>x.evidence[1].reviewedSha='f'.repeat(40),
   x=>x.evidence[1].subjectDigest=sha('other contract'),
   x=>x.evidenceDigest=sha('other review evidence'),
   x=>x.evidence[1].detail=x.evidence[1].detail.replace('candidate-exit=0','candidate-exit=1'),
   x=>x.evidence[1].detail=x.evidence[1].detail.replace('clean-exit-before-first-observation','unknown'),
 ]) {
   const changed=structuredClone(cleanExit); mutate(changed);
   assert.equal(repairReview(changed,frozen),false);
 }
 assert.equal(repairReview(cleanExit,sha('wrong frozen contract')),false);
 console.log('Clean exit repair requires exact host classification, revision, contract and review evidence');
 }

// Trial 49698911077: the actual mixed read-error/green-check stop is not proof of a safe retry.
const mixedGreenInspectionStop={
  "category": "implementation-agent-failed:ToolFailureLimitReached",
  "remaining": 2,
  "observations": [
    {
      "outcome": "Failed",
      "failureCategory": "Failed",
      "summary": "Execution port returned; model identity is requested; steps=25; toolErrors=1; factory.tool.list-files=tool-error; check=wall-limit; check=101; check=0; check=0; check=101; reason=verification-not-ready"
    },
    {
      "outcome": "Failed",
      "failureCategory": "ToolFailureLimitReached",
      "summary": "Execution port returned; model identity is requested; steps=6; toolErrors=0; reason=closed-inspections"
    },
    {
      "outcome": "Failed",
      "failureCategory": "ToolFailureLimitReached",
      "summary": "Execution port returned; model identity is requested; steps=8; toolErrors=5; factory.tool.read-file=tool-error; factory.tool.read-file=tool-error; factory.tool.read-file=tool-error; check=0; reason=closed-inspections"
    }
  ]
};
assert.equal(accepts(mixedGreenInspectionStop),false);

// Trial 49770563314: a native launch passed AC-1, but the AC-2 step 9 frame
// and OCR were unchanged after the create-task sequence. Neither is acceptance.
{
 const sha=s=>'sha256:'+require('node:crypto').createHash('sha256').update(s).digest('hex');
 const kinds=['Validation','RequirementCoverage','ArchitecturalConformance','Security'];
 const aggregate=e=>sha('review-evidence|'+e.map((check,i)=>kinds[i]+':'+check.artifactDigest).join('|'));
 const observed={
  "headSha": "53fdde1b71343034a6f973460c8486a7aca97d9c",
  "evidenceDigest": "sha256:bfd8a8ad31120ddcb4ce2373509307dcdde24897d549284c99acd8fee97a3c8b",
  "evidence": [
    {
      "kind": 1,
      "outcome": "passed",
      "reviewedSha": "53fdde1b71343034a6f973460c8486a7aca97d9c",
      "artifactDigest": "sha256:5f1429b19745c6aa4d7ed0e96ebda555c924b57ba10091acb226f447dd756478",
      "subjectDigest": "sha256:fbc137f3aa137c0befac35198d04252f28b14b30310aac00b6b12629be6509ff",
      "detail": "cargo --release --locked --workspace;build=passed;regressions=passed;repository=not-applicable"
    },
    {
      "kind": 2,
      "outcome": "failed",
      "reviewedSha": "53fdde1b71343034a6f973460c8486a7aca97d9c",
      "artifactDigest": "sha256:92f16346c6bc815d1bdb736e6178d524e2475e8d5fd3617161712c1a3c36daf9",
      "subjectDigest": "sha256:f71d6f6475d85bf1627a4edf157649cf7365ed4f099f76a237fb8b031a576904",
      "detail": "scenarios=desktop=fail;platform=Win32NT;failures=desktop:desktop-driver-failed:evidence=C:\\Users\\runneradmin\\AppData\\Local\\Temp\\factory-operator-5VTqsH\\runner-temp\\factory-gui-ewvvxjba.4xx"
    },
    {
      "kind": 3,
      "outcome": "passed",
      "reviewedSha": "53fdde1b71343034a6f973460c8486a7aca97d9c",
      "artifactDigest": "sha256:a70cdddbc3f281bca2608d9701f6a5b4a26197a3af03a4860f3ccaf02627971e",
      "subjectDigest": "sha256:286944bc282fe07ba2054c17fc8fee5ad4c4490f9cda848ede001e55150e8b18",
      "detail": "no-reparse-escape=pass;cargo-metadata=pass;single-repository=pass;project-inside-worktree=pass;cargo-binary-count=pass"
    },
    {
      "kind": 4,
      "outcome": "passed",
      "reviewedSha": "53fdde1b71343034a6f973460c8486a7aca97d9c",
      "artifactDigest": "sha256:045d5ba002148c8e820b07975db437504778a4dece7688329e11348a1149e1ba",
      "subjectDigest": "sha256:eb03778db6da68a7dea28deb7ab4cc13d29c731fd612a98313c4c0a37a5e20f3",
      "detail": "no-reparse-escape=pass;no-executable-payload=pass;no-secret-material=pass;pinned-tool-surface=pass;closed-dotnet-subcommands=pass;closed-cargo-subcommands=pass;child-output-redaction=pass"
    }
  ]
};
 const contract="{\"schemaVersion\":1,\"supportedClass\":\"rust-desktop\",\"desktop\":[{\"id\":\"AC-1\",\"steps\":[\"see:Tasks\"]},{\"id\":\"AC-2\",\"steps\":[\"key:ctrl\\u002Bn\",\"type:orchard\",\"key:tab\",\"type:garden\",\"key:tab\",\"type:2031-04-22\",\"key:tab\",\"type:high\",\"key:enter\",\"see:orchard\",\"key:ctrl\\u002Be\",\"key:ctrl\\u002Ba\",\"type:harvest\",\"key:enter\",\"absent:orchard\",\"see:harvest\",\"key:space\",\"key:ctrl\\u002B3\",\"see:harvest\",\"key:ctrl\\u002B2\",\"absent:harvest\",\"see:Tasks\",\"key:ctrl\\u002B3\",\"key:space\",\"key:ctrl\\u002B2\",\"see:harvest\",\"key:delete\",\"key:ctrl\\u002B1\",\"absent:harvest\",\"see:Tasks\"]},{\"id\":\"AC-3\",\"steps\":[\"key:ctrl\\u002Bn\",\"type:apples\",\"key:tab\",\"type:garden\",\"key:tab\",\"type:2031-04-22\",\"key:tab\",\"type:high\",\"key:enter\",\"see:apples\",\"see:garden\",\"see:2031-04-22\",\"see:high\",\"key:ctrl\\u002Bn\",\"type:ledger\",\"key:tab\",\"type:office\",\"key:tab\",\"type:2032-05-23\",\"key:tab\",\"type:low\",\"key:enter\",\"see:ledger\",\"see:office\",\"see:2032-05-23\",\"see:low\",\"key:ctrl\\u002Bf\",\"type:garden\",\"key:enter\",\"absent:ledger\",\"see:apples\",\"key:ctrl\\u002Bf\",\"key:ctrl\\u002Ba\",\"type:office\",\"key:enter\",\"absent:apples\",\"see:ledger\",\"key:space\",\"key:ctrl\\u002B2\",\"absent:ledger\",\"see:Tasks\",\"key:ctrl\\u002B3\",\"see:ledger\",\"key:ctrl\\u002Bf\",\"key:ctrl\\u002Ba\",\"key:delete\",\"key:enter\",\"key:ctrl\\u002B1\",\"see:apples\",\"see:ledger\"]},{\"id\":\"AC-4\",\"steps\":[\"restart\",\"key:ctrl\\u002B1\",\"absent:harvest\",\"see:apples\",\"see:ledger\",\"see:2031-04-22\",\"see:high\",\"key:ctrl\\u002B3\",\"absent:apples\",\"see:ledger\",\"see:office\",\"see:2032-05-23\",\"see:low\",\"key:ctrl\\u002B2\",\"absent:ledger\",\"see:apples\",\"see:garden\"]},{\"id\":\"AC-5\",\"steps\":[\"key:ctrl\\u002Bn\",\"key:enter\",\"see:Required\",\"key:esc\",\"key:ctrl\\u002B1\",\"see:apples\",\"see:ledger\"]},{\"id\":\"AC-6\",\"steps\":[\"restart\",\"key:ctrl\\u002B1\",\"absent:harvest\",\"see:apples\",\"see:ledger\",\"see:Tasks\"]}]}";
 const frozen=sha(contract);
 assert.equal(observed.evidence[1].subjectDigest,frozen);
 assert.equal(aggregate(observed.evidence),observed.evidenceDigest);
 const plan=JSON.parse(contract);
 assert.equal(repairReview(observed,frozen,plan),false);
 const classified=structuredClone(observed);
 const coverage=classified.evidence[1];
 coverage.detail=coverage.detail.replace('desktop-driver-failed:evidence=','desktop-driver-failed:cause=desktop-observation-mismatch;scenario=AC-2;step=9;binary=sha256:9b1eafdc547dd2b6bfaa3e54292fb8f2558c7eb0ccc09eed93b0c029b8e0076b;frame=sha256:d72b7093a9dd80135c1b9073ee78603002789bb62135e363458df10c8c1d674f;ocr=sha256:16122dcfc2e7d50b11db0e70f328578b970230b1b69acb187688ea3bee5599b7;evidence=');
 const rehash=x=>{x.evidence[1].artifactDigest=sha(frozen+'|'+x.evidence[1].detail+'|');x.evidenceDigest=aggregate(x.evidence);};
 rehash(classified);
 const exactEvidence=m=>m[1]==='AC-2'&&m[2]==='9'&&m[3]==='9b1eafdc547dd2b6bfaa3e54292fb8f2558c7eb0ccc09eed93b0c029b8e0076b'&&m[4]==='d72b7093a9dd80135c1b9073ee78603002789bb62135e363458df10c8c1d674f'&&m[5]==='16122dcfc2e7d50b11db0e70f328578b970230b1b69acb187688ea3bee5599b7';
 assert.equal(repairReview(classified,frozen,plan,exactEvidence),true,'Observed native mismatch must permit bounded rework, not acceptance');
 assert.equal(repairReview(classified,frozen,plan),false);
 assert.equal(repairReview(classified,frozen,plan,()=>false),false);
 for(const mutate of [
  x=>x.evidence[1].detail=x.evidence[1].detail.replace('step=9','step=8'),
  x=>x.evidence[1].detail=x.evidence[1].detail.replace('scenario=AC-2','scenario=AC-99'),
  x=>x.evidence[1].detail=x.evidence[1].detail.replace('d72b7093','00000000'),
  x=>x.evidence[1].reviewedSha='f'.repeat(40),
  x=>x.evidence[1].subjectDigest=sha('other contract'),
  x=>x.evidence[0].detail=x.evidence[0].detail.replace('regressions=passed','regressions=no-tests'),
  x=>x.evidence[3].outcome='failed',
 ]) {const changed=structuredClone(classified);mutate(changed);rehash(changed);assert.equal(repairReview(changed,frozen,plan,exactEvidence),false);}
 const close=structuredClone(classified);
 close.evidence[1].detail=close.evidence[1].detail.replace('desktop-observation-mismatch','desktop-close-timeout');
 rehash(close);
 assert.equal(repairReview(close,frozen,plan,()=>true),false);
 close.evidence[1].detail=close.evidence[1].detail.replace('AC-2;step=9','AC-3;step=49');
 rehash(close);
 assert.equal(repairReview(close,frozen,plan,()=>true),true);
 assert.equal(repairReview(close,frozen,plan,()=>false),false);
 const altered=structuredClone(classified);altered.evidenceDigest=sha('tampered');
 assert.equal(repairReview(altered,frozen,plan,exactEvidence),false);
 console.log('Native mismatch rework requires exact revision, contract, step, review digests and retained evidence');
}

{
 const fs=require('node:fs'), p=require('node:path'), crypto=require('node:crypto');
 const start=source.indexOf('function verifyNativeMismatch(');
 const end=source.indexOf('function repairMissingCargoRequirements(',start);
 const verify=new Function('require','path','createHash',source.slice(start,end)+';return verifyNativeMismatch;')(require,p,crypto.createHash);
 const root=fs.mkdtempSync(p.join(require('node:os').tmpdir(),'native-repair-test-'));
 try{
  const folder=p.join(root,'factory-gui-fixture.1');fs.mkdirSync(folder);
  const contract='sha256:'+'a'.repeat(64),binary='b'.repeat(64),frame=Buffer.from('frame'),ocr=Buffer.from('tasks');
  const hash=b=>crypto.createHash('sha256').update(b).digest('hex');
  fs.writeFileSync(p.join(folder,'identity.json'),JSON.stringify({contractDigest:contract,sha256:binary,platform:'Win32NT'}));
  fs.writeFileSync(p.join(folder,'driver.log'),'Traceback\nRuntimeError: desktop-observation-mismatch\r\n');
  fs.writeFileSync(p.join(folder,'AC-2-9.png'),frame);fs.writeFileSync(p.join(folder,'AC-2-9.txt'),ocr);
  const match=['','AC-2','9',binary,hash(frame),hash(ocr),folder];
  assert.equal(verify(match,root,contract),true);
  const closing=['desktop-driver-failed:cause=desktop-close-timeout;',...match.slice(1)];
  assert.equal(verify(closing,root,contract),false);
  fs.writeFileSync(p.join(folder,'driver.log'),'RuntimeError: desktop-close-timeout\n');
  assert.equal(verify(closing,root,contract),true);
  assert.equal(verify(match,root,contract),false);
  fs.writeFileSync(p.join(folder,'driver.log'),'RuntimeError: desktop-observation-mismatch\n');
  // The trusted temporary root may be spelled through an OS alias (Windows
  // short name or junction), whereas the Python driver returns its long path.
  const alias=p.join(root,'trusted-root-alias');
  fs.symlinkSync(root,alias,process.platform==='win32'?'junction':'dir');
  const aliasReasons=[];
  assert.equal(verify(match,alias,contract,reason=>aliasReasons.push(reason)),true,
    'native review accepts the canonical spelling of the trusted scratch root: '+aliasReasons.join(','));

  // Model the distinct DOS short-name spellings independently of whether the
  // CI volume happens to generate 8.3 names. Only native resolution knows
  // these are the same directory; no path prefix is stripped or guessed.
  const win=p.win32, canonical=String.raw`C:\Users\runneradmin\AppData\Local\Temp\factory-operator-test\runner-temp`,
    supplied=String.raw`C:\Users\RUNNER~1\AppData\Local\Temp\factory-operator-test\runner-temp`,
    configured=String.raw`C:\Users\runneradmin\AppData\Local\Temp\FACTO~1\runner-temp`;
  const base='factory-gui-fixture.1', trustedChild=win.join(canonical,base), suppliedChild=win.join(supplied,base);
  const contents=new Map([
    [win.join(trustedChild,'identity.json'),Buffer.from(JSON.stringify({contractDigest:contract,sha256:binary,platform:'Win32NT'}))],
    [win.join(trustedChild,'driver.log'),Buffer.from('Traceback\nRuntimeError: desktop-observation-mismatch\r\n')],
    [win.join(trustedChild,'AC-2-9.png'),frame],[win.join(trustedChild,'AC-2-9.txt'),ocr]]);
  const nativeResolution=new Map([[configured,canonical],[supplied,canonical],[canonical,canonical],[suppliedChild,trustedChild],[trustedChild,trustedChild]]);
  const fakeFs={
    realpathSync:{native:value=>{if(!nativeResolution.has(value))throw new Error('unexpected path');return nativeResolution.get(value);}},
    lstatSync:value=>({isFile:()=>contents.has(value),isDirectory:()=>!contents.has(value),isSymbolicLink:()=>false,size:contents.get(value)?.length||0}),
    readFileSync:value=>{if(!contents.has(value))throw new Error('read outside trusted evidence');return contents.get(value);}
  };
  const verifyWin=new Function('require','path','createHash',source.slice(start,end)+';return verifyNativeMismatch;')(
    id=>id==='node:fs'?fakeFs:require(id),win,crypto.createHash);
  const winReasons=[];
  assert.equal(verifyWin([...match.slice(0,-1),suppliedChild],configured,contract,reason=>winReasons.push(reason)),true,
    'native Windows path resolution, not spelling, establishes the exact trusted parent: '+winReasons.join(','));

  const unrelated=fs.mkdtempSync(p.join(require('node:os').tmpdir(),'native-unrelated-'));
  try{
    const unrelatedAlias=p.join(unrelated,'foreign-root-alias');
    fs.symlinkSync(root,unrelatedAlias,process.platform==='win32'?'junction':'dir');
    const foreign=[...match.slice(0,-1),p.join(unrelatedAlias,p.basename(folder))];
    assert.equal(verify(foreign,root,contract),false,'untrusted parent alias is not a trial path');
    // A junction to a trusted ancestor must not smuggle a foreign path into
    // the observation verifier either.
    const ancestorAlias=p.join(unrelated,'foreign-ancestor');
    fs.symlinkSync(p.dirname(root),ancestorAlias,process.platform==='win32'?'junction':'dir');
    assert.equal(verify([...match.slice(0,-1),p.join(ancestorAlias,p.basename(root),p.basename(folder))],root,contract),false);
  }finally{fs.rmSync(unrelated,{recursive:true,force:true});}
  const link=p.join(root,'factory-gui-link.1');
  fs.symlinkSync(folder,link,process.platform==='win32'?'junction':'dir');
  assert.equal(verify([...match.slice(0,-1),link],root,contract),false,'linked observation folder cannot authorize rework');
  assert.equal(verify(match,root,'sha256:'+'c'.repeat(64)),false);
  assert.equal(verify(match,folder,contract),false);
  fs.writeFileSync(p.join(folder,'AC-2-9.png'),'changed');assert.equal(verify(match,root,contract),false);
 }finally{fs.rmSync(root,{recursive:true,force:true});}
}

// Trial 49800891061 produced the first truly typed native visual rejection.
// Replaying its retained review must reach the evidence verifier; if it cannot
// authorize rework live, report a named refusal rather than silently giving up.
{
 const observed={
  "headSha": "051f3e1ee207f4079556b752e6b6b37e4fab1b78",
  "evidenceDigest": "sha256:e4b8a11efef4ccaeb43d2204e81482ae3f77b77954e72b0714f1964d379d6344",
  "evidence": [
    {
      "kind": 1,
      "outcome": "passed",
      "reviewedSha": "051f3e1ee207f4079556b752e6b6b37e4fab1b78",
      "artifactDigest": "sha256:edb2be29f01e486f7f57638608fcfc016c76f59e88fc5b1571ce5cb1ce81872c",
      "subjectDigest": "sha256:f0aaf822325a3d1dfd1740f894e097673d7e591f9d15830b083b69b984d64aba",
      "detail": "cargo --release --locked --workspace;build=passed;regressions=passed;repository=not-applicable"
    },
    {
      "kind": 2,
      "outcome": "failed",
      "reviewedSha": "051f3e1ee207f4079556b752e6b6b37e4fab1b78",
      "artifactDigest": "sha256:4f42dbb3f8c2bd57710a57811e43dc87f0e1eff36a94e2e9823a07b883ddc8cf",
      "subjectDigest": "sha256:f71d6f6475d85bf1627a4edf157649cf7365ed4f099f76a237fb8b031a576904",
      "detail": "scenarios=desktop=fail;platform=Win32NT;failures=desktop:desktop-driver-failed:cause=desktop-observation-mismatch;scenario=AC-1;step=0;binary=sha256:917806765b12872d9aa6fbc8b30ca2a0a75751fbbe7fbfb69bba154871a66256;frame=sha256:7c5cc62ce58828879992264061b169a15296c21ac38250f32a441727c885d605;ocr=sha256:454349e422f05297191ead13e21d3db520e5abef52055e4964b82fb213f593a1;evidence=C:\\Users\\runneradmin\\AppData\\Local\\Temp\\factory-operator-vq4U57\\runner-temp\\factory-gui-srs5rhzn.l45"
    },
    {
      "kind": 3,
      "outcome": "passed",
      "reviewedSha": "051f3e1ee207f4079556b752e6b6b37e4fab1b78",
      "artifactDigest": "sha256:89df678a15debb8c050bdf991541bd874692183f75f6619d20dc048cb946e315",
      "subjectDigest": "sha256:12bb6c403f41036f5b9ebb62c6b76c66695aedb9429b0bd539d472c1664435bf",
      "detail": "no-reparse-escape=pass;cargo-metadata=pass;single-repository=pass;project-inside-worktree=pass;cargo-binary-count=pass"
    },
    {
      "kind": 4,
      "outcome": "passed",
      "reviewedSha": "051f3e1ee207f4079556b752e6b6b37e4fab1b78",
      "artifactDigest": "sha256:045d5ba002148c8e820b07975db437504778a4dece7688329e11348a1149e1ba",
      "subjectDigest": "sha256:eb03778db6da68a7dea28deb7ab4cc13d29c731fd612a98313c4c0a37a5e20f3",
      "detail": "no-reparse-escape=pass;no-executable-payload=pass;no-secret-material=pass;pinned-tool-surface=pass;closed-dotnet-subcommands=pass;closed-cargo-subcommands=pass;child-output-redaction=pass"
    }
  ]
};
 const contract="{\"schemaVersion\":1,\"supportedClass\":\"rust-desktop\",\"desktop\":[{\"id\":\"AC-1\",\"steps\":[\"see:Tasks\"]},{\"id\":\"AC-2\",\"steps\":[\"key:ctrl\\u002Bn\",\"type:orchard\",\"key:tab\",\"type:garden\",\"key:tab\",\"type:2031-04-22\",\"key:tab\",\"type:high\",\"key:enter\",\"see:orchard\",\"key:ctrl\\u002Be\",\"key:ctrl\\u002Ba\",\"type:harvest\",\"key:enter\",\"absent:orchard\",\"see:harvest\",\"key:space\",\"key:ctrl\\u002B3\",\"see:harvest\",\"key:ctrl\\u002B2\",\"absent:harvest\",\"see:Tasks\",\"key:ctrl\\u002B3\",\"key:space\",\"key:ctrl\\u002B2\",\"see:harvest\",\"key:delete\",\"key:ctrl\\u002B1\",\"absent:harvest\",\"see:Tasks\"]},{\"id\":\"AC-3\",\"steps\":[\"key:ctrl\\u002Bn\",\"type:apples\",\"key:tab\",\"type:garden\",\"key:tab\",\"type:2031-04-22\",\"key:tab\",\"type:high\",\"key:enter\",\"see:apples\",\"see:garden\",\"see:2031-04-22\",\"see:high\",\"key:ctrl\\u002Bn\",\"type:ledger\",\"key:tab\",\"type:office\",\"key:tab\",\"type:2032-05-23\",\"key:tab\",\"type:low\",\"key:enter\",\"see:ledger\",\"see:office\",\"see:2032-05-23\",\"see:low\",\"key:ctrl\\u002Bf\",\"type:garden\",\"key:enter\",\"absent:ledger\",\"see:apples\",\"key:ctrl\\u002Bf\",\"key:ctrl\\u002Ba\",\"type:office\",\"key:enter\",\"absent:apples\",\"see:ledger\",\"key:space\",\"key:ctrl\\u002B2\",\"absent:ledger\",\"see:Tasks\",\"key:ctrl\\u002B3\",\"see:ledger\",\"key:ctrl\\u002Bf\",\"key:ctrl\\u002Ba\",\"key:delete\",\"key:enter\",\"key:ctrl\\u002B1\",\"see:apples\",\"see:ledger\"]},{\"id\":\"AC-4\",\"steps\":[\"restart\",\"key:ctrl\\u002B1\",\"absent:harvest\",\"see:apples\",\"see:ledger\",\"see:2031-04-22\",\"see:high\",\"key:ctrl\\u002B3\",\"absent:apples\",\"see:ledger\",\"see:office\",\"see:2032-05-23\",\"see:low\",\"key:ctrl\\u002B2\",\"absent:ledger\",\"see:apples\",\"see:garden\"]},{\"id\":\"AC-5\",\"steps\":[\"key:ctrl\\u002Bn\",\"key:enter\",\"see:Required\",\"key:esc\",\"key:ctrl\\u002B1\",\"see:apples\",\"see:ledger\"]},{\"id\":\"AC-6\",\"steps\":[\"restart\",\"key:ctrl\\u002B1\",\"absent:harvest\",\"see:apples\",\"see:ledger\",\"see:Tasks\"]}]}";
 const sha=s=>'sha256:'+require('node:crypto').createHash('sha256').update(s).digest('hex');
 const predicateStart=source.indexOf('        const visualMismatch=');
 const predicateEnd=source.indexOf('\n',predicateStart);
 assert.ok(predicateStart>=0&&predicateEnd>predicateStart);
 const classifyVisual=new Function('rejected',source.slice(predicateStart,predicateEnd)+'\nreturn visualMismatch;');
 assert.equal(classifyVisual(observed),true,'Real driver mismatch has colon-delimited cause; refusal diagnostics must recognize it');
 const unrelated=structuredClone(observed);unrelated.evidence[1].detail=unrelated.evidence[1].detail.replace('desktop-observation-mismatch','another-failure');
 assert.equal(classifyVisual(unrelated),false);
 const reasons=[];
 let invoked=false;
 assert.equal(repairReview(observed,sha(contract),JSON.parse(contract),match=>{
  invoked=true;assert.equal(match[1],'AC-1');assert.equal(match[2],'0');
  assert.equal(match[3],'917806765b12872d9aa6fbc8b30ca2a0a75751fbbe7fbfb69bba154871a66256');
  assert.equal(match[4],'7c5cc62ce58828879992264061b169a15296c21ac38250f32a441727c885d605');
  assert.equal(match[5],'454349e422f05297191ead13e21d3db520e5abef52055e4964b82fb213f593a1');
  return true;
 },reason=>reasons.push(reason)),true);
 assert.equal(invoked,true);
 assert.equal(repairReview(observed,sha(contract),JSON.parse(contract),()=>false,reason=>reasons.push(reason)),false);
 assert.ok(reasons.includes('retained-observation-refused'),'Live visual repair must name the exact refused proof stage');
 const tampered=structuredClone(observed);tampered.evidenceDigest=sha('wrong');
 assert.equal(repairReview(tampered,sha(contract),JSON.parse(contract),()=>true,reason=>reasons.push(reason)),false);
 assert.ok(reasons.includes('review-evidence-digest-mismatch'));
}
