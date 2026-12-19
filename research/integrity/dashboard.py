"""Generate an offline dashboard from an anchored baseline and separate pilot receipts."""
import json
from pathlib import Path
import sys
from ledger import verify

root=Path(__file__).parent
rows=[json.loads(l) for l in (root/'frozen.jsonl').read_text().splitlines()]
verify(rows,'c2885a7baeb24541c5b06c858c9e209d81800603b553bce60ed66ff071d9a78c')
pilots=[json.loads(Path(p).read_bytes()) for p in sys.argv[2:]]
receipts=[json.loads(line) for line in (root/'pilots/receipts.jsonl').read_text().splitlines()]
verify(receipts,'1fc0a64cfe7c69bac50e2b7fb0595b1320b997aff92c71aaba3bed7d473bfef8')
by_run={r['data']['run']:r['data'] for r in receipts}
if len({p['run'] for p in pilots})!=len(pilots) or any(by_run.get(p['run'])!=p for p in pilots):
    raise ValueError('pilot differs from frozen study')
pilots.sort(key=lambda p:int(p['run']))
for pilot in pilots:
    pilot['condition']=pilot.get('condition','Frozen' if pilot['run']=='50432846458' else 'Intervention')
payload=dict(history=rows,pilots=pilots,
             evidence={p.stem:json.loads(p.read_bytes()) for p in (root/'results').glob('*.json')})
