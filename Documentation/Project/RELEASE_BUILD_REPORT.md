# Release build report

Release target: a new timestamped directory such as `Release/GamingCafe-Production-20261202-153000`, or `Release/GCMS-<label>-<timestamp>` when the build is given `-ReleaseLabel <label>` (for example `1.0.1-rc1`). Existing release directories are preserved and must not be relabelled as a new release.

The build publishes self-contained win-x64 Server, Client Agent, Lock Screen, and Agent Setup artifacts; packages the frontend in `Server/wwwroot`; includes an explicit self-contained EF migration bundle; omits `appsettings.Development.json` and the development administrator seed; and emits `SHA256SUMS.txt` after all artifacts are written. The migration bundle is never invoked by startup or installation.

Production configuration is generated only by `Install-Server.ps1`, which requires HTTPS, certificate selection, PostgreSQL settings, and a randomly generated JWT signing secret. First administrator creation is an explicit elevated interactive server command. Checksums must be verified before deployment.

The builder refuses to overwrite an existing release directory; requires a .NET 10 SDK before it creates output; passes the just-published Agent payload to the Setup Wizard; checks the real `GamingCafeAgentSetup-x64.exe` output; packages the Agent connection template; validates x64 PE artifacts; removes `appsettings.Development.json`; rejects development seed/settings/private-key patterns in production configuration; then generates and re-verifies `SHA256SUMS.txt`.

## Release preflight and provenance

The builder requires the .NET 10 SDK and EF CLI, Node/npm with the locked
frontend dependencies, and the win-x64 runtime assets. It records the full
Git base commit, whether the working tree is dirty, and a SHA-256 fingerprint
of Git-tracked and unignored untracked source paths and their on-disk contents
in `SOURCE-MANIFEST.json`. The builder compares source fingerprints before and
after packaging. The fingerprint does not cover ignored files, external
dependencies, or environment inputs. Review those inputs separately on the
controlled build host. `SHA256SUMS.txt` covers every packaged file except
itself, including the source manifest.

`RELEASE-MANIFEST.json` is the one record of what the package is made from. It holds
the release label, the classification (`unsigned internal testing candidate` unless
every packaged executable and PowerShell script passed Authenticode validation), the
source commit and working-tree fingerprint, the .NET, EF, Node and npm versions, and for
the Backend API, migration bundle, Client Agent, Lock Screen (which contains the kiosk
components and the Recovery Center), setup wizard and `GCMS-Client-Setup.exe` the file
version, product version, size, SHA-256 and Authenticode status. It also holds a digest of
the Admin dashboard build, a digest of the database scripts with the migration order,
and the SHA-256 of every deployment script. Physical acceptance is recorded in it as
`PENDING`. It contains no absolute paths, host names, credentials, keys, backups or device
identity files, and the content check scans it like every other file. The label is a
package label; assembly versions are not rewritten, so the manifest records the versions
the binaries really carry.

The offline migration gate compares the embedded API resources for scripts
06 (branch), 07 (stations), 08 (outbox and maintenance), and 09 (enrollment
revision) against the packaged SQL files. It generates EF migration SQL with
a non-routable placeholder database hostname and checks the migration history
order and required DDL. This is a packaging check. An approved restore and a
clean target are still needed to exercise the bundle executable.

The recursive package scan rejects known development, identity and key files,
loopback and in-memory database configuration, recognized plaintext secret
assignments, connection strings, PEM private keys, and common token formats.
Placeholder-only configuration templates are supported. Operational examples
in documentation are excluded from the generic endpoint and connection
patterns. Findings report relative paths and categories without printing
matched content. Pattern matching cannot establish that a release is
secret-free. Unrecognized names, encoded or split values, generated secrets,
unusual file encodings, and contents of binaries, archives, images or Office
documents require separate review or scanning on the release host.

Verification labels are finalized only after the build command, test suite, package inspection, isolated PostgreSQL migration, and any local TLS/WSS run complete. Physical two-PC acceptance is deliberately reported separately and cannot be inferred from this build.
