"""A UI approval cannot silently clear an earlier cross-component contract finding."""
from governance import approved,digest
from web import require

def revise(request,out,call,event):
    p=request['planning']
    require(p['contract']==out['contract'] and p['state']=='design-approved','not approved')
    source=p['artifacts']
    view=approved(source)
    if 'statusExtension' in request:
        return review_status(request,out,call,event,source,view)
    issues=[dict(role=role,issue=issue) for round in source['reviews'] for role,v in round['votes'].items() for issue in v['blockers']]
    require(issues,'no basis for amendment')
    index={str(i):v for i,v in enumerate(issues)}
    context=dict(architecture=source['architecture'],approvedDesign=view,issues=index)
    if request.get('priorVeto'):
        v=request['priorVeto']
        require(v['contract']==request['digest'] and v['state']=='amendments-veto','wrong history')
        context['conflicts']=v['artifacts']
        event('architecture-reopened',parent=v['run'])
    if request.get('rejectedShape'):
        context['rejectedShape']=request['rejectedShape']
        context['requiredKeys']=list(index)
        context['correction']='Extra or missing amendment identifiers blocked the preceding proposal. Use exactly requiredKeys as the map keys. Place global clauses under rules. Preserve independently reviewable effects.'
    changes=call('strategic','Prior UI review found issues crossing the API or architecture boundary. Resolve each against the exact contract. The previous point by point treatment caused contradictory clauses. Define one canonical transition table per shared invariant first in a new top level rules field of concise strings. Use one vocabulary for all interactions, resolve every prior conflict and refer to rules by ID from individual dispositions. Treat the new version as replacing previous proposals in full. Return {version,rules,amendments:{index:conciseString}}. Each issue index needs its own binding disposition, including affected versioned HTTP fields, transactions, state and consumers when applicable. State how to verify each. Supersede conflicting clauses explicitly. Do not change approved visual layouts. No implementation.',context,14600)
    out['artifacts']['changes']=changes
    require(set(changes['amendments'])==set(index) and all(changes['amendments'].values()),'disposition key mismatch')
    votes={}
    out['artifacts']['votes']=votes
    for role in ['tactical','review']:
        votes[role]=call(role,'Audit the versioned amendments against the initial objections and frozen design. Return {approve:boolean,blockers:[],evidence:[]}. Reject unresolved material conflict or invalidated design. Cite specific evidence.',dict(context,amendments=changes),4600)
    out['state']='amendments-approved' if all(v['approve'] is True and v['blockers']==[] and v['evidence'] for v in votes.values()) else 'amendments-veto'
    event(out['state'],parent=p['run'],delta=digest(changes),design=source['approved'])

def review_status(request,out,call,event,source,view):
    """An additive server failure clause requires fresh architecture and review votes."""
    old=request['amendment']
    votes=old['artifacts']['votes']
    original=old['artifacts']['changes']
    last=old['events'][-1]
    require(old['contract']==request['digest'] and old['state']==last['kind']=='amendments-approved'
        and last['design']==source['approved'] and last['delta']==digest(original)==request['statusExtension']
        and {'tactical','review'}==set(votes)
        and all(v['approve'] is True and v['evidence'] and v['blockers']==[] for v in votes.values()),'unsigned parent')
    rules=list(original['rules'])
    require(len(rules)==22 and rules[17].startswith('R18 STATUS MAP is total:') and '503' not in rules[17],'unexpected status map')
    clause=(' For API server failures only, extend this map with 503 for temporary store unavailability '
        'and 500 for unexpected internal failure. Keep the existing JSON error envelope with a stable code, '
        'opaque request ID and safe fixed pt-BR message. Never expose internal error strings or secrets. '
        'These responses cannot replace any existing client or business refusal. A 5xx does not establish '
        'whether a commit occurred. For uncertain submits reconcile or retry the identical command and key. '
        'Verify both envelopes, rollback before commit and lost acknowledgement after commit under I12 and I11 '
        'and retain all existing refusal and replay checks.')
    rules[17]+=clause
    changes=dict(original,version=original['version']+'+server-errors.1',rules=rules)
    decisions={}
    out['artifacts'].update(changes=changes,votes=decisions)
    context=dict(architecture=source['architecture'],approvedDesign=view,amendments=changes,
        addition=clause,previousVersion=original['version'],issue='I12 requires interruption and retry. R18 omits server failures.')
    for role in ('strategic','tactical','review'):
        v=call(role,'Independently audit this proposed additive R18 clause against the governing goals, '
            'existing rules, design, transaction semantics, observability and case obligations. Reject material '
            'ambiguity or regression. Do not judge implementation. Return {approve:boolean,blockers:[],evidence:[]} '
            'with concrete reasons and references.',context,3200)
        require(type(v['approve']) is bool and type(v['blockers']) is list and v['approve']==(not v['blockers'])
            and isinstance(v['evidence'],list) and v['evidence'],'invalid vote')
        if role=='strategic':
            out['artifacts']['strategic']=v
        else:
            decisions[role]=v
    ok=out['artifacts']['strategic']['approve'] and all(v['approve'] for v in decisions.values())
    out['state']='amendments-approved' if ok else 'amendments-veto'
    event(out['state'],parent=old['run'],before=digest(original),delta=digest(changes),design=source['approved'])
