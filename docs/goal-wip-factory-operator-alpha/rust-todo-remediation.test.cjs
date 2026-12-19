const assert=require('node:assert/strict');
const {RemediationController,LIMITS,TOTAL_LIMIT,STALL_LIMIT,implementationClass,implementationFingerprint,
  reviewFingerprint}=require('./rust-todo-remediation.cjs');
const prefix='Execution port returned; model identity is requested; steps=8; toolErrors=';
const fault=(category,summary)=>({category:'implementation-agent-failed:'+category,remaining:30,
  observations:[{outcome:'Failed',failureCategory:category,summary}]});
const token=fault('TokenBudgetExhausted',prefix+'0');
assert.equal(implementationClass(token,false),'checkpoint');
const unfinished={category:'implementation-agent-failed:verification-not-ready',observations:[
  {outcome:'Failed',failureCategory:'Failed',summary:prefix+'0; check=0; reason=verification-not-ready'}]};
assert.equal(implementationClass(unfinished,false),'checkpoint','green partial slice may continue, never pass acceptance');
const closed=fault('ToolFailureLimitReached',prefix+'0; reason=closed-inspections');
assert.equal(implementationClass(closed,false),'checkpoint','safe incomplete inspection session can continue');
const unsafeUnfinished=structuredClone(unfinished);
unsafeUnfinished.observations[0].summary=prefix+'1; factory.tool.write-file=path-outside-worktree; reason=verification-not-ready';
assert.equal(implementationClass(unsafeUnfinished,false),null);

assert.equal(implementationClass(fault('MaxStepsReached',prefix+'0'),false),'checkpoint');
assert.equal(implementationClass(fault('TimedOut',prefix+'0'),false),'transient');
const provider={category:'implementation-agent-failed:model-http-429',remaining:30,
  observations:[{outcome:'Failed',failureCategory:'Failed',summary:prefix+'0; reason=model-http-429'}]};
assert.equal(implementationClass(provider,false),'transient');
const unauthorized=structuredClone(provider);
unauthorized.category='implementation-agent-failed:model-http-401';
unauthorized.observations[0].summary=prefix+'0; reason=model-http-401';
assert.equal(implementationClass(unauthorized,true),null);
const patch=fault('ToolFailureLimitReached',prefix+'3; factory.tool.apply-patch=patch-context-not-found; factory.tool.apply-patch=patch-context-not-found; factory.tool.apply-patch=patch-context-not-found');
assert.equal(implementationClass(patch,false),'patch');
const batch=structuredClone(patch);
batch.observations[0].summary='Execution port returned; model identity is requested; steps=8; toolErrorCounts=factory.tool.apply-patch/patch-context-not-found:3,factory.tool.apply-patch/patch-unsupported-form:2; toolErrors=5; factory.tool.apply-patch=patch-context-not-found; factory.tool.apply-patch=patch-context-not-found; factory.tool.apply-patch=patch-unsupported-form';
assert.equal(implementationClass(batch,false),'patch','classified atomic rejects beyond the display sample remain recoverable');
const hiddenUnsafe=structuredClone(batch);
hiddenUnsafe.observations[0].summary=hiddenUnsafe.observations[0].summary.replace('patch-unsupported-form:2','patch-unsupported-form:1,factory.tool.write-file/path-outside-worktree:1');
assert.equal(implementationClass(hiddenUnsafe,true),null,'unshown unsafe error in full count refuses retry');
const wrongTotal=structuredClone(batch);
wrongTotal.observations[0].summary=wrongTotal.observations[0].summary.replace('toolErrors=5','toolErrors=6');
assert.equal(implementationClass(wrongTotal,true),null);
const malformedSearch=structuredClone(unfinished);
malformedSearch.observations[0].summary=prefix+'1; factory.tool.search-text=search-invalid-pattern; reason=verification-not-ready';
assert.equal(implementationClass(malformedSearch,false),'checkpoint');
const searchLimit=fault('ToolFailureLimitReached',prefix+'2; factory.tool.search-text=search-invalid-pattern; factory.tool.search-text=search-invalid-pattern');
assert.equal(implementationClass(searchLimit,false),'checkpoint','a classified search correction must not need a prior compiler failure');
const inspectionLimit=fault('ToolFailureLimitReached',prefix+'1; factory.tool.read-file=timeout');
assert.equal(implementationClass(inspectionLimit,false),'transient','a classified inspection timeout permits bounded backoff');
const unknownSearch=structuredClone(malformedSearch);
unknownSearch.observations[0].summary=unknownSearch.observations[0].summary.replace('search-invalid-pattern','tool-error');
assert.equal(implementationClass(unknownSearch,true),null,'unclassified search error remains terminal');
const unsupported=fault('ToolFailureLimitReached',prefix+'1; factory.tool.apply-patch=patch-unsupported-form');
assert.equal(implementationClass(unsupported,false),'patch');

