"""Offline, detached audit of a decrypted six-arm reply. Run only in a private directory."""
import argparse
import json
import re
import sys
from decimal import Decimal
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'phase3'))
from governance import digest
from web import require

ORDER = ('context', 'memory', 'baseline', 'scheduler', 'router', 'combined')
NANO = Decimal(10**9)


def design_coverage(design, inventory):
    """Literal route and viewport coverage, with no claim of live behavior."""
    routes = [row['path'] for row in inventory.get('routes', []) if isinstance(row, dict)
              and row.get('path') and not row.get('deferred')]
    screens = design.get('screens', [])
    route_fields = [json.dumps(screen['route'], ensure_ascii=False) for screen in screens]
    def has_route(path):
        # A mention of /setup/menu does not prove either / or /setup.
        pattern = r'(?<![\w/{.:-])' + re.escape(path) + r'(?![\w/{}:-])'
        return any(re.search(pattern, field) for field in route_fields)
    viewport_text = json.dumps([s['viewport'] for s in screens], ensure_ascii=False)
    return dict(routes=sum(map(has_route, routes)), requiredRoutes=len(routes),
                diner=bool(re.search(r'\b390\s*[×xX*]\s*844\b', viewport_text)),
                staff=bool(re.search(r'\b1024\s*[×xX*]\s*768\b', viewport_text)))


def check_rounds(events, reviews):
    decisions = [e for e in events if e['kind'] in ('generated', 'design-rejected', 'design-approved')]
    require(len(decisions) == 5 * len(reviews), 'incomplete evidence')
    seen = set()
    for index, record in enumerate(reviews):
        start = index * 5
        design, *panel, decision = decisions[start:start+5]
        require(design['kind'] == 'generated' and design['role'] == 'designer'
                and design['artifact'] == record['digest'], 'wrong design round')
        expected = {role: digest(vote) for role, vote in record['votes'].items()}
        require(all(e['kind'] == 'generated' for e in panel)
                and {e['role']: e['artifact'] for e in panel} == expected, 'wrong vote round')
        for event in [design, *panel]:
            require(event['session'] not in seen, 'reused session')
            seen.add(event['session'])
        if all(vote['approve'] for vote in record['votes'].values()):
            require(decision['kind'] == 'design-approved' and decision['digest'] == record['digest'], 'approval event')
        else:
            require(decision['kind'] == 'design-rejected' and decision['attempt'] == index + 1, 'rejection event')


def check_ledger(value, contract, run, revision, ceiling, max_calls):
    require(value['accepted'] is False and value['run'] == run and value['factory'] == revision
            and value['contract'] == contract, 'identity')
    head = '0' * 64
    reserves, finishes = {}, {}
    allocated = estimate = held = peak = 0
    for index, line in enumerate(value['ledger'].splitlines()):
        row = json.loads(line)
        item = row['data']
        require(row['previous'] == head and digest([head, item]) == row['digest'], 'ledger chain')
        head = row['digest']
        if index == 0:
            require(item['budgetNano'] == ceiling and item['rates'] == [3, 150, 600]
                    and item['maxCalls'] == max_calls and item['model'] == 'deepseek-flash', 'tariff')
            continue
        i = item['id']
        if item['event'] == 'reserve':
            require(i == len(reserves) + 1 and i <= max_calls and item['model'] == 'deepseek-flash'
                    and item['maxInput'] > 0 and item['maxOutput'] > 0
                    and item['reservedNano'] == 2 * (150 * item['maxInput'] + 600 * item['maxOutput']), 'reservation')
            retry = item.get('retryOf')
            if retry is not None:
                require(retry in finishes and reserves[retry]['role'] == item['role']
                        and finishes[retry]['status'] == 'failed', 'retry provenance')
            reserves[i] = item
            allocated += item['reservedNano']
            peak = max(peak, len(reserves) - len(finishes))
            require(allocated <= ceiling, 'overspend')
            continue
        require(item['event'] == 'finish' and i in reserves and i not in finishes, 'finish')
        finishes[i] = item
        if 'input' not in item:
            require(item['status'] == 'failed', 'unpriced success')
            held += reserves[i]['reservedNano']
            continue
        require(item['hit'] >= 0 and item['miss'] >= 0 and
                item['hit'] + item['miss'] == item['input'] <= reserves[i]['maxInput']
                and 0 <= item['output'] <= reserves[i]['maxOutput'], 'tokens')
        cost = 3 * item['hit'] + 150 * item['miss'] + 600 * item['output']
        require(item['estimateLowNano'] == cost and item['estimateHighNano'] == cost * 2, 'pricing')
        estimate += cost
        allocated += 2 * cost - reserves[i]['reservedNano']

    usage = value['usage']
    require(usage['head'] == head and usage['sessions'] == len(reserves) == len(finishes)
            and Decimal(usage['estimateLowUSD']) * NANO == estimate
            and Decimal(usage['estimateHighUSD']) * NANO == estimate * 2
            and Decimal(usage['heldUSD']) * NANO == held and allocated == estimate * 2 + held
            and Decimal(usage['remainingUSD']) * NANO == ceiling - allocated, 'reconciliation')
    for key in ('input', 'output', 'hit', 'miss'):
        require(usage[key] == sum(x.get(key, 0) for x in finishes.values()), 'usage')
    generations = [e for e in value['events'] if e['kind'] in ('generated', 'consulted')]
    for event in generations:
        i = event['session']
        require(reserves[i]['role'] == event['role'] and finishes[i]['status'] == 'succeeded'
                and finishes[i]['result'] == event['artifact'], 'generation')
    return reserves, finishes, generations, peak, held


