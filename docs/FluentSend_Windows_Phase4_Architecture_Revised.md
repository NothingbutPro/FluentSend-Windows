# FluentSend Windows — Revised Phase 4 Architecture (Direct Google Sign-In & Shared Account Parity)

> **Status:** Architecture Specification — **STOPPED for approval before implementation.**  
> **Inspection Basis:** Direct read-only inspection of:
> - **Windows:** `P:\Projects\FluentSendWindows` (`feature/windows-ph3-speech-worker`)
> - **Android:** `P:\Projects\Voxora` (`feature/dev_parag_v18_lan_support` @ `4211251`)
> - **Backend:** `P:\Projects\VoxoraBackend` (`develop` @ `dd27b88`, note: local branch is 9 commits behind `origin/develop`)
>
> **Zero modifications** were made to Android, Backend, production, or Windows during this revision. No secrets or `.env` values were read or logged.

---

## 1. Executive Summary

Re-inspecting the current Android and Backend repos revealed that **almost the entire shared account foundation already exists** in `VoxoraBackend`:

- **`POST /api/v1/auth/google`** already verifies Google ID tokens server-side (`RS256` JWKS, `iss`, `aud` in `GOOGLE_OAUTH_CLIENT_IDS`, `exp`, `iat`, `sub` — never email).
- **`GOOGLE_FIRST_ACCOUNTS`** already implements Google-first account lifecycle (`claimed`, `signed_in`, `attached`, `switched`, `registered`), cross-installation account sharing, and safe account switching (issuing a new `device_id` on switch so old data is never leaked).
- **`POST /api/v1/auth/logout`** already revokes **only** the calling device's tokens (`session_version` bump) without touching Android, credits, subscriptions, or the Google link.
- **`GET /api/v1/usage/me`** already returns the full shared plan, monthly/daily credits, billing period, subscription status, renewal date, and opaque `account_ref` UUID.
- **Luna routing** is strictly a **backend-only, development-only override** (`DEV_REWRITE_PROVIDER=openai_luna`, refused outside dev) — clients never pick Luna directly.

Therefore, Windows Phase 4 **does NOT need a new account system, subscription system, or device-limit scheme.** It removes QR pairing from the Windows UI/client and plugs directly into the exact Android/backend account contract using a **desktop OAuth 2.0 loopback + PKCE** flow to acquire the Google `id_token`.

---

## 2. Verified Current State (Android vs. Backend vs. Windows)

| Capability | Android (`P:\Projects\Voxora`) | Backend (`P:\Projects\VoxoraBackend`) | Windows (Today) |
| --- | --- | --- | --- |
| **Auth Entry** | `device-login` (`device-<uuid>`) → Google Credential Manager → `POST /api/v1/auth/google` | `POST /api/v1/auth/device-login`, `POST /api/v1/auth/google` (gated by `ENABLE_GOOGLE_SIGN_IN`) | QR pairing only (`POST /api/v1/pairing/sessions`, `win-<hex>` ID) |
| **Google-First Sharing** | Handles `claimed`, `signed_in`, `attached`, `switched`, `registered` (stores returned `device_id`!) | Implemented in `auth_service.py` (gated by `GOOGLE_FIRST_ACCOUNTS`, **default `false`**) | Not implemented |
| **Token Rotation** | `POST /api/v1/auth/refresh-session`, mutex + file lock, preserves refresh on transient failures | Conditional single-row `UPDATE` on SHA-256 hash; rotates atomically | Already implemented identically (`CancellationToken.None` + atomic DPAPI save) |
| **Logout** | `LogoutCoordinator`: snapshots proof, cancels HTTP, clears caches/billing/usage, rotates `LOCAL_SCOPE`, calls `POST /api/v1/auth/logout` | `POST /api/v1/auth/logout` bumps `session_version` (protected devices); leaves Google link, credits, subs, and other devices intact | **Not implemented** (only reacted to server revocation) |
| **Account Identity & Isolation** | Opaque `account_ref` UUID from backend; `AccountOwnership.kt` maps `verified_account_scope_<uuid>` → `local_account_scope`; display name saved locally only | `google_identity.py` uses `sub` only (email never stored/returned); returns `account_ref` UUID | Only `win-<hex>` `device_id`; no `account_ref`, no local scope isolation, no profile display name |
| **Device Limit Policy** | Shares backend limit; surfaces `device_limit_reached` error message | `GOOGLE_ACCOUNT_MAX_DEVICES` (default **`10`**) across unrevoked non-`win-` installations; auto-retires idle LRU devices | Separate pairing limit (`PAIRING_MAX_DEVICES_PER_ACCOUNT`, default `5`) |
| **Subscriptions & Quotas** | `UsageViewModel` + `UsageUiState` read `/api/v1/usage/me`: `plan_type`, `monthly_quota`, `credits_used`, `credits_remaining`, `next_reset_at`, `quota_period`, `subscription_status`, `subscription_expires_at`, `auto_renewing` | `routes_usage.py` resolves account-scoped entitlement (always account-scoped for Google-linked devices when `GOOGLE_FIRST_ACCOUNTS=true` or `ACCOUNT_SCOPED_BILLING=true`) | Reads only nullable `quota_remaining` |
| **AI Rewriting & Luna** | Calls `POST /api/v1/ai/rewrite` with **no** Luna selector | `model_router.py` + `openai_luna_provider.py`: `DEV_REWRITE_PROVIDER=openai_luna` is **dev-only** (`PUBLIC_DEPLOYMENT` fails closed unless pinned dev service; prod/staging refuse to boot with Luna env vars set) | Calls `POST /api/v1/ai/rewrite` identically (no model parameter needed) |
| **Voice STT Contract** | Uses `/api/v1/voice/rewrite` (multipart) | `/api/v1/voice/transcribe` returns `VoiceTranscriptionResponse` with `charged: bool = False` | Calls `/api/v1/voice/transcribe`, hard-rejects `charged != false` |

