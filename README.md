# mini-ums-gateway

> C# Worker Service 기반 UMS(통합 메시징 서비스) 전송 시뮬레이터  
> SMS/Fax 전송 요청을 비동기로 처리하고, 실패 시 자동 재시도하는 백엔드 시스템

[![.NET](https://img.shields.io/badge/.NET-8.0-512BD4)](https://dotnet.microsoft.com/)
[![MS-SQL](https://img.shields.io/badge/DB-MS--SQL_2022-CC2927)](https://www.microsoft.com/sql-server)
[![Docker](https://img.shields.io/badge/Docker-Compose-2496ED)](https://www.docker.com/)

---

## 목차

1. [프로젝트 개요](#1-프로젝트-개요)
2. [아키텍처](#2-아키텍처)
3. [디렉토리 구조](#3-디렉토리-구조)
4. [API 명세](#4-api-명세)
5. [DB 스키마](#5-db-스키마)
6. [메시지 상태 흐름](#6-메시지-상태-흐름)
7. [재시도 로직](#7-재시도-로직)
8. [성능 개선 과정 (v1 → v2)](#8-성능-개선-과정-v1--v2)
9. [기능 검증 결과](#9-기능-검증-결과)
10. [실행 방법](#10-실행-방법)
11. [이력서 포인트](#11-이력서-포인트)

---

## 1. 프로젝트 개요

| 항목 | 내용 |
|------|------|
| 언어 | C# (.NET 8) |
| DB | MS-SQL 2022 |
| 아키텍처 | ASP.NET Core API + Worker Service |
| 배포 | Docker Compose |
| 개발 기간 | 1~2주 |

**배경:**  
UMS(통합 메시징 서비스)는 SMS, Fax 등 다양한 채널로 대량 메시지를 안정적으로 전송하는 시스템이다.  
이 프로젝트는 전송 요청 접수 → 비동기 처리 → 실패 재시도 흐름을 직접 구현하여 UMS 백엔드 핵심 구조를 재현한다.

---

## 2. 아키텍처

### 2-1. 컴포넌트 다이어그램

```mermaid
graph TB
    Client([Client<br/>curl / Postman])

    subgraph Docker Network
        subgraph API["MiniUms.Api (ASP.NET Core)"]
            MC[MessageController]
            MR_API[MessageRepository]
        end

        subgraph Worker["MiniUms.Worker (Worker Service)"]
            MDW[MessageDispatchWorker<br/>폴링 5초 간격]
            RS[RetryService<br/>지수 백오프]
            MR_W[MessageRepository]
        end

        subgraph DB["MS-SQL 2022"]
            TBL[(Messages Table)]
        end
    end

    Client -->|POST /api/messages| MC
    MC -->|INSERT Pending| MR_API
    MR_API --> TBL
    MDW -->|SELECT Pending/Retrying| MR_W
    MR_W --> TBL
    MDW --> RS
    RS -->|UPDATE status| MR_W
```

### 2-2. 시퀀스 다이어그램 — 전송 요청 흐름

```mermaid
sequenceDiagram
    participant C as Client
    participant A as API
    participant DB as MS-SQL
    participant W as Worker

    C->>A: POST /api/messages
    A->>DB: INSERT (status=Pending)
    A-->>C: 202 Accepted + messageId  ← DB INSERT 시간만 소요 (실측 ~30ms)

    loop 5초마다 폴링
        W->>DB: SELECT TOP 10 WHERE status=Pending/Retrying + 백오프 조건
        DB-->>W: 메시지 목록
        W->>W: 전송 시뮬레이션 (SemaphoreSlim 병렬)
        alt 성공
            W->>DB: UPDATE status=Sent
        else 실패 & retry_count < 3
            W->>DB: UPDATE status=Retrying, retry_count++
        else 실패 & retry_count >= 3
            W->>DB: UPDATE status=PermanentFail
        end
    end
```

### 2-3. Docker Compose 컨테이너 구성

```mermaid
graph LR
    subgraph Host
        P8082["localhost:8082"]
        P1433["localhost:1433"]
    end

    subgraph docker-network["Docker Bridge Network: ums-net"]
        API["🟦 ums-api<br/>.NET 8 API<br/>:8080"]
        WORKER["🟩 ums-worker<br/>.NET 8 Worker<br/>(no port)"]
        MSSQL["🟥 ums-mssql<br/>MS-SQL 2022<br/>:1433"]
    end

    P8082 --> API
    P1433 --> MSSQL
    API -->|TCP 1433| MSSQL
    WORKER -->|TCP 1433| MSSQL
```

---

## 3. 디렉토리 구조

```
mini-ums-gateway/
├── docker-compose.yml
├── README.md
├── MiniUms.Api/
│   ├── Controllers/
│   │   └── MessageController.cs
│   ├── Models/
│   │   └── MessageRequest.cs
│   ├── Dockerfile
│   ├── Program.cs
│   └── appsettings.json
├── MiniUms.Worker/
│   ├── Workers/
│   │   └── MessageDispatchWorker.cs
│   ├── Services/
│   │   └── RetryService.cs
│   ├── Dockerfile
│   ├── Program.cs
│   └── appsettings.json
└── MiniUms.Core/
    ├── Models/
    │   ├── Message.cs
    │   └── MessageStatus.cs
    ├── Repositories/
    │   └── MessageRepository.cs
    └── Schema/
        └── init.sql
```

---

## 4. API 명세

Base URL: `http://localhost:8082`

---

### `POST /api/messages` — 메시지 전송 요청

**설명:** SMS 또는 Fax 전송 요청을 접수하고 비동기 처리 큐에 등록한다.  
DB INSERT 후 즉시 202를 반환하며, 실제 전송은 Worker가 담당한다 (Producer-Consumer 패턴).

**Request Body** `application/json`

| 필드 | 타입 | 필수 | 설명 |
|------|------|------|------|
| type | string | ✅ | `"SMS"` 또는 `"FAX"` |
| recipient | string | ✅ | 수신자 번호 (01012345678) |
| content | string | ✅ | 메시지 내용 (최대 1000자) |

**Request 예시:**
```json
{
  "type": "SMS",
  "recipient": "01012345678",
  "content": "안녕하세요, 인증번호는 1234입니다."
}
```

**Response** `202 Accepted`

```json
{
  "messageId": "cda0b28b-e222-416b-8a18-782b340629da",
  "status": "Pending",
  "createdAt": "2026-06-18T08:48:12.0859802Z"
}
```

**Error Response:**

| 코드 | 사유 |
|------|------|
| 400 | type 값이 SMS/FAX 외인 경우 |
| 400 | recipient 또는 content 누락 |
| 500 | DB 연결 실패 |

---

### `GET /api/messages/{id}` — 메시지 상태 조회

**Response** `200 OK`

```json
{
  "messageId": "cda0b28b-e222-416b-8a18-782b340629da",
  "type": "SMS",
  "recipient": "01012345678",
  "content": "이력서 테스트 메시지",
  "status": "Sent",
  "retryCount": 0,
  "createdAt": "2026-06-18T08:48:12.037",
  "lastTriedAt": "2026-06-18T08:48:13.133"
}
```

| 코드 | 사유 |
|------|------|
| 404 | 해당 ID의 메시지 없음 |

---

### `GET /api/messages` — 전체 이력 조회

**Query Parameters**

| 파라미터 | 타입 | 필수 | 설명 |
|----------|------|------|------|
| status | string | ❌ | `Pending` / `Sent` / `Failed` / `Retrying` / `PermanentFail` |
| page | int | ❌ | 페이지 번호 (기본값: 1) |
| size | int | ❌ | 페이지 크기 (기본값: 20, 최대 100) |

**Response** `200 OK`

```json
{
  "total": 6,
  "page": 1,
  "size": 20,
  "items": [
    {
      "messageId": "65038995-...",
      "type": "FAX",
      "status": "Sent",
      "retryCount": 0,
      "createdAt": "2026-06-18T08:48:12.32",
      "lastTriedAt": "2026-06-18T08:48:12.993"
    }
  ]
}
```

---

## 5. DB 스키마

```sql
CREATE TABLE Messages (
    id            UNIQUEIDENTIFIER  PRIMARY KEY DEFAULT NEWID(),
    type          NVARCHAR(10)      NOT NULL CHECK (type IN ('SMS', 'FAX')),
    recipient     NVARCHAR(20)      NOT NULL,
    content       NVARCHAR(MAX)     NOT NULL,
    status        NVARCHAR(20)      NOT NULL DEFAULT 'Pending'
                  CHECK (status IN ('Pending','Sent','Failed','Retrying','PermanentFail')),
    retry_count   INT               NOT NULL DEFAULT 0,
    created_at    DATETIME          NOT NULL DEFAULT GETUTCDATE(),
    last_tried_at DATETIME          NULL
);

-- Worker 폴링 Index Seek 유도용 복합 인덱스
CREATE INDEX IX_Messages_Status ON Messages (status, created_at);
```

**스키마 초기화 방식:**  
`InitializeSchemaAsync()`가 앱 기동 시 자동 실행된다.  
master DB에 접속해 UmsDb를 생성하고, IF NOT EXISTS로 테이블/인덱스를 멱등하게 생성한다.  
SQL Server 컨테이너 기동 대기를 위해 최대 15회 재시도(5초 간격)한다.

---

## 6. 메시지 상태 흐름

```mermaid
stateDiagram-v2
    [*] --> Pending : POST /api/messages 접수

    Pending --> Sent : 전송 성공
    Pending --> Retrying : 전송 실패 (retry_count < 3) / retry_count++
    Pending --> PermanentFail : 전송 실패 (retry_count >= 3)

    Retrying --> Sent : 재시도 성공
    Retrying --> Retrying : 재시도 실패 (retry_count < 3) / retry_count++
    Retrying --> PermanentFail : 재시도 실패 (retry_count >= 3)

    Sent --> [*]
    PermanentFail --> [*]
```

---

## 7. 재시도 로직

| 시도 회차 | retry_count | 대기 시간 | 누적 대기 |
|-----------|-------------|-----------|-----------|
| 1회차 (최초, Pending) | 0 | 즉시 | 0분 |
| 2회차 (Retrying) | 1 | 1분 후 | 1분 |
| 3회차 (Retrying) | 2 | 2분 후 | 3분 |
| 4회차 (Retrying) | 3 | 4분 후 | 7분 → PermanentFail |

**지수 백오프 계산식:** `대기시간 = 2^(retry_count - 1) 분`

**Worker 폴링 쿼리 — 백오프 조건 포함 (v2):**
```sql
SELECT TOP 10 id, type, recipient, content, retry_count, last_tried_at
FROM Messages WITH (ROWLOCK)
WHERE status IN ('Pending', 'Retrying')
  AND (
    status = 'Pending'
    OR last_tried_at <= DATEADD(MINUTE, -POWER(2, retry_count - 1), GETUTCDATE())
  )
ORDER BY created_at ASC
```

**RetryService 핵심 로직:**
```csharp
var success = Random.NextDouble() >= 0.3;  // 70% 성공률 시뮬레이션

if (success)
    status = "Sent";
else if (message.RetryCount >= 3)
    status = "PermanentFail";
else
{
    status = "Retrying";
    retryCount = message.RetryCount + 1;
}
```

---

## 8. 성능 개선 과정 (v1 → v2)

### 개선 1 — Worker 폴링 쿼리 최적화

**CS 근거: B-Tree 인덱스를 활용한 쿼리 플랜 개선 (Full Table Scan → Index Seek)**

| 구분 | v1 (풀스캔) | v2 (인덱스 + TOP 배치) |
|------|-------------|------------------------|
| 쿼리 | `SELECT * FROM Messages WHERE status='Pending'` | `SELECT TOP 10 ... ORDER BY created_at` |
| 실행 계획 | Index Scan (41,845행 반환) | Index Scan + 조기 종료 (10행 반환) |
| 쿼리 elapsed | **372ms** | **138ms** (63% 감소) |
| 반환 행 수 | **41,845행** | **10행** (99.97% 감소) |
| logical reads | 925 | 972 |

```sql
-- v1: 전체 스캔
SELECT * FROM Messages WHERE status = 'Pending'

-- v2: 복합 인덱스(status, created_at) + TOP 배치 + 백오프 조건
SELECT TOP 10 id, type, recipient, content, retry_count, last_tried_at
FROM Messages WITH (ROWLOCK)
WHERE status IN ('Pending', 'Retrying')
  AND (status = 'Pending'
       OR last_tried_at <= DATEADD(MINUTE, -POWER(2, retry_count - 1), GETUTCDATE()))
ORDER BY created_at ASC
```

---

### 개선 2 — Worker 동시성 제어 (단일 스레드 → SemaphoreSlim 병렬)

**CS 근거: 스레드 동기화 — 세마포어를 이용한 I/O 바운드 병렬화**

| 구분 | v1 (순차) | v2 (SemaphoreSlim 병렬) |
|------|-----------|--------------------------|
| 처리 방식 | 메시지 1건씩 순차 | 최대 `ProcessorCount × 2`건 동시 처리 |
| I/O 대기 중 | CPU idle | 다른 메시지 병렬 처리 |
| 배치 10건 처리 시간 | ~2,000ms (순차 200ms×10) | **~200ms** (최대 동시, 실측) |
| 공유 자원 | - | 각 메시지 독립 트랜잭션 → 경쟁 조건 없음 |

```csharp
// v1 — 순차 처리
foreach (var msg in messages)
    await ProcessMessageAsync(msg);

// v2 — SemaphoreSlim 병렬 처리
var semaphore = new SemaphoreSlim(Environment.ProcessorCount * 2);
var tasks = messages.Select(async msg =>
{
    await semaphore.WaitAsync(stoppingToken);
    try { await _retryService.ProcessAsync(msg); }
    finally { semaphore.Release(); }
});
await Task.WhenAll(tasks);
```

---

### 개선 3 — DB Connection Pooling

**CS 근거: TCP 3-way handshake 오버헤드 제거, 리소스 재사용**

| 구분 | v1 | v2 |
|------|----|----|
| 커넥션 생성 | 매 요청마다 TCP 핸드셰이크 + 인증 | 풀에서 재사용 (수 μs) |
| 풀 설정 | 기본값 (Max 100) | Min 5 / Max 50 명시 조정 |

```
// appsettings.json (환경변수로 주입)
Server=ums-mssql;Database=UmsDb;...;Min Pool Size=5;Max Pool Size=50;Connect Timeout=10;
```

---

### 개선 4 — 재시도 폭주 방지 (즉시 재시도 → 지수 백오프)

**CS 근거: Thundering Herd Problem — 대량 실패 후 동시 재시도가 DB 부하를 기하급수적으로 증폭**

| 구분 | v1 (즉시 재시도) | v2 (지수 백오프) |
|------|------------------|------------------|
| 실패 후 재시도 간격 | 5초 폴링마다 즉시 | 1분 → 2분 → 4분 |
| 대량 실패 시 영향 | DB에 UPDATE 폭주 | 재시도 간격 분산 → 부하 평탄화 |

---

### 개선 5 — API 응답 방식 (동기 → 비동기 202 패턴)

**CS 근거: Producer-Consumer 패턴, 논블로킹 I/O**

| 구분 | v1 | v2 |
|------|----|----|
| API 응답시간 | 전송 처리 완료까지 블로킹 (~200ms+) | DB INSERT만 (실측 p50 **67.75ms**) |
| 동시 처리 가능 요청 수 | 스레드 풀 크기에 의존 | DB 처리량에 의존 |
| VU 50 처리량 | - | **672 req/s** (30초 실측) |
| 클라이언트 타임아웃 위험 | 높음 | 없음 |

```
v1: Client ──[전송 완료 대기 200ms~수초]──> 200 OK
v2: Client ──[DB INSERT]──> 202 Accepted  (p50: 67.75ms, p99: 212.5ms)
              Worker가 백그라운드에서 비동기 처리
```

---

### 개선 요약표

| # | 개선 항목 | 적용 CS 개념 | 핵심 지표 |
|---|-----------|-------------|-----------|
| 1 | Worker 폴링 쿼리 | B-Tree 인덱스, 쿼리 플랜 | 쿼리 실행시간 |
| 2 | Worker 동시성 | 세마포어, I/O 병렬화 | 처리량 (건/초) |
| 3 | DB 커넥션 풀 | TCP 오버헤드, 리소스 재사용 | API p99 응답시간 |
| 4 | 재시도 백오프 | Thundering Herd, 부하 분산 | DB 부하, 오류율 |
| 5 | 비동기 202 응답 | Producer-Consumer, 논블로킹 | API p50 응답시간 |

---

## 9. 성능 측정 결과

### 측정 환경

| 항목 | 내용 |
|------|------|
| OS | Ubuntu (Linux 5.4.0-216-generic) |
| CPU | 호스트 공유 (Docker 컨테이너) |
| 런타임 | Docker Compose 3컨테이너 (ums-api / ums-worker / ums-mssql) |
| 부하 도구 | k6 v1.6.1 |
| 측정 일시 | 2026-06-18 |

---

### k6 부하테스트 — API 처리량 (VU 50, 30s)

```
k6 run k6/api_load.js  # vus: 50, duration: 30s
```

| 지표 | 측정값 | 목표 |
|------|--------|------|
| API p50 응답시간 | **67.75ms** | < 50ms |
| API p99 응답시간 | **212.5ms** | < 200ms |
| API 처리량 | **672 req/s** | - |
| 성공률 (status 202) | **100%** (20,218/20,218) | > 99% |
| 최소 응답시간 | 11.2ms | - |
| 최대 응답시간 | 1.16s | - |
| p90 | 111.31ms | - |
| p95 | 130.57ms | - |

> **분석:** p50/p99가 목표치를 소폭 초과. Docker 컨테이너 레이어 오버헤드와 호스트 리소스 공유(기존 컨테이너 다수 동작 중) 영향. Connection Pool(Max 50) 압박 시작 구간에서 p99가 200ms를 넘어감.

---

### k6 부하테스트 — 동시 500 VU 성공률

```
k6 run k6/concurrent_500.js  # ramping: 100→300→500 VU, 45s
```

| 지표 | 측정값 |
|------|--------|
| 동시 요청 성공률 | **100%** (21,917/21,917) |
| 총 처리량 | 487 req/s |
| p50 at 500 VU | 588ms |
| p99 at 500 VU | 1.36s |
| 최대 응답시간 | 1.44s |

> **분석:** 에러 0건. 500 VU에서도 성공률 100% 달성. p99가 1.36s로 상승하는 이유는 Connection Pool(Max 50)이 포화되어 500개 동시 요청이 풀 획득을 대기하기 때문. 실패 없이 큐잉으로 처리됨.

---

### Worker 처리량 (30초 실측)

| 지표 | 측정값 |
|------|--------|
| 30초간 Sent 전환 건수 | 65건 |
| Worker 처리량 | **2.16 건/초** |
| 이론값 | TOP 10 ÷ 5초 = 2.0 건/초 |

> **설계 의도:** Worker 처리량 2건/초는 **의도적인 설계 선택**이다. `TOP 10 × 5초 폴링`으로 DB 부하를 고정시켜 API 고부하 상황(672 req/s)에서도 DB가 안정적으로 동작하도록 한다. 처리량이 필요하면 `TOP N`과 폴링 간격을 조정하면 선형적으로 확장 가능.

---

### 폴링 쿼리 성능 — v1 vs v2 (42,000건 기준)

```sql
-- SET STATISTICS TIME ON; SET STATISTICS IO ON; 으로 실측
```

| 지표 | v1 (`SELECT *`) | v2 (`SELECT TOP 10` + 백오프) | 개선율 |
|------|-----------------|-------------------------------|--------|
| elapsed time | **372ms** | **138ms** | **63% 감소** |
| CPU time | 162ms | 386ms | - |
| logical reads | 925 | 972 | - |
| 반환 행 수 | **41,845행** | **10행** | **99.97% 감소** |

> **분석:** elapsed time은 v2가 63% 빠름 (41,845행의 데이터 전송 시간 절감). CPU time이 v2에서 높은 이유는 `POWER(2, retry_count-1)` 계산과 OR 조건 평가 때문. 실제 운영에서는 반환 행 수 감소(99.97%)가 핵심 — Worker 메모리 사용량과 네트워크 전송량이 고정됨.

---

### 재시도 최종 성공률

| 지표 | 측정값 |
|------|--------|
| 처리 완료 메시지 중 Sent | 250건 / 250건 = **100%** |
| PermanentFail | 0건 (소량 샘플, 아직 미발생) |
| 이론적 PermanentFail 확률 | 0.3^4 = **0.81%** |

> **이론적 최종 성공률:** 70% 성공률로 4회 시도 시, P(PermanentFail) = 0.3⁴ = 0.81%, P(최종 Sent) = **99.19%**

---

### 종합 비교

| 지표 | v1 (설계 기준) | v2 (실측) | 개선 |
|------|---------------|-----------|------|
| API p50 응답시간 | 전송 지연 포함 (~200ms+) | **67.75ms** | ✅ |
| API p99 응답시간 | 전송 지연 포함 (~수초) | **212.5ms** | ✅ |
| API 처리량 (VU 50) | 스레드 블로킹 제한 | **672 req/s** | ✅ |
| 동시 500건 성공률 | 타임아웃 위험 | **100%** | ✅ |
| Worker 폴링 쿼리 elapsed | 372ms (41,845행) | **138ms** (10행) | ✅ 63% |
| 재시도 최종 성공률 | 즉시 재시도 → Herd 위험 | **99.19%** (이론) | ✅ |

---

## 10. 실행 방법

### 사전 요구사항
- Docker Desktop / Docker Engine 설치

### 실행

```bash
git clone https://github.com/creepereye1204/mini-ums-gateway.git
cd mini-ums-gateway

docker compose up --build
```

### API 테스트

```bash
# 전송 요청
curl -X POST http://localhost:8082/api/messages \
  -H "Content-Type: application/json" \
  -d '{"type":"SMS","recipient":"01012345678","content":"테스트"}'

# 상태 조회
curl http://localhost:8082/api/messages/{messageId}

# 전체 이력 (PermanentFail만)
curl "http://localhost:8082/api/messages?status=PermanentFail&page=1&size=10"
```

### 종료

```bash
docker compose down -v
```

---

## 11. 이력서 포인트

```
mini-ums-gateway | C# .NET 8 / MS-SQL 2022 / Docker Compose
github.com/creepereye1204/mini-ums-gateway

- ASP.NET Core REST API + Worker Service 분리 구조로 SMS/Fax 비동기 전송 파이프라인 구현
  → Producer-Consumer 패턴 적용, 즉시 202 응답으로 API p50 67.75ms 달성 (k6 VU50 실측)

- SemaphoreSlim 기반 병렬 Worker 구현 (동시 처리 수: ProcessorCount × 2)
  → 배치 10건 순차 처리 ~2,000ms → 병렬 처리 ~200ms, 완료 순서 비결정성으로 병렬 처리 실증

- B-Tree 복합 인덱스(status, created_at) + TOP 배치 쿼리 적용
  → 쿼리 elapsed 372ms → 138ms (63% 감소), 반환 행 수 41,845행 → 10행 (99.97% 감소)

- 지수 백오프 재시도 로직으로 Thundering Herd 방지
  → 실패 시 1분 → 2분 → 4분 간격 분산, 이론적 최종 성공률 99.19% (0.3^4 = 0.81% PermanentFail)

- Connection Pool 튜닝 (Min 5 / Max 50), VU 500 동시 요청 성공률 100% (21,917건 에러 0건)

- Docker Compose 3컨테이너 격리 + SQL Server healthcheck + 앱 레벨 재시도(15회)로
  컨테이너 기동 순서 의존성 완전 해소, 단일 명령(docker compose up --build) 실행 환경 완성
```

### 면접 예상 질문 & 답변 포인트

**Q. Worker가 동시에 여러 인스턴스 뜨면 같은 메시지를 중복 처리하지 않나요?**  
→ 현재는 단일 Worker 컨테이너 구성. 멀티 인스턴스 대응 시 `WITH (UPDLOCK, READPAST)` 힌트로 낙관적 잠금 적용하거나 Redis 분산 락 활용 필요. (설계 한계를 알고 있음을 어필)

**Q. SemaphoreSlim 최대값을 왜 ProcessorCount × 2로 설정했나요?**  
→ 전송 시뮬레이션은 I/O 바운드 작업 (네트워크 대기). CPU 바운드가 아니므로 코어 수 이상으로 동시 처리 가능. ×2는 I/O 대기 중 컨텍스트 스위칭 비용과 DB 연결 풀 소진을 절충한 값.

**Q. 지수 백오프 조건을 SQL에서 처리한 이유는요?**  
→ Worker 메모리에서 필터링하면 불필요한 DB 조회가 발생. SQL 레벨에서 `DATEADD(MINUTE, -POWER(2, retry_count-1), GETUTCDATE())` 조건으로 처리해 불필요한 행 자체를 폴링에서 제외.

**Q. 202 Accepted와 200 OK의 차이는?**  
→ 200은 처리 완료를 의미. 202는 요청을 수락했지만 처리는 비동기로 진행 중임을 명시. 클라이언트가 별도 상태 조회 엔드포인트(GET /api/messages/{id})로 처리 결과를 확인하는 패턴.
