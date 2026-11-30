# Gaming Session Management – API Specification

## 1. REST Endpoints (`/api/sessions`)

### 1.1 Start Gaming Session
- **Endpoint**: `POST /api/sessions/start`
- **Authorization**: Bearer JWT (Admin / Staff)
- **Request Body**:
```json
{
  "deviceId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "customerName": "Rahul Sharma",
  "customerPhone": "+91 9876543210",
  "pricingType": "HOURLY",
  "durationMinutes": 60,
  "discountAmount": 0,
  "paymentMethod": "CASH"
}
```
- **Response**: `200 OK` with `GamingSessionDto`.

### 1.2 Session Operations
- `POST /api/sessions/{id}/pause`: Pauses session timer and locks station.
- `POST /api/sessions/{id}/resume`: Resumes session and unlocks station.
- `POST /api/sessions/{id}/extend`: Adds duration and logs transaction.
- `POST /api/sessions/{id}/end`: Manually terminates session.
- `POST /api/sessions/{id}/cancel`: Cancels session and records refund.
- `POST /api/sessions/{id}/discount`: Applies an authorized promotional discount.

### 1.3 Pricing & Packages
- `GET /api/sessions/packages`: Lists active prepaid packages.
- `GET /api/sessions/calculate-price`: Calculates price for a given duration or package.

### 1.4 Extension Requests
- `POST /api/sessions/{id}/extension-requests`: Customer requests time extension.
- `GET /api/sessions/extension-requests/pending`: Lists pending extension requests for operator approval.
- `POST /api/sessions/extension-requests/{requestId}/review`: Operator approves or rejects extension request.

---

## 2. SignalR Hub Events (`/hubs/agent`)

### Server to Client Invocations:
- `SessionStarted(ClientSessionNotificationDto)`
- `SessionUpdated(ClientSessionNotificationDto)` (Timer sync)
- `SessionPaused(ClientSessionNotificationDto)`
- `SessionResumed(ClientSessionNotificationDto)`
- `SessionEnded(ClientSessionEndedNotificationDto)`

### Client to Server Invocations:
- `RequestSessionExtension(ClientExtensionRequestDto)`
