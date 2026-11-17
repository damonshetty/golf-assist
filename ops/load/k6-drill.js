// Background traffic for the failure drills: steady grounded asks + searches, plus a low rate of llm asks.
//   k6 run -e BASE=http://127.0.0.1:5177 -e DURATION=8m --out csv=ops/drills/<id>/k6.csv ops/load/k6-drill.js
import http from 'k6/http';
import { check } from 'k6';

const BASE = __ENV.BASE || 'http://127.0.0.1:5177';
const golden = JSON.parse(open('../../eval/GolfAssist.Eval/golden.json')).items.map(i => i.question);
const D = __ENV.DURATION || '8m';
export const options = {
  scenarios: {
    grounded: { executor: 'constant-arrival-rate', rate: 2, timeUnit: '1s', duration: D, preAllocatedVUs: 5, maxVUs: 20, exec: 'grounded' },
    llm: { executor: 'constant-arrival-rate', rate: Number(__ENV.LLM_PER_MIN || 6), timeUnit: '1m', duration: D, preAllocatedVUs: 5, maxVUs: 30, exec: 'llm' },
  },
};
const q = () => golden[Math.floor(Math.random() * golden.length)];
export function grounded() {
  const r = http.post(`${BASE}/api/ask`, JSON.stringify({ question: q() }), { headers: { 'content-type': 'application/json' }, tags: { kind: 'grounded' } });
  check(r, { 'grounded 200': x => x.status === 200 });
}
export function llm() {
  const r = http.post(`${BASE}/api/ask`, JSON.stringify({ question: q(), mode: 'llm' }), { headers: { 'content-type': 'application/json' }, tags: { kind: 'llm' }, timeout: '120s' });
  let mode = 'error';
  try { mode = r.json().mode; } catch (e) {}
  check(r, { 'llm 200': x => x.status === 200, 'llm mode llm': () => mode === 'llm' });
}
