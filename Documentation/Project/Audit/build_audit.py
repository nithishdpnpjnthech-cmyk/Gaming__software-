from pathlib import Path
import hashlib, json, re, subprocess
from collections import Counter
from docx import Document
from docx.shared import Cm, Pt, RGBColor
from docx.oxml import OxmlElement
from docx.oxml.ns import qn

root = Path(__file__).resolve().parents[3]
out = Path(__file__).parent
docpath = root / 'Documentation/Project/GCMS_COMPLETE_VERIFIED_PROJECT_AUDIT_REPORT.docx'
baseline = Path(r'C:\Users\Roope\OneDrive\Downloads\GCMS_Complete_Development_Audit_and_Work_Allocation_14_Dec_2026.docx')
source = Document(baseline)

# Fingerprint precisely records its own scope, excluding generated audit outputs.
paths = subprocess.check_output(['git','ls-files','--cached','--others','--exclude-standard','-z'], cwd=root).decode('utf-8').split('\0')
h = hashlib.sha256(); count = 0
for name in sorted(filter(None, paths)):
    if name.startswith('Documentation/Project/Audit/') or name == 'Documentation/Project/GCMS_COMPLETE_VERIFIED_PROJECT_AUDIT_REPORT.docx': continue
    path = root / name
    if path.is_dir(): continue
    digest = hashlib.sha256(path.read_bytes()).hexdigest().upper() if path.is_file() else 'MISSING'
    h.update((name+'\0'+digest+'\0').encode('utf-8')); count += 1
fingerprint = h.hexdigest().upper()