const denied=structuredClone(patch);
denied.observations[0].summary=denied.observations[0].summary.replace('patch-context-not-found','path-outside-worktree');
assert.equal(implementationClass(denied,true),null,'a path escape cannot become a retry even if another predicate approves');
const truncated=structuredClone(patch);
truncated.observations[0].summary=truncated.observations[0].summary.replace('toolErrors=3','toolErrors=4');
assert.equal(implementationClass(truncated,true),null);
const refusal=structuredClone(token);
refusal.observations[0].summary+='; refusal=not-in-offered-set';
assert.equal(implementationClass(refusal,true),null);
const compiler={category:'validation-failed',observations:[{outcome:'Failed',failureCategory:'validation-failed',
  summary:'revision='+'a'.repeat(40)+'; Cargo locked build/test failed; exit=101; isolated=True; wall=False; memory=False; codes=E0425; sites=src/ui.rs:6:24 E0425; failedTests='}]};
assert.equal(implementationClass(compiler,true),'compile');
assert.equal(implementationClass(compiler,false),null);
const test=structuredClone(compiler);
test.observations[0].summary=test.observations[0].summary.replace('codes=E0425; sites=src/ui.rs:6:24 E0425; failedTests=','codes=; sites=; failedTests=create_task');
assert.equal(implementationClass(test,true),'test');
// 49959721798: rustc syntax errors have a source coordinate without an E-code.
const syntax=structuredClone(compiler);
syntax.observations[0].summary=syntax.observations[0].summary.replace(
  'codes=E0425; sites=src/ui.rs:6:24 E0425','codes=; sites=src/main.rs:379:9 ');
assert.equal(implementationClass(syntax,false),'compile');
for(const [before,after] of [
  ['src/main.rs','../main.rs'],['src/main.rs','src/../foreign.rs'],['src/main.rs','src/main.txt'],
  [':379:9 ',':0:9 '],['exit=101','exit=1'],['wall=False','wall=True; unknown=True'],
  ['isolated=True','isolated=False'],['memory=False','memory=True'],['failedTests=','failedTests=; refusal=unknown'],
  ['src/main.rs:379:9 ',''],['revision=','untrusted=']]){
  const invalid=structuredClone(syntax);
  invalid.observations[0].summary=invalid.observations[0].summary.replace(before,after);
  assert.equal(implementationClass(invalid,false),null,after);
}
const hazardous=structuredClone(syntax);
hazardous.observations.unshift(...denied.observations);
assert.equal(implementationClass(hazardous,false),null);
const nextSha=structuredClone(compiler);
nextSha.observations[0].summary=nextSha.observations[0].summary.replace('a'.repeat(40),'b'.repeat(40));
assert.equal(implementationFingerprint(compiler),implementationFingerprint(nextSha));
assert.notEqual(implementationFingerprint(test),implementationFingerprint(compiler));
const controller=new RemediationController();
for(let i=0;i<LIMITS.patch;i++)assert.equal(controller.next('patch').allowed,true);
assert.equal(controller.next('patch').allowed,false);
for(let i=0;i<LIMITS.compile;i++)assert.equal(controller.next('compile','changed:'+i).allowed,true);
for(let i=0;i<LIMITS.test;i++)assert.equal(controller.next('test','changed:'+i).allowed,true);
assert.equal(controller.total,TOTAL_LIMIT);
assert.equal(controller.next('review').reason,'total-budget-exhausted');
const stall=new RemediationController();
for(let i=0;i<STALL_LIMIT;i++)assert.equal(stall.next('compile','same').allowed,true);
assert.equal(stall.next('compile','same').reason,'repeated-diagnostic-no-observed-progress');
assert.equal(stall.next('compile','changed').allowed,true);
const transient=new RemediationController();
for(let i=0;i<LIMITS.transient;i++)assert.equal(transient.next('transient').backoffMs,Math.min(30000,2000*2**i));
assert.equal(transient.next('transient').allowed,false);
const observation=(scenario,step,binary,frame)=>reviewFingerprint({evidence:[{
  kind:2,outcome:'failed',detail:'scenarios=desktop=fail;platform=Win32NT;failures=desktop:desktop-driver-failed:'+
    'cause=desktop-observation-mismatch;scenario='+scenario+';step='+step+';binary=sha256:'+binary+';frame=sha256:'+frame
}]});
assert.equal(observation('AC-3',7,'abc','def'),'AC-3:7');
assert.equal(reviewFingerprint({evidence:[{kind:2,detail:'non-visual failure;scenario=AC-3;step=7;'}]}),null);

