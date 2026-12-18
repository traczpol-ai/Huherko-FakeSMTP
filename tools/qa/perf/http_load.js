// k6 load script for the panel/API (stage 7). Run through run_perf.py, which starts an isolated server and passes
// BASE_URL, TOKEN and the profile. Never point this at a production instance.
import http from 'k6/http';
import { check, sleep, group } from 'k6';
import { Trend, Rate } from 'k6/metrics';

const BASE = __ENV.BASE_URL;
const TOKEN = __ENV.TOKEN;
const THINK = parseFloat(__ENV.THINK || '0.5'); // seconds between actions (0 = stress)
const PROFILE = __ENV.PROFILE || 'steady';
const VUS = parseInt(__ENV.VUS || '10');
const DURATION = __ENV.DURATION || '60s';
const IDS = (__ENV.IDS || '').split(',').filter(Boolean);

const headers = { Authorization: `Bearer ${TOKEN}` };
const listTime = new Trend('t_list', true);
const openTime = new Trend('t_open', true);
const searchTime = new Trend('t_search', true);
const functionalFail = new Rate('functional_fail');

const profiles = {
  steady: { executor: 'constant-vus', vus: VUS, duration: DURATION },
  // sudden surge: base load, then 10x within 5 s, then back
  spike: {
    executor: 'ramping-vus', startVUs: Math.max(1, Math.floor(VUS / 10)),
    stages: [
      { duration: '30s', target: Math.max(1, Math.floor(VUS / 10)) },
      { duration: '5s', target: VUS },
      { duration: '30s', target: VUS },
      { duration: '5s', target: Math.max(1, Math.floor(VUS / 10)) },
      { duration: '60s', target: Math.max(1, Math.floor(VUS / 10)) },
    ],
  },
};

export const options = {
  scenarios: { main: profiles[PROFILE] },
  summaryTrendStats: ['avg', 'min', 'med', 'p(90)', 'p(95)', 'p(99)', 'max'],
  thresholds: {},
};

function pick() { return IDS[Math.floor(Math.random() * IDS.length)]; }

export default function () {
  const ok = (r, name, status = 200) => {
    const good = check(r, { [`${name} ${status}`]: (x) => x.status === status });
    functionalFail.add(!good);
    return good;
  };
  group('list', () => {
    const r = http.get(`${BASE}/api/Messages?pageSize=50&page=${1 + Math.floor(Math.random() * 5)}`, { headers, tags: { name: 'list' } });
    listTime.add(r.timings.duration);
    if (ok(r, 'list')) { const j = r.json(); functionalFail.add(!(j.rowCount > 0 && j.results.length > 0)); }
  });
  sleep(THINK);
  group('search', () => {
    const r = http.get(`${BASE}/api/Messages?searchTerms=needle&pageSize=20`, { headers, tags: { name: 'search' } });
    searchTime.add(r.timings.duration);
    ok(r, 'search');
  });
  sleep(THINK);
  group('open', () => {
    const id = pick();
    const d = http.get(`${BASE}/api/Messages/${id}`, { headers, tags: { name: 'detail' } });
    openTime.add(d.timings.duration);
    if (ok(d, 'detail')) {
      ok(http.get(`${BASE}/api/Messages/${id}/plaintext`, { headers, tags: { name: 'plaintext' } }), 'plaintext', 200);
    }
  });
  sleep(THINK);
  group('counts', () => { ok(http.get(`${BASE}/api/Messages/counts`, { headers, tags: { name: 'counts' } }), 'counts'); });
  sleep(THINK);
}

export function handleSummary(data) {
  return { [__ENV.SUMMARY_OUT || 'summary.json']: JSON.stringify(data) };
}
