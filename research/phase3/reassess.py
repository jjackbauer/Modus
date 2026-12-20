"""Read-only reconsideration of vetoes after independent paired tests.
No implementation, alteration of prior votes, acceptance or publication.
The supervising replay verifies the signed run bindings and audit inputs locally.
"""
import hashlib,re
from governance import digest, fileset, approved
from web import require

def validate(vote,keys):
    require(isinstance(vote,dict) and type(vote.get('blockers')) is list and
            type(vote.get('approve')) is bool and isinstance(vote.get('judgments'),dict)
            and set(vote['judgments'])==set(keys),'missing judgment')
    for key,row in vote['judgments'].items():
        require(isinstance(row,dict) and row.get('status') in ('resolved','refuted','open','outside')
                and isinstance(row.get('basis'),str) and row['basis'].strip(),'empty judgment '+key)
    require(all(isinstance(b,str) and b.strip() for b in vote['blockers']),'empty objection')
    unresolved=any(r['status']=='open' for r in vote['judgments'].values())
    require((not unresolved or vote['blockers']) and vote['approve']==(not vote['blockers']),'inconsistent decision')

def objections(vote):
    """Keep each source of dissent. Never infer clearance from an absent summary."""
    rows=vote['judgments']
    opened={k:r['basis'] for k,r in rows.items() if r['status']=='open'}
    named={}
    other=[]
    for reason in vote['blockers']:
        match=re.fullmatch(r'([0-9]+-[0-9]+):\s*(.+)',reason.strip(),re.S)
        if match and match[1] in rows and match[2].strip():
            named.setdefault(match[1],[]).append(reason)
        else:
            other.append(reason)
    ids=sorted(set(opened)|set(named))
    return dict(ids=ids,openRows=opened,named=named,unassigned=other,
                summaryOnly=sorted(set(named)-set(opened)),rowOnly=sorted(set(opened)-set(named)))

def reconcile(combined):
    """Add missing reasons to the derived summary. Raw topic ballots remain immutable."""
    index=objections(combined)
    combined['objections']=index
    combined['blockers'].extend(k+': '+index['openRows'][k] for k in index['rowOnly'])
    require(combined['approve']==(not index['ids'] and not index['unassigned']),'lost dissent')

