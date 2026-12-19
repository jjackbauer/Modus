"""Rust single-binary profile. Dependency files show compilation, never runtime coverage."""
from pathlib import Path
import shlex


def production_root(repo, metadata, binary):
    targets=[t for package in metadata['packages'] for t in package['targets']]
    roots=[t for t in targets if 'bin' in t['kind']]
    entry=repo/'src/main.rs'
    if (len(roots)!=1 or roots[0]['name']!=binary.name or roots[0]['test'] is not True
            or Path(roots[0]['src_path']).resolve()!=entry.resolve()
            or any('lib' in kind for t in targets for kind in t['kind'])
            or (repo/'src/lib.rs').exists()):
        raise ValueError('single production root required by this profile')
    info=binary.with_suffix('.d')
    if info.is_symlink() or info.stat().st_size>2_000_000:
        raise ValueError('invalid compiler dependency file')
    target,_,sources=info.read_text().splitlines()[0].partition(': ')
    if (repo/shlex.split(target)[0]).resolve()!=binary.resolve():
        raise ValueError('dependency file for different executable')
    used={(repo/item).resolve() for item in shlex.split(sources)}
    declared=set()
    for path in (repo/'src').rglob('*.rs'):
        if path.is_symlink() or not path.resolve().is_relative_to(repo.resolve()):
            raise ValueError('external source')
        declared.add(path.resolve())
    if entry.resolve() not in used or not declared<=used:
        raise ValueError('unconnected Rust source, move test-only files to tests/')
    return sorted(str(p.relative_to(repo.resolve())) for p in declared)
