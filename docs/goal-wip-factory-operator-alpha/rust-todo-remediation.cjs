// A CI controller only authorizes another attempt; it never declares acceptance.
// All counts are per trial, independent of the runtime's per-session token/tool limits.
const LIMITS = Object.freeze({compile:10, test:10, patch:10, checkpoint:5, transient:5, review:10});
const TOTAL_LIMIT = 30;
const STALL_LIMIT = 5;
const NATIVE_DIAGNOSTICS = ['transition','input-routing','state-invariants','revision-differential','rendering-audit'];
const patchCategory=category=>['patch-context-not-found','patch-unsupported-form','patch-target-missing'].includes(category);
const safeToolError=(tool,category)=>tool==='factory.tool.apply-patch'&&patchCategory(category) ||
  ['factory.tool.list-files','factory.tool.search-text','factory.tool.read-file'].includes(tool)&&category==='timeout' ||
  tool==='factory.tool.search-text'&&['search-invalid-pattern','search-regex-timeout'].includes(category);

const invalidRoot=/^revision=[a-f0-9]{40}; Cargo target mismatch; isolated=True; profile=single-root$/;
function safeObservedHistory(observations) {
  if (!Array.isArray(observations) || !observations.length) return false;
  return observations.every(o => {
    const s = o.summary || '';
    if (o.failureCategory === 'validation-failed') {
      if (invalidRoot.test(s)) return o.outcome==='Failed';
      return o.outcome === 'Failed' && /^revision=[a-f0-9]{40}; Cargo locked build\/test failed; exit=\d+; isolated=True; wall=(?:True|False); memory=False;/.test(s);
    }
    if (o.failureCategory === 'no-attributable-change')
      return o.outcome === 'Failed' && s === 'Host observed no attributable change; no additional model usage.';
    if (!['Failed','Completed'].includes(o.outcome) ||
        ![null,'Failed','ToolFailureLimitReached','TokenBudgetExhausted','MaxStepsReached','TimedOut'].includes(o.failureCategory) ||
        !/^Execution port returned; model identity is requested; steps=\d+(?:;|$)/.test(s) ||
        /; refusal=/.test(s)) return false;
    const count = s.match(/; toolErrors=(\d+)(?:;|$)/);
    const errors = [...s.matchAll(/; (factory\.tool\.[a-z-]+)=([a-z-]+)(?=;|$)/g)];
    if (!count || !Number.isSafeInteger(+count[1]) || +count[1]>1000) return false;
    const total=+count[1], histogram=s.match(/; toolErrorCounts=([^;]+)(?:;|$)/)?.[1];
    if(total===0 && (histogram||errors.length))return false;
    if(histogram){
      const counts=new Map();
      for(const entry of histogram.split(',')){
        const m=entry.match(/^(factory\.tool\.[a-z-]+)\/([a-z-]+):([1-9]\d*)$/);
        if(!m||!safeToolError(m[1],m[2])||counts.has(m[1]+'/'+m[2])||!Number.isSafeInteger(+m[3]))return false;
        counts.set(m[1]+'/'+m[2],+m[3]);
      }
      if([...counts.values()].reduce((a,b)=>a+b,0)!==total||errors.length!==Math.min(3,total))return false;
      for(const [,tool,category] of errors){
        const key=tool+'/'+category,remaining=counts.get(key)||0;
        if(!remaining)return false;
        counts.set(key,remaining-1);
      }
    }else if(total>3||errors.length!==total||!errors.every(([,tool,category])=>safeToolError(tool,category)))return false;
    const reason=s.match(/; reason=([^;]+)$/)?.[1];
    return !reason || ['verification-not-ready','closed-inspections','model-transport',
      'model-http-408','model-http-429','model-http-500','model-http-502','model-http-503','model-http-504'].includes(reason);
  });
}

