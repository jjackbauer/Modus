"""Research-only counterfactual, applied outside production to the frozen Git bundle."""
from pathlib import Path
import subprocess

if subprocess.check_output(['git','rev-parse','HEAD']).strip()!=b'f3b95467a597d7a292ee358dd2de600c2ce56c66':
    raise RuntimeError("unexpected control tree")
p=Path('src/main.rs')
s=p.read_text().replace('#[derive(Debug)]\nstruct App', '#[derive(Debug, Clone)]\nstruct App')
s=s.replace('    let mut state = App::new(tasks);','    let writable = startup_error.is_empty();\n    let mut state = App::new(tasks);')
s=s[:s.index('            let (effect, changed) = state.apply(action);')]+'''            let effect = if writable {
                transact(&mut state, action, |rows| save(path.as_deref().unwrap(), rows))
            } else {
                state.notice("Load error".to_string())
            };
            render(&mut board, effect);
        }
    }
}

fn transact(state: &mut App, action: Action, persist: impl FnOnce(&[Task]) -> Result<(),String>) -> Effect {
    let mut proposed = state.clone();
    let (effect, changed) = proposed.apply(action);
    if changed && persist(&proposed.tasks).is_err() {
        state.editing = None;
        state.selected = state.saved_selection.take().or(state.selected);
        return state.notice("Save error".into());
    }
    *state = proposed;
    effect
}

#[test]
fn invalid_or_unreadable_data_never_becomes_an_empty_store() {
    let f = std::env::temp_dir().join(format!("reject-{}", std::process::id()));
    std::fs::create_dir(&f).unwrap();
    assert!(load(&f).is_err());
    std::fs::remove_dir(&f).unwrap();
    for invalid in ["!", "[", "{}", "{\\"version\\":999}"] {
        std::fs::write(&f, invalid).unwrap();
        assert!(load(&f).is_err());
        assert_eq!(std::fs::read_to_string(&f).unwrap(), invalid);
    }
    std::fs::remove_file(&f).unwrap();
}

#[test]
fn rollback_preserves_selection_and_durable_state() {
    let task = Task{id:42,title:"old".into(),project:"p".into(),date:"2031-04-22".into(),priority:"high".into(),done:false};
    for action in [Action::Toggle(0), Action::Delete] {
        let mut app = App::new(vec![task.clone()]);
        let result = transact(&mut app, action, |_| Err("serialization or persistence failed".into()));
        assert!(matches!(result,Effect::List{message,..} if message=="Save error"));
        assert_eq!(app.tasks,vec![task.clone()]);
        assert_eq!(app.selected,Some(42));
    }
}
'''
p.write_text(s)
board=Path('src/daymark.rs')
board.write_text(board.read_text().replace('"Saved locally"','"Local storage"'))
# Remove the disconnected library target from this control build only. Retain its source.
Path('src/lib.rs').rename('archived-library.rs.txt')
