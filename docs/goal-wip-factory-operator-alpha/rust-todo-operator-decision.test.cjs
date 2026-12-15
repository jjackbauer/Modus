const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const path = require('node:path');

const source = readFileSync(path.join(__dirname, 'rust-todo-operator-probe.cjs'), 'utf8');
const start = source.indexOf('      const compilerFailure=');
const end = source.indexOf('      await retry.click()', start);
assert.ok(start >= 0 && end > start, 'retry decision fragment not found');
const decide = new Function('fault', 'deadline',
  'do{' + source.slice(start, end) + ' return true;}while(false);return false;');

const fault = {
  category: 'implementation-agent-failed:ToolFailureLimitReached',
  remaining: 1,
  observations: [
    {
      outcome: 'Failed',
      failureCategory: 'ToolFailureLimitReached',
      summary: 'Execution port returned; model identity is requested; steps=7; toolErrors=0; reason=closed-inspections'
    },
    {
      outcome: 'Failed',
      failureCategory: 'Failed',
      summary: 'Execution port returned; model identity is requested; steps=22; toolErrors=0; check=101; check=101; check=101; reason=verification-not-ready'
    },
    {
      outcome: 'Failed',
      failureCategory: 'ToolFailureLimitReached',
      summary: 'Execution port returned; model identity is requested; steps=7; toolErrors=0; reason=closed-inspections'
    }
  ]
};
const accepts = value => decide(value, Date.now() + 10000);
assert.equal(accepts(fault), true);
assert.equal(accepts({ ...fault, remaining: 0 }), false);
assert.equal(accepts({ ...fault, observations: fault.observations.filter((_, index) => index !== 1) }), false);
const green = structuredClone(fault);
green.observations[1].summary = green.observations[1].summary.replace('check=101', 'check=0');
assert.equal(accepts(green), false);
const unrelated = structuredClone(fault);
unrelated.observations[2].summary = unrelated.observations[2].summary.replace('closed-inspections', 'permission-denied');
assert.equal(accepts(unrelated), false);
