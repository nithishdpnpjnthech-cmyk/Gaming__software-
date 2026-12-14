# GCMS Admin Button Functional Audit

Audit date 10 December 2026

| Page | Action | Frontend handler | API endpoint | Backend | Client required | Result | Known issue or required fix |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Login | Sign in | App login submit | auth login | AuthController | No | Automated only | Credentialed role matrix pending |
| Devices | Approve reject revoke re-enroll | device operations review handlers | devices approvals | DeviceApprovalController | No | Automated only | Disposable lifecycle needed |
| Devices | Assign station maintenance | device operations | stations maintenance lease | Stations and Device controllers | No | Automated only | Conflict and maintenance acceptance |
| Commands | Lock unlock status message | device operations dispatch | devices commands dispatch | Command service AgentHub | Yes | Automated and 401 guard | Needs responsive LockScreen proof |
| Commands | Power Wake | guarded catalog | devices commands dispatch | Command service Wake sender | Yes | Automated only | Physical outcome deliberately unclaimed |
| Commands | Launch close update refresh | payload forms | devices commands dispatch | Agent extensions | Yes | Automated only | Needs approved software and signed update |
| Sessions | Start | Sessions StartForm | sessions start | SessionsController | Yes | Automated and 401 guard | Need device station LockScreen lifecycle |
| Sessions | Pause resume extend end cancel | Sessions ArenaDetails | sessions id actions | SessionsController | Yes | Automated and 401 guard | Billing UI acceptance |
| Floor | Create edit assign unassign | ServerLayoutEditor | layouts | LayoutsController | No | Automated only | Cross browser acceptance |
| Billing | Invoice cash receipt void wallet | Billing pages | billing routes | Billing FinalInvoices | No | Automated only | Financial reconciliation |
| Commercial | Food POS bookings games tournaments | modulesApi pages | module routes | BusinessModulesController | No | Source tests API | Full browser rule coverage |
| Reports | Summary analytics export | ReportsPage | reports routes | ReportsController | No | Source API | Reconciliation and export acceptance |
| Audit | Backup view | AuditBackup | logs audit | DeviceLogsController | No | Automated | Browser backup intentionally unavailable |
## Findings

- Generic session-like remote commands are intentionally unavailable; Sessions and Floor own session state.
- Command cancellation is intentionally unavailable because the Agent does not support cancellation.
- Five hook dependency warnings remain in AuditLogsPage, NotificationsPage, ReportsPage, SettingsPage and UsersPage.
- No authenticated browser mutations were run against gamingcafe_gcms.
