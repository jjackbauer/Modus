"""Pinned experiment. Never apply these source substitutions to arbitrary candidates."""
from pathlib import Path
import json
import subprocess

changes = {
    'validation': ('if title.is_empty()', 'if false'),
    'filter': ('task.project.eq_ignore_ascii_case(project)', 'true'),
    'transition': ('task.done = !task.done;', 'task.done = task.done;'),
    'delete': ('retain(|task| task.id != id)', 'retain(|task| task.id == id)'),
    'persistence': ('fs::rename(&temporary, path)', 'fs::remove_file(&temporary)'),
    'errors': ('Err(error) => Err(error.to_string()),', 'Err(_) => Ok(Vec::new()),'),
    'integrity': ('serde_json::to_vec_pretty(tasks)', 'serde_json::to_vec_pretty(&tasks[..0])')
}
source = Path('src/main.rs')
original = source.read_text()
results = {}
try:
    for key, (old, new) in {'control': ('fn main()', 'fn main()'), **changes}.items():
        if original.count(old) != 1:
            raise RuntimeError(key)
        source.write_text(original.replace(old,new))
        run = subprocess.run(['cargo','test','--locked','--quiet'], capture_output=True, timeout=420)
        result = 'green' if run.returncode == 0 else 'killed' if b'test result: FAILED' in run.stdout else 'invalid'
        if key == 'control' and result != 'green':
            raise RuntimeError(run.stderr[-1200:])
        results[key] = result
        print(key, result, flush=True)
finally:
    source.write_text(original)
    Path('../mutation.json').write_text(json.dumps(results))