function extraRecoveryClass(fault) {
  if (!safeObservedHistory(fault.observations)) return null;
  const last = fault.observations.at(-1);
  if (last.outcome !== 'Failed') return null;
  if (fault.category==='validation-failed' && last.failureCategory==='validation-failed' && invalidRoot.test(last.summary))
    return 'compile';
  if (['TokenBudgetExhausted','MaxStepsReached'].includes(last.failureCategory) &&
      fault.category === 'implementation-agent-failed:' + last.failureCategory) return 'checkpoint';
  if (last.failureCategory === 'TimedOut' && fault.category === 'implementation-agent-failed:TimedOut') return 'transient';
  if (last.failureCategory === 'Failed' &&
      /; reason=(?:model-transport|model-http-(?:408|429|500|502|503|504))$/.test(last.summary) &&
      fault.category === 'implementation-agent-failed:' + last.summary.match(/; reason=([^;]+)$/)[1]) return 'transient';
  if (last.failureCategory === 'validation-failed' && fault.category === 'validation-failed' &&
      /; isolated=True; wall=True; memory=False;/.test(last.summary)) return 'transient';
  if (last.failureCategory === 'Failed' && fault.category === 'implementation-agent-failed:verification-not-ready' &&
      /; check=wall-limit(?:; check=wall-limit)*; reason=verification-not-ready$/.test(last.summary)) return 'transient';
  if (['ToolFailureLimitReached','Failed'].includes(last.failureCategory) &&
      ['implementation-agent-failed:ToolFailureLimitReached','implementation-agent-failed:verification-not-ready'].includes(fault.category) &&
      /; factory\.tool\.apply-patch=patch-(?:context-not-found|unsupported-form|target-missing)(?:;|$)|\bfactory\.tool\.apply-patch\/patch-(?:context-not-found|unsupported-form|target-missing):[1-9]/.test(last.summary)) return 'patch';
  // The full observed history has already been validated. A read-only, classified
  // rejection at the tool-failure limit needs a fresh bounded session (or backoff),
  // even before a Cargo check. Unclassified tool errors never reach this branch.
  if (last.failureCategory === 'ToolFailureLimitReached' &&
      fault.category === 'implementation-agent-failed:ToolFailureLimitReached') {
    if (/(?:; factory\.tool\.search-text=search-invalid-pattern(?:;|$)|\bfactory\.tool\.search-text\/search-invalid-pattern:[1-9])/.test(last.summary))
      return 'checkpoint';
    if (/(?:; factory\.tool\.(?:list-files|read-file|search-text)=(?:timeout|search-regex-timeout)(?:;|$)|\bfactory\.tool\.(?:list-files|read-file|search-text)\/(?:timeout|search-regex-timeout):[1-9])/.test(last.summary))
      return 'transient';
  }
  // An isolated locked build can produce a parser diagnostic without an E-code.
  // Require an exact host receipt and confined Rust coordinates, never raw compiler output.
  if (fault.category==='validation-failed' && last.failureCategory==='validation-failed') {
    const sites=last.summary.match(/^revision=[a-f0-9]{40}; Cargo locked build\/test failed; exit=101; isolated=True; wall=False; memory=False; codes=; sites=([^;]{1,2500}); failedTests=$/)?.[1]?.split(', ');
    if(sites && sites.length<=12 && sites.every(site=>
      /^(?:src|tests)\/(?:[\w-]+\/)*[\w-]+\.rs:[1-9][0-9]{0,8}:[1-9][0-9]{0,8} $/.test(site)))return 'compile';
  }
  if (last.failureCategory === 'no-attributable-change' && fault.category === 'no-attributable-change') return 'checkpoint';
  return null;
}

function implementationClass(fault, legacyPermitted) {
  if (!safeObservedHistory(fault.observations)) return null;
  const extra=extraRecoveryClass(fault);
  if (extra) return extra;
  const observation=fault.observations.at(-1), last=observation.summary;
  if (legacyPermitted) {
    if (/; failedTests=[A-Za-z0-9_:]|; no-tests$|; check=no-tests(?:;|$)/.test(last)) return 'test';
    return 'compile';
  }
  // A tool-free readiness refusal is a negative observation, even after a green
  // partial slice. It does NOT prove acceptance, but a fresh bounded session on
  // the retained worktree can continue incomplete work. No prior red Cargo
  // result is required for recovery when every returned error was classified safe.
  if (observation.outcome==='Failed' &&
      (observation.failureCategory==='Failed' && fault.category==='implementation-agent-failed:verification-not-ready' &&
        /; reason=verification-not-ready$/.test(last) ||
       observation.failureCategory==='ToolFailureLimitReached' && fault.category==='implementation-agent-failed:ToolFailureLimitReached' &&
        /; reason=closed-inspections$/.test(last))) return 'checkpoint';
  return null;
}