page="""<!doctype html><html lang=en><meta charset=utf-8><meta name=viewport content="width=device-width, initial-scale=1">
<title>Modus · Production integrity</title>
<style>
*{box-sizing:border-box}body{margin:0 auto;padding:4vw;max-width:1260px;background:#f6f6f0;color:#142f35;font:15px/1.55 system-ui}h1{font:normal clamp(34px,5vw,65px)/1.1 Georgia;margin:20px 0}h2{font-size:20px;margin:32px 0 8px}header,nav,.grid{display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:10px}header{font-weight:bold;letter-spacing:2px;border-bottom:1px solid #c3d1cd;padding-bottom:18px}button,select{padding:10px 14px;border-radius:6px;background:white;border:1px solid #bccac6;color:inherit;cursor:pointer}button{background:#15383b;color:white}p{max-width:85ch;color:#445c60}article{padding:18px;background:white;flex:1;min-width:155px;border-top:3px solid #1e8279}strong{display:block;font-size:27px}nav{justify-content:flex-start;margin:25px 0}section{overflow:auto}table{width:100%;border-collapse:collapse;font-variant-numeric:tabular-nums;white-space:nowrap}th,td{text-align:right;padding:9px;border-bottom:1px solid #d5dcd6}th:first-child,td:first-child{text-align:left}th{font-size:12px;text-transform:uppercase}a{color:#126861}#bars{height:175px;display:flex;gap:5px;align-items:end;border-bottom:1px solid grey;padding-top:16px}#bars button{flex:1;min-width:3px;border:0;border-radius:3px 3px 0 0;padding:0;background:#bd583b}#bars button.ok{background:#168172}#bars button:hover{outline:2px solid black}#detail{padding:14px;background:#e4eeea}small{color:#486461}summary{cursor:pointer}code{overflow-wrap:anywhere}footer{margin-top:40px}
</style>
<header>MODUS / RESEARCH 01 <button id=download>Export evidence · JSON</button></header>
<h1>What did delivery cost?</h1>
<p>Historical approvals are workflow decisions. The archived Daymark failed independent storage checks. The corrected controls are supervised experiments and are excluded from production yields. Select Prospective pilots to inspect new runs. Counts and costs cover the selected rows. Use All outcomes to include failed attempts in cost per approval.</p>
<nav><select id=group aria-label=Cohort><option value=history>Historical trajectory</option><option value=pilots>Prospective pilots</option></select><select id=filter aria-label=Outcome><option value=all>All outcomes</option><option value=passed>Approved</option><option value=failed>Failed</option></select><select id=metric aria-label=Metric><option value=measuredEstimate>Estimated USD</option><option value=seconds>Seconds</option><option value=implementationAttempts>Implementation sessions</option><option value=inputTokens>Input tokens</option></select></nav>
<div class=grid id=cards></div><p id=statistics></p>
<details open><summary>Production and recovery</summary><section id=efficiency></section></details>
<h2>Attempts in chronological order</h2><small>Teal indicates workflow approval. Rust indicates other outcomes. Select a bar to inspect the session evidence.</small>
<div id=bars></div><p id=detail></p><section id=sessions></section>
<h2>Inference by role</h2><section id=roles></section>
<h2>Execution ledger</h2><section id=runs></section>
<h2>Independent checks · native products</h2><section id=faults></section>
<p>The single producer stopped before delivery QA inference. Its diagnostic Linux rebuild passed all seven probes. The Windows replacement function lost committed data under a missing temporary file. No autonomous pilot met independent acceptance. The single producer reused an approved design costing $0.000809364. Its marginal estimate excludes that upstream cost.</p>
<p>Production mutation kills rose from 6/7 to 7/7 on the manually corrected control. The deterministic visual checker went from 6/20 false approvals to 0/20 on the same perturbed frames. No original frame was rejected (18 tested). A second product reproduced all 12 initial misses across four capture sets. The revised checker caught all 40 perturbations and passed all 36 unmodified frames. These are in-sample checks.</p>
<footer><small>Historical duration comes from the audit. Inference estimates use $0.003 cached, $0.15 uncached and $0.60 output per million tokens for deepseek-flash. No invoice, CI tariff or human time is assumed. Missing observations are shown as —. First-pass candidates have one implementation session, no recorded session failure, design rejection or outer retry. Internal failed checks are listed separately. No causal comparison is implied.</small></footer>
<script id=raw type=application/json>DATAHERE</script><script>
const $=id=>document.getElementById(id), raw=JSON.parse($('raw').textContent), sum=(a,k)=>a.reduce((v,r)=>v+(r[k]??0),0), fmt=x=>x==null?'—':Number(x).toLocaleString('en-US',{maximumFractionDigits:5}), pct=(a,b)=>b?(100*a/b).toFixed(2)+'%':'—';
function table(id,headers,rows){let t=document.createElement('table');for(let [i,r] of [headers,...rows].entries()){let tr=t.insertRow();for(let v of r){let c=document.createElement(i?'td':'th');if(v instanceof Node)c.append(v);else c.textContent=v??'—';tr.append(c)}}$(id).replaceChildren(t)}
function inspect(r){$('detail').textContent=r?'Run '+r.run+' · '+r.factory.slice(0,8)+' · '+(r.condition||r.stage)+' · Independent assessment '+(r.independent===false?'rejected':r.independent===true?'accepted':'unmeasured')+(r.inclusiveEstimate!=null?' · Including prior design $'+fmt(r.inclusiveEstimate):''):'No matching runs';table('sessions',['Role','Record','Outcome','Steps','Requests','Tools','Input','Check exits','USD'],(r?.sessions||[]).map(s=>[s.role.slice(8),s.kind,s.outcome,s.steps,s.requests,s.invocations??s.tools,fmt(s.input),s.checks.join(' / '),fmt(s.estimate)]))}
function draw(){
let items=$('group').value=='history'?raw.history.map(({data:r})=>r.run==='50426756911'?{...r,independent:raw.evidence.faults.passed}:r):raw.pilots, rows=items.filter(r=>$('filter').value=='all'||r.outcome==$('filter').value), sessions=rows.flatMap(r=>r.sessions), ok=rows.filter(r=>r.outcome=='passed'), verified=rows.filter(r=>r.independent===true), total=sum(rows,'measuredEstimate'), times=rows.map(r=>r.seconds).filter(t=>t!=null).sort((a,b)=>a-b), q=p=>fmt(times[Math.ceil(p*times.length)-1]);
$('cards').replaceChildren();for(let [k,v] of [['Workflow approval',ok.length+' / '+rows.length],['Estimated USD',rows.length?fmt(total):'—'],['USD / approval',ok.length?fmt(total/ok.length):'—'],['USD / verified',verified.length?fmt(total/verified.length):'—'],['Cache hit',pct(sum(sessions,'hit'),sum(sessions,'input'))]]){let a=document.createElement('article'),b=document.createElement('strong');b.textContent=v;a.append(k,b);$('cards').append(a)}
$('statistics').textContent='Median / P90 / P95 seconds · '+[q(.5),q(.9),q(.95)].join(' / ')+' · Failed workflow USD '+fmt(sum(rows.filter(r=>r.outcome=='failed'),'measuredEstimate'))+' · First-pass candidates '+ok.filter(r=>r.implementationAttempts===1&&!r.designRejections&&!r.retries&&!r.failedImplementations).length+' · '+sessions.length+' records / '+sum(rows,'uniqueSessionIds')+' sessions · Unpriced sessions '+sum(rows,'unpriced');
let attempts=rows.map(r=>r.sessions.filter(s=>s.kind==='session'&&s.role==='factory.implementations-analyst')),repeated=attempts.flatMap(a=>a.slice(1)),recovered=rows.filter(r=>r.failedImplementations>0),active=rows.filter(r=>r.implementationAttempts>0),assessed=ok.filter(r=>typeof r.independent==='boolean');
table('efficiency',['Measure','Observation'],[
['First implementation sessions / subsequent sessions',active.length+' / '+repeated.length],
['Failed implementations / all implementation sessions',sum(rows,'failedImplementations')+' / '+attempts.flat().length],
['Estimated inference after first implementation (USD)',fmt(sum(repeated,'estimate'))],
['Workflow approvals after an implementation failure',recovered.filter(r=>r.outcome==='passed').length+' / '+recovered.length],
['Approvals with no observed failing numeric check',ok.filter(r=>!r.sessions.some(s=>s.checks.some(n=>n!==0))).length+' / '+ok.length],
['Observed independent rejections / evaluated approvals',assessed.filter(r=>r.independent===false).length+' / '+assessed.length],
['Mean time for approved runs (s)',ok.length?fmt(sum(ok,'seconds')/ok.length):'—'],
['Recorded CI job time / inter-job gaps (s)',rows.length&&rows.every(r=>r.ciSeconds!=null)?fmt(sum(rows,'ciSeconds'))+' / '+fmt(sum(rows,'interJobGapSeconds')):'—'],
['Measured tool time (s)',sessions.length&&sessions.every(s=>s.toolMs!=null)?fmt(sum(sessions,'toolMs')/1000):'—'],
['Human time · development · provider invoice','Unmeasured']]);
let m=$('metric').value,max=Math.max(...rows.map(r=>r[m]),.00001);$('bars').replaceChildren();
for(let r of rows){let b=document.createElement('button');b.style.height=Math.max(2,100*r[m]/max)+'%';b.className=r.outcome==='passed'?'ok':'';b.title=r.run+' · '+fmt(r[m]);b.setAttribute('aria-label',b.title);b.onclick=()=>inspect(r);$('bars').append(b)}inspect(rows.at(-1));
table('roles',['Role','Sessions','Failed sessions','Input','Output','USD'],[...new Set(sessions.map(s=>s.role))].map(k=>{let a=sessions.filter(s=>s.role===k&&s.kind==='session');return [k.slice(8),a.length,a.filter(s=>s.outcome==='Failed').length,fmt(sum(a,'input')),fmt(sum(a,'output')),fmt(sum(a,'estimate'))]}));
table('runs',['Run','Condition','Factory','Status','Impl.','Failed impl.','Retries','Design veto rounds','Seconds','USD'],rows.map(r=>{let a=document.createElement('a');a.href='https://github.com/jjackbauer/Modus/actions/runs/'+r.run;a.textContent=r.run;return [a,r.condition||'History',r.factory.slice(0,8),r.outcome,r.implementationAttempts,r.failedImplementations,r.retries,r.designRejections,r.seconds,fmt(r.measuredEstimate)]}))}
const sources=[['Archived Linux',raw.evidence.faults],['Archived Windows',raw.evidence.windows],...raw.pilots.filter(r=>r.nativeFaults).map(r=>[r.condition+' Linux',r.nativeFaults]),['Single rebuild Linux',raw.evidence['single-rebuilt']],['Archived repair Linux',raw.evidence.corrected],...['linux','windows'].map(os=>['Supervised '+os,raw.evidence['manual-'+os]?.faults])];
table('faults',['Scenario',...sources.map(a=>a[0])],Object.keys(raw.evidence.faults.checks).map(k=>[k,...sources.map(([,r])=>r?.checks?.[k]?.passed==null?'—':r.checks[k].passed?'Pass':'Fail')]));
document.querySelectorAll('select').forEach(s=>s.onchange=draw);$('download').onclick=()=>{let a=document.createElement('a');a.href=URL.createObjectURL(new Blob([JSON.stringify(raw)],{type:'application/json'}));a.download='modus-evidence.json';a.click();setTimeout(()=>URL.revokeObjectURL(a.href),5000)};draw()
</script></html>"""
Path(sys.argv[1]).write_text(page.replace('DATAHERE',json.dumps(payload,separators=(',',':')).replace('<',r'\u003c')))