# Only classifications with source actually inspected are upgraded; unexamined baseline rows stay unknown.
evidence = {
 'INF-01':('PARTIALLY IMPLEMENTED','Backend/GamingCafe.Api.csproj:3; GamingCafe.slnx; Frontend/package.json; Client/Agent/Agent/AgentWorkerService.cs:203','Architecture present; integration, build and runtime not fully audited.'),
 'INF-02':('NEEDS VERIFICATION','Backend/Hosting/EnvironmentFiles.cs; Backend/Program.cs:40','Both requested env files exist and are Git-ignored; contents and precedence were not fully audited.'),
 'INF-03':('NEEDS VERIFICATION','Start-LocalGCMS.ps1; Start-LanGCMS.ps1; Test-GCMSConfiguration.ps1','Scripts exist; no configuration or running services were changed.'),
 'AGT-05':('IMPLEMENTED — TESTING PENDING','Backend/Controllers/CustomerPortalController.cs:199; Backend/Services/DeviceEnrollmentService.cs','Endpoints exist; lifecycle and physical enrollment not independently verified.'),
 'AGT-06':('PARTIALLY IMPLEMENTED','Client/Agent/Agent/AgentWorkerService.cs:488; Client/Agent/Commands/CommandExecutor.cs:130','Journal, acknowledgements and handlers exist; per-command end-to-end acceptance incomplete.'),
 'AGT-10':('PARTIALLY IMPLEMENTED','Client/Agent/Commands/CommandExecutor.cs:363; Release/GCMS-1.0.2-rc9/RELEASE_STATUS.md','Update handler exists; RC9 installer is unsigned. Verify update trust and signing before deployment.'),
 'CUS-01':('IMPLEMENTED — TESTING PENDING','Backend/Controllers/CustomerPortalController.cs:41; Backend/Services/CustomerAuthService.cs; Client/LockScreen/CustomerAccountPanel.xaml','Registration source exists; no end-to-end or live SMS acceptance in this audit.'),
 'CUS-02':('IMPLEMENTED — TESTING PENDING','Backend/Controllers/CustomerPortalController.cs:50; Backend/Controllers/CustomerPortalController.cs:62','Login and recovery endpoints exist; independent end-to-end verification pending.'),
 'CUS-03':('NEEDS VERIFICATION','Backend/Program.cs:247; Backend/Services/CustomerAuthService.cs','Program refuses Test SMS outside Development; full OTP, concurrency and enumeration review pending.'),
 'CUS-04':('BLOCKED — EXTERNAL DEPENDENCY','Backend/Services/SmsProviders.cs:64; Backend/Program.cs:254','Generic HTTP provider exists; real provider credentials and delivery acceptance unavailable.'),
 'FIN-05':('NEEDS VERIFICATION','Documentation/Project/ReleaseNotes/1.0.2-rc10.md','No verified gateway, signed webhook, reconciliation or live provider was established; requires source and provider validation.'),
 'SES-01':('PARTIALLY IMPLEMENTED','Backend/Services/CustomerSessionService.cs:77; Backend/Services/CustomerSessionService.cs:112','Start occurs before wallet debit; recovery exists, transactional payment reservation before unlock is not established.'),
 'SES-02':('BLOCKED — EXTERNAL DEPENDENCY','Backend/Tests/IntegrationTests/CustomerSessionPostgreSqlTests.cs:230','Physical unlock on a dedicated workstation has not been independently verified.'),
 'SES-03':('PARTIALLY IMPLEMENTED','Backend/Services/SessionActivationReconciler.cs:139; Backend/Services/SessionActivationReconciler.cs:171; Backend/Tests/IntegrationTests/CustomerSessionPostgreSqlTests.cs:257','Refund, cancellation and late-ack tests exist; refund failures enter REVIEW; no current PostgreSQL or real workstation test.'),
 'SES-04':('IMPLEMENTED — BUG FOUND','Backend/Services/CustomerSessionService.cs:293; Backend/Services/CustomerSessionService.cs:322; Backend/Services/CustomerSessionService.cs:334','Approved time can remain after wallet debit fails; staff are alerted to collect. P0 financial consistency gap.'),
 'RES-01':('IMPLEMENTED — TESTING PENDING','Backend/Data/Migrations/20261213120000_BookingOccupancyProtection.cs; Backend/Tests/IntegrationTests/BookingOccupancyPostgreSqlTests.cs:92','Migration and overlap tests exist; current isolated PostgreSQL execution pending.'),
 'RES-02':('IMPLEMENTED — TESTING PENDING','Backend/Services/StationOccupancy.cs:49; Backend/Tests/IntegrationTests/BookingOccupancyPostgreSqlTests.cs:112','Shared occupancy guard and boundary test exist; all call paths and current concurrent integration remain unverified.'),
 'RES-04':('PARTIALLY IMPLEMENTED','Client/LockScreen/ExtendSessionWindow.xaml; Client/LockScreen/ViewModels/CustomerExtensionViewModel.cs; Backend/Tests/IntegrationTests/CustomerSessionPostgreSqlTests.cs:428','Restriction UI and alternatives have source; live station transfer and physical acceptance remain pending.'),
 'UI-03':('IMPLEMENTED — TESTING PENDING','Client/LockScreen/MainWindow.xaml; Client/LockScreen/Styles/ElectricArena.xaml:8','Five requested colors present in WPF resources; design, artwork and physical displays not fully verified.'),
 'UI-05':('IMPLEMENTED — TESTING PENDING','Client/LockScreen/QuickHudWindow.xaml; Client/LockScreen/Services/GlobalHotkey.cs','Timer source exists; gameplay, multi-monitor and DPI acceptance pending.'),
 'UI-06':('IMPLEMENTED — TESTING PENDING','Client/LockScreen/Services/SessionWarningScheduler.cs:15; Client/Tests/SessionWarningSchedulerTests.cs','Required seven warning thresholds are defaults; current tests and physical behavior pending.'),
 'UI-08':('IMPLEMENTED — TESTING PENDING','Client/LockScreen/ExtendSessionWindow.xaml; Client/LockScreen/ViewModels/CustomerExtensionViewModel.cs','Source exists; actual popup and alternate station workflow need physical test.'),
 'UI-09':('BLOCKED — EXTERNAL DEPENDENCY','Documentation/Project/GCMS_MASTER_IMPLEMENTATION_TRACKER.md','Dedicated workstations, displays and games required for physical and performance evidence.'),
 'FNB-03':('IMPLEMENTED — TESTING PENDING','Backend/Controllers/FoodController.cs:66; Backend/Services/FoodImageProcessor.cs; Frontend/AdminDashboard/src/features/food/ProductPhotos.tsx','Image upload and processing source exists; full security and workflow testing pending.'),
 'FNB-04':('PARTIALLY IMPLEMENTED','Client/LockScreen/FoodMenuView.xaml; Client/LockScreen/ViewModels/CustomerFoodViewModel.cs','Menu source exists; variants/add-ons and connected behavior need verification.'),
 'FNB-05':('IMPLEMENTED — TESTING PENDING','Backend/Controllers/CustomerPortalController.cs:155; Backend/Services/FoodOrderService.cs','Order and checkout source exists; current race and payment tests not run.'),
 'FNB-07':('PARTIALLY IMPLEMENTED','Backend/Models/FoodEntities.cs:49; Frontend/AdminDashboard/src/features/food/pages/Kitchen.tsx','NEW, PREPARING, READY, DELIVERED, CANCELLED exist; distinct ACCEPTED state absent from inspected status model.'),
 'FNB-09':('IMPLEMENTED — TESTING PENDING','Backend/Services/FoodOrderService.cs; Backend/Tests/IntegrationTests/CustomerSessionPostgreSqlTests.cs','Transaction code exists; no current concurrent stock/refund test was executed.'),
 'BIL-03':('PARTIALLY IMPLEMENTED','Backend/Services/CustomerSessionService.cs:160; Backend/Services/CustomerSessionService.cs:186','Current bill source includes food; final invoice reconciliation and no double charge not established.'),
 'BIZ-01':('EXCLUDED FROM BUILD','Backend/GamingCafe.Api.csproj:25; Backend/GamingCafe.Api.csproj:28','Membership controller, service, model and migration excluded by default unless experimental flag is enabled.'),
 'OPS-01':('NEEDS VERIFICATION','Backend/Program.cs; Documentation/Project/ReleaseNotes/1.0.2-rc10.md','Search did not find a Dockerfile or UseForwardedHeaders in inspected project paths; full cloud architecture review pending.'),
 'SEC-02':('BLOCKED — EXTERNAL DEPENDENCY','Release/GCMS-1.0.2-rc9/RELEASE_STATUS.md; Client/Agent/Commands/CommandExecutor.cs:363','RC9 Setup is NotSigned; signing certificate and verified signed update workflow required.'),
 'QA-01':('PARTIALLY IMPLEMENTED','Documentation/Project/ReleaseNotes/1.0.2-rc8.md:45; Release/GCMS-1.0.2-rc8/SOURCE-MANIFEST.json','RC8 package exists and release notes report full integration 249/249; result is historical, not independently rerun.'),
 'QA-02':('BLOCKED — EXTERNAL DEPENDENCY','Release/GCMS-1.0.2-rc9/RELEASE_STATUS.md','Physical two-PC and cloud acceptance evidence not available.'),
}
from expanded_evidence import E
evidence.update(E)
rows=[]
for table in source.tables:
    for row in table.rows:
        cells=[c.text.replace('\n',' / ').strip() for c in row.cells]
        m=re.match(r'^((?:INF|NET|AGT|CUS|FIN|SES|RES|UI|FNB|BIL|BIZ|OPS|SEC|QA)-\d+)\s+(.*)', cells[0]) if cells else None
        if m and len(cells)>=3:
            ident,desc=m.groups(); status,loc,remaining=evidence.get(ident,('NEEDS VERIFICATION','Not independently traced','Trace source, API, DB, UI, authorization, tests and physical acceptance; do not infer status from prior report.'))
            rows.append(dict(id=ident,description=desc,previous=cells[1],previous_evidence=cells[2],status=status,location=loc,remaining=remaining))
