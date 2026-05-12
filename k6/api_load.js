// API 부하테스트 — VU 50, 30초
// 측정 항목: p50, p99 응답시간 / 처리량(req/s) / 성공률
import http from 'k6/http';
import { check, sleep } from 'k6';
import { Trend, Rate, Counter } from 'k6/metrics';

const postDuration = new Trend('post_duration', true);
const successRate  = new Rate('success_rate');
const totalSent    = new Counter('total_sent');

export const options = {
  vus: 50,
  duration: '30s',
  thresholds: {
    'post_duration{type:p50}': ['p(50)<50'],
    'post_duration{type:p99}': ['p(99)<200'],
    'success_rate':            ['rate>0.99'],
  },
};

export default function () {
  const payload = JSON.stringify({
    type: Math.random() > 0.5 ? 'SMS' : 'FAX',
    recipient: '01012345678',
    content: `부하테스트 메시지 ${__VU}-${__ITER}`,
  });

  const res = http.post('http://localhost:8082/api/messages', payload, {
    headers: { 'Content-Type': 'application/json' },
    tags: { type: 'post' },
  });

  const ok = check(res, { 'status 202': (r) => r.status === 202 });
  postDuration.add(res.timings.duration, { type: ok ? 'p50' : 'err' });
  postDuration.add(res.timings.duration, { type: ok ? 'p99' : 'err' });
  successRate.add(ok);
  totalSent.add(1);
}
