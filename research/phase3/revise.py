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
    changes=call('strategic','Prior UI review found issues crossing the API or architecture boundary. Resolve each against the exact contract. Return {version,amendments:{index:conciseString}}. Each issue index needs its own binding disposition, including affected versioned HTTP fields, transactions, state and consumers when applicable. State how to verify each. Supersede conflicting clauses explicitly. Do not change approved visual layouts. No implementation.',context,7800)
    out['artifacts']['changes']=changes
    require(set(changes['amendments'])==set(index) and all(changes['amendments'].values()),'missing disposition')
    votes={}
    out['artifacts']['votes']=votes
    for role in ['tactical','review']:
        votes[role]=call(role,'Audit the versioned amendments against the initial objections and frozen design. Return {approve:boolean,blockers:[],evidence:[]}. Reject unresolved material conflict or invalidated design. Cite specific evidence.',dict(context,amendments=changes),4600)
    out['state']='amendments-approved' if all(v['approve'] is True and v['blockers']==[] and v['evidence'] for v in votes.values()) else 'amendments-veto'
    event(out['state'],parent=p['run'],delta=digest(changes),design=source['approved'])