assert len(rows)==len({r['id'] for r in rows}) and len(rows)>50
counts=Counter(r['status'] for r in rows)
header = '# GCMS source audit and development work allocation\n\nAudit date: 14 December 2026. The supplied baseline is inventoried and traced to available source; some detailed behaviors remain unverified. “Needs verification” is not a failure or a claim of completion. Automated and physical acceptance are separate. No application changes were made.\n\n'
base = f'Repository: `{root}`; branch `Dev-roo`; HEAD `f70c54d87f5b514c71b3f0f8a72752cc6926944f`. At start: 235 status entries, including 168 untracked, six stashes, no unmerged paths. Source-only SHA-256 `{fingerprint}` over {count} Git-tracked/unignored paths, excluding generated audit directory and report; ignored files, including actual .env files, are excluded. This scope differs from a release build output exclusion. RC9 manifest fingerprint `9D05D79AC34DA81309031F50338870386D04FBF56CCE8ECEFD226BB61689F52F`. The two differ, so this is not the RC9 source snapshot.\n'
summary=header+base+f'\nBaseline inventory: {len(rows)} unique IDs; '+', '.join(f'{k}: {v}' for k,v in sorted(counts.items()))+'. These are baseline-ID counts, not complete product scope or a percentage. The original 78-section master prompt was not located and its full inventory cannot be asserted.\n\nRC9 is latest packaged candidate found; Setup file version 1.0.2.9, SHA-256 `7B97B70215E4BE7E383D90307FA4AD0EA736BDCF1EFEA642762A5B416A15C406`, Authenticode NotSigned. RC10 notes describe source changes and tests pending; no RC10 package was found. RC8 notes report historical 249/249 PostgreSQL tests and RC8 package exists; neither establishes current results. Latest actual binary or physical verification was not independently identified. Thirty migration source files were counted; the experimental membership migration is excluded from the default build, leaving 29 in the RC9 manifest.\n\nP0: self-service extension approves time before wallet debit; failure path explicitly retains time and asks for counter payment. Failed unlock recovery exists but no current live physical proof establishes money and workstation safety. Unsigned artifacts and physical acceptance remain open. Do not use with paying customers.\n'
matrix=header+'Baseline report IDs only; original 78-section prompt and every button were not fully verified. Prior statuses are claims in the supplied report. Automated and physical tests are **not independently passed** unless explicitly stated in test results.\n\n'
for r in rows:
    matrix+=f"## {r['id']} — {r['description']}\n\nPrevious: {r['previous']}. Current: **{r['status']}**.\n\nEvidence: `{r['location']}`.\n\nRemaining: {r['remaining']}\n\nPrevious report evidence: {r['previous_evidence']}\n\nAPI, entity/migration, UI, authorization and test linkage: only as identified by evidence above; other dimensions need verification. Physical status: not independently verified. Priority/owner: determine from work packages in 08 and 09.\n\n"