// Run 49872246398. Replay the seven rejected binaries in order with the actual
// interleaved implementation failures. Hash prefixes identify the captures.
const replay=new RemediationController();
const reviews=[];
for(const event of [
  'compile','patch','patch','patch','checkpoint','patch','patch','patch','patch',
  ['e89a176','7fd8bc7'],['52df439','cdb5d41'],'checkpoint',
  ['1c50022','f6b13c7'],['9385900','f6b13c7'],'patch','checkpoint','checkpoint','patch',
  ['360c760','2218aec'],['c8aee32','2218aec'],['55e0aa8','2218aec']
]){
  if(typeof event==='string')assert.equal(replay.next(event).allowed,true);
  else reviews.push(replay.next('review',observation('AC-2',18,...event)));
}
assert.deepEqual(reviews.map(d=>d.allowed),[true,true,true,true,true,false,false]);
assert.deepEqual(reviews.slice(0,5).map(d=>d.streak),[1,2,3,4,5]);
assert.deepEqual(reviews.slice(0,5).map(d=>d.strategy),
  ['transition','input-routing','state-invariants','revision-differential','rendering-audit']);
for(const decision of reviews.slice(5))assert.equal(decision.reason,'repeated-diagnostic-no-observed-progress');
assert.equal(replay.total,19,'refusals must not allocate another repair');
assert.equal(replay.counts.review,5);

// New progress earns its own diagnostic sequence. Returning to an old step
// after other steps, non-visual rejections or compile retries must resume it.
const progress=new RemediationController();
assert.equal(progress.next('review','AC-2:18').strategy,'transition');
assert.equal(progress.next('review','AC-2:21').strategy,'transition');
assert.equal(progress.next('review','AC-3:18').strategy,'transition');
assert.equal(progress.next('compile','site-1').allowed,true);
assert.equal(progress.next('review',reviewFingerprint({evidence:[{kind:2,detail:'validation-failed-before-coverage'}]})).streak,0);
assert.equal(progress.next('review','AC-2:18').strategy,'input-routing');
assert.equal(progress.next('review','AC-2:21').streak,2);
assert.equal(new RemediationController().next('review','AC-2:18').streak,1);
for(let i=progress.counts.review;i<LIMITS.review;i++)
  assert.equal(progress.next('review','AC-4:'+i).allowed,true);
assert.equal(progress.next('review','AC-5:0').reason,'review-budget-exhausted');
console.log('Classified independent recovery budgets, fresh-session admission, fail-closed history, progress and backoff checks pass.');
for(const [signal,strategy] of [
  [{transition:' Regression: revision a reached the next group'},'revision-differential'],
  [{sameFrame:true},'rendering-audit'],
  [{sameFrame:true,transition:' Form labels detected'},'input-routing'],
  [{transition:'previously matched unchanged fields'},'state-invariants']
]){
  const c=new RemediationController();
  c.next('review','AC-1:3');
  const decision=c.next('review','AC-1:3',signal);
  assert.equal(decision.strategy,strategy);
  assert.ok(decision.rationale);
}

{
  const check=require('node:assert/strict'),policy=require('./rust-todo-remediation.cjs');
  const o={outcome:'Failed',failureCategory:'validation-failed',summary:'revision='+'b'.repeat(40)+'; Cargo target mismatch; isolated=True; profile=single-root'};
  const f={category:'validation-failed',observations:[o]};
  check.equal(policy.implementationClass(f,false),'compile');
  check.equal(policy.implementationFingerprint(f),'cargo-single-root');
  o.summary+=' unexpected';
  check.equal(policy.implementationClass(f,false),null);
}
