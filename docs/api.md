# API 명세서

Base URL: `http://localhost:8082`

---

## POST /api/messages — 전송 요청 접수

전송 요청을 DB에 등록하고 즉시 202를 반환한다. 실제 전송은 Worker가 비동기로 처리한다.

### Request

```http
POST /api/messages
Content-Type: application/json
```

```json
{
  "type": "SMS",
  "recipient": "01012345678",
  "content": "안녕하세요, 인증번호는 1234입니다."
}
```

| 필드 | 타입 | 필수 | 제약 |
|------|------|------|------|
| type | string | ✅ | `"SMS"` 또는 `"FAX"` (대소문자 무관) |
| recipient | string | ✅ | 최대 20자 |
| content | string | ✅ | 최대 1000자 |

### Response — 202 Accepted

```json
{
  "messageId": "cda0b28b-e222-416b-8a18-782b340629da",
  "status": "Pending",
  "createdAt": "2026-06-18T08:48:12.0859802Z"
}
```

### Error Responses

```json
// 400 — type 오류
{ "error": "type must be SMS or FAX" }

// 400 — 필드 누락 (ASP.NET Core 기본 검증)
{
  "errors": {
    "Recipient": ["The Recipient field is required."]
  }
}
```

### curl 예시

```bash
curl -X POST http://localhost:8082/api/messages \
  -H "Content-Type: application/json" \
  -d '{"type":"SMS","recipient":"01012345678","content":"테스트"}'
```

---

## GET /api/messages/{id} — 단건 상태 조회

### Request

```http
GET /api/messages/cda0b28b-e222-416b-8a18-782b340629da
```

### Response — 200 OK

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

| 필드 | 설명 |
|------|------|
| status | `Pending / Sent / Retrying / PermanentFail` |
| retryCount | 재시도 횟수 (최초 0, 최대 3) |
| lastTriedAt | 마지막 전송 시도 시각 (UTC) |

### Error Responses

```json
// 404
{ "error": "Message cda0b28b-... not found" }
```

---

## GET /api/messages — 전체 이력 조회

### Request

```http
GET /api/messages?status=PermanentFail&page=1&size=10
```

| 파라미터 | 타입 | 기본값 | 설명 |
|----------|------|--------|------|
| status | string | (전체) | `Pending / Sent / Failed / Retrying / PermanentFail` |
| page | int | 1 | 1 이상 |
| size | int | 20 | 1~100 |

### Response — 200 OK

```json
{
  "total": 6,
  "page": 1,
  "size": 20,
  "items": [
    {
      "messageId": "65038995-80f7-4ccc-bc7f-36946fb97c0a",
      "type": "FAX",
      "status": "Sent",
      "retryCount": 0,
      "createdAt": "2026-06-18T08:48:12.32",
      "lastTriedAt": "2026-06-18T08:48:12.993"
    }
  ]
}
```

### Error Responses

```json
// 400 — 잘못된 status 값
{ "error": "invalid status. allowed: Pending, Sent, Failed, Retrying, PermanentFail" }

// 400 — 잘못된 page/size
{ "error": "page >= 1, 1 <= size <= 100" }
```

### curl 예시

```bash
# 전체 조회
curl "http://localhost:8082/api/messages"

# Retrying 상태만
curl "http://localhost:8082/api/messages?status=Retrying"

# PermanentFail 2페이지
curl "http://localhost:8082/api/messages?status=PermanentFail&page=2&size=5"
```
