"""Independent receipt verifier. No actor, policy selection or production mutations."""
from audit import digest, require

PRODUCERS = {'inventory': 'factory.requirements-analyst', 'architecture': 'factory.strategic-architecture-analyst',
             'design': 'factory.ui-ux-designer'}


def inspect(rows, kind, args):
    if not isinstance(rows, list) or not rows:
        return 'missing-section'
    if kind == 'PinnedSection':
        return 'verified' if digest(rows) == args[0] else 'section-changed'
    if kind == 'Unique':
        keys = [r.get(args[0]) if isinstance(r, dict) else None for r in rows]
        valid = all(isinstance(k, str) and k.strip() for k in keys) and len(set(keys)) == len(keys)
        return 'verified' if valid else 'missing-or-duplicate-key'
    if kind == 'SameRow':
        found = any(isinstance(r, str) and all(x in r for x in args) for r in rows)
        return 'verified' if found else 'missing-cooccurrence'
    require(kind in ('RowEquals', 'RowText'), 'unknown invariant')
    matches = [r for r in rows if isinstance(r, dict) and r.get(args[0]) == args[1]]
    if len(matches) != 1:
        return 'ambiguous-row' if matches else 'missing-row'
    value = matches[0].get(args[2])
    if kind == 'RowEquals':
        return 'verified' if value == args[3] else 'different-value'
    if not isinstance(value, str) or args[3] not in value:
        return 'missing-clause'
    return 'conflicting-clause' if args[4] in value else 'verified'


def evaluate(spec, current, snapshot):
    results = []
    invalid = set()
    ids, checks = set(), set()
    for d in spec['decisions']:
        require(d['id'] not in ids and set(d['dependsOn']) <= ids and d['invariants'], 'decision graph')
        ids.add(d['id'])
        blocked = [x for x in d['dependsOn'] if x in invalid]
        evidence = []
        for c in d['invariants']:
            require(c['id'] not in checks, 'duplicate invariant')
            checks.add(c['id'])
            origin = c['origin']
            rows = current[origin].get(c['field'])
            reason = inspect(rows, c['kind'], c['args'])
            evidence.append(dict(id=c['id'], origin=origin, owner=PRODUCERS[origin], reason=reason,
                                 section=digest(rows if isinstance(rows, list) else None), passed=reason == 'verified'))
        if blocked or not all(c['passed'] for c in evidence):
            invalid.add(d['id'])
        results.append(dict(id=d['id'], revision=d['revision'], checks=evidence, invalidatedBy=blocked,
                            reopened=d['id'] in invalid))
    return dict(pin=digest(spec), snapshot=snapshot, decisions=results)


def violations(evidence):
    return [dict(reviewer='factory.decision-verifier', origin=c['origin'],
                 issue=f"{d['id']}/{c['id']}: {c['reason']}")
            for d in evidence['decisions'] for c in d['checks'] if not c['passed']]
