"""Read-only diagnostic for an existing change. Cannot issue a delivery verdict."""
from governance import digest,fileset
from implement import review_input,check_change_coverage
from web import require

def trace_change(before,changes,call,event,artifacts):
    fileset(before)
    fileset(changes)
    fileset(before|changes)
    ctx=review_input({},before,changes,None,None)
    paths=ctx['changedPaths']
    require(0<len(paths)<=12,'trace batch')
    # Keep the original sources for both sides. No producer rationale or prior votes.
    data=dict(changedLines=ctx['changedLines'],
              before={p:before.get(p) for p in paths},
              after={p:changes[p] for p in paths})
    data['requiredOutput']={'evidence':[dict(path=p,line=1 if ctx['changedLines'][p].get('wholeFile') else
        ctx['changedLines'][p]['spans'][0]['start'],trace='',negative='') for p in paths]}
    event('trace-input',base=digest(before),candidate=digest(before|changes),projection=digest(data))
    reply=call('change-trace',
        'Inspect only this diff. Return a JSON object with only the key evidence. '
        'Its value is an array of exactly one object per changed file. Each object has exactly '
        'four fields: path (relative file path), line (integer start of a changed span in after, '
        'or 1 for wholeFile), trace (specific changed check and its effect on a caller), '
        'negative (one discriminating test input and predicted outcome). Use changedLines for coordinates. '
        'Copy requiredOutput exactly, filling only the empty trace and negative strings. Do not assert execution or judge delivery.',data,3200)
    artifacts['rawTrace']=reply
    require(isinstance(reply,dict) and set(reply)=={'evidence'},'unexpected trace fields')
    rows=reply['evidence']
    event('trace-shape',expected=len(paths),actual=len(rows) if type(rows)==list else None)
    require(type(rows)==list and len(rows)==len(paths) and all(
            isinstance(row,dict) and set(row)=={'path','line','trace','negative'} for row in rows),
            'trace shape')
    # Reuse the strict branch of the coordinate validator. No vote is emitted.
    check_change_coverage(dict(approve=True,evidence=rows),ctx,event)
    return reply

def replay(request,out,call,event):
    before,changes=request['files'],request['changes']
    require(digest(before)==request['base'] and digest(before|changes)==request['candidate'],'trace drift')
    trace_change(before,changes,call,event,out['artifacts'])
    out['artifacts']['trace']=out['artifacts'].pop('rawTrace')
    out['state']='trace-only'
    event('trace-only',candidate=request['candidate'])
