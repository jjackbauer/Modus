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
assert.equal(reviewFingerprint({evidence:[{kind:2,detail:'cause=mismatch;scenario=AC-3;step=7;binary=sha256:abc'}]}),'AC-3:7');
console.log('Classified independent recovery budgets, fresh-session admission, fail-closed history, progress and backoff checks pass.');
