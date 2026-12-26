"""Offline replay of a single authorized owner-directed design revision series."""
import argparse
from copy import deepcopy
from decimal import Decimal
import json
from pathlib import Path

from audit_decisions import evaluate, violations
from audit import check_ledger, design_coverage, digest, require

OWNERS = {'inventory': 'requirements', 'architecture': 'strategic', 'design': 'designer'}
PANEL = ('strategic', 'tactical', 'review')


def apply_change(current, receipt, direct):
    origin = receipt['origin']
    require(receipt['owner'] == OWNERS[origin] and digest(current[origin]) == receipt['before'], 'producer')
    item = deepcopy(current[origin])
    proposal = receipt['proposal']
    require(set(proposal) == {'edits', 'rationale'} and proposal['rationale'].strip(), 'repair explanation')
    for key, value in proposal['edits'].items():
        field, index = key.split('/')
        require(isinstance(item[field], list), 'owned field')
        if index == '*':
            require(origin != 'inventory' and field != 'screens' and isinstance(value, list) and value
                    and all(isinstance(x, str) and x.strip() for x in value)
                    and sum(k.startswith(field + '/') for k in proposal['edits']) == 1, 'section')
            item[field] = deepcopy(value)
        elif index == '+':
            require((origin != 'inventory' or field == 'roleMatrix') and isinstance(value, list) and value, 'append')
            item[field].extend(deepcopy(value))
        else:
            i = int(index)
            require(str(i) == index and 0 <= i < len(item[field]), 'index')
            if origin == 'inventory':
                for name in ('id', 'actor', 'cases', 'path', 'requires', 'deferred'):
                    require(item[field][i].get(name) == value.get(name), 'changed scope')
            if field == 'screens':
                require(item[field][i]['id'] == value['id'], 'screen identity')
            item[field][i] = deepcopy(value)
    require(digest(item) == receipt['after'] and (not direct or receipt['before'] != receipt['after']), 'repair')
    current[origin] = item


def contains(node, quote):
    if isinstance(node, str):
        return quote in node
    if isinstance(node, dict):
        return any(contains(v, quote) for v in node.values())
    return isinstance(node, list) and any(contains(v, quote) for v in node)


def verify_impact(parent, view, record, docs):
    old, snapshot, votes, eligible = parent
    before, changed = {}, []
    for origin, artifact in old.items():
        for field, rows in artifact.items():
            if not isinstance(rows, list):
                continue
            now = view[origin][field]
            for j in range(max(len(rows), len(now))):
                left = rows[j] if j < len(rows) else None
                right = now[j] if j < len(now) else None
                if left != right:
                    before[f'{origin}/{field}/{j}'] = left
                    changed.append(right)
    enabled = eligible and not violations(view['decisions']['evidence'])
    contexts, chain = {}, {}
    require(set(record['assessments']) == set(PANEL), 'missing impact assessment')
    for role in PANEL:
        assessment = record['assessments'][role]
        require(assessment['approve'] is (not assessment['blockers']) and
                isinstance(assessment['blockers'], list) and assessment['evidence'], 'impact ballot')
        action, context, effective = 'fresh', view, assessment
        if enabled and votes[role]['approve']:
            context = dict(view, approval=dict(snapshot=snapshot, vote=votes[role],
                           register=digest(view['decisions']['register']), before=before))
            passages = [q.strip() for q in assessment['quotes']]
            require(all(len(q) >= 12 for q in passages), 'short impact quote')
            if not passages:
                require(assessment['approve'], 'unsupported reversal')
                action, effective = 'retain', votes[role]
            else:
                require((len(passages) == 1 and (passages[0] in before or contains(changed, passages[0]))) or
                        (len(passages) == 2 and passages[0] not in passages[1] and passages[1] not in passages[0]
                         and all(contains([view[o] for o in OWNERS] + [docs], q) for q in passages)),
                        'impact citations')
                action = 'renew' if assessment['approve'] else 'reopen'
            require(assessment['impact'] == action, 'impact action')
        require(record['votes'][role] == effective, 'substituted vote')
        contexts[role] = digest(context)
        chain[role] = dict(action=action, context=contexts[role], assessment=digest(assessment), effective=digest(effective))
    return contexts, chain


