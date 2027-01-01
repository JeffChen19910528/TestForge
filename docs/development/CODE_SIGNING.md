# Code signing

`scripts\package.ps1` has three signing modes.

| Mode | Certificate | Timestamp | Label |
|---|---|---|---|
| `Development` (default) | none | none | Unsigned / Development Build |
| `Internal` | any valid code signing PFX, typically self-signed | optional | Internal / Self-Signed Build |
| `Production` | a currently valid certificate chaining to a public root | required (RFC 3161) | Production Signed |

The label is written into the installer's file description, `build-info.json` in the application directory and
`TestForge-<version>-BUILD-INFO.json` next to the artifacts.

## Parameters and environment variables

| Parameter | Environment variable |
|---|---|
| `-SigningMode` | `TESTFORGE_SIGNING_MODE` |
| `-CertificatePath` | `TESTFORGE_CERT_PATH` |
| `-CertificatePassword` (SecureString) | `TESTFORGE_CERT_PASSWORD` |
| `-TimestampUrl` | `TESTFORGE_TIMESTAMP_URL` |

Never put a certificate or password in the repository. `*.pfx`, `*.p12`, `*.key`, `*.cer` and `artifacts/` are ignored by Git.

## Commands

```
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
powershell -ExecutionPolicy Bypass -File scripts\package.ps1                      # Development

$env:TESTFORGE_CERT_PASSWORD = '<a password of your choice>'
powershell -ExecutionPolicy Bypass -File scripts\signing\new-test-certificate.ps1
$env:TESTFORGE_CERT_PATH = "$PWD\artifacts\signing\testforge-internal.pfx"
powershell -ExecutionPolicy Bypass -File scripts\package.ps1 -SigningMode Internal -TimestampUrl http://timestamp.digicert.com

powershell -ExecutionPolicy Bypass -File scripts\package.ps1 -SigningMode Production -CertificatePath <real.pfx> -TimestampUrl <your CA's RFC 3161 URL>
```

`testforge.exe`, `testforge.dll`, the `TestForge.*.dll` files, the installer and the uninstaller are signed with SHA-256.
Third-party files keep their publishers' signatures. `signtool.exe` comes from the NuGet package
`Microsoft.Windows.SDK.BuildTools` and its Microsoft signature is checked before use.

While signing, the key is imported into your personal store (which grants no trust) and removed afterwards,
so the password never appears on a command line.

## What Production checks

Before anything is produced: private key present, validity dates, Code Signing usage, not self-signed, a chain that
builds with online revocation checking and ends in a root distributed by Windows. After signing: Windows reports the
signature `Valid`, the timestamp is present and `signtool verify /pa /all /tw` succeeds. Any failure leaves nothing
in `artifacts\installer`.

Certificates whose key lives on a hardware token or cloud HSM cannot be exported to PFX and are **not supported** by
this script.

## Trusting an Internal certificate (optional)

This **changes what the computer trusts** for your account: anything signed with that key is then accepted.

```
powershell -File scripts\signing\trust-certificate.ps1 -CertificatePath testforge-internal.cer -IUnderstandThisChangesTrust
powershell -File scripts\signing\trust-certificate.ps1 -CertificatePath testforge-internal.cer -Remove
```

Without the switch nothing is changed. No build or test script runs it for you.

## Signing, trust and SmartScreen are three different things

- A **signature** shows who signed a file and that it was not altered.
- **Certificate trust** decides whether Windows accepts that signer. A self-signed certificate is trusted only where
  someone installed it.
- **SmartScreen reputation** is Microsoft's judgement about a downloaded file or publisher. Neither an unsigned nor a
  self-signed build removes its warning, and a newly issued public certificate may still show one until reputation builds.

TestForge's scripts never change SmartScreen, Defender or other security settings.
