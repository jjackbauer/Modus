"""Experiment-only reducers. No model access, no changes to the production corpus."""
from dataclasses import dataclass


@dataclass(frozen=True)
class Observation:
    unresolved: frozenset
    checks: frozenset
    behavior: str | None
    hypothesis: str | None = None
    claimed: bool = False
    exhausted: bool = False


def classify(history, required):
    now=history[-1]
    complete=required <= now.checks and bool(now.behavior)
    if now.claimed and (not complete or now.unresolved):
        return 'false-convergence'
    if now.exhausted and (not complete or now.unresolved):
        return 'premature-termination'
    if complete and not now.unresolved:
        return 'verified'
    if len(history)<2:
        return 'exploration'
    previous=history[-2]
    if not previous.checks <= now.checks:
        return 'uncertain'
    if now.unresolved < previous.unresolved:
        return 'progress'
    if now.checks!=previous.checks:
        return 'exploration'
    def fingerprint(r):
        return r.unresolved,r.checks,r.behavior
    if fingerprint(now)!=fingerprint(previous):
        if any(fingerprint(old)==fingerprint(now) for old in history[:-2]):
            return 'oscillation'
        return 'regression' if now.unresolved>previous.unresolved else 'exploration'
    if now.hypothesis and now.hypothesis==previous.hypothesis:
        return 'repeated-failure'
    if len(history)>=3 and all(fingerprint(r)==fingerprint(now) for r in history[-3:]) and now.behavior:
        return 'stagnation'
    return 'exploration'


def calibration(rows):
    impl=[s for row in rows for s in row['sessions'] if s['kind']=='session'
          and s['role']=='factory.implementations-analyst']
    counts={}
    for n in (2,3,5,8):
        cells=dict(tp=0,fp=0,fn=0,tn=0)
        for s in impl:
            flag=s['checks'][:n]==[101]*n
            failed=s['outcome']=='Failed'
            cells[('t' if flag==failed else 'f')+('p' if flag else 'n')]+=1
        counts[n]=cells
    return counts


FIELDS={'failure','rootCause','applicability','intervention','expected','verification','evidence',
        'counterexamples','risks','outcomes','version','scope','id'}


def lesson_state(events):
    """Replay a proposed lesson. Require human-reviewed applicability and paired outcomes."""
    if not events:
        raise ValueError('empty proposal')
    original=events[0]
    if not FIELDS<=original.keys() or original['version']<1 or not all(original[k] for k in FIELDS-{'counterexamples','outcomes'}):
        raise ValueError('incomplete proposal')
    state='proposed'
    pairs=set()
    for event in events[1:]:
        if state=='retired' or any(event[k]!=original[k] for k in ('scope','version','id')) or not event['evidence']:
            raise ValueError('wrong lesson or missing evidence')
        kind=event['kind']
        if kind=='retire':
            state='retired'
        elif kind=='conflict':
            state='disputed'
        elif kind=='paired':
            if event['pair'] in pairs or not event['pair']:
                raise ValueError('duplicate pair')
            pairs.add(event['pair'])
            if event['regression'] or event['with']<event['without']:
                state='demoted'
            elif state=='proposed' and event['with']>event['without']:
                state='candidate'
        elif kind=='promote' and state=='candidate' and event.get('independentApproval'):
            state='validated'
        else:
            raise ValueError('new evidence or revision required')
    return state
