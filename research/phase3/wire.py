"""Avoid JSON string escaping in multiline artifacts. Decode only explicitly framed records."""
from web import require

def decode(role,content,*,exact_edits=False):
    if role=='designer':
        lines=content.strip().splitlines()
        design={'system':[], 'accessibility':[], 'screens':[]}
        for line in lines:
            if not line.strip(): continue
            kind,_,value=line.partition('|')
            if kind in ('system','accessibility') and value.strip():
                design[kind].append(value.strip())
            elif kind=='screen':
                parts=[p.strip() for p in value.split('|')]
                require(len(parts)==6 and all(parts),'screen fields')
                design['screens'].append(dict(zip(('id','route','viewport','layout','states','controls'),parts)))
            else: raise ValueError('unframed design')
        require(all(design.values()),'incomplete design')
        return design
    require(role in ('implementation','test-engineering'),'format')
    result={}
    current=None
    parts=[]
    for line in content.splitlines(keepends=True):
        if current is None:
            if not line.strip(): continue
            require(line.startswith('@@FILE '),'unframed file')
            current=line[7:].strip()
            require(current and current not in result,'duplicate file')
        elif line.strip()=='@@END':
            result[current]=''.join(parts)
            current=None
            parts=[]
        else: parts.append(line)
    require(current is None and result,'incomplete file')
    if exact_edits:
        require(role=='implementation','edit role')
        for body in result.values():
            markers=[line for line in body.splitlines(keepends=True) if line.startswith('@@')]
            if body.startswith('@@CREATE\n'):
                require(markers==['@@CREATE\n'] and body.removeprefix('@@CREATE\n').strip(),'invalid creation')
                continue
            if '@@UNTIL\n' in markers:
                require(markers==['@@SEARCH\n','@@UNTIL\n','@@REPLACE\n'] and
                        body.startswith('@@SEARCH\n') and body.endswith('@@REPLACE\n'),
                        'range deletion must be the only edit in its file')
                continue
            require(body.startswith('@@SEARCH\n') and
                    markers==['@@SEARCH\n','@@REPLACE\n']*(len(markers)//2),
                    'expected alternating search and replacement markers')
            # Reject the entire record while the broker can still request
            # one correction. Never drop blocks or consult the baseline here.
            for block in body.split('@@SEARCH\n')[1:]:
                old,sep,new=block.partition('@@REPLACE\n')
                require(sep and old!=new,'expected a non-identical replacement')
    return {'files':result}
