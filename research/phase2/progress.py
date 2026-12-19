"""Reduce only comparable native observations. Expenditure is never an acceptance score."""
from pathlib import Path
import json, hashlib, math, subprocess
from recover import check, digest

LINUX={'control','denied','corrupt','truncated','version','unreadable','stale','concurrent',
       'beforeReplace','afterReplace','missingTemporary','replaceFailure','partialWrite','writeDeath'}
WINDOWS={'control','denied','corrupt','truncated','version','unreadable','interrupted'}
SCOPE={'linux':LINUX,'windows':WINDOWS}

def observations(spec,reports):
    """The caller supplies independently pinned report hashes, never candidate assertions."""
    passed,failed,unknown=set(),set(),set()
    sources={}
    for platform,names in SCOPE.items():
        if platform=='windows' and spec.get('version',2) in (3,4,6,7,8):
            names=names|{'concurrent'}
        if platform=='windows' and spec.get('version') in (7,8):
            names=names|{'futureRecord','idLimit'}
        if platform=='linux' and spec.get('version') in (6,7,8):
            names=names|{'readOnlyStartup','idLimit','futureRecord'}
        keys={platform+'/'+n for n in names}
        if platform not in reports:
            unknown.update(keys)
            continue
        path=reports[platform]
        binding=spec['receipts'][platform]
        check(digest(path)==binding['digest'],'verdict changed')
        r=json.loads(path.read_bytes())
        check(r['platform']==platform and r['binary']==binding['binary'] and r['evaluation']==binding['evaluation']
              and all(r[k]==spec[k] for k in ('product','tree','contract')),'receipt identity')
        sources[platform]=binding
        c=r['checks']
        check(set(c)<=names,'unregistered evaluator')
        if platform=='windows' and spec.get('version') in (7,8):
            check(r.get('recordControl',{}).get('passed') is True,'secondary control missing')
        if c.get('control',{}).get('passed') is not True:
            unknown.update(keys)
            control=c.get('control',{})
            if (control.get('incompatibleWrite') in ('object','invalid-json','non-array','non-record')
                and control.get('passed') is False and control.get('before') and control.get('after')
                and control['before']!=control['after'] and r.get('format')=='json'):
                failed.add(platform+'/schema')
            continue
        for name in names:
            o=c.get(name,{})
            answer=o.get('passed')
            if spec.get('version')==8 and name=='futureRecord' and o.get('copied') is not False:
                answer=False if o.get('copied') is True else None
            if platform=='linux' and name in {'beforeReplace','afterReplace','missingTemporary','replaceFailure','partialWrite','writeDeath'} and o.get('injected') is not True:
                answer=None
            (passed if answer is True else failed if answer is False else unknown).add(platform+'/'+name)
    return dict(D=sorted(failed),V=sorted(passed),U=sorted(unknown),evidence=sources)

def dominates(a,b):
    # A lost observation is uncertainty. A newly discovered defect is never a fix.
    if a['block']!=b['block']: return False
    return (set(a['D'])<=set(b['D']) and set(a['V'])>=set(b['V']) and set(a['U'])<=set(b['U'])
            and (set(a['V'])>set(b['V']) or set(a['D'])<set(b['D'])))

def reduce(history,spec,reports,active=(),refuted=(),cost=None):
    check(all(h['block']==spec['block'] and h['contract']==spec['contract'] for h in history),'incomparable')
    obs=observations(spec,reports)
    before=history[-1] if history else None
    prior=before['H']['rejected'] if before else {}
    rejected={**prior,**dict(refuted)}
    check(not set(active)&set(rejected) and all(rejected.values()),'unsupported hypothesis')
    check(cost is None or (math.isfinite(cost) and cost>=0 and
        (not before or before['C'] is None or cost>=before['C'])),'invalid resource total')
    regressions=set(before['V'])&set(obs['D']) if before else set()
    fixed=set(before['D'])&set(obs['V']) if before else set()
    state={k:spec[k] for k in ('block','contract','product','tree')}
    matches=[i for i,p in enumerate(history) if all(p[k]==obs[k] for k in ('V','D','U'))]
    state.update(**obs,H=dict(active=sorted(active),rejected=rejected),R=sorted(regressions),C=cost,
                 eliminated=sorted(fixed),information=sorted(set(rejected)-set(prior)),
                 newlyObserved=sorted(set(before['U'])-set(obs['U'])) if before else [],
                 equivalent=matches,oscillation=bool(matches and matches[-1]!=len(history)-1),
                 repeatedHypotheses=sorted(set(active)&set(before['H']['active'])) if before else [])
    all_states=history+[state]
    state['frontier']=[i for i,s in enumerate(all_states) if s['V'] and not any(dominates(x,s) for x in all_states)]
    state['superior']=[i for i in state['frontier'] if dominates(all_states[i],state)]
    state['decision']=select(state)
    return state

def select(s):
    if s['superior']: return ['restore in new worktree','a same-contract verified revision strictly dominates this one']
    if not s['V']: return ['evaluator review','positive control missing on both platforms']
    if s['oscillation']: return ['architectural reconsideration','previously abandoned behavior recurred']
    if s['R']: return ['subsystem isolation','an observed passing property now fails']
    if s['repeatedHypotheses'] and s['equivalent']: return ['alternative strategy','same observable behavior and explanation']
    if s['information'] and not s['eliminated']: return ['hypothesis rejection','counterevidence only']
    if any(d.endswith('/concurrent') for d in s['D']): return ['interface inspection','stale update across two processes']
    if s['D']: return ['minimal reproduction','confirmed failing behavior']
    if s['U']: return ['complete evaluation','unobserved requirements remain']
    return ['independent QA','native checks alone cannot authorize delivery']

def restore(history,index,repo,destination):
    """Never reset a branch. Confirm identity, require strict superiority and create a new detached worktree."""
    check(index in history[-1]['superior'] and not destination.exists(),'restore refused')
    chosen=history[index]
    def git(*args):
        return subprocess.check_output(['git','-C',repo,*args]).decode().strip()
    sha=chosen['product']
    check(len(sha)==40 and all(c in '0123456789abcdef' for c in sha) and
          git('rev-parse',sha+'^{tree}')==chosen['tree'],'wrong revision')
    git('worktree','add','--detach',destination,sha)
    return chosen

def pair(rows):
    """Within-block discordance, risk difference and exact binomial null tail for discordant pairs."""
    check(len({r[0] for r in rows})==len(rows) and all(type(x) is bool for _,a,b in rows for x in (a,b)),'bad pair')
    wins=sum(b and not a for _,a,b in rows)
    losses=sum(a and not b for _,a,b in rows)
    n=len(rows)
    d=wins+losses
    return dict(pairs=n,wins=wins,losses=losses,delta=(wins-losses)/n if n else None,
                exactP=min(1,2*sum(math.comb(d,i) for i in range(min(wins,losses)+1))/2**d) if d else None)
