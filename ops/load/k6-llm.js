// Local LLM-mode load test: a CPU-only Ollama model is the bottleneck, so this is a low, constant arrival rate.
//   k6 run -e BASE=http://127.0.0.1:5177 -e RATE=6 -e DURATION=120s ops/load/k6-llm.js   (RATE = requests per minute)
import http from 'k6/http';
import { check } from 'k6';
import { Trend, Rate, Counter } from 'k6/metrics';

const BASE = __ENV.BASE || 'http://127.0.0.1:5177';
const golden = JSON.parse(open('../../eval/GolfAssist.Eval/golden.json')).items.map(i => i.question);
const llmMs = new Trend('llm_ask_ms', true);
const modeLlm = new Rate('mode_llm');
const fellBack = new Rate('mode_fallback_or_unavailable');
const ungrounded = new Rate('ungrounded_answers');
const tokensIn = new Counter('tokens_in');
const tokensOut = new Counter('tokens_out');

export const options = {
  scenarios: {
    steady: { executor: 'constant-arrival-rate', rate: Number(__ENV.RATE || 6), timeUnit: '1m', duration: __ENV.DURATION || '120s', preAllocatedVUs: 10, maxVUs: 40 },
  },
  thresholds: { 'http_req_failed': ['rate<0.005'], 'ungrounded_answers': ['rate==0'], 'llm_ask_ms': ['p(95)<15000'] },
};

export default function () {
  const q = golden[Math.floor(Math.random() * golden.length)];
  const r = http.post(`${BASE}/api/ask`, JSON.stringify({ question: q, mode: 'llm' }), { headers: { 'content-type': 'application/json' }, timeout: '120s' });
  llmMs.add(r.timings.duration);
  if (check(r, { 'ask 200': x => x.status === 200 })) {
    const j = r.json();
    modeLlm.add(j.mode === 'llm');
    fellBack.add(j.mode === 'llm-fallback' || j.mode === 'llm-unavailable');
    ungrounded.add(!(j.guard_verdict === 'passed' || j.guard_verdict === 'fell_back'));
    tokensIn.add(j.usage.input_tokens); tokensOut.add(j.usage.output_tokens);
  }
}