---

## 3. Luna Routing Verification (Backend Verified)

From direct inspection of `app/providers/openai_luna_provider.py`, `app/services/model_router.py`, and `app/core/config.py`:

- **Luna is NOT a client-selectable model.** There is no `model` or `luna` field exposed to Android or Windows clients in `POST /api/v1/ai/rewrite`.
- **Luna is strictly a backend development override**, active only when ALL of these hold:
  1. `DEV_REWRITE_PROVIDER=openai_luna`
  2. `ENABLE_OPENAI_LUNA=true`
  3. `OPENAI_LUNA_API_KEY` is set (separate from STT `OPENAI_API_KEY`)
  4. `AI_PROVIDER_MODE=deepinfra_only`
  5. Both `ENV` and `ENVIRONMENT` are development values (startup fails closed in staging/production!)
  6. On public deployments, `_hosted_dev_luna_identity_problem()` passes (pinned dev Render service check).
- **Windows Requirement:** **Zero Windows changes needed for Luna.** Windows continues calling `POST /api/v1/ai/rewrite` with the same payload as Android; backend routing controls DeepInfra Qwen vs. dev-only Luna transparently.

---

## 4. Required Backend Changes & Config Checks (BEFORE Windows Implementation)

> **Do NOT modify production or remove shared pairing endpoints without explicit approval.**  
> `ENABLE_DEVICE_PAIRING` and `/api/v1/pairing/*` + `/api/v1/account/devices*` stay intact for existing Android versions until deprecated separately.

### A. Mandatory Backend Config / Environment (No Code Change Required)