admin=header+'A complete button audit has not been performed. `Frontend/AdminDashboard/src/App.tsx:550` maps routes; `Backend/Controllers/FoodController.cs:19` defines food routes and role authorization. Kitchen source exists at `Frontend/AdminDashboard/src/features/food/pages/Kitchen.tsx`; it was not exercised. Enumerate every route, action, API, permission, DB change and failure state before acceptance. No button is classified passed by this audit. Preserve the Admin theme.\n'
wpf=header+'`Client/LockScreen/Styles/ElectricArena.xaml:8` contains all five specified colors; `MainWindow.xaml`, `QuickHudWindow.xaml`, `ExtendSessionWindow.xaml`, `FoodMenuView.xaml` and associated view models exist. `SessionWarningScheduler.cs:15` contains the seven requested defaults. No interactive screenshots, gameplay, DPI, multi-monitor, resource usage, real food purchase or physical station acceptance were performed. Source existence is not proof of functional completion.\n'
agent=header+'The Agent journals execution and retries acknowledgements (`Client/Agent/Agent/AgentWorkerService.cs:488`, `:537`, `:742`). `Client/Agent/Commands/CommandExecutor.cs:130` lists handlers for status, power, lock/unlock, messages, maintenance, configuration, close, update and launch. Wake is explicitly unsupported by a running Agent at :171; backend Wake-on-LAN needs separate verification. Start/pause/resume/end/timer command cases return FAILED at :407 because session state travels separately; this does not establish a session API defect. Per-action authorization, actual execution, retries and physical outcomes remain unverified. Do not execute power or kiosk operations on the developer machine.\n'
bugs=header+'## F-01 — P0: time granted before successful payment\n\n`Backend/Services/CustomerSessionService.cs:293` approves the extension before `:322` debits the wallet; on failure `:334–337` reports that extra time was added and asks the customer to pay at the counter. This is a confirmed code-path financial consistency gap, not a claim of observed production loss. Reproduce using a forced debit failure in an isolated database. Design an atomic or recoverable authorization/settlement protocol, reconcile existing unpaid invoices and test concurrent retries and restarts.\n\n## F-02 — P1: kitchen state gap\n\n`Backend/Models/FoodEntities.cs:49` defines NEW, PREPARING, READY, DELIVERED and CANCELLED; there is no separate ACCEPTED state required by the baseline. Confirm operational semantics and add a distinct state only if required, with migrations and transition tests.\n\n## F-03 — P0 release gate: unsigned candidate\n\nRC9 Setup Authenticode is NotSigned and the release status reports 33 unsigned/invalid artifacts. Commercial deployment requires signed, verified artifacts. This is a packaging finding, not a claim that the live system was compromised.\n\n## Risk requiring investigation\n\n`Backend/Services/SessionActivationReconciler.cs:162` selects an unlock by device, actor and time window; assess whether a distinct activation can correlate to the wrong command under overlapping or delayed operations. No exploit or failure has been confirmed. Certificate callbacks include strict diagnostic validation and a pairing retrieval path; a comprehensive TLS bypass audit was not completed.\n'
tests=header+'Current checks: `npm.cmd run lint` — exit 0; `node .\\node_modules\\typescript\\bin\\tsc --noEmit` — exit 0. The initial `npm.cmd test -- --reporter=dot` startup failed because esbuild could not read a parent directory in the sandbox; a later `--configLoader runner` run executed the suite (results below). Initial PowerShell npm/npx invocations were blocked by execution policy; `.cmd` and direct node avoid changing policy.\n\n`dotnet test Backend\\Tests\\BackendTests\\GamingCafe.Api.Tests.csproj --artifacts-path Documentation\\Project\\Audit\\test-artifacts --filter "FullyQualifiedName~CustomerAuthRulesTests|FullyQualifiedName~StationOccupancyRulesTests|FullyQualifiedName~TimerSettingsTests" -p:RestoreIgnoreFailedSources=true --verbosity quiet` — 37 passed, 0 failed, 0 skipped. Full Backend using the same isolated build and `--no-build --no-restore` — 416 passed, 1 failed, 0 skipped. The failing GcmsSettingsTests.TheApi_StartsOnLocalhost_FromItsOwnDotEnv_EvenWithAStaleLanApproval also failed on a focused rerun; logs show missing or unavailable development HTTPS certificate and a DPAPI cryptographic error. This is an environment-dependent test failure, not enough evidence to confirm a product regression.\n\n`dotnet test Backend\\Tests\\SecurityTests\\GamingCafe.SecurityTests.csproj --artifacts-path Documentation\\Project\\Audit\\test-artifacts -p:RestoreIgnoreFailedSources=true --verbosity quiet` — 27 passed, 2 failed. A focused rerun confirmed failures importing a PKCS#12 key and provisioning a certificate. The provisioning test attempted a CurrentUser certificate-store installation despite the audit restriction; it reported installation failed. No further certificate-provisioning tests were run. The outcome cannot establish whether any unrelated store state was changed; no manual store change was performed.\n\nRestore vulnerability metadata could not reach nuget.org (NU1900). Historical RC8/RC9 counts are claims about those candidates, not current results. PostgreSQL integration, physical, provider, signing, full secret audit, complete dependency audits and full builds remain pending. No production database, privileged setup, firewall or kiosk policies were used.\n'
backlog=header+'''All work and effort estimates are proposals; team lead approval required. Estimates exclude waiting for hardware/provider credentials, source review of unknowns, and integration rework.

- WP01 / P0 / Roopesh / 3–8 developer-days: make extension and wallet settlement atomic or explicitly reserved; protect retry, restart and accounting. Evidence F-01. Accept: forced debit failure never grants uncollectable time; ledger and expiry reconcile under concurrency. Coordinate session, wallet and DB ownership.
- WP02 / P0 / Roopesh + Karthik / 4–10 days: correlate activation to an exact command; verify refund, late ACK, cancellation, offline and restart behavior on isolated PostgreSQL and authorized PC2. Acceptance: no duplicate money movement or access after cancellation, including unknown device state. Confirm findings before changing existing recovery.
- WP03 / P0 / Karthik / 5–12 days: verify and finish installer upgrade/repair/rollback, certificate-code pairing, Agent command outcomes, recovery and supported kiosk. Gate activation on demonstrated independent admin recovery; signed update depends on approved certificate.
- WP04 / P1 / Amrutha / 4–10 days: exercise existing WPF screens, HUD, warnings, reservation popup and food flow; address only verified gaps. Test resolutions, DPI, multi-monitor and game performance. Coordinate API contracts with Roopesh and Jagadesh.
- WP05 / P1 / Jagadesh / 6–15 days: food workflow and kitchen state/permissions, stock/refund races, current and final invoice integration. Preserve existing food/wallet services. Requires stable ledger contract, approved billing rules and tests.
- WP06 / P1 / Jagadesh with Roopesh review / 8–20 days: CRM, excluded memberships and reports; identify scope, migration, entitlement idempotency and accounting behavior before implementation. No separate wallet engine.
- WP07 / P1 / Roopesh / 6–15 days: audit and prepare single-cafe cloud architecture, TLS, proxy, storage, secret injection, monitored backups and verified restore. External infrastructure separate.
- WP08 / P1 / Karthik + QA / 4–10 days: exact source build and complete tests, package checksum and signing, PC2 and offline/reboot acceptance. Add SMS/gateway sandbox and physical provider verification when available.
- WP09 / P1 / team / unknown until traced: finish every baseline ID and original 78-section scope; enumerate every Admin and WPF action, endpoints, DB, role enforcement, positive/negative tests and physical/provider evidence. Re-estimate after tracing.
'''
allocation=header+'Suggested only; no claims about actual skill or ownership. Roopesh owns WP01, WP02 backend and WP07; Karthik owns WP03, workstation side of WP02 and WP08; Amrutha owns WP04 and WPF part of WP05; Jagadesh owns WP05 and WP06. WP04 and cloud design can proceed in parallel with financial safety; integration uses shared contracts. Roopesh is sole integration owner for session/wallet/occupancy, Jagadesh consumes reviewed APIs; migrations require one coordinated sequence. All estimates are ranges in 08; validation, hardware and providers may extend them. No assignment is approved.\n'
readiness=header+'Local development: CONDITIONAL GO for isolated development only; lint/typecheck passed, one Backend and two Security tests failed in this environment. Two-PC internal testing: CONDITIONAL GO after authorized dedicated PC, recovery plan, backups and correct isolated configuration; no paid usage. Local production: NO-GO. Cloud staging: NO-GO until architecture, safe environment and deployment are verified. Cloud production: NO-GO. Paying-customer usage: NO-GO.\n\nMandatory gates: exact source build and full automated suite; database migration and isolated backup restore; signed package; RC4 right/wrong verification code and separate enrollment; PC2 installation/repair/rollback and recovery; every Agent command and offline/reboot; real OTP; failed unlock compensation including late ACK; reservation 25-minute boundary and concurrency; WPF timer and kiosk; food/stock/refund; final invoice and no double charge; payment gateway webhook/reconciliation; RBAC/security; monitoring/cloud restore; real provider delivery. All are open unless independently documented on final candidate.\n\nThe Word document was structurally validated; visual rendering was not available through the bundled document renderer, so page layout has not been visually verified.\n'
summary += '\nFurther source review confirmed that analytics hard-codes wallet top-up and cash-wallet inflow to zero, and registration distinguishes already-used usernames and mobile numbers. RC9 checksum verification: 963 of 963 listed paths match; this establishes integrity against that manifest, not authenticity or secret absence.\n'
bugs += '''\n## F-04 — P0: wallet reporting is hard-coded to zero

`Backend/Services/ReportingAndAnalyticsService.cs:128`, `:136`, `:145`, and `:240` provide zero for wallet top-ups, cash-wallet inflow, method wallet top-ups and customer wallet liability. `Backend/Controllers/WalletController.cs:49` provides top-ups and `ReportsController.cs:61–81` exposes the analytics/CSV, so a nonzero recharge can be omitted from reported cash and liability. Create a known ledger with cash recharge, wallet spend and refund in an isolated database; reconcile cash movement, liability, sales and expense separately and avoid double counting recharge as sales. `Backend/Tests/BackendTests/GamingCafe.Api.Tests.csproj` excludes Phase3BusinessOpsTests.cs by default; do not assume that excluded tests cover the current reporting path.

## F-05 — P1: registration account enumeration

`Backend/Services/CustomerAuthService.cs:104–107` distinguishes username-taken from mobile-registered before OTP proof. `Backend/Controllers/CustomerPortalController.cs:15–16, 41` limits the surface to a device token and applies request throttling, but a person using an approved station can still learn account existence. Assess the privacy tradeoff; use equivalent responses or ownership proof and test repeated requests, timing, usability and recovery without weakening duplicate prevention.

## Test stability

Frontend full suite had one navigation failure but the same test passed individually. The Backend startup and two Security failures involved unavailable developer certificate, DPAPI or certificate storage. These outcomes need a correctly provisioned disposable test environment; they are not sufficient evidence of application regressions.
'''
tests += '''\n## Additional current runs

`npm.cmd test -- --configLoader runner --reporter=dot`: 518 passed, 1 failed, 47 files, exit 1. Focused rerun `npm.cmd test -- --configLoader runner AdminDashboard/src/App.navigation.test.tsx -t 'opening / directly as Owner' --reporter=dot --silent`: 1 passed, 122 skipped. Do not count that rerun as a separate additional product test.

`dotnet test Client/Tests/GamingCafe.Agent.Tests.csproj --artifacts-path Documentation/Project/Audit/test-artifacts --filter 'FullyQualifiedName~CustomerExtensionViewModelTests|FullyQualifiedName~SessionWarningSchedulerTests|FullyQualifiedName~CustomerFoodViewModelTests|FullyQualifiedName~CustomerBillViewModelTests' -p:RestoreIgnoreFailedSources=true --verbosity quiet`: 24 passed. These use focused view-model and scheduler scenarios, not installed workstation behavior. WPF build emitted nullability warnings; vulnerability metadata was unavailable.

`python Documentation/Project/Audit/verify_package.py`: RC9 checksum list 963 listed, 963 matching, zero missing or mismatched. It did not check unlisted files, package authenticity or secrets. No release was rebuilt.
'''
backlog += '''\n- WP10 / P0 / Roopesh with Jagadesh / 3–8 days: correct wallet cash inflow, liability and analytics using authoritative ledger data. Deliver a documented accounting mapping and isolated database reconciliation tests for recharge, session spend, food spend, refund and cash shift. Coordinate shared reports and wallet schema; no duplicate ledger.
- WP11 / P1 / Jagadesh with Roopesh security review / 2–5 days: remove customer identity enumeration at registration while preserving duplicate prevention and a usable recovery path. Add approved-device negative, rate-limit, timing and concurrency tests.
- WP12 / P1 / Jagadesh and Amrutha / 2–5 days: confirm whether kitchen requires explicit ACCEPTED state, agree transitions and event DTO, update existing service/UI if necessary and test permissions, cancellation and player notification.
- WP13 / P1 / Roopesh and Jagadesh / 4–10 days: final invoice includes correctly snapped food, payments, refund and paid/due totals; test session expiry with outstanding orders and preserve historical invoices. Agree tax and revenue policy with owner.
- WP14 / P1 / Karthik and QA / 2–5 days: independently run exact release on disposable PC2, prove offline expiry, late unlock, service recovery, safe kiosk rollback and every remote command. Record observed outcomes, not delivery alone.
'''
allocation += '\nAdditional proposals: Roopesh owns WP10 accounting integration with Jagadesh as reviewer; Jagadesh leads WP11 and WP12 with Roopesh and Amrutha reviewing security and player UI; Roopesh/Jagadesh jointly specify WP13 with a single session/wallet integration owner. Karthik and QA lead WP14 on authorized hardware. Estimates are non-additive and assume existing services can be reused.\n'
# Reserve the supplied report's WP01–WP12 meanings; audit backlog IDs are distinct.
backlog=backlog.replace('WP','AUD-')
allocation=allocation.replace('WP','AUD-')

