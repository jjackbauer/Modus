"""A UI approval cannot silently clear an earlier cross-component contract finding."""
from governance import approved,digest
from web import require

def revise(request,out,call,event):
    p=request['planning']
    require(p['contract']==out['contract'] and p['state']=='design-approved','not approved')
    source=p['artifacts']
    view=approved(source)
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