def reassess(request,out,call,event):
    # Version one exists for historical replay only. Production requires version two.
    protocol=request.get('reviewProtocol',1)
    require(type(protocol) is int and protocol in (1,2),'unknown review protocol')
    scope=request['scopePin']
    plan=request['planning']
    require(plan['contract']==scope['contract']==out['contract'] and
            scope['design']==plan['artifacts']['approved'],'wrong contract')
    design=approved(plan['artifacts'])
    rules=request['amendment']
    require(rules['contract']==out['contract'] and rules['state']=='amendments-approved'
            and rules['events'][-1]['design']==scope['design'] and
            rules['events'][-1]['delta']==scope['amendment']==digest(rules['artifacts']['changes']),'wrong rules')
    source=request['files']
    fileset(source)
    require({k:hashlib.sha256(s.encode()).hexdigest() for k,s in source.items()}==scope['files'],'source drift')
    record=request['results']
    obs=record['observations']
    require(all(scope[k]==obs[k] for k in ('source','tree','contract')) and obs['V01'] is True
            and set(obs['V02']['controls'])=={'price','write','kitchen'} and obs['V02']['stale']
            and obs['release'] is False,'missing qualification')
    runs={s['run'] for s in obs['shards'].values()}
    require(len(runs)==len(record['selected'])==15 and runs==set(record['selected'])
            and runs<={s['id'] for s in record['attempts'] if s['conclusion']=='success'},'missing run')
    for entry in scope['independentRuns']:
        v=entry['fixture']['id']
        observed=[case for s in obs['shards'].values() if s['fixture']==v for case in s.get('cases',[])]
        require(sorted(observed)==sorted(entry['required']) and len(observed)==29,'incomplete pair')
    claims={}
    for trial,prior in request['prior'].items():
        v=prior['review']
        require(prior['digest']==digest(v) and v['approve'] is False and v['blockers'],'missing veto')
        for i,b in enumerate(v['blockers'],1):
            claims[trial+'-'+str(i)]=b
    require(claims and str(scope['trial']) in request['prior'],'no current veto')
    excerpts={}
    for path,ranges in request['ranges'].items():
        lines=source[path].splitlines()
        for start,end in ranges:
            require(0<start<=end<=len(lines),'bad range')
            excerpts[path+'#'+str(start)]='\n'.join(lines[start-1:end])
    require(digest(excerpts)==request['excerptDigest'],'excerpt drift')
    context=dict(design=design,rules=rules['artifacts']['changes']['rules'],subject=scope['source'],
        tree=scope['tree'],sourceExcerpts=excerpts,pairedObservations=obs,
        inspection=request['inspection'],findings=claims)
    # Keep the claims and corresponding primary evidence together after the long
    # source listing. Recheck the quoted source against this exact candidate.
    inspection=dict(request['inspection'])
    disputes=inspection.pop('exhibits',{})
    context['inspection']=inspection
    for key,exhibit in disputes.items():
        require(key in claims,'unknown finding')
        for label,body in exhibit['exactCandidateLines'].items():
            path,span=label.rsplit('#',1)
            lo,hi=map(int,span.split('-'))
            require(0<lo<=hi and '\n'.join(source[path].splitlines()[lo-1:hi])==body,'invalid quotation')
    context['verificationExhibits']=disputes
    context['voteInstructions']={
        'requiredJudgmentKeysInOrder':sorted(claims),
        'exactCount':len(claims),
        'allowedStatuses':['open','resolved','refuted','outside'],
        'check':'Return only these exact judgment keys, once each. No placeholder, suffix or extra ID. Give every open issue a matching blocker with ID and reason. Include new issues in blockers, never add a judgment key. Reconcile all statuses, blockers and approval before returning.'}
    if protocol==2:
        context['voteInstructions'].update(protocol=2,objections='Use one ID: reason per open finding and NEW: reason for additional defects. Any open row, named blocker or further objection vetoes clearance.')
    event('reconsideration',subject=scope['source'],tree=scope['tree'],scope=digest(scope),
          prior=digest(request['prior']),results=digest(record),context=digest(context),count=len(claims))
    task="""First evaluate the original claims independently. For disputed claims consult
    verificationExhibits near the end. The earlier opinions are fallible hypotheses. Reconcile
    them with the exact source and case text. Identify the controlling requirement and the
    specific reachable path for each blocker. A defined component might be unused. Quote
    the relevant branch or case ID in your basis. Give the same scrutiny to the supervisor's notes.
    Reconsider the enumerated production objections after independent testing. This is a read-only
    assessment of their materiality for the frozen local first slice. Prior negative decisions must remain
    in history. Distinguish a reachable execution path from unused code and distinguish the packaged
    command from the separate acceptance suite. Review the numbered source excerpts, test results,
    coverage and limitations critically. Do not infer missing code purely from an excerpt boundary.
    Challenge the supervisor's inspection. Keep material defects, safety issues and missing acceptance
    proof open. A passing check for a different property is insufficient. Return a JSON object with keys
    approve (boolean), blockers (list of concrete strings, include IDs of all open findings and any newly
    demonstrated material failure), judgments (object keyed by EVERY exact findings ID, each value
    {status: resolved or refuted or outside or open, basis: specific concise string citing relevant source or
    measured case and explaining why}). Outside means genuinely outside the agreed slice with no blocking
    effect. Never use it for an unresolved required check. Approve this reconsideration only when there
    are no remaining blockers. Do not edit files, claim to run tests or authorize delivery."""
    require(set(disputes)==set(claims),'incomplete source packets')
    topics=('lifecycle','setup','orders','operations')
    require({v['topic'] for v in disputes.values()}==set(topics),'topics')
    for role in ('tactical','delivery-review'):
        combined=dict(approve=True,blockers=[],judgments={})
        key=role.replace('-','_')
        for topic in topics:
            subset={k:v for k,v in disputes.items() if v['topic']==topic}
            view={k:context[k] for k in ('rules','subject','tree','pairedObservations')}
            view.update(topic=topic,verificationExhibits=subset,
                findings={k:claims[k] for k in subset},design=design,
                voteInstructions=dict(context['voteInstructions'],requiredJudgmentKeysInOrder=sorted(subset),exactCount=len(subset)))
            view['inspection']={k:inspection[k] for k in ['limits','comparison','history','evidence','contractEvidence']}
            view['inspection']['measurements']={v:x['measurements'] for v,x in inspection['screens'].items()}
            view['inspection']['reviewEvidence']={k:v for k,v in inspection['reviewEvidence'].items() if k!='prior287'}
            for reviewer,v in inspection['reviewEvidence']['prior287'].items():
                view['inspection'][reviewer+'287']={k:b for k,b in v['openFindings'].items() if k in subset}
            view['sourceExcerpts']={label:body for item in subset.values() for label,body in item['exactCandidateLines'].items()}
            # Include store authorization and web action code in the respective review.
            for label,body in excerpts.items():
                if topic=='operations' and ('store/src/tracking.rs' in label or 'staff.rs#736' in label):
                    view['sourceExcerpts'][label]=body
                if topic=='orders' and ('pricing.rs' in label or 'store/src/checkout.rs#497' in label):
                    view['sourceExcerpts'][label]=body
            if protocol==2:
                view['carryForward']={k:v['priorObjections'] for k,v in subset.items() if 'priorObjections' in v}
            vote=call(role,task+' Review only the IDs in this topic. Use the literal status outside for out-of-scope cases. An earlier review claim is not evidence that it occurred.',view,4200)
            try:
                validate(vote,subset)
            except ValueError as invalid:
                if protocol==2 and not (isinstance(vote,dict) and vote.get('approve') is True
                        and vote.get('blockers')==[] and isinstance(vote.get('judgments'),dict)
                        and all(isinstance(row,dict) and row.get('status') in ('resolved','refuted','outside')
                                for row in vote['judgments'].values())):
                    # Never solicit a replacement for a negative decision, even a
                    # malformed one. Fail the dispatch closed with its raw record.
                    out['artifacts'][key+'_'+topic+'_invalid']=vote
                    raise
                # A malformed ballot has no authority. Preserve the entire failed
                # response and request one consistent ballot. Never retry a valid veto.
                out['artifacts'][key+'_'+topic+'_invalid']=vote
                view=dict(view,invalidBallot=vote,validationError=str(invalid))
                vote=call(role,task+' Prior ballot is invalid. Reconcile against the supplied evidence, preserve outstanding objections. Every open status requires approval false and a concrete reason in blockers. Use exactly the four allowed status names.',view,4200)
            out['artifacts'][key+'_'+topic]=vote
            validate(vote,subset)
            combined['approve'] &= vote['approve']
            combined['blockers'].extend(vote['blockers'])
            combined['judgments'].update(vote['judgments'])
        validate(combined,claims)
        if protocol==2:reconcile(combined)
        out['artifacts'][key]=combined
    ok=all(v['approve'] for v in out['artifacts'].values())
    out['state']='reassessment-clear' if ok else 'reassessment-veto'
    event(out['state'],subject=scope['source'],votes=digest(out['artifacts']))
