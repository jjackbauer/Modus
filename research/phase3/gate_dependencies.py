"""Project producer-command dependencies without changing acceptance authority."""
from web import require

def project(work, item, gate, plan, goal):
    # The controller supplies observed command dependencies, never new commands,
    # milestone ownership or pass/fail decisions. Work is the parsed frozen DAG.
    require(type(gate) is dict and set(gate)=={'command','cases'},'gate shape')
    command, cases = gate['command'], gate['cases']
    rows = [m for m in plan['milestones'] if m['id']==item['id']]
    require(type(command) is str and command.strip() and len(rows)==1 and
            type(rows[0]['commands']) is list and command in rows[0]['commands'] and
            command in [cell.strip() for line in goal.splitlines() for cell in line.split('|')],
            'undocumented gate')
    require(type(cases) is list and cases and all(type(c) is str for c in cases)
            and len(set(cases))==len(cases),'gate cases')
    owners = {c:w['id'] for w in work for c in w['cases']}
    require(set(cases)<=owners.keys(),'unknown gate case')
    downstream = {item['id']}
    for w in work:
        if downstream.intersection(w['requires']):
            downstream.add(w['id'])
    downstream.remove(item['id'])
    require(all(owners[c] in downstream and owners[c]!=work[-1]['id'] for c in cases),
            'expected downstream producer case')
    return dict(command=command, work=item['id'],
                dependencies=[dict(owner=w['id'], cases=sorted(set(cases).intersection(w['cases'])))
                              for w in work if w['id'] in {owners[c] for c in cases}],
                policy='Implement prerequisites within current path ownership only. Preserve every full gate. '
                       'No skips, placeholder passes or reassignment. Owners still require independent verification.')
