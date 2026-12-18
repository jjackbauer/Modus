"""Compile the trusted presentation layer before starting any paid model session."""
from pathlib import Path
from tempfile import TemporaryDirectory
import subprocess
import re

root=Path(__file__).resolve().parents[2]
template=(root/"WIP/Wip.Factory.Host/Factory/board.rs.in").read_text(encoding="utf-8")
tokens=dict(DESIGN="fixture", tint="EAF0FF", radius="14", guidance="Create a task", surface="FFFFFF", text="19223C", accent="364FBB",
            onAccent="FFFFFF", focus="364FBB", error="AD223C", meta="13",body="16",
            title="32",small="8",medium="16",large="24")
source=re.sub(r"__([a-zA-Z]+)__",lambda match:tokens[match[1]],template)
with TemporaryDirectory() as tmp:
    p=Path(tmp)
    (p/"src").mkdir()
    (p/"src/lib.rs").write_text(source,encoding="utf-8")
    (p/"Cargo.toml").write_text(
        '[package]\nname="native-view-check"\nversion="0.0.0"\nedition="2021"\n'
        '[dependencies]\nfltk={version="=1.5.24",features=["fltk-bundled"]}\n',encoding="utf-8")
    subprocess.run(["cargo","check","--quiet"],cwd=p,check=True,timeout=300)