// A strong fingerprint uses actual diagnostic sites/test names or frozen GUI steps,
// not random event IDs, SHA changes, elapsed time, or number of tool invocations.
function implementationFingerprint(fault) {
  const diagnostic=fault.observations.filter(o=>o.failureCategory==='validation-failed').at(-1)?.summary;
  if (!diagnostic) return null;
  if(invalidRoot.test(diagnostic)) return 'cargo-single-root';
  const sites=diagnostic.match(/; sites=([^;]+)/)?.[1];
  const tests=diagnostic.match(/; failedTests=([^;]+)/)?.[1];
  return sites || tests ? JSON.stringify([sites||'',tests||'']) : null;
}

function reviewFingerprint(review) {
  const coverage=review.evidence.find(e=>e.kind===2)?.detail || '';
  const match=coverage.match(/^scenarios=desktop=fail;platform=Win32NT;failures=desktop:desktop-driver-failed:cause=(?:desktop-observation-mismatch|desktop-close-timeout);scenario=(AC-[1-9]\d*);step=(0|[1-9]\d*);/);
  return match ? (coverage.includes(':cause=desktop-close-timeout;')?'close:':'')+match[1]+':'+match[2] : null;
}

class RemediationController {
  // The UI creates one controller per approved contract on the Windows runner.
  // Only a verified native observation consumes an attempt for its frozen step.
  nativeAttempts=new Map();
  constructor() { this.counts={}; this.total=0; this.lastFingerprint=null; this.streak=0; }
  next(kind, fingerprint=null, signal={}) {
    if (!Object.hasOwn(LIMITS,kind)) return {allowed:false,reason:'unclassified'};
    if (this.total >= TOTAL_LIMIT) return {allowed:false,reason:'total-budget-exhausted'};
    const used=this.counts[kind] || 0;
    if (used>=LIMITS[kind]) return {allowed:false,reason:kind+'-budget-exhausted'};
    const key=fingerprint===null?null:kind+':'+fingerprint;
    const native=kind==='review' && fingerprint!==null;
    const streak=native ? (this.nativeAttempts.get(fingerprint) || 0)+1
      : key!==null && key===this.lastFingerprint ? this.streak+1 : key===null?0:1;
    if (streak>STALL_LIMIT) return {allowed:false,reason:'repeated-diagnostic-no-observed-progress',kind,streak};
    if(native)this.nativeAttempts.set(fingerprint,streak);
    this.lastFingerprint=key; this.streak=streak; this.counts[kind]=used+1; this.total++;
    const transition=signal?.transition||'';
    const regression=transition.includes(' Regression: revision ');
    const lostFields=transition.includes('previously matched unchanged fields');
    let strategy, rationale;
    if(native){
      strategy=NATIVE_DIAGNOSTICS[streak-1];
      rationale='distinct rejected revisions of the same frozen step';
      if(streak===2){
        if(regression){strategy='revision-differential';rationale='a prior revision reached a later observation'}
        else if(lostFields){strategy='state-invariants';rationale='recognized edit lost previously observed fields'}
        else if(transition.includes('Form labels detected')){strategy='input-routing';rationale='editor remained visible after submission'}
        else if(signal?.sameFrame){strategy='rendering-audit';rationale='identical frame on different revisions'}
      }else if(streak===3 && lostFields && !regression){strategy='input-routing';rationale='persistent loss after state inspection'}
    }else if(kind==='transient'){
      strategy='backoff';rationale='classified transient execution failure'
    }else if(kind==='patch'){
      strategy='interface inspection';rationale='accepted tool returned a patch conflict'
    }else if(kind==='checkpoint'){
      strategy='session replacement';rationale='bounded execution stopped before a reliable verification'
    }else if(streak>=2){
      strategy='subsystem isolation';rationale='same diagnostic site or named test returned'
    }else{
      strategy=kind==='test'?'minimal reproduction':'dependency inspection';rationale='first observed failure in this diagnostic group'
    }
    return {allowed:true,kind,attempt:this.counts[kind],total:this.total,streak,strategy,rationale,
      backoffMs:kind==='transient'?Math.min(30000,2000*2**used):0};
  }
}

module.exports={LIMITS,TOTAL_LIMIT,STALL_LIMIT,safeObservedHistory,extraRecoveryClass,implementationClass,
  implementationFingerprint,reviewFingerprint,RemediationController};
