# Local authentication

The API listens on loopback only, and since 1.1.0 every `/api` request except health, sign-in and webhooks needs a
token. Loopback alone is not treated as trust: other accounts on the computer can reach it.

- The master token is stored in `auth.token` in the data directory, encrypted for your user (DPAPI on Windows; a
  key file readable only by you on Linux).
- `testforge open` signs the browser in with a one-time code valid for two minutes.
- Or paste the output of `testforge token` into the sign-in page. The browser keeps a signed 30-day session, not the
  master token.
- `testforge token --rotate` invalidates the token and every session.
- Scripts send `Authorization: Bearer <token>`, and `X-TestForge: 1` on requests that change something.
- A webhook has its own per-pipeline secret in `X-TestForge-Webhook`.

Running a project's tests or pipeline executes its code with your account. TestForge is not a sandbox. See the
[security policy](../../SECURITY.md).
