# Reproduced functional defects

December 1, 2026. Evidence comes from the running API on localhost:5022 with isolated PostgreSQL 16.

| ID | Component | Severity | Reproduction | Expected | Actual and root cause |
| --- | --- | --- | --- | --- | --- |
| FT-01 | Device authentication | Medium | POST an empty JSON object to each of /api/auth/device/challenge and /api/auth/device/login. | 401 denial with a security event. | Both returned 500. AuthService used the requested, nonexistent device ID as the security event's foreign key. PostgreSQL rejected the insert with SQLSTATE 23503. |
| FT-02 | Sessions | Medium | As admin, POST pause, resume, extend, end, and cancel for a well-formed nonexistent session ID. For extend, submit an empty JSON object. | 404 with a client-facing error. | All five returned 500. GamingSessionService threw KeyNotFoundException, which escaped SessionsController. |
| FT-03 | Session billing | Medium | As admin, POST an empty JSON object to /api/sessions/{id}/discount. | 400 for a nonpositive discount. | Returned 500. ApplyDiscountAsync threw ArgumentException, which escaped SessionsController. |

## Fixes and retest

- **FT-01** was fixed in `backend/GamingCafeApi/Services/Services.cs`. Rejection logs use the stored device ID when available and a null foreign key for an unknown device. Both original requests returned 401 on PostgreSQL after rebuilding.
- **FT-02** was fixed in `backend/GamingCafeApi/Controllers/SessionsController.cs`. The five mutations return 404 with a message for an absent session. Each original request passed its HTTP retest. A positive discount against an absent session also returned 404.
- **FT-03** was fixed in the same controller. The invalid discount now returns 400. The full paid session workflow and all 50 xUnit tests passed after the changes. No routes, DTOs or database schema were changed.

## Outstanding high-severity finding

**FT-04 — Device identity proof | High | Source-confirmed, functional bypass test NOT TESTED.** The Device Agent and backend use the certificate thumbprint as the HMAC key during challenge-response. A thumbprint identifies a certificate and is not a private secret, so this design cannot establish possession of the private key. The relevant files are `backend/GamingCafeApi/Services/Services.cs` and the Agent authentication/identity code in `client/GamingCafeClientAgent`. The required change is a coordinated authentication protocol and re-enrollment change. It remains open. No critical runtime failure was reproduced in the executed cases.