# Enumerate static button declarations, preserving an explicit verification boundary.
admin_candidates=[]
for p in sorted((root/'Frontend/AdminDashboard/src').rglob('*.tsx')):
    if re.search(r'\.(test|spec)\.tsx$',p.name): continue
    for n,line in enumerate(p.read_text(encoding='utf-8').splitlines(),1):
        if re.search(r'<(?:button|Button)\b',line):
            admin_candidates.append((str(p.relative_to(root)).replace('\\','/'),n,' '.join(line.strip().split())[:240]))
admin += f'\n## Static action inventory ({len(admin_candidates)} declarations)\n\nA declaration can represent multiple rendered buttons or none. Labels, route context, API, authorization and outcomes require manual trace; this is not a claim that every button was exercised. Shared controls and dynamically constructed actions may not be included.\n\n'
for path,n,line in admin_candidates: admin += f'- `{path}:{n}` — `{line}` — NEEDS VERIFICATION.\n'
wpf_candidates=[]
for p in sorted((root/'Client/LockScreen').glob('*.xaml')):
    for n,line in enumerate(p.read_text(encoding='utf-8').splitlines(),1):
        if re.search(r'<Button\b',line): wpf_candidates.append((str(p.relative_to(root)).replace('\\','/'),n,' '.join(line.strip().split())[:200]))
