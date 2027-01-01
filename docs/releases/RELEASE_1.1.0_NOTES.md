# TestForge 1.1.0

Local CI/CD and advanced testing. See the [changelog](../../CHANGELOG.md) and the
[acceptance report](RELEASE_1.1.0_ACCEPTANCE_REPORT.md).

## Before upgrading

- The API and dashboard now require a token: use `testforge open` or `testforge token`. Scripts that call the API must
  send `Authorization: Bearer <token>`.
- The database is migrated at first start; 1.0.x data is kept. Back up first with `testforge backup`.

## Downloads

Windows x64 installer and portable zip; Linux x64 tar.gz, .deb and AppImage. Builds are not signed.
