"""Exact, inert replacement blocks. No fuzzy matches, sequential edits or shell."""
from governance import fileset
from web import require

def creation_scope(base,raw,scope):
    additions=set(raw['files'])-set(base)
    if additions:
        owned=scope.get('owned') if type(scope) is dict else None
        require(type(owned) is list and all(path in owned for path in additions),
                'new file requires explicit ownership')

def bounded_deletion(original,body):
    """Only delete from one unique full line up to another, excluding the latter."""
    lines=body.splitlines(keepends=True)
    require(len(lines)==5 and lines[0]=='@@SEARCH\n' and
            lines[2]=='@@UNTIL\n' and lines[4]=='@@REPLACE\n','invalid range deletion')
    def anchor(line):
        require(line.endswith('\n') and len(line.strip())>=16 and
                not line.lstrip().startswith('@@'),'short range anchor')
        mark='\n'+line
        data='\n'+original
        pos=data.find(mark)
        require(pos>=0 and data.find(mark,pos+1)<0,'ambiguous or stale edit range')
        return pos
    start,stop=anchor(lines[1]),anchor(lines[3])
    require(0<stop-start and len(original[start:stop].encode())<=32768,
            'invalid range bounds')
    return original[:start]+original[stop:]

def expand(base,raw):
    fileset(raw['files'])
    changes={}
    for path,body in raw['files'].items():
        if body.startswith('@@CREATE\n'):
            new=body.removeprefix('@@CREATE\n')
            require(path not in base and new.strip() and not any(
                line.startswith('@@') for line in new.splitlines()),'invalid creation')
            changes[path]=new
            continue
        require(path in base and body.startswith('@@SEARCH\n'),'edit needs an existing file and a search block')
        original=base[path]
        if '\n@@UNTIL\n' in body:
            changes[path]=bounded_deletion(original,body)
            continue
        spans=[]
        for index,part in enumerate(body.split('@@SEARCH\n')[1:],1):
            require(part.count('@@REPLACE\n')==1,'missing replacement')
            old,new=part.split('@@REPLACE\n')
            require(old!=new,'identical search and replacement '+path)
            matches=original.count(old)
            if not old.strip() or not old.endswith('\n') or matches!=1:
                hint='use complete nonempty lines'
                if old.strip() and old.endswith('\n'):
                    if matches:
                        hint='include a unique adjacent declaration'
                    elif any(old in base.get(p,'') for p in raw['files'] if p!=path):
                        hint='check file ownership: found in another submitted path'
                    else:
                        hint='copy exact original lines before any edits'
                raise ValueError(f'ambiguous or stale edit {path} block {index} matches {matches}: {hint}')
            start=original.index(old)
            spans.append((start,start+len(old),new))
            require(len(spans)<=48,'too many replacements')
        right=len(original)
        for start,end,new in sorted(spans,reverse=True):
            require(end<=right,'overlapping replacements')
            original=original[:start]+new+original[end:]
            right=start
        changes[path]=original
    fileset(changes)
    fileset(base|changes)
    return dict(files=changes)