wpf += f'\n## Static WPF action inventory ({len(wpf_candidates)} declarations)\n\nDeclarative controls only; no physical execution is implied.\n\n'
for path,n,line in wpf_candidates: wpf += f'- `{path}:{n}` — `{line}` — NEEDS VERIFICATION.\n'

from report_supplement import SECTIONS
supplement=header
for title,body in SECTIONS: supplement += f'## {title}\n\n{body}\n\n'
(out/'11_MODULE_AUDIT_AND_ACCEPTANCE.md').write_text(supplement,encoding='utf-8')

# Preserve the user's explicit scope checklist as an unassessed-detail register, without treating it as the missing specification.
request=Path(r'C:\Users\Roope\.codex\attachments\cde52c84-750f-4e5b-a1e7-210c99dabd31\Pasted text.txt').read_text(encoding='utf-8')
scope=[]; active=None
for line in request.splitlines():
    match=re.match(r'^## (\d+)\. (.+)$',line)
    if match:
        number=int(match.group(1)); active=match.group(2) if 6 <= number <= 23 else None
    elif active and line.startswith('- '): scope.append((active,line[2:]))
scope_text=header+'These are explicit requested checks from sections 6–23, not a substitute for the unavailable original 78-section specification. Each item is an acceptance checklist; the baseline matrix and module audit state what evidence was actually obtained. Absence of a pass is not a finding of failure.\n\n'
last=None
for category,item in scope:
    if category != last: scope_text += f'## {category}\n\n'; last=category
    scope_text += f'- [ ] {item}\n'
