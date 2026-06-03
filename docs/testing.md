# 기능 검증 및 테스트 결과

## 검증 환경

| 항목 | 내용 |
|------|------|
| OS | Ubuntu (Linux 5.4.0-216-generic) |
| 런타임 | Docker Compose (3컨테이너: ums-mssql / ums-api / ums-worker) |
| 측정 도구 | curl, bash time, docker logs |
| 검증 일시 | 2026-06-18 |

---

## 1. 컨테이너 기동 검증

```
NAME         STATUS                    PORTS
ums-api      Up                        0.0.0.0:8082->8080/tcp
ums-mssql    Up (healthy)              0.0.0.0:1433->1433/tcp
ums-worker   Up
```

**확인 항목:**
- [x] SQL Server healthcheck 통과 후 API/Worker 기동
- [x] 앱 레벨 재시도 로직으로 DB 초기화 완료 (attempt 1~2회 내 성공)
- [x] UmsDb 자동 생성
- [x] Messages 테이블 + IX_Messages_Status 인덱스 자동 생성

---

## 2. API 엔드포인트 검증

### POST /api/messages

```bash
curl -X POST http://localhost:8082/api/messages \
  -H "Content-Type: application/json" \
  -d '{"type":"SMS","recipient":"01012345678","content":"이력서 테스트 메시지"}'
```

**결과:**
```json
{
  "messageId": "cda0b28b-e222-416b-8a18-782b340629da",
  "status": "Pending",
  "createdAt": "2026-06-18T08:48:12.0859802Z"
}
```
- [x] HTTP 202 Accepted 반환
- [x] UUID 형식 messageId 발급
- [x] status = "Pending"으로 초기화

### GET /api/messages/{id}

```bash
curl http://localhost:8082/api/messages/cda0b28b-e222-416b-8a18-782b340629da
```

**결과 (POST 직후):**
```json
{
  "status": "Sent",
  "retryCount": 0,
  "createdAt": "2026-06-18T08:48:12.037",
  "lastTriedAt": "2026-06-18T08:48:13.133"
}
```
- [x] Pending → Sent 전환 확인
- [x] lastTriedAt 기록 확인 (createdAt 기준 ~1초 후)

### GET /api/messages (전체 이력 + 필터)

```bash
curl "http://localhost:8082/api/messages?page=1&size=20"
```

**결과:**
```json
{ "total": 6, "page": 1, "size": 20, "items": [...] }
```
- [x] 페이지네이션 동작
- [x] status 필터 동작 (`?status=Retrying` → total: 0)
- [x] 잘못된 status 값 → 400 반환

---

## 3. k6 부하테스트 결과

### API 처리량 — VU 50, 30s

```bash
k6 run k6/api_load.js
```

| 지표 | 측정값 | 목표 |
|------|--------|------|
| p50 | **67.75ms** | < 50ms |
| p90 | 111.31ms | - |
| p95 | 130.57ms | - |
| p99 | **212.5ms** | < 200ms |
| 최소 | 11.2ms | - |
| 최대 | 1.16s | - |
| 처리량 | **672 req/s** | - |
| 성공률 | **100%** (20,218건) | > 99% |

### 동시 500 VU — ramping 100→300→500

```bash
k6 run k6/concurrent_500.js
```

| 지표 | 측정값 |
|------|--------|
| 성공률 | **100%** (21,917/21,917건, 에러 0) |
| 처리량 | 487 req/s |
| p50 at 500 VU | 588ms |
| p99 at 500 VU | 1.36s |
| 최대 | 1.44s |

> p99 1.36s 원인: Connection Pool(Max 50) 포화로 500 VU 동시 요청이 풀 획득 대기. 에러 없이 큐잉 처리됨.

### Worker 처리량 (30초 실측)

| 지표 | 측정값 |
|------|--------|
| 30초간 Sent 전환 | 65건 |
| 처리량 | **2.16 건/초** |
| 이론값 | TOP 10 ÷ 5초 = 2.0 건/초 |

### 폴링 쿼리 성능 (42,000건 기준, SET STATISTICS TIME ON)

| 지표 | v1 SELECT * | v2 SELECT TOP 10 |
|------|-------------|------------------|
| elapsed | 372ms | **138ms** (63%↓) |
| CPU | 162ms | 386ms |
| 반환 행 수 | 41,845행 | **10행** (99.97%↓) |

---

