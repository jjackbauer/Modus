"""Trusted Daymark screen and pointer oracle. Product data cannot select actions or code."""
import hashlib
import io
import subprocess
import json
import secrets
import time
from PIL import Image, ImageGrab, ImageOps


def require(value, reason):
    if not value:
        raise RuntimeError("design-mismatch:" + reason)


def digest(data):
    return "sha256:" + hashlib.sha256(data).hexdigest()


def rgb(hex_color):
    return tuple(bytes.fromhex(hex_color[1:]))


def count(im, box, color):
    patch = im.crop(box)
    return sum(n for n, c in patch.getcolors(patch.width * patch.height)
               if max(abs(a-b) for a, b in zip(c, color)) <= 3)


def client(im):
    # Window decorations are part of the retained original on Windows.
    w, h = im.size
    require(920 <= w <= 980 and 640 <= h <= 720, "client-size")
    x = (w-920)//2
    y = h-640-x
    require(y >= 0, "window-insets")
    return im.crop((x,y,x+920,y+640)).convert("RGB"), (x,y)


def check_completed_label(panel):
    # The regular face fits even when the selected face loses the last two letters.
    # Check this label alone: the column header and counts cannot satisfy the read.
    patch = ImageOps.invert(panel.crop((46,264,148,292)).convert("L"))
    for scale in (3,2):
        buf = io.BytesIO()
        patch.resize((102*scale,28*scale)).point(lambda x: 0 if x<100 else 255).save(buf,"PNG")
        read = subprocess.check_output(["tesseract","stdin","stdout","--psm","7"],input=buf.getvalue(),timeout=8)
        if read.strip().lower()==b"completed":
            return
    require(False,"completed-label-clipped")


def check_mark(panel, surface):
    # Both arms must meet below their ends. A white stripe or solid square is not a tick.
    for x,y in ((255,251),(259,255),(268,246)):
        require(count(panel,(x-1,y-1,x+2,y+2),surface)>=5,"check-mark")
    require(count(panel,(254,244,270,259),surface)>12,"check-mark")


def check(im, colors, state, priority="high"):
    panel, offset = client(im)
    accent, fg, surface, error = [rgb(colors[k]) for k in ("accent","text","surface","error")]
    def assess(name, rect, color, minimum):
        found = count(panel, rect, color)
        require(found >= minimum, f"{name}-{found}-below-{minimum}")
    def typography(name, box, minimum, contrast=120):
        patch = panel.crop(box).convert("L")
        pixels = patch.histogram()
        require(sum(pixels[:contrast]) >= minimum, name+"-missing")
    assess("navigation-rail", (0,0,196,640), fg, 83000)
    assess("brand", (24,30,58,64), accent, 680)
    assess("canvas", (196,0,224,640), (243,245,251), 17000)
    if state in ("editor","invalid"):
        assess("editor-surface", (228,126,888,588), surface, 222000)
        assess("save-button", (718,528,856,570), accent, 3900)
        for name,x,y,w in (("title",260,176,596),("project",260,270,596),("date",260,364,286),("priority",570,364,286)):
            typography(name+"-label",(x,y-30,x+w,y-4),40)
            assess(name+"-field",(x+10,y+5,x+w-10,y+37),surface,(w-20)*25)
        if state == "editor":
            require(count(panel,(260,146,414,171),error)==0 and
                    count(panel,(260,450,856,492),error)==0,"validation-before-submit")
        if state == "invalid":
            assess("inline-error", (260,450,856,492),error,100)
            assess("required-by-title",(320,147,412,169),error,35)
        return offset
    assess("active-navigation", (12,152,184,300), accent, 5200)
    assess("primary-action", (748,32,888,74),accent,4000)
    assess("card", (228,166,888,556),surface,32000)
    typography("heading",(228,24,520,67),200)
    typography("filter-label",(228,112,302,136),55)
    typography("apply",(790,106,882,141),50)
    if state in ("empty", "checked", "unchecked"):
        # In the pointer trial the filter is visible and unfocused. Contract
        # frames may legitimately use a different outline while typing.
        assess("filter-outline", (308,102,776,146), (185,197,218), 600)
    if state == "empty":
        assess("empty-illustration",(478,220,640,365),accent,860)
        typography("empty-heading",(300,378,810,414),180)
        typography("empty-hint",(260,418,858,448),90,155)
    elif state in ("row","checked","unchecked"):
        for name,x,w in (("title",286,166),("project",464,126),("date",604,136),("priority",760,96)):
            typography(name+"-column-header",(x,181,x+w,205),30,150)
            typography(name+"-value",(x,231,x+w,271),28,140)
        if state in ("checked","unchecked"):
            # Pointer fixture uses a multiword title and a short project.
            # Require ink beyond the prefix and a clear inter-column gutter.
            typography("title-tail",(322,231,445,269),55,150)
            gap=panel.crop((450,232,462,267)).convert("L")
            require(sum(gap.histogram()[:140])<45, "column-overlap")
        square=(251,240,273,262)
        tick=count(panel,square,accent)
        border=count(panel,square,(121,137,166))
        require(tick>250 or border>85,"missing-checkbox")
        if state=="checked":
            require(tick>250,"checked-fill")
            check_mark(panel,surface)
        if state=="unchecked":
            require(tick<20 and border>85,"checkbox-clear")
        if state!="row":
            chip=(253,232,229) if priority=="high" else (221,245,238)
            assess("priority-chip",(760,234,856,268),chip,1760)
    return offset