(out/'12_REQUESTED_SCOPE_CHECKLIST.md').write_text(scope_text,encoding='utf-8')
docs=[('01_EXECUTIVE_SUMMARY.md',summary),('02_COMPLETE_FEATURE_MATRIX.md',matrix),('03_ADMIN_BUTTON_AUDIT.md',admin),('04_WPF_CLIENT_AUDIT.md',wpf),('05_AGENT_COMMAND_AUDIT.md',agent),('06_BUGS_AND_SECURITY_FINDINGS.md',bugs),('07_AUTOMATED_TEST_RESULTS.md',tests),('08_PENDING_DEVELOPMENT_TASKS.md',backlog),('09_DEVELOPER_WORK_ALLOCATION.md',allocation),('10_PRODUCTION_READINESS.md',readiness)]
for name, content in docs: (out/name).write_text(content,encoding='utf-8')

d=Document(); sec=d.sections[0]; sec.page_width=Cm(21); sec.page_height=Cm(29.7); sec.top_margin=Cm(2.3); sec.bottom_margin=Cm(2.3); sec.left_margin=Cm(2.3); sec.right_margin=Cm(2.3)
styles=d.styles
for sty in ['Normal','Title','Heading 1','Heading 2']:
    styles[sty].font.name='Times New Roman'
