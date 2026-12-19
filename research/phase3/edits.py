"""Exact, inert replacement blocks. No fuzzy matches, sequential edits or shell."""
from governance import fileset
from web import require

def expand(base,raw):
    fileset(raw['files'])
    changes={}
    for path,body in raw['files'].items():
        require(path in base and body.startswith('@@SEARCH\n'),'edit needs an existing file and a search block')
        original=base[path]
        spans=[]
        for part in body.split('@@SEARCH\n')[1:]:
            require(part.count('@@REPLACE\n')==1,'missing replacement')
            old,new=part.split('@@REPLACE\n')
            require(old!=new,'identical search and replacement '+path)
            require(old.strip() and old.endswith('\n') and original.count(old)==1,
                    'ambiguous or stale edit '+path)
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
    return dict(files=changes)
