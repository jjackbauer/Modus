const {chromium}=require('playwright'), crypto=require('crypto');
(async()=>{
 const [mode,port,expected]=process.argv.slice(2),url='http://127.0.0.1:'+port;
 const get=async path=>{const r=await fetch(url+path,{signal:AbortSignal.timeout(2500)}); if(!r.ok)throw Error('http');return r};
 const count=async()=>Number(await (await get('/count')).text());
 const deadline=Date.now()+15000;
 while(true){
  try{if(await (await get('/ready')).text()==='ready')break}catch{}
  if(Date.now()>deadline)throw Error('readiness');
  await new Promise(r=>setTimeout(r,100));
 }
 const start=await count();
 if(mode==='read'){console.log(JSON.stringify({start}));return}
 const browser=await chromium.launch(mode==='missing'?{executablePath:'/absent/chromium'}:{});
 try{
  const ctx=await browser.newContext({viewport:{width:800,height:640},recordVideo:{dir:'/tmp/video'}});
  const page=await ctx.newPage();
  const wasmRequest=page.waitForResponse(url+'/client.wasm');
  await page.goto(url);
  const wasm=crypto.createHash('sha256').update(await (await wasmRequest).body()).digest('hex');
  await page.waitForFunction(value=>!document.querySelector('button').disabled && document.querySelector('output').value===String(value),start,{timeout:5000});
  await page.getByRole('button',{name:'Record'}).click({timeout:5000});
  await page.waitForFunction(value=>document.querySelector('output').value===String(value),start+Number(expected),{timeout:5000});
  const value=Number(await page.locator('output').textContent());
  const screenshot=await page.screenshot();
  await ctx.close();
  const video=require('fs').readFileSync(await page.video().path());
  console.log(JSON.stringify({start,wasm,browser:value,http:await count(),version:browser.version(),png:screenshot.toString('base64'),video:video.toString('base64')}));
 }finally{await browser.close()}
})().catch(e=>{console.error(e.message);process.exitCode=1})
