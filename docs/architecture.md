# 아키텍처 설계 문서

## 1. 전체 구조

```
[Client]
    │
    │ POST /api/messages (HTTP)
    ▼
[MiniUms.Api — ASP.NET Core]
    │ INSERT status=Pending
    │ 즉시 202 반환
    ▼
[MS-SQL 2022 — Messages 테이블]
    ▲
    │ SELECT TOP 10 (5초 폴링)
[MiniUms.Worker — BackgroundService]
    │
    ├─ 성공 → UPDATE status=Sent
    ├─ 실패 + retryCount < 3 → UPDATE status=Retrying, retryCount++
    └─ 실패 + retryCount >= 3 → UPDATE status=PermanentFail
```

## 2. 프로젝트 분리 전략

### MiniUms.Core (공유 라이브러리)
- `Message.cs` — 도메인 모델
- `MessageStatus.cs` — 유효 상태 상수 (`Pending / Sent / Failed / Retrying / PermanentFail`)
- `MessageRepository.cs` — DB 접근 계층 (Dapper)

API와 Worker가 동일한 Repository를 공유하여 DB 로직 중복 방지.

### MiniUms.Api (ASP.NET Core Web API)
- `POST /api/messages` — 전송 요청 접수
- `GET /api/messages/{id}` — 단건 상태 조회
- `GET /api/messages` — 전체 이력 + 상태 필터 + 페이지네이션

DB에 INSERT 후 즉시 202 Accepted 반환. 전송 처리는 Worker에 위임.

### MiniUms.Worker (Worker Service)
- `MessageDispatchWorker` — 5초 간격 폴링 BackgroundService
- `RetryService` — 전송 시뮬레이션 + 상태 전이 결정

## 3. 설계 결정 사항

### 왜 202 Accepted인가?
- 200 OK: 처리가 완료됨을 의미 → 전송까지 기다려야 해 클라이언트 블로킹
- 202 Accepted: 요청 수락, 처리는 비동기 → DB INSERT 시간만 소요 (~30ms)
- 클라이언트는 `messageId`를 받아 GET으로 폴링하거나 WebSocket/SSE로 상태 구독 가능

### 왜 SemaphoreSlim인가?
전송 시뮬레이션은 I/O 바운드(네트워크 대기) 작업이므로 `async/await`로 CPU를 점유하지 않고 대기한다.  
단순 `foreach + await`는 직렬 처리라 I/O 대기 중 CPU가 놀게 된다.  
`SemaphoreSlim`으로 동시 처리 수를 `ProcessorCount × 2`로 제한하면:
- I/O 대기 중 다른 메시지 병렬 처리 (처리량 향상)
- DB 연결 풀 고갈 방지 (Max Pool Size = 50 기준)

### 왜 복합 인덱스 (status, created_at)인가?
```sql
WHERE status IN ('Pending', 'Retrying')
ORDER BY created_at ASC
```
- `status` 단일 인덱스: 카디널리티 낮음 (5가지 값) → SQL Server가 Full Scan 선택 가능
- `(status, created_at)` 복합 인덱스: Index Seek 후 created_at으로 정렬 → 추가 Sort 불필요

### 왜 TOP 10 배치인가?
- 무제한 폴링: 1만 건 Pending 시 Worker 1사이클에 모두 메모리 로드 → OOM 위험
- TOP 10: 처리량을 폴링 간격(5초)에 맞게 제한, DB 쿼리 비용 고정

### 멱등한 스키마 초기화
```csharp
IF NOT EXISTS (SELECT name FROM sys.databases WHERE name = N'UmsDb')
    CREATE DATABASE UmsDb;

IF NOT EXISTS (SELECT * FROM sys.tables WHERE name = 'Messages')
BEGIN
    CREATE TABLE ...
    CREATE INDEX ...
END
```
재배포/재시작 시 데이터 손실 없이 스키마 유지. Docker Compose `restart: on-failure`와 궁합이 좋음.

## 4. 컨테이너 기동 순서 처리

```
ums-mssql (healthcheck 통과)
    └─▶ ums-api (depends_on: service_healthy)
    └─▶ ums-worker (depends_on: service_healthy)
```

healthcheck가 통과해도 SQL Server 내부 초기화(model_msdb 업그레이드 등)가 남아있을 수 있다.  
이를 위해 앱 레벨에서 **최대 15회 × 5초 간격 재시도**를 추가로 구현.

## 5. 한계 및 확장 포인트

| 한계 | 확장 방안 |
|------|-----------|
| Worker 멀티 인스턴스 시 중복 처리 | `WITH (UPDLOCK, READPAST)` 또는 Redis 분산 락 |
| 30% 고정 실패율 | 실제 UMS 게이트웨이 HTTP 클라이언트로 교체 |
| 폴링 방식 (5초 지연) | 메시지 큐(RabbitMQ/Kafka) 도입으로 즉시 처리 |
| 인증 없음 | JWT Bearer 인증 추가 |
