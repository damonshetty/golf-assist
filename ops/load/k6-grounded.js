// Local load test for Golf Assist (grounded mode + search). Local only: never point this at a shared or live host.
//   k6 run -e BASE=http://127.0.0.1:5177 --summary-export ops/load/results/grounded-summary.json ops/load/k6-grounded.js
import http from 'k6/http';
import { check } from 'k6';
import { Trend, Rate, Counter } from 'k6/metrics';

const BASE = __ENV.BASE || 'http://127.0.0.1:5177';
const golden = JSON.parse(open('../../eval/GolfAssist.Eval/golden.json')).items.map(i => i.question);
const searches = ['location=Wigan&holes=9&max_fee=20', 'location=Fife&course_type=links', 'location=HX1&radius_miles=10',
  'location=Cornwall&sort=fee', 'location=Leeds&visitor_friendly=true', 'location=Norfolk&holes=18'];

const askMs = new Trend('ask_ms', true);
const searchMs = new Trend('search_ms', true);
const ungrounded = new Rate('ungrounded_answers');
const abstained = new Rate('abstained_answers');
const served5xx = new Counter('served_5xx');

export const options = {
  scenarios: {
    ramp: {
      executor: 'ramping-arrival-rate', startRate: 5, timeUnit: '1s', preAllocatedVUs: 50, maxVUs: 200,
      stages: [
        { target: 20, duration: '30s' },   // warm-up
        { target: 100, duration: '60s' },  // 100 req/s sustained ramp
        { target: 200, duration: '60s' },  // stress: 200 req/s
        { target: 0, duration: '10s' },
      ],
    },
  },
  thresholds: {
    'http_req_failed': ['rate<0.005'],              // availability SLO 99.5%
    'ask_ms': ['p(95)<500'],                        // grounded ask p95 SLO 500 ms
    'search_ms': ['p(95)<300'],
    'ungrounded_answers': ['rate==0'],              // groundedness SLO 100%
  },
};

export default function () {
  if (Math.random() < 0.5) {
    const q = golden[Math.floor(Math.random() * golden.length)];
    const r = http.post(`${BASE}/api/ask`, JSON.stringify({ question: q }), { headers: { 'content-type': 'application/json' }, tags: { route: 'ask' } });
    askMs.add(r.timings.duration);
    if (r.status >= 500) served5xx.add(1);
    const ok = check(r, { 'ask 200': x => x.status === 200 });
    if (ok) {
      const j = r.json();
      ungrounded.add(!(j.guard_verdict === 'passed' || j.guard_verdict === 'fell_back'));
      abstained.add(j.abstained === true);
    }
  } else {
    const s = searches[Math.floor(Math.random() * searches.length)];
    const r = http.get(`${BASE}/api/search?${s}`, { tags: { route: 'search' } });
    searchMs.add(r.timings.duration);
    if (r.status >= 500) served5xx.add(1);
    check(r, { 'search 200': x => x.status === 200 });
  }
}
