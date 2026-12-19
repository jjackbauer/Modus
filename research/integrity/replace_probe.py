"""Disposable diagnostic. Extract the archived Windows fallback and exercise both failing renames."""
from pathlib import Path
import sys, subprocess
from rust_mutation import destructive_replacements

src=Path(sys.argv[1]).read_bytes().replace(b'\r\n',b'\n')
assert list(destructive_replacements(src))==[87]
body=src.split(b'#[cfg(target_os = "windows")]\n',1)[1].split(b'\nfn sync_directory',1)[0]
assert body.startswith(b'fn replace_file(')
p=Path('probe.rs')
p.write_bytes(b'use std::{fs,io,path::Path};\n'+body+b'''
fn main(){
    let from=Path::new("absent.new");
    let to=Path::new("previous.json");
    assert!(!from.exists() && !to.exists());
    fs::write(to,b"committed").unwrap();
    assert!(replace_file(from,to).is_err());
    assert!(!to.exists(), "old fallback no longer reproduces data loss");
    fs::write(to,b"committed").unwrap();
    assert!(fs::rename(from,to).is_err());
    assert_eq!(fs::read(to).unwrap(),b"committed");
    println!("Reproduced destination loss. Direct rename preserved prior bytes.");
}''')
subprocess.run(['rustc','probe.rs','-o','probe.exe'],check=True)
subprocess.run([str(Path('probe.exe').resolve())],check=True)
assert not list(destructive_replacements(b'fn save(){ if fs::rename(tmp, dest).is_err(){ fs::remove_file(tmp); } }'))
assert not list(destructive_replacements(b'fn a(){ fs::remove_file(to); } fn b(){ fs::rename(from,to); }'))
assert not list(destructive_replacements(b'fn save(){ /* fs::remove_file(to); */ fs::rename(from,to); }'))
