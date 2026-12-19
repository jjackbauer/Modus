"""Read-only diagnostic for an existing change. Cannot issue a delivery verdict."""
from governance import digest,fileset
from implement import review_input,check_change_coverage
from web import require

def trace_change(before,changes,call,event):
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
    event('trace-input',base=digest(before),candidate=digest(before|changes),projection=digest(data))
    reply=call('change-trace',
        'Inspect only this diff. Return a JSON object with only the key evidence. '
        'Its value is an array of exactly one object per changed file. Each object has exactly '
        'four fields: path (relative file path), line (integer start of a changed span in after, '
        'or 1 for wholeFile), trace (specific changed check and its effect on a caller), '
        'negative (one discriminating test input and predicted outcome). Use changedLines for coordinates. '
        'Do not assert execution or judge delivery. No broad product evaluation.',data,3200)
    require(isinstance(reply,dict) and set(reply)=={'evidence'},'unexpected trace fields')
    rows=reply['evidence']
    require(type(rows)==list and len(rows)==len(paths) and all(
            isinstance(row,dict) and set(row)=={'path','line','trace','negative'} for row in rows),
            'trace shape')
    # Reuse the strict branch of the coordinate validator. No vote is emitted.
    check_change_coverage(dict(approve=True,evidence=rows),ctx,event)
    return reply

def replay(request,out,call,event):
    before,changes=request['files'],request['changes']
    require(digest(before)==request['base'] and digest(before|changes)==request['candidate'],'trace drift')
    out['artifacts']['trace']=trace_change(before,changes,call,event)
    out['state']='trace-only'
    event('trace-only',candidate=request['candidate'])
