# Daily ChatGPT compatibility checks

The [monitor workflow](../.github/workflows/monitor.yml) runs at 07:15 UTC and by manual dispatch on the default branch. Its read-only job runs the tests, compiles the compatibility DLLs and starts the extracted-style QuickStart example. A separate publisher reads the sanitized result and manages the tracking issue. The check uses HTTP and never starts a browser.

## Optional account probe

Only configure `CHATGPT_WEB_MONITOR_AUTH` as a GitHub Actions secret if an authorized dedicated test account may be used on that runner. A session export grants access to the account. Limit repository write access, review workflow changes and revoke the login when it is no longer needed. Only the example step receives the secret. Without the secret, the public page check can still run. A blocked example is marked unavailable.

The example compares model discovery with the compatible model list and tests up to two enabled models. Each test uses a fresh temporary thread, sends a synthetic marker and checks whether a streamed follow-up remembers it. These requests can consume account allowance. A service challenge ends the check. It never retries a potentially accepted turn.

## Interpreting the result

| Status | Action |
| --- | --- |
| `HEALTHY` | Successful checks match the baseline. Resolve an existing monitor issue. |
| `UNAVAILABLE` | Missing credentials, access challenge, a rate limit, an unavailable model or another inconclusive condition. Do not infer a platform change. |
| `CHANGE` | A public structural fingerprint, model catalog or API shape changed, or some example cases failed. Inspect the report. Asset changes alone can be harmless. |
| `CRITICAL` | The example reports a confirmed failure. Check the failing operation and reproduce locally before drawing conclusions about other accounts. |

The public comparison hashes selected asset paths and structural markers, discarding the HTML. It cannot see the authenticated UI. The authenticated report retains model slugs, a structural hash, boolean results and restricted error codes. It never needs a transcript. A signature change can reflect a rollout, a locale or an account difference.

## Accept a reviewed baseline

Use a private development machine. Run the example only when live requests are authorized.

```powershell
./build.ps1 -BuildRoot artifacts/build
New-Item -Type Directory -Force artifacts/monitor
dotnet run --project artifacts/dist/2.1.0/sdk/QuickStart -- --smoke-test --report artifacts/monitor/smoke.json
node tools/monitor/check.mjs
```

Review the fingerprints and outcome before running `node tools/monitor/check.mjs --accept-baseline`. Both the example and public check must pass. Commit only the reviewed baseline. Never upload raw diagnostics or authentication data.
