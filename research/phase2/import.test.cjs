// Run the exact operator initialization up to the host boundary in a fresh directory.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const probe=path.resolve('docs/goal-wip-factory-operator-alpha/rust-todo-operator-probe.cjs');
const source=fs.readFileSync(probe,'utf8');
const scope=source.slice(source.indexOf('  const dir = path.resolve('),source.indexOf('  const host = path.resolve('));
assert(scope.includes('MODUS_REPAIR_BASE'));
const init=new Function('require','process',`
const provider={DEEPSEEK_API_KEY:'offline',DEEPSEEK_BASE_URL:'https://api.deepseek.com/'};
const { mkdirSync, mkdtempSync } = require('node:fs');
const {existsSync,readFileSync}=require('node:fs');
const {execFileSync}=require('node:child_process');
const {tmpdir}=require('node:os');
const path=require('node:path');
${scope}
return {repair,workspace};`);
const state=init(require,process);
try{
  assert.equal(state.repair.product.slice(0,7),process.env.MODUS_REPAIR);
  assert.match(process.env.MODUS_DESIGN_KEY,/^[a-f0-9]{64}$/);
  assert(process.env.MODUS_REPAIR_BRIEF && process.env.MODUS_REPAIR_BASE);
}finally{
  fs.rmSync(state.workspace,{recursive:true,force:true});
}