def replay(request, response, run, revision, opening):
    require(response['run'] == run and response['revision'] == revision and response['input'] == digest(request)
            and set(response['results']) == {'resolution'} and request['event'] == 'resolve-veto', 'dispatch')
    cents = request['dispatchCents']
    require(0 < cents <= 95 and Decimal(cents) / 100 <= opening, 'budget')
    v = response['results']['resolution']
    reserves, finishes, generations, peak, held = check_ledger(
        v, request['digest'], run, revision, cents * 10000000, 48)
    require(len({e['session'] for e in generations}) == len(generations), 'reused session')
    usage = v['usage']
    total = Decimal(usage['estimateHighUSD']) + Decimal(usage['heldUSD'])
    require(total <= opening, 'balance')
    result = dict(run=run, revision=revision, input=response['input'], state=v['state'], approved=False,
                  openingUSD=str(opening), lowUSD=usage['estimateLowUSD'], highUSD=usage['estimateHighUSD'],
                  heldUSD=usage['heldUSD'], remainingUSD=str(opening-total), calls=len(reserves), peak=peak,
                  wallMs=v['wallMs'], inputTokens=usage['input'], hits=usage['hit'], outputTokens=usage['output'],
                  failed=sum(f['status'] == 'failed' for f in finishes.values()), panels=[], changes=[])
    a = v['artifacts']
    events_for_replay = v['events']
    if v['state'] not in ('design-hold', 'design-approved'):
        # Recover a fully decided prefix only when the next repair failed before producing any edits.
        rejected = [i for i, e in enumerate(v['events']) if e['kind'] == 'design-rejected']
        if (request.get('conditionalApprovals') and v['state'] == 'hold'
                and len(a.get('reviews', [])) == len(rejected) + 1
                and len([e for e in v['events'] if e['kind'] == 'panel-opened']) == len(rejected) + 1):
            opened = max(i for i,e in enumerate(v['events']) if e['kind'] == 'panel-opened')
            tail = v['events'][opened+1:]
            require(tail[-1]['kind'] == 'fault' and not any(e['kind'] in
                    ('panel-scored', 'design-approved', 'design-rejected', 'artifact-reconciled') for e in tail),
                    'unexpected partial panel')
            rec = a['reviews'][-1]
            partial = {e['role']:e['artifact'] for e in tail if e['kind'] == 'generated'}
            require(not rec['votes'] and set(partial) < set(PANEL) and
                    partial == {role:digest(vote) for role,vote in rec['assessments'].items()}, 'partial votes')
            events_for_replay = v['events'][:opened+1]
            result['incompletePanel'] = True
        elif (request.get('rejectedPanel') and len(a.get('reviews', [])) == 1 and not rejected
                and any(e['kind'] == 'panel-opened' for e in v['events'])):
            opened = next(i for i,e in enumerate(v['events']) if e['kind'] == 'panel-opened')
            events_for_replay = v['events'][:opened+1]
            result['incompletePanel'] = True
        elif not rejected or len(rejected) != len(a['reviews']) or any(
                e['kind'] == 'generated' for e in v['events'][rejected[-1]+1:]):
            return result
        else:
            events_for_replay = v['events'][:rejected[-1]+1]
            result['interruptedAfterVeto'] = True
    current = {k: deepcopy(request['planning']['artifacts'][k]) for k in OWNERS}
    require(request['sourcePin'] == digest(current) and request['planning']['contract'] == request['digest'], 'seed')
    previous = request.get('priorFindings', [])
    records = a['reviews']
    require(1 <= len(records) <= 8, 'round count')
    events = iter(e for e in events_for_replay if e['kind'] in
                  ('decisions-checked', 'panel-scored', 'repair-restored', 'resumed-veto', 'panel-opened', 'generated', 'design-approved', 'design-rejected', 'veto-routed',
                   'artifact-reconciled', 'requested', 'retry-requested'))
    changes = iter(a['repairs'])
    seen = set()
    spec = request.get('decisionRegister')
    best, stagnant = None, 0
    version = a.get('convergenceVersion', 1)
    require(version in (1, 2) and (version == 1 or spec is not None), 'invalid convergence version')
    previous_ids, encountered, prior_yes = None, set(), set()
    individual = request.get('individualConvergence') is True
    conditional = request.get('conditionalApprovals') is True
    parent = None
    pending = request.get('pendingRepairs')
    if pending is not None:
        require(conditional and pending and digest(pending) == request['pendingPin'], 'pending pin')
    if conditional:
        require(version == 2 and not individual and request['approvalPin'] == digest(dict(
            panel=request['rejectedPanel'], register=digest(spec), run=request['planning']['run'])), 'approval pin')
    prev_eligible, reached, stopped = False, set(), False
    require(not individual or version == 2, 'panel scores required')
    if spec is not None:
        require(spec == a['decisionRegister'] and spec['version'] == 1 and spec['contract'] == request['digest']
                and spec['decisions'] and len(a['decisionHistory']) == len(records) + int('rejectedPanel' in request),
                'decision register')
    else:
        require(not any(k in a for k in ('decisionRegister', 'decisionHistory', 'approvedDecisions')), 'unsealed register')

    def score_panel(entry, evidence, votes, findings):
        nonlocal best, stagnant, prior_yes, previous_ids, prev_eligible, stopped
        eligible = not any(d['reopened'] for d in evidence['decisions'])
        yes = {role for role, vote in votes.items() if vote['approve']}
        ids = {(f['reviewer'], f['origin'], ' '.join(f['issue'].split())) for f in findings}
        score = len(yes), len(ids)
        unanimous = eligible and len(yes) == len(PANEL)
        advanced = eligible and best is not None and score != best and score[0] >= best[0] and score[1] <= best[1]
        if best is None or advanced or unanimous:
            best, stagnant = score, 0
        else:
            stagnant += 1
        added = ids - previous_ids if previous_ids is not None else set()
        panel = dict(votes=digest(votes), eligible=eligible, approvals=score[0], open=score[1],
                     bestApprovals=best[0], bestOpen=best[1], removed=len((previous_ids or set()) - ids),
                     added=len(added), reappeared=len(added & encountered), lostApprovals=len(prior_yes - yes),
                     unanimous=unanimous)
        if individual:
            streak = yes & prior_yes if eligible and prev_eligible else set()
            if streak - reached:
                stagnant = 0
            reached.update(streak)
            prev_eligible = eligible
            entry['individual'] = dict(waiting=not reached and not unanimous,
                                       consecutive=[r for r in PANEL if r in streak],
                                       reached=[r for r in PANEL if r in reached])
        stopped = stagnant >= 2 and (not individual or bool(reached))
        entry.update(panel=panel, advanced=advanced, stagnant=stagnant, stopped=stopped)
        previous_ids, prior_yes = ids, yes
        encountered.update(ids)

    if 'convergencePrefix' in request:
        prefix = request['convergencePrefix']
        require(version == 2 and prefix and digest(prefix) == request['prefixPin'], 'prefix pin')
        for item in prefix:
            source = item['source']
            snapshot = digest(dict(source, contract=request['digest']))
            require(set(source) == set(OWNERS) and snapshot == item['snapshot'] and snapshot not in seen, 'prefix snapshot')
            seen.add(snapshot)
            votes = item['votes']
            require(set(votes) == set(PANEL), 'prefix votes')
            findings = []
            for role, vote in votes.items():
                require(vote['approve'] is (not vote['blockers']) and vote['evidence'], 'prefix vote')
                for b in vote['blockers']:
                    require(b['origin'] in (*OWNERS, 'contract') and b['issue'].strip(), 'prefix origin')
                    findings.append(dict(reviewer=role, origin=b['origin'], issue=b['issue']))
            prior_score = {}
            score_panel(prior_score, evaluate(spec, source, snapshot), votes, findings)
            require(not prior_score['stopped'] and not prior_score['panel']['unanimous'], 'terminal prefix')
        restored = [e for e in v['events'] if e['kind'] == 'convergence-restored']
        require(len(restored) == 1 and restored[0]['pin'] == digest(prefix) and restored[0]['count'] == len(prefix)
                and restored[0]['stagnant'] == stagnant, 'prefix restoration')

    def take(kind):
        event = next(events)
        require(event['kind'] == kind, kind)
        return event

    def generated(expected, context):
        outstanding = set(expected)
        called = set()
        while outstanding:
            e = next(events)
            role = e['role']
            require(role in outstanding, 'wrong producer or reviewer')
            if e['kind'] in ('requested', 'retry-requested'):
                projection = context[role] if isinstance(context, dict) else context
                require(e['context'] == projection and e['projection'] == projection, 'context mismatch')
                require((role in called) == (e['kind'] == 'retry-requested'), 'request sequence')
                called.add(role)
            else:
                require(e['kind'] == 'generated' and role in called and
                        e['artifact'] == digest(expected[role]), 'model output')
                outstanding.remove(role)

    iterations = list(enumerate(records, 1))
    if 'rejectedPanel' in request:
        iterations.insert(0, (0, request['rejectedPanel']))
    for i, rec in iterations:
        snapshot = digest(dict(current, contract=request['digest']))
        extra = {}
        if spec is not None:
            require((stagnant < 2 if version == 1 else not stopped), 'progress exhausted')
            evidence = evaluate(spec, current, snapshot)
            entry = dict(session=f'{run}/{i}', evidence=evidence)
            stored = a['decisionHistory'][i - (0 if 'rejectedPanel' in request else 1)]
            if version == 1:
                verified = {c['id'] for d in evidence['decisions'] for c in d['checks'] if c['passed']}
                advanced = best is not None and verified > best
                if best is None or advanced:
                    best, stagnant = verified, 0
                else:
                    stagnant += 1
                entry.update(advanced=advanced, stagnant=stagnant, stopped=stagnant >= 2)
            event = take('decisions-checked')
            require(all(stored[k] == value for k, value in entry.items()) and (version == 2 or entry == stored)
                    and event['round'] == i and event['snapshot'] == snapshot and event['receipt'] == digest(entry)
                    and (i == 0 or rec['decisionEvidence'] == digest(evidence)), 'decision receipt')
            extra['decisions'] = dict(register=spec, evidence=evidence)
        if i == 0:
            start = take('resumed-veto')
            require(start['snapshot'] == rec['snapshot'] == snapshot and start['panel'] == digest(rec)
                    and start['parent'] == request['planning']['run'], 'invalid resume')
            votes = rec['votes']
            require(set(votes) == set(PANEL), 'incomplete veto')
            seen.add(snapshot)
        else:
            require(snapshot not in seen and rec['snapshot'] == snapshot and rec['design'] == current['design']
                    and rec['digest'] == digest(current['design']), 'stale panel')
            seen.add(snapshot)
            start = take('panel-opened')
            if 'regressionCases' in start:
                cases = {case for w in json.loads(request['docs']['contracts/work.json'])['work'] for case in w['cases']}
                affected = sorted(case for case in cases if any(case in text for text in previous))
                require(start['regressionCases'] == affected, 'regression cases')
                view = dict(current, snapshot=snapshot, regressionCases=affected, **extra)
                context = digest(view)
            else:
                context = digest(dict(current, snapshot=snapshot, priorFindings=previous))
            require(start['round'] == i and start['snapshot'] == snapshot and start['context'] == context, 'panel')
            if result.get('incompletePanel') and i == len(records):
                break
            votes = rec['votes']
            require(set(votes) == set(PANEL), 'missing reviewer')
            if conditional:
                require('regressionCases' in start and parent, 'missing impact history')
                contexts, entry['continuity'] = verify_impact(parent, view, rec, request['docs'])
                generated(rec['assessments'], contexts)
            else:
                generated(votes, context)
        findings = []
        for reviewer in PANEL:
            vote = votes[reviewer]
            require(vote['approve'] is (not vote['blockers']) and isinstance(vote['blockers'], list)
                    and isinstance(vote['evidence'], list) and vote['evidence'], 'invalid vote')
            for issue in vote['blockers']:
                require(issue['origin'] in (*OWNERS, 'contract') and issue['issue'].strip(), 'invalid finding')
                findings.append(dict(reviewer=reviewer, origin=issue['origin'], issue=issue['issue']))
        if conditional:
            parent = deepcopy(current), snapshot, votes, not violations(evidence)
        if i == 0:
            require(findings, 'cannot inherit approval')
        if version == 2:
            score_panel(entry, evidence, votes, findings)
            scored = take('panel-scored')
            require(entry == stored and scored['receipt'] == digest(entry) and scored['round'] == i
                    and scored['snapshot'] == snapshot, 'convergence receipt')
        if spec is not None:
            findings.extend(violations(evidence))
        if i != 0:
            result['panels'].append(dict(snapshot=snapshot, votes={k: v['approve'] for k, v in votes.items()},
                                         blockers=len(findings), byOrigin={k: sum(x['origin'] == k for x in findings)
                                         for k in (*OWNERS, 'contract')}))
            if not findings:
                e = take('design-approved')
                require(i == len(records) and e['round'] == i and e['snapshot'] == a['approvedSnapshot'] == snapshot
                        and e['digest'] == a['approved'] == rec['digest'] and not held, 'approval')
                if spec is not None:
                    require(a['approvedDecisions'] == digest(dict(history=a['decisionHistory'], votes=votes)), 'decision approval')
                result['approved'] = True
                break
            reject = take('design-rejected')
            require(reject['attempt'] == i and reject['snapshot'] == snapshot and reject['count'] == len(findings), 'veto')
            if i == len(records):
                break
        require(not any(f['origin'] == 'contract' for f in findings), 'changed frozen contract')
        history = previous
        previous = [x['issue'] for x in findings]
        active = False
        upstream = []
        restored = []
        for origin, owner in OWNERS.items():
            assigned = [x for x in findings if x['origin'] == origin]
            active = active or bool(assigned)
            if not active:
                continue
            rows = {f'{k}/{j}': row for k, items in current[origin].items()
                    if isinstance(items, list) for j, row in enumerate(items)}
            other = {k: obj for k, obj in current.items() if k != origin}
            if i == 0:
                dependency = {'architecture':'inventory','design':'architecture'}.get(origin)
                other = {k: obj for k, obj in other.items() if k == dependency}
            view = dict(origin=origin, snapshot=snapshot, writableRows=rows, otherArtifacts=other,
                        assigned=assigned, allFindings=findings, upstreamRepairs=upstream, **extra)
            if i == 0 or 'regressionCases' in start:
                view['historicalFindings'] = [] if i == 0 else history
            route = take('veto-routed')
            require(route['round'] == i and route['snapshot'] == snapshot and route['origin'] == origin and
                    route['owner'] == owner and route['assigned'] == assigned and route['context'] == digest(view), 'routing')
            receipt = next(changes)
            require(receipt['round'] == i and receipt['origin'] == origin and receipt['snapshot'] == snapshot, 'receipt')
            if i == 0 and pending is not None:
                saved = pending[len(restored)]
                evt = take('repair-restored')
                require(evt['origin'] == origin and evt['receipt'] == digest(saved)
                        and dict(saved, round=0) == receipt, 'restored producer')
                restored.append(saved)
            else:
                generated({owner: receipt['proposal']}, route['context'])
            apply_change(current, receipt, assigned)
            require(take('artifact-reconciled')['receipt'] == digest(receipt), 'commit')
            upstream.append(receipt['proposal']['rationale'])
            result['changes'].append(dict(round=i, origin=origin, owner=owner, assigned=len(assigned),
                                          edits=len(receipt['proposal']['edits'])))
        if i == 0 and pending is not None:
            require(restored == pending, 'pending set')
    require(next(events, None) is None and next(changes, None) is None, 'extra evidence')
    require(result['approved'] == (v['state'] == 'design-approved') and
            all(current[k] == a[k] for k in current), 'final version')
    result['coverage'] = design_coverage(a['design'], a['inventory'])
    result['sourcePin'] = digest(current)
    return result


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    for field in ('request', 'reply', 'run', 'revision', 'opening'):
        parser.add_argument(field)
    args = parser.parse_args()
    print(json.dumps(replay(json.loads(Path(args.request).read_bytes()), json.loads(Path(args.reply).read_bytes()),
                            args.run, args.revision, Decimal(args.opening)), indent=2))
