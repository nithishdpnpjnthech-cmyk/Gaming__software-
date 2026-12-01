# Security audit

The new payment read shares the existing administrator/staff dashboard authorization. It returns no customer names, payment references, credentials or device secrets. The existing deployment guard requires HTTPS and PostgreSQL VerifyFull. Previous loopback coverage exercised trusted TLS, WSS and RSA challenge proof. The four existing automated suites include security and IPC checks.

Immediate revocation of an idle socket, duplicate hub connection eviction, cross-session pipe trust, dependency vulnerability scanning and complete role-matrix coverage remain open. See the [security hardening report](SecurityHardeningReport.md) for the prior implementation and legacy re-enrollment procedure.