styles['Normal'].font.size=Pt(10.5); styles['Normal'].paragraph_format.space_after=Pt(5)
footer=sec.footer.paragraphs[0]; footer.alignment=2; footer.add_run('GCMS audit | Page ')
fld=OxmlElement('w:fldSimple'); fld.set(qn('w:instr'),'PAGE'); footer._p.append(fld)
sec.header.paragraphs[0].text='GCMS | Provisional source audit'
d.add_heading('GCMS source audit and work allocation',0)
d.add_paragraph('Source audit, evidence, acceptance gaps and proposed allocation — 14 December 2026')
d.add_paragraph('Standalone Gaming Cafe Management System | Decision support for the development team')
d.add_paragraph('Evidence boundary: this report covers the available baseline, source and test results. Individual actions and physical/provider acceptance are not certified by static inventories. The separately referenced 78-section prompt was not located.')
d.add_page_break(); d.add_heading('Contents',level=1)
titles=['Executive summary and source baseline','Prior report comparison and requirement inventory','Admin routes and actions','Gamer PC WPF','Agent and remote commands','Bugs and security findings','Automated test evidence','Pending development work','Proposed developer allocation','Production readiness and release gates']
for title in titles: d.add_paragraph(title,style='List Bullet')
for title,_ in SECTIONS: d.add_paragraph(title,style='List Bullet')
d.add_paragraph('Requested scope checklist',style='List Bullet')
for title,(_,content) in zip(titles,docs):
    d.add_page_break(); d.add_heading(title,level=1)
    if title.startswith('Prior report'):
        d.add_paragraph('Each baseline requirement is retained below. Untraced dimensions remain unknown. See the supporting matrix for prior report detail.')
        for r in rows:
            d.add_heading(r['id']+' — '+r['description'],level=2)
            d.add_paragraph('Previous: '+r['previous']+'; current: '+r['status']+'.')
            d.add_paragraph('Evidence: '+r['location']+'. '+r['remaining'])
            d.add_paragraph('Prior report: '+r['previous_evidence']+' Automated and physical acceptance: see test and release-gate sections.')
        continue
    for line in content.splitlines():
        line=line.strip()
        if not line or line.startswith('# GCMS source audit'): continue
        if line.startswith('## '): d.add_heading(line[3:],level=2)
        elif line.startswith('- '): d.add_paragraph(line[2:],style='List Bullet')
        else: d.add_paragraph(line.replace('**','').replace('`',''))
for title,body in SECTIONS:
    d.add_page_break(); d.add_heading(title,level=1); d.add_paragraph(body)
d.add_page_break(); d.add_heading('Requested scope checklist',level=1)
d.add_paragraph('Explicit checks from the task, reproduced as an acceptance register. An unchecked item is not necessarily missing; see the evidence in the baseline inventory and module sections. The original 78-section specification was not found.')
last=None
for category,item in scope:
    if category != last: d.add_heading(category,level=2); last=category
    d.add_paragraph(item,style='List Bullet')
d.save(docpath)
check=Document(docpath)
assert len(check.paragraphs)>100 and abs(check.sections[0].page_width.cm-21)<0.01
print(json.dumps({'rows':len(rows),'counts':dict(counts),'fingerprint':fingerprint,'paths':count,'docx':str(docpath),'paragraphs':len(check.paragraphs)},ensure_ascii=False))
