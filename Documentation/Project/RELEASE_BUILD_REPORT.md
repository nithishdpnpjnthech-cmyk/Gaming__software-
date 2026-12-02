# Release build report

Release target: a new timestamped directory such as `Release/GamingCafe-Production-20261202-153000`. Existing release directories are preserved and must not be relabelled as a new release.

The build publishes self-contained win-x64 Server, Client Agent, Lock Screen, and Agent Setup artifacts; packages the frontend in `Server/wwwroot`; includes an explicit self-contained EF migration bundle; omits `appsettings.Development.json` and the development administrator seed; and emits `SHA256SUMS.txt` after all artifacts are written. The migration bundle is never invoked by startup or installation.

Production configuration is generated only by `Install-Server.ps1`, which requires HTTPS, certificate selection, PostgreSQL settings, and a randomly generated JWT signing secret. First administrator creation is an explicit elevated interactive server command. Checksums must be verified before deployment.

The builder refuses to overwrite an existing release directory; requires a .NET 10 SDK before it creates output; passes the just-published Agent payload to the Setup Wizard; checks the real `GamingCafeAgentSetup-x64.exe` output; packages the Agent connection template; validates x64 PE artifacts; removes `appsettings.Development.json`; rejects development seed/settings/private-key patterns in production configuration; then generates and re-verifies `SHA256SUMS.txt`.

Current status: **BLOCKED**. This workspace has no .NET SDK, so .NET source/tests cannot be rerun and a fresh executable release/checksum manifest cannot be produced. The builder preflight was run and correctly stopped without creating an output directory. The frontend tests (2) and production build passed. The existing candidate must not be installed because it predates these fixes and lacks release-gate evidence.

Verification labels are finalized only after the build command, test suite, package inspection, isolated PostgreSQL migration, and any local TLS/WSS run complete. Physical two-PC acceptance is deliberately reported separately and cannot be inferred from this build.