| Setting | Current Default | Required for Windows Direct Google Sign-In |
| --- | --- | --- |
| `ENABLE_GOOGLE_SIGN_IN` | `false` | **`true`** (in target dev/staging/prod environment) |
| `GOOGLE_FIRST_ACCOUNTS` | `false` | **`true`** — **CRITICAL:** without this, signing in on Windows with an existing Android Google account fails with `409 account_link_conflict`! |
| `GOOGLE_OAUTH_CLIENT_IDS` | `""` | Add the **Windows Desktop OAuth Client ID** (comma-separated alongside Android's Web/server client ID) so `GoogleIdTokenVerifier` accepts the desktop `id_token` `aud` claim |

### B. Recommended Minimal Backend Code Changes (Review & Approve Separately)

1. **Desktop OAuth Authorization Code + PKCE Exchange Endpoint *(Recommended for security)*:**
   - Google's **Desktop app** OAuth flow requires exchanging `authorization_code` + `code_verifier` at `https://oauth2.googleapis.com/token` — and Google Desktop OAuth clients still emit a `client_secret` value.
   - **Option 1 (Preferred — Zero Secret in Windows Binary):** Add a thin backend endpoint `POST /api/v1/auth/google/desktop-exchange` (rate-limited, accepts `{ device_id, code, code_verifier, redirect_uri, app_version }`), validates `redirect_uri` is strictly loopback (`http://127.0.0.1:<port>/callback` or `http://localhost:<port>/callback`), exchanges the code server-side using the confidential client secret held only in backend env vars, verifies the returned `id_token`, and delegates directly to the existing `auth_service.google_sign_in()`. Returns `GoogleSignInResponse` (identical to `/api/v1/auth/google`).
   - **Option 2 (Zero Backend Code Change):** Windows uses a Google Desktop OAuth client directly over loopback + PKCE to fetch `id_token` and calls the existing `POST /api/v1/auth/google`. *(Trade-off: Google Desktop OAuth requires embedding Google's installed-app `client_secret`, which is treated as non-confidential by Google OAuth docs, and Windows has to handle Google token-endpoint errors directly.)*
2. **Rename/Audit `account_service.android_devices_of_account()` (Optional hygiene):**
   - Technically already works for Windows `device-<uuid>` installations (it filters `~startswith("win-")`), so **not** blocking — just document/rename later so no future engineer accidentally filters `platform == "android"`.
3. **Device Management Route Decoupling *(Optional, non-blocking)*:**
   - `GET /api/v1/account/devices` and `DELETE /api/v1/account/devices/{device_ref}` are currently gated by `ENABLE_DEVICE_PAIRING` (`routes_pairing.py:121-137`). If you eventually disable pairing in production while keeping Google-linked device management, un-gate `/api/v1/account/*` from `ENABLE_DEVICE_PAIRING` and gate on `ENABLE_GOOGLE_SIGN_IN`.
4. **Update Local Backend Branch Notice:**
   - Local `P:\Projects\VoxoraBackend` (`develop` @ `dd27b88`) is **9 commits behind `origin/develop`** — pull/verify those 9 commits before finalizing any backend diff!

### C. Backend Contracts Reused Unchanged (Zero Changes Needed)
- `POST /api/v1/auth/device-login` (already accepts `platform: "windows"`)
- `POST /api/v1/auth/google` (reuses `GoogleIdTokenVerifier`, `sub` identity, `GOOGLE_FIRST_ACCOUNTS` outcomes)
- `POST /api/v1/auth/refresh-session` (reuses atomic rotation, `invalid_refresh_session`)
- `POST /api/v1/auth/logout` (reuses `session_version` bump, preserves credits/subs/other devices)
- `GET /api/v1/usage/me` (already returns full shared plan, credits, status, expiry, `account_ref`)
- `POST /api/v1/ai/rewrite` & `POST /api/v1/voice/transcribe` (note: keep `charged` check aligned with backend `VoiceTranscriptionResponse.charged: bool = False`)

---

## 5. Revised Windows Phase 4 Architecture

### A. Direct Google Sign-In Flow (Loopback + PKCE)

```mermaid
sequenceDiagram
    actor User
    participant Win as FluentSend Windows (WPF)
    participant Browser as System Browser (Google OAuth)
    participant API as FluentSend Backend
    participant DPAPI as WindowsCredentialStore (DPAPI)

    User->>Win: Click "Sign in with Google"
    Win->>Win: Generate PKCE (verifier + S256 challenge), random state, bind HttpListener on 127.0.0.1:<ephemeral>
    Win->>Browser: Launch Google OAuth URL (scope=openid profile, redirect_uri=loopback, state, code_challenge)
    User->>Browser: Selects Google account & approves
    Browser-->>Win: GET /callback?code=...&state=... (verify state, return clean "You can close this tab" HTML)
    Win->>Win: Ensure device-<uuid> (NOT legacy win-*) via POST /api/v1/auth/device-login (platform="windows")
    alt Option 1 (Preferred: Backend Exchange)
        Win->>API: POST /api/v1/auth/google/desktop-exchange (device_id, code, code_verifier, redirect_uri)
    else Option 2 (Direct Google Exchange)
        Win->>Browser: Exchange code+verifier at oauth2.googleapis.com/token -> id_token
        Win->>API: POST /api/v1/auth/google (Bearer optional/first-link, device_id, id_token)
    end
    API-->>Win: { device_id, access_token, refresh_token, account_ref, sign_in_outcome, plan_type, quota_remaining, ... }
    Win->>DPAPI: Atomically save { DeviceId, RefreshToken, AccountRef, CredentialEpoch, LocalScope, SignedOut=false }
    Win->>Win: Save sanitized display_name locally (keyed to account_ref), clear old caches if account switched
    Win->>API: GET /api/v1/usage/me (populate plan, credits, status, expiry, auto_renewing)
```

### B. Exact Parity with Android Account Lifecycle

1. **QR Pairing Removed from Windows:**
   - Delete QR generation UI (`PairingQr`, `PairingCode`, `PairingExpiry`, `QrPanel`, `PairStart`, `PairCancel`) and `PairAsync` polling logic from Windows.
   - Remove `QRCoder` NuGet dependency from `FluentSend.Desktop.csproj` (after verifying no other usage).
   - **Important:** Do **not** remove `/api/v1/pairing/*` from the backend!
2. **Safe Upgrade from Legacy QR-Paired Installs (`win-<hex>`):**
   - `auth_service.google_sign_in()` **refuses** `win-<hex>` paired devices with `409 account_link_conflict`.
   - On upgrade, preserve `settings.json`, `AppId=Voxora.Windows.Test`, and existing `WindowsCredentialStore` folder.
   - If a legacy `win-<hex>` session is detected:
     - **Do not** wipe it silently on launch; show a clear banner: *"QR pairing has been replaced by Google Sign-In. Sign in with your Google account to continue using your shared plan and credits."*
     - Never pass the legacy `win-<hex>` `device_id` to `device-login` or `google`. Register a fresh `device-<uuid4>` (`platform: "windows"`) when signing in with Google; atomically replace the DPAPI credential only **after** Google Sign-In succeeds (or clear it if the user clicks Sign Out).
3. **DPAPI Credential Storage & Token Rotation (Preserved + Extended):**
   - Keep `%LOCALAPPDATA%\FluentSend\Sessions\{SHA256(origin)}.bin` + `.lock` + atomic `.new` swap + `DataProtectionScope.CurrentUser` + `CryptographicOperations.ZeroMemory`.
   - Extend the encrypted credential record (versioned schema, backward-compatible reader for legacy `{ DeviceId, RefreshToken }`):
     - `DeviceId` (`device-<uuid4>` or legacy `win-<hex>`)
     - `RefreshToken`
     - `AccountRef` (opaque UUID, never email/sub)
     - `CredentialEpoch` (`long`, mirrors Android `Keys.CREDENTIAL_EPOCH`)
     - `LocalScope` (mirrors Android `local_account_scope` — isolated namespace per verified `account_ref`)
     - `SignedOut` (`bool`, prevents stale background refresh after explicit logout)
     - `GoogleLinked` (`bool`)
     - `DisplayName` (optional sanitized presentation-only string bound to `AccountRef`, never sent to backend)
   - Keep `CancellationToken.None` + save-before-use during refresh rotation!
4. **Account Isolation & Switching (Exact Android Rules):**
   - Mirror `AccountOwnership.kt` in `FluentSend.Core/Authentication/AccountOwnership.cs`:
     - Validate `account_ref` UUID format.
     - On `sign_in_outcome` in `{"switched", "registered"}`: **always store the new `device_id`** returned by the server.
     - Maintain `verified_account_scope_<account_ref>` mappings so switching accounts **never** exposes another account's local history, caches, or display name.
     - In-memory `RewriteViewModel`, `VoiceSession`, `UsageSnapshot`, and `AccountViewModel` clear immediately on sign-out or account switch (`sessionGeneration` fence matching Android's `SessionEpoch`).
5. **Logout Security (Exact Android `LogoutCoordinator` Pattern):**
   - Clicking **Sign out**:
     1. Immediately increments `sessionGeneration` / sets in-memory fence so no in-flight HTTP or background timer can write back tokens.
     2. Snapshots `{ device_id, refresh_token, access_token }` as logout proof.
     3. Cancels active rewrite, dictation, and HTTP operations.
     4. Clears in-memory drafts/transcripts/outputs, usage snapshot, and display name.
     5. Persists `SignedOut = true`, clears access/refresh tokens, increments `CredentialEpoch`, rotates `LocalScope` (preserves `DeviceId` so signing back into the same Google account reuses the installation cleanly, matching Android!).
     6. Best-effort calls `POST /api/v1/auth/logout` with captured proof (invalid/expired proof is a harmless 401; never blocks local sign-out!).
     7. Reports clear status if server logout was unconfirmed (offline) vs. confirmed.
6. **Subscription Entitlements & Shared Quotas UI:**
   - Replace nullable `int? SharedCreditsRemaining` with a full `UsageSnapshot` record mapped 1:1 from `GET /api/v1/usage/me`:
     - `PlanType`, `QuotaRemaining`, `MonthlyQuota`, `CreditsUsed`, `CreditsRemaining`
     - `DailyQuotaLimit`, `DailyQuotaUsed`, `BaseQuotaLimit`, `BaseQuotaRemaining`, `BonusCreditsRemaining`
     - `NextResetAt`, `QuotaPeriod` (`calendar_month` | `billing_period`)
     - `SubscriptionStatus` (`active`, `cancelled`, `grace_period`, etc.), `SubscriptionExpiresAt`, `AutoRenewing`
     - `AccountRef`
   - Exact same error messages as Android `LoginViewModel.kt` / `UsageViewModel.kt` for `account_link_conflict`, `guest_subscription_conflict`, `device_limit_reached`, `google_sign_in_unavailable`, `device_session_required`, `quota_exceeded`, `invalid_refresh_session`.
   - **No separate Windows billing/subscription system** — Windows displays the account's shared entitlement (managed via Google Play on Android today) with a clean status card.
7. **Account Management Screen (Replaces `PairPage`):**
   - **Signed Out:** Clean *"Sign in with Google"* primary CTA, Cancel button during browser wait, clear status/error messages, optional *"Continue offline (mock mode)"* in Development.
   - **Signed In:** Local Google display name (when available), status pill (`Connected`), opaque device/account status (no raw email/sub stored), **Shared Plan & Credits card** (plan tier, remaining/total credits, reset date, renewal/status), **Check connection / Refresh usage**, and **Sign out** button.
   - No arbitrary Windows-only device limit enforced on the client!
8. **STT Charging Flag Note:**
   - Keep backend contract honest: `VoiceTranscriptionResponse.charged` is currently `bool = False` (`routes_voice.py` / `app/schemas/voice.py`). Do not silently invent paid voice billing on Windows; surface `charged` safely if the backend ever updates it in a future phase.

---

## 6. Security & Migration Checklist

- [ ] Loopback listener binds strictly to `127.0.0.1` on an ephemeral free port (never `0.0.0.0` or `+`).
- [ ] Cryptographically random `state` (32 bytes) and PKCE `code_verifier` (S256) verified with constant-time comparison; listener closes immediately after first valid callback or timeout (2 minutes).
- [ ] Never log `id_token`, `authorization_code`, `code_verifier`, `access_token`, `refresh_token`, or email.
- [ ] Never send `displayName` or `email` to the backend (matches Android & `google_identity.py`).
- [ ] Legacy DPAPI files (`{ DeviceId, RefreshToken }`) deserialize cleanly and detect `win-` prefix without crashing or deleting user settings/models.
- [ ] `settings.json`, `Models/`, `Logs/`, and Inno Setup `AppId=Voxora.Windows.Test` remain untouched during upgrades.
- [ ] `device_limit_reached` (from backend `GOOGLE_ACCOUNT_MAX_DEVICES`) handled with Android-matching copy — no client-side hardcoded limit.
- [ ] Keep `/api/v1/pairing/*` untouched on backend until separately deprecated.

---

## 7. Decisions Needed Before Implementing Phase 4

1. **OAuth Code Exchange Path:**
   - **Option 1 (Recommended):** Add thin `POST /api/v1/auth/google/desktop-exchange` on backend so no OAuth `client_secret` ever sits inside the Windows binary (and add desktop redirect handling).
   - **Option 2:** Direct Google Desktop OAuth exchange from Windows → existing `POST /api/v1/auth/google` (zero backend code changes, but embeds Google's non-confidential desktop `client_secret` and requires adding the Desktop Client ID to `GOOGLE_OAUTH_CLIENT_IDS`).
2. **Backend Environment Readiness:** Confirm whether `ENABLE_GOOGLE_SIGN_IN=true`, `GOOGLE_FIRST_ACCOUNTS=true`, and your Windows Desktop OAuth Client ID in `GOOGLE_OAUTH_CLIENT_IDS` are ready (or should be configured) in dev/staging first, and whether to sync `P:\Projects\VoxoraBackend` (`develop` is currently 9 commits behind `origin/develop`).
3. **Commit Phase 3 First:** Approve committing `feature/windows-ph3-speech-worker` before branching `feature/windows-ph4-google-auth` (so QR removal & Google Sign-In stay cleanly isolated).
4. **Guest/Mock Mode Behavior:** Keep Development **Local mock mode** available when signed out (recommended for QA/testing), while requiring Google Sign-In for all live cloud rewriting & cloud STT.
