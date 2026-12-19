"""Read-only diagnostic for an existing change. Cannot issue a delivery verdict."""
from difflib import unified_diff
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
    # Only the actual patch and surrounding context. No rationale or prior votes.
    data={'patches':{},'requiredOutput':{'evidence':[]}}
    for path in paths:
        info=ctx['changedLines'][path]
        start=1 if info.get('wholeFile') else info['spans'][0]['start']
        old,new=before.get(path,''),changes[path]
        if info.get('wholeFile'):
            data['patches'][path]=dict(before=old,after=new)
        else:
            patch=unified_diff(old.splitlines(True),new.splitlines(True),
                fromfile='before',tofile='after',n=4)
            data['patches'][path]=''.join(x if x.endswith('\n') else x+'\n\\ No newline at end of file\n' for x in patch)
        data['requiredOutput']['evidence'].append(dict(path=path,line=start,trace='',negative=''))
    event('trace-input',base=digest(before),candidate=digest(before|changes),projection=digest(data))
    reply=call('change-trace',
        'Inspect only added and removed lines, never attribute unchanged context to this edit. Summarize all hunks together per file. Return a JSON object with only the key evidence. '
        'Its value is an array of exactly one object per changed file. Each object has exactly '
        'four fields: path (relative file path), line (integer start of a changed span in after, '
        'or 1 for wholeFile), trace (specific changed check and its observable effect), '
        'negative (one discriminating test input and predicted outcome). Use the supplied file coordinate. '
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
