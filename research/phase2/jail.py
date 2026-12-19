"""Single-use helper in a fresh private mount and network namespace."""
import os, sys, subprocess, ctypes
from pathlib import Path

uid,root,home,binary,boundary=sys.argv[1:]
root=Path(root)
def bind(src,to,ro=True):
    p=root/to
    p.parent.mkdir(parents=True,exist_ok=True)
    if Path(src).is_dir(): p.mkdir(exist_ok=True)
    else: p.touch()
    subprocess.run(['mount','--bind',src,p],check=True)
    if ro: subprocess.run(['mount','-o','remount,bind,ro,nosuid,nodev' if not to.startswith('dev/') else 'remount,bind,ro,nosuid',p],check=True)
for name in ['usr','etc/fonts','etc/ld.so.cache','var/cache/fontconfig','tmp/.X11-unix','dev/null','dev/urandom','dev/random']:
    bind('/'+name,name)
for name in ['lib','lib64','bin']:
    (root/name).symlink_to('usr/'+name)
bind(os.environ['XAUTHORITY'],'cookie')
bind(binary,'program')
bind(home,'profile',False)
extra={}
if boundary:
    bind(Path(__file__).with_name('faults.so'),'boundary.so')
    extra=dict(LD_PRELOAD='/boundary.so',STORAGE_BOUNDARY=boundary)
os.chroot(root)
os.chdir('/profile')
os.setgroups([])
os.setgid(int(uid))
os.setuid(int(uid))
if ctypes.CDLL(None).prctl(38,1,0,0,0)!=0: raise RuntimeError('no_new_privs')
os.execve('/program',['/program'],dict(DISPLAY=os.environ['DISPLAY'],HOME='/profile',XDG_DATA_HOME='/profile',
                                   XAUTHORITY='/cookie',LANG='C.UTF-8',**extra))