def review(approved, binary, evidence, scenarios, app, focused, keys):
    design = json.loads(approved["Design"])
    require(approved["Digest"] == digest(approved["Design"].encode()), "design-digest")
    colors = design["designSystem"]["colors"]
    priority = approved["priority"]
    require(priority in ("low","high"),"qa-plan")
    captures = {}
    for scenario in scenarios:
        for index,step in enumerate(scenario["steps"]):
            f = evidence / (scenario["id"]+"-"+str(index)+".png")
            if not f.exists():
                continue
            with Image.open(f) as image:
                state = "invalid" if step.casefold()=="see:required" else "list"
                check(image,colors,state)
            captures[f.name] = digest(f.read_bytes())
    require(len(captures)>=len(scenarios),"incomplete-capture-set")

    def shot(name, state):
        time.sleep(.35)
        box=focused(app)
        frame=ImageGrab.grab(bbox=box)
        require(focused(app)==box,"unstable-window")
        path=evidence/("qa-"+name+".png")
        # Persist and share only the application client. Never transmit the desktop
        # behind transparent native window borders or the runner's title bar.
        panel,_=client(frame)
        panel.save(path)
        if name in ("completed-view","reopened-empty"):
            check_completed_label(panel)
        captures[path.name]=digest(path.read_bytes())
        x,y=check(frame,colors,state,priority)
        return box[0]+x,box[1]+y

    origin=shot("empty","empty")
    def click(x,y):
        bounds=focused(app)
        px,py=origin[0]+x,origin[1]+y
        require(bounds[0]<=px<bounds[2] and bounds[1]<=py<bounds[3],"outside-window")
        keys.click(px,py)
        keys.moveTo(origin[0]+206,origin[1]+590)
        time.sleep(.21)
    click(818,53)
    shot("editor","editor")
    click(787,549)
    shot("required","invalid")
    # The conversation contains neither this text nor a list of candidate answers.
    title = "Canvas "+str(1000+secrets.randbelow(9000))
    for x,y,value in [(310,196,title),(310,291,"Studio"),(300,384,"2035-08-19"),(610,384,priority)]:
        click(x,y)
        keys.hotkey("ctrl","a")
        keys.write(value,interval=.04)
        if y==196:
            time.sleep(.2)
            bounds=focused(app)
            panel,_=client(ImageGrab.grab(bbox=bounds))
            require(focused(app)==bounds,"unstable-window")
            for box in ((320,147,412,169),(260,450,856,492)):
                require(count(panel,box,rgb(colors["error"]))==0,"stale-title-feedback")
    click(786,546)
    shot("created","unchecked")
    click(260,252)
    shot("completed","checked")
    click(90,226)
    shot("active-empty","empty")
    click(95,278)
    shot("completed-view","checked")
    click(261,252)
    shot("reopened-empty","empty")
    click(85,225)
    shot("reopened","unchecked")
    return dict(passed=True,design=approved["Digest"],head=approved["Head"],contract=approved["Contract"],
                phase=approved["phase"],binary=binary,priority=priority,pointer=True,
                witness=digest(title.casefold().encode()),
                checks=["palette","geometry","empty","labels","validation","row-columns","priority-chip",
                        "checkbox-create-complete-reopen","filtered-visibility","full-selected-label","title-validation-recovery"],captures=captures)
