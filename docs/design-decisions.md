# 설계 결정 및 CS 개념 적용

## 1. Producer-Consumer 패턴 (202 Accepted)

### 문제
전송 처리(외부 UMS 호출)는 수백 ms ~ 수초 소요. API가 완료를 기다리면:
- 클라이언트 타임아웃 발생 가능
- 스레드가 블로킹 상태로 점유 → ASP.NET Core 스레드 풀 고갈

### 해결
```
Producer: API → DB에 Pending INSERT → 즉시 202 반환
Consumer: Worker → 5초마다 폴링 → 백그라운드 전송 처리
```

### 트레이드오프
- ✅ API 응답시간 = DB INSERT 시간만 (~35ms)
- ✅ 클라이언트 블로킹 없음
- ⚠️ 전송 완료 여부를 즉시 알 수 없음 → 클라이언트가 폴링하거나 WebSocket/SSE 필요

---

## 2. SemaphoreSlim — I/O 바운드 병렬화

### 왜 Task.WhenAll만으로 안되나?
메시지 수가 늘어나면 DB 연결을 무제한 동시에 열 수 있음 → Connection Pool 고갈.

### 왜 SemaphoreSlim인가?
```csharp
var semaphore = new SemaphoreSlim(Environment.ProcessorCount * 2);
// ProcessorCount=4 기준 → 최대 8개 동시 처리
```

- **Mutex**: 1개 스레드만 진입 → 병렬성 없음
- **SemaphoreSlim**: N개 동시 진입 허용 → I/O 대기 중 다른 작업 처리
- `ProcessorCount × 2`: CPU 코어보다 많이 설정 가능한 이유는 I/O 대기 중 CPU가 비어있기 때문

### 공유 자원 안전성
각 메시지는 독립된 DB UPDATE 트랜잭션 → 경쟁 조건 없음.

---

## 3. B-Tree 복합 인덱스

### 인덱스 설계
```sql
CREATE INDEX IX_Messages_Status ON Messages (status, created_at);
```

### 왜 복합 인덱스인가?
```sql
SELECT TOP 10 ...
WHERE status IN ('Pending', 'Retrying')
ORDER BY created_at ASC
```

- **status 단일 인덱스**: 카디널리티 5 (5가지 상태값) → 전체 데이터의 20~80%를 스캔할 수 있어 SQL Server가 Index Scan 대신 Full Table Scan을 선택할 수 있음
- **(status, created_at) 복합 인덱스**: status로 먼저 필터 → created_at 순서가 인덱스에 이미 포함 → 추가 Sort 연산 불필요 → Index Seek

### TOP 10 배치의 의미
메시지 10만 건 누적 시 `SELECT *`는 모든 Pending 행을 메모리에 올림.  
`TOP 10`으로 폴링당 처리량을 제한 → Worker 메모리 사용량 고정, DB 부하 분산.

---

## 4. 지수 백오프 (Thundering Herd 방지)

### 문제 시나리오
외부 UMS 서버 장애 → 1000건 동시 실패 → 5초 후 1000건 동시 재시도 → DB/외부 서버 부하 폭증 → 또 실패 → 반복

### 해결: 지수 백오프
```
1회차 실패: 즉시
2회차 실패: 1분 후 (2^0)
3회차 실패: 2분 후 (2^1)
4회차 실패: 4분 후 (2^2) → PermanentFail
```

재시도 시점을 SQL에서 필터링:
```sql
last_tried_at <= DATEADD(MINUTE, -POWER(2, retry_count - 1), GETUTCDATE())
```
Worker 폴링 시 아직 대기 시간이 지나지 않은 메시지는 **쿼리에서 제외** → 불필요한 조회 자체가 없음.

---

## 5. Connection Pool 튜닝

### 기본값의 문제
SQL Server 드라이버 기본 Max Pool Size = 100.  
고부하 시 100개 연결이 모두 사용 중이면 새 요청은 Pool 획득까지 대기.

### 조정 방식
```
Min Pool Size=5   → 앱 기동 시 최소 5개 연결 유지 (초기 응답 지연 없음)
Max Pool Size=50  → Worker SemaphoreSlim(ProcessorCount×2=8)과 API 동시 요청 고려한 상한
Connect Timeout=10 → 10초 내 연결 불가 시 예외 (무한 대기 방지)
```

### SQL Server의 커넥션 풀 동작
`new SqlConnection(connStr).Open()` 시 내부적으로 풀에서 기존 연결 재사용.  
`Dispose()` 시 풀에 반환 (실제 TCP 연결 종료 X).  
→ `using var conn = CreateConnection()` 패턴이 Dapper에서 권장되는 이유.

---

## 6. 멱등한 스키마 초기화

```csharp
// master에 접속해 DB 생성
IF NOT EXISTS (SELECT name FROM sys.databases WHERE name = N'UmsDb')
    CREATE DATABASE UmsDb

// UmsDb에 접속해 테이블 생성
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name = 'Messages')
BEGIN
    CREATE TABLE ...
    CREATE INDEX ...
END
```

### 왜 마이그레이션 툴 대신 IF NOT EXISTS인가?
- 이 프로젝트의 스코프: 단일 스키마 버전, 데이터 마이그레이션 불필요
- EF Core Migrations / FlywayDB 등은 버전 이력 관리가 필요한 장기 운영 프로덕트에 적합
- 간단한 초기화 목적에는 IF NOT EXISTS가 더 명확하고 의존성이 없음

### 재시도 루프와의 조합
SQL Server 컨테이너가 healthcheck를 통과해도 내부 초기화(model_msdb 업그레이드)가 수 초 더 걸릴 수 있다.  
15회 × 5초 = 최대 75초 대기로 안정적인 기동 보장.
