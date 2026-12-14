# GCMS source audit and development work allocation

Audit date: 14 December 2026. The supplied baseline is inventoried and traced to available source; some detailed behaviors remain unverified. “Needs verification” is not a failure or a claim of completion. Automated and physical acceptance are separate. No application changes were made.

Current checks: `npm.cmd run lint` — exit 0; `node .\node_modules\typescript\bin\tsc --noEmit` — exit 0. The initial `npm.cmd test -- --reporter=dot` startup failed because esbuild could not read a parent directory in the sandbox; a later `--configLoader runner` run executed the suite (results below). Initial PowerShell npm/npx invocations were blocked by execution policy; `.cmd` and direct node avoid changing policy.

`dotnet test Backend\Tests\BackendTests\GamingCafe.Api.Tests.csproj --artifacts-path Documentation\Project\Audit\test-artifacts --filter "FullyQualifiedName~CustomerAuthRulesTests|FullyQualifiedName~StationOccupancyRulesTests|FullyQualifiedName~TimerSettingsTests" -p:RestoreIgnoreFailedSources=true --verbosity quiet` — 37 passed, 0 failed, 0 skipped. Full Backend using the same isolated build and `--no-build --no-restore` — 416 passed, 1 failed, 0 skipped. The failing GcmsSettingsTests.TheApi_StartsOnLocalhost_FromItsOwnDotEnv_EvenWithAStaleLanApproval also failed on a focused rerun; logs show missing or unavailable development HTTPS certificate and a DPAPI cryptographic error. This is an environment-dependent test failure, not enough evidence to confirm a product regression.

`dotnet test Backend\Tests\SecurityTests\GamingCafe.SecurityTests.csproj --artifacts-path Documentation\Project\Audit\test-artifacts -p:RestoreIgnoreFailedSources=true --verbosity quiet` — 27 passed, 2 failed. A focused rerun confirmed failures importing a PKCS#12 key and provisioning a certificate. The provisioning test attempted a CurrentUser certificate-store installation despite the audit restriction; it reported installation failed. No further certificate-provisioning tests were run. The outcome cannot establish whether any unrelated store state was changed; no manual store change was performed.

Restore vulnerability metadata could not reach nuget.org (NU1900). Historical RC8/RC9 counts are claims about those candidates, not current results. PostgreSQL integration, physical, provider, signing, full secret audit, complete dependency audits and full builds remain pending. No production database, privileged setup, firewall or kiosk policies were used.

## Additional current runs

`npm.cmd test -- --configLoader runner --reporter=dot`: 518 passed, 1 failed, 47 files, exit 1. Focused rerun `npm.cmd test -- --configLoader runner AdminDashboard/src/App.navigation.test.tsx -t 'opening / directly as Owner' --reporter=dot --silent`: 1 passed, 122 skipped. Do not count that rerun as a separate additional product test.

`dotnet test Client/Tests/GamingCafe.Agent.Tests.csproj --artifacts-path Documentation/Project/Audit/test-artifacts --filter 'FullyQualifiedName~CustomerExtensionViewModelTests|FullyQualifiedName~SessionWarningSchedulerTests|FullyQualifiedName~CustomerFoodViewModelTests|FullyQualifiedName~CustomerBillViewModelTests' -p:RestoreIgnoreFailedSources=true --verbosity quiet`: 24 passed. These use focused view-model and scheduler scenarios, not installed workstation behavior. WPF build emitted nullability warnings; vulnerability metadata was unavailable.

`python Documentation/Project/Audit/verify_package.py`: RC9 checksum list 963 listed, 963 matching, zero missing or mismatched. It did not check unlisted files, package authenticity or secrets. No release was rebuilt.