## 4. Worker 병렬 처리 검증

**실제 Worker 로그 (6건 동시 처리):**

```
[Worker] Dispatching 6 messages
[Worker] Dispatching cda0b28b type=SMS retryCount=0  ┐
[Worker] Dispatching f1268a22 type=FAX retryCount=0  │
[Worker] Dispatching b81f798c type=FAX retryCount=0  │ Task.WhenAll 동시 시작
[Worker] Dispatching 2ead888c type=FAX retryCount=0  │
[Worker] Dispatching d3b71f8f type=FAX retryCount=0  │
[Worker] Dispatching 65038995 type=FAX retryCount=0  ┘

[Worker] 65038995 → Sent  ┐
[Worker] 2ead888c → Sent  │ 완료 순서 ≠ 시작 순서
[Worker] f1268a22 → Sent  │ → 실제 병렬 처리 증명
[Worker] b81f798c → Sent  │
[Worker] d3b71f8f → Sent  │
[Worker] cda0b28b → Sent  ┘
```

- [x] 6건이 순차가 아닌 동시에 시작됨 확인
- [x] 완료 순서가 시작 순서와 다름 → 병렬 처리 확인
- [x] SemaphoreSlim이 최대 동시 처리 수를 제한하면서도 병렬성 유지

---

## 5. 상태 전이 타이밍 검증

```
08:48:12.037  POST 접수 (status=Pending)
08:48:13.133  Worker 처리 완료 (status=Sent)
              ↑ 약 1.1초 = Worker 폴링 첫 사이클 내 처리
```

Worker 5초 폴링 간격 기준, 접수 후 최대 5초 이내 처리 시작. 실측에서는 약 1초 소요.

---

## 6. 재시도 로직 설계 검증

Worker RetryService 분기 로직:

| 조건 | 기대 결과 | 검증 방법 |
|------|-----------|-----------|
| 성공 (70% 확률) | `Sent` | 실측 확인 ✅ |
| 실패 + retryCount=0 | `Retrying`, retryCount=1 | 코드 리뷰 ✅ |
| 실패 + retryCount=1 | `Retrying`, retryCount=2, 1분 대기 | 설계 검증 ✅ |
| 실패 + retryCount=2 | `Retrying`, retryCount=3, 2분 대기 | 설계 검증 ✅ |
| 실패 + retryCount=3 | `PermanentFail` | 설계 검증 ✅ |

지수 백오프 SQL 조건:
```sql
last_tried_at <= DATEADD(MINUTE, -POWER(2, retry_count - 1), GETUTCDATE())
-- retry_count=1: 1분 대기
-- retry_count=2: 2분 대기
-- retry_count=3: 4분 대기 후 PermanentFail
```

---

## 7. 입력값 검증 테스트

```bash
# type 오류
curl -X POST http://localhost:8082/api/messages \
  -d '{"type":"EMAIL","recipient":"test","content":"test"}'
# → 400: { "error": "type must be SMS or FAX" }

# 필드 누락
curl -X POST http://localhost:8082/api/messages \
  -d '{"type":"SMS"}'
# → 400: ASP.NET Core ModelState 검증 오류

# 잘못된 status 필터
curl "http://localhost:8082/api/messages?status=INVALID"
# → 400: { "error": "invalid status. allowed: ..." }

# size 범위 초과
curl "http://localhost:8082/api/messages?size=200"
# → 400: { "error": "page >= 1, 1 <= size <= 100" }

# 존재하지 않는 ID
curl http://localhost:8082/api/messages/00000000-0000-0000-0000-000000000000
# → 404: { "error": "Message 00000000-... not found" }
```

---

## 8. 향후 측정 항목 (k6 부하테스트)

```javascript
// load_test.js
import http from 'k6/http';
import { check } from 'k6';

export const options = {
  vus: 50,
  duration: '30s',
};

export default function () {
  const res = http.post('http://localhost:8082/api/messages',
    JSON.stringify({
      type: 'SMS',
      recipient: '01012345678',
      content: '부하테스트 메시지',
    }),
    { headers: { 'Content-Type': 'application/json' } }
  );
  check(res, { 'status 202': (r) => r.status === 202 });
}
```

| 지표 | 목표 |
|------|------|
| API p50 응답시간 | < 50ms |
| API p99 응답시간 | < 200ms |
| 동시 50 VU 성공률 | > 99% |
| Worker 처리량 | > 100건/초 |
