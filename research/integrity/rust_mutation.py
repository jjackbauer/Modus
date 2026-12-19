"""Bounded Rust rollback-mutation adapter. Only for an isolated disposable build job."""
from pathlib import Path
import json
import re
import subprocess
import sys


def nodes(node):
    yield node
    for child in node.named_children:
        yield from nodes(child)


def rollback_sites(raw):
    from tree_sitter import Language, Parser
    import tree_sitter_rust
    tree=Parser(Language(tree_sitter_rust.language())).parse(raw)
    if tree.root_node.has_error:
        raise ValueError('unsupported syntax')
    for item in nodes(tree.root_node):
        if item.type!='if_expression':
            continue
        condition=item.child_by_field_name('condition')
        block=item.child_by_field_name('consequence')
        if not re.search(rb'\blet\s+Err\s*\(|\.is_err\s*\(',condition.text):
            continue
        for stmt in block.named_children:
            if stmt.type!='expression_statement' or not stmt.named_children:
                continue
            assignment=stmt.named_children[0]
            if assignment.type!='assignment_expression':
                continue
            lhs=assignment.child_by_field_name('left')
            rhs=assignment.child_by_field_name('right')
            if lhs.type not in ('identifier','unary_expression') or rhs.type!='identifier':
                continue
            # Look for a local snapshot of this binding in the enclosing function.
            parent=item.parent
            while parent and parent.type!='function_item':
                parent=parent.parent
            if parent is None:
                continue
            preceding=raw[parent.start_byte:item.start_byte]
            pattern=rb'\blet\s+'+re.escape(rhs.text)+rb'\s*=\s*'+re.escape(lhs.text.lstrip(b'*'))+rb'\s*\.clone\s*\('
            if re.search(pattern,preceding):
                yield stmt.start_byte,stmt.end_byte,stmt.start_point.row+1


def tests(root):
    result=subprocess.run(['cargo','test','--offline','--locked','--release','--bins','--jobs','1'],
                          cwd=root,capture_output=True,timeout=420)
    matches=re.findall(rb'^test ([^\s]+) \.\.\. (ok|FAILED)\r?$',result.stdout,re.M)
    return result.returncode,{name for name,status in matches if status==b'ok'},{name for name,status in matches if status==b'FAILED'}


def evaluate(root):
    code,green,errors=tests(root)
    if code or errors or not green:
        raise ValueError('missing green control')
    results=[]
    for path in sorted((root/'src').rglob('*.rs')):
        if path.is_symlink() or not path.resolve().is_relative_to(root.resolve()) or path.stat().st_size>500000:
            raise ValueError('unsupported source')
        raw=path.read_bytes()
        for start,end,line in rollback_sites(raw):
            if len(results)>=4:
                raise ValueError('rollback mutation budget exceeded')
            try:
                path.write_bytes(raw[:start]+b'{}'+raw[end:])
                code,passed,failed=tests(root)
                verdict=('killed' if code and failed & green else
                         'survived' if not code and green<=passed else 'invalid')
                results.append(dict(file=str(path.relative_to(root)),line=line,result=verdict,
                                    witnesses=sorted(x.decode() for x in failed & green)))
            finally:
                path.write_bytes(raw)
    return dict(operator='remove-error-branch-snapshot-restore',green=len(green),sites=results,
                outcome='unmapped' if not results else 'killed' if all(r['result']=='killed' for r in results) else 'blocked')


if __name__=='__main__':
    report=evaluate(Path(sys.argv[1]).resolve())
    Path(sys.argv[2]).write_text(json.dumps(report,indent=2))
    print(json.dumps(report))
    if report['outcome']=='blocked':
        sys.exit(1)