def audit_arm(name, value, contract, run, revision, ceiling, max_calls=24):
    reserves, finishes, generations, peak, held = check_ledger(value, contract, run, revision, ceiling, max_calls)
    usage = value['usage']
    reviews = value['artifacts']['reviews']
    for record in reviews:
        require(record['digest'] == digest(record['design']) and any(
            e['role'] == 'designer' and e['artifact'] == record['digest'] for e in generations), 'design')
        for role, vote in record['votes'].items():
            require(role in ('strategic', 'tactical', 'review') and vote['evidence']
                    and vote['approve'] == (not vote['blockers']) and any(
                        e['role'] == role and e['artifact'] == digest(vote) for e in generations), 'vote')
    last = reviews[-1] if reviews else {}
    votes = last.get('votes', {})
    approvals = sum(v['approve'] is True for v in votes.values())
    if value['state'] == 'design-approved':
        require(approvals == 3 and last['digest'] == value['artifacts']['approved'], 'approval')
    complete = value['state'] in ('design-hold', 'design-approved')
    if complete:
        require(value['state'] != 'design-hold' or len(reviews) == 3, 'partial panel')
        require(1 <= len(reviews) <= 3 and all(len(r['votes']) == 3 for r in reviews), 'partial panel')
        require(all(any(not v['approve'] for v in r['votes'].values())
                    for r in (reviews if value['state'] == 'design-hold' else reviews[:-1])), 'spurious revision')
        check_rounds(value['events'], reviews)
        require(not held, 'unresolved cost')
    # Calls in subsequent panels are the incremental cost of revising after a veto.
    # Each complete panel is closed before any call for the next panel starts.
    revision_cost = revision_ms = None
    if complete:
        first = next(e for e in value['events'] if e['kind'] in ('design-approved', 'design-rejected'))
        cutoff = max(e['session'] for e in [v for v in generations if v['kind'] == 'generated'][:4])
        revision_cost = str(Decimal(sum(v['estimateHighNano'] for i, v in finishes.items() if i > cutoff)) / NANO)
        revision_ms = value['wallMs'] - first['ms'] if len(reviews) > 1 else 0
        require(revision_ms >= 0, 'round timing')
    coverage = design_coverage(last.get('design', {}), value['artifacts']['inventory'])
    return dict(arm=name, comparable=complete, coverage=coverage, status=value['state'], wallMs=value['wallMs'], providerMs=usage['elapsedMs'],
                revisionHighUSD=revision_cost, revisionMs=revision_ms,
                calls=len(reserves), peak=peak, input=usage['input'], hit=usage['hit'], output=usage['output'],
                lowUSD=usage['estimateLowUSD'], highUSD=usage['estimateHighUSD'], heldUSD=usage['heldUSD'],
                retries=sum(r.get('retryOf') is not None for r in reserves.values()),
                failed=sum(r['status'] == 'failed' for r in finishes.values()),
                lessons=sum(bool(r.get('lessons')) for r in reserves.values()),
                expert=sum(r.get('route') in ('Escalated', 'IndependentReview', 'Consultation') for r in reserves.values()),
                rejected=sum(e['kind'] == 'design-rejected' for e in value['events']),
                rounds=len(reviews), revisions=max(0, len(reviews)-1),
                approvalsByRound=[sum(v['approve'] for v in r['votes'].values()) for r in reviews],
                blockersByRound=[sum(len(v['blockers']) for v in r['votes'].values()) for r in reviews],
                votes=len(votes), approvals=approvals,
                blockers=sum(len(v['blockers']) for v in votes.values()),
                screens=len(last.get('design', {}).get('screens', [])))


def audit(request, response, run, revision, max_calls=24):
    require(max_calls in (14, 24) and (max_calls == 14 or request['dispatchCents'] <= 45), 'experiment limits')
    require(response['input'] == digest(request) and response['run'] == run and response['revision'] == revision
            and request['event'] == 'design' and 0 < request['dispatchCents'] <= 60, 'pilot')
    observed = response['results']
    require(observed and set(observed) == set(ORDER[:len(observed)]), 'incomplete arm sequence')
    rows = []
    for name in ORDER[:len(observed)]:
        arm = observed[name]
        require(arm['artifacts']['architecture'] == request['planning']['artifacts']['architecture']
                and arm['artifacts']['inventory'] == request['planning']['artifacts']['inventory'], 'input drift')
        rows.append(audit_arm(name, arm, request['digest'], run, revision, request['dispatchCents'] * 10000000, max_calls))
    return rows


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    for field in ('request', 'response', 'run', 'revision'):
        parser.add_argument(field)
    parser.add_argument('--legacy', action='store_true', help='Archived 14-call protocol only')
    args = parser.parse_args()
    print(json.dumps(audit(json.loads(Path(args.request).read_bytes()), json.loads(Path(args.response).read_bytes()),
                           args.run, args.revision, 14 if args.legacy else 24), indent=2))
