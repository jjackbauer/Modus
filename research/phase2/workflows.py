"""Account runner use for every job observed before the analysis cutoff. Never infer billing from duration."""
import sys,json
from collections import Counter
from pathlib import Path
from recover import check,HERE
from account import span,read

def profile(rows):
    check(len({r['id'] for r in rows})==len(rows),'duplicate run')
    times=Counter()
    failures=Counter()
    for r in rows:
        check(r['conclusion'] and r['jobs'],'incomplete index')
        if r['conclusion']=='failure':failures[r['workflow']]+=1
        for j in r['jobs']:
            if j['result']=='skipped':continue
            check(j['start'] and j['end'] and j['result'],'open job')
            times[r['workflow']]+=span(j['start'],j['end'])
    production=sum(times[name] for name in ['Governed production repair','Factory Rust todo delivery'])
    engineering=sum(times[name] for name in ['Research regression','Research evidence report'])
    return dict(runs=len(rows),byWorkflowSeconds=times,failedWorkflows=failures,
               productionSeconds=production,engineeringSeconds=engineering,
               standaloneEvaluationSeconds=sum(times.values())-production-engineering,
               totalJobSeconds=sum(times.values()),billedUSD=None)

if __name__=='__main__':
    rows=read(Path(sys.argv[1]))
    outcome=profile(rows)
    check(outcome['productionSeconds']==read(HERE/'economics.json')['jobSeconds'],'production time drift')
    (HERE/'workflows.json').write_text(json.dumps(dict(summary=outcome,workflows=rows),separators=(',',':'))+'\n')
    print(outcome)
