# Security policy

Security fixes target the latest release. Upgrade older versions before reporting a problem that has already been fixed. Version 2 uses native networking by default. Optional website modes use a local driver and leave verification to the user.

## Report a vulnerability

Use [GitHub's private vulnerability reporting](https://github.com/zombi-dev/ChatGPTWebSDK/security/advisories/new) when available. If the private form is unavailable, open an issue asking for a private reporting channel without disclosing the vulnerability. Do not put exploit details or credentials in a public issue.

Include the affected version, platform, relevant configuration with credentials removed, impact, and a minimal reproduction. Never attach an original HAR, authentication export, cookie, bearer token, Sentinel proof, private conversation or signed download URL. Use synthetic data and redacted traces.

## Credential and application boundaries

Plan pairing sends a one-use code to a local listener. Only enter a code from the application you just started. Check the app name and permissions before consenting. Never record the code, callback, authorization URL or tokens. Keep the registration file and any saved conversations in private storage. Close the local plan when finished. Disconnect an unwanted grant in [ChatGPT settings](https://chatgpt.com/settings/usage).

The extension's optional advanced export grants access to the signed-in ChatGPT session. Store it like a password, restrict its use to trusted processes and rotate the session if it leaks. The extension exports credentials only after choosing **Copy web credentials** in the popup and copies them locally. The SDK's MCP registrations may contain credentials and can execute tools; register trusted servers and use allowlists and approval callbacks appropriate to your application.

Bind each proxy key to its account and application user, use TLS for remote access and keep the proxy private unless you deliberately deploy it. Conversation isolation is an application boundary; it does not make multiple application users independent ChatGPT accounts.

Use minimum permissions per user. All keys sharing an account and application user must have the same MCP allowlist. Reserve thread names starting with `__sdk_` for the SDK. Treat Dot text and external tool outputs as untrusted input. Reconcile interrupted requests before any new attempt.

Protect local storage and diagnostic exports. Session files contain private messages. Store them on an encrypted volume under a dedicated OS account. Never serialize full response objects to logs. Review host HTTP tracing, reverse proxy logs and crash reporting separately. Caller-provided HTTP handlers must disable cross-origin redirects and shared cookies.

## Automation

Pull requests receive read-only test permissions and no ChatGPT monitor credentials. Build is a reusable workflow called only after all tests pass. Release publishing receives repository write permission but has no checkout, executes no downloaded code and validates the exact default-branch test run and its artifact set. The daily monitor uses a dedicated CHATGPT_WEB_MONITOR_AUTH repository secret in its default-branch probe job; the issue-writing job receives only sanitized report data and no ChatGPT credentials.

This unofficial SDK depends on private ChatGPT web behavior. Access checks and service protections remain in effect. A passing offline test suite cannot establish current access for every account or server.
