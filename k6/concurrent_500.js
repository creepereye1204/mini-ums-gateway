// 동시 500건 성공률 테스트 — ramping VUs → 500
import http from 'k6/http';
import { check } from 'k6';
import { Rate } from 'k6/metrics';

const successRate = new Rate('success_rate_500');

export const options = {
  stages: [
    { duration: '10s', target: 100 },
    { duration: '10s', target: 300 },
    { duration: '10s', target: 500 },
    { duration: '10s', target: 500 },
    { duration: '5s',  target: 0   },
  ],
  thresholds: {
    'success_rate_500': ['rate>0.99'],
    'http_req_duration': ['p(99)<500'],
  },
};

export default function () {
  const res = http.post('http://localhost:8082/api/messages',
    JSON.stringify({
      type: 'SMS',
      recipient: '01012345678',
      content: '동시성 테스트',
    }),
    { headers: { 'Content-Type': 'application/json' } }
  );
  const ok = check(res, { 'status 202': (r) => r.status === 202 });
  successRate.add(ok);
}
