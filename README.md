# Logonexus — AI Work, Knowledge & Document Workspace

Logonexus is a modular monolith workspace combining **Project/Task/Calendar/Markdown Note management**, **multi-format document ingestion with grounded source provenance**, and a **server-managed AI assistant** built on **.NET 9 (Minimal APIs)**, **EF Core 9 + PostgreSQL 19**, and **SvelteKit 3 / Svelte 5 (Runes) / TailwindCSS v4**.

## Solution Layout

- `src/Logonexus.Core` — Domain models (`Workspace`, `Project`, `TaskItem`, `Note`, `CalendarEvent`, `DocumentCollection`, `SourceFile`, `DocumentChunk`, `SegmentSourceSpan`, `ProcessingJob`, `KnowledgeEntity`, `KnowledgeFact`, `UserAiQuota`, `AiUsageAuditLog`) and core abstractions (`IAiProvider`, `ISystemAiCredentialProvider`, `IAiUsageQuotaService`, `AiRetryPolicy`, `AiSecretRedactor`).
- `src/Logonexus.Module.Identity` — Google OAuth 2.0 provisioning (`ApplicationUser` with `IsAiAccessEnabled`, `OAuthUserProvisioner`).
- `src/Logonexus.Module.Ai` — Server-managed AI adapters (`GeminiProvider`, `OpenAiProvider`, `OfflineAiProvider`), fixed SSRF-safe upstream endpoints, operator credential resolution (`SystemAiCredentialProvider`), and `AiUsageQuotaService`.
- `src/Logonexus.Module.Documents` — Strict UTF-8/legacy text/markdown decoding (`TxtParser`), multi-file assembly (`MultiFileDocumentAssembler`), `NaturalSortComparer`, `SourceManifestHasher`, and `NormalizedSourceSpanMap`.
- `src/Logonexus.Module.Knowledge` — Grounded extraction (`KnowledgeExtractor`), Unicode normalization & prompt delimiter sanitization (`KnowledgeNormalizer`), and merge serialization (`KnowledgeMergeGate`).
- `src/Logonexus.Module.Workspace` — Workspace provisioning & access baseline (`WorkspaceProvisioner`, `WorkspaceAccessService`).
- `src/Logonexus.Api` — Minimal APIs, Antiforgery/CSRF, dual `UserId` + `ClientIP` rate limiting, `LogonexusDbContext`, atomic `RelationalAiUsageQuotaStore`, and lease-fenced `BackgroundJobWorker`.
- `src/frontend` — SvelteKit 3 / Svelte 5 multi-route workspace UI (`/`, `/tasks`, `/calendar`, `/notes`, `/documents`, `/assistant`, `/settings`).

## Quick Start (Local Development)

1. Configure `.env` or `src/Logonexus.Api/appsettings.Local.json` (both git-ignored; see `.env.example`):
   - For Google sign-in, set Google OAuth credentials (`Google:ClientId`, `Google:ClientSecret`). Email/password accounts require email verification before sign-in. Configure working SMTP or a local test inbox as described in [email verification](EMAIL_VERIFICATION.md).
   - Optionally set operator AI provider/key (`AiService:Provider`, `AiService:DefaultModel`, `AiCredentials:GeminiApiKey` or `Mock` for local offline testing). **End users never enter or override API keys/models (`ADR-004`).**
Set a unique database password in the ignored .env file for Compose. For local .NET commands, set ConnectionStrings__DefaultConnection to a PostgreSQL connection string with the same credentials (host 127.0.0.1, port 5433, database logonexus_dev, user logonexus). Keep this value outside the repository.

2. Start PostgreSQL 19 (`logonexus-postgres`, port `5433`, DB `logonexus_dev`):
   ```powershell
   docker compose up -d postgres --wait
   dotnet ef database update -p src/Logonexus.Api -s src/Logonexus.Api
   ```
3. Run the API and Frontend:
   ```powershell
   dotnet run --project src/Logonexus.Api
   # In src/frontend:
   pnpm install && pnpm dev
   ```

Email registration leaves the account pending verification and does not sign the user in. Open the email link, verify the address, then sign in at `/login`. Google sign-in already verifies the address. The frontend server checks authentication before serving protected application pages and bundles.

The frontend server reads `AUTH_API_ORIGIN` only on the server, defaulting to `http://127.0.0.1:5000`. Set it in the frontend process environment if the API uses another origin. Compose supplies `http://api:8080`. Never expose this setting through `PUBLIC_` or `VITE_` variables.

## Optional DeepSeek configuration

The existing Gemini defaults remain in place. Select DeepSeek with `AiService__Provider=DeepSeek`, `AiService__DefaultModel=deepseek-flash` and either `AiCredentials__DeepSeekApiKey` or `AiCredentials__DeepSeekApiKeyFile` in the API process environment. Keep credentials on the server. [DeepSeek documentation](https://api-docs.deepseek.com/quick_start/pricing/) identifies `deepseek-flash` as the V4.1 Flash model name.

For local startup, run `./start.ps1 -AiProvider DeepSeek`. The launcher accepts either DeepSeek credential environment variable above. If neither is supplied, it reads `deepseek api key.txt` from `-SecretsDirectory`, which defaults to `documents/Test screets`. Google OAuth JSON validation still applies. The launcher selects `deepseek-flash` automatically. `-MockAi` keeps the existing offline workflow.

For deployment, set `AI_SERVICE_PROVIDER=DeepSeek`, `AI_SERVICE_DEFAULT_MODEL=deepseek-flash` and `AI_DEEPSEEK_API_KEY` in the ignored `.env`. For a file, leave the direct key blank, set `AI_DEEPSEEK_API_KEY_FILE` to its path inside the API container and add a read-only bind mount in a private Compose override. A host file path alone does not mount a file. Validate the combined files with `docker compose -f docker-compose.deploy.yml -f <private-override.yml> config --quiet`. The development `docker-compose.yml` runs PostgreSQL only and needs no provider settings.

## Deploy through Cloudflare Tunnel

`docker-compose.deploy.yml` runs a locally managed named tunnel. The browser uses one HTTPS origin. The connector preserves the path and sends `/api` and `/api/...` to the ASP.NET Core API, including the Google callback. SvelteKit serves all other paths on that hostname. No application port is published on the host. The development workflow above stays local.

### Prepare the hostname and credentials

1. Use a hostname in a Cloudflare-managed zone. With the [cloudflared CLI](https://developers.cloudflare.com/cloudflare-one/networks/connectors/cloudflare-tunnel/do-more-with-tunnels/local-management/create-local-tunnel/), create a tunnel once or reuse an existing locally managed tunnel. Replace `app.example.com` throughout this guide with your hostname.

   ```powershell
   cloudflared tunnel login
   cloudflared tunnel create logonexus
   cloudflared tunnel route dns logonexus app.example.com
   ```

2. From the repository root, create only the files that are missing.

   ```powershell
   if (!(Test-Path .env)) { Copy-Item .env.example .env }
   if (!(Test-Path docker/cloudflared/config.yml)) {
       Copy-Item docker/cloudflared/config.example.yml docker/cloudflared/config.yml
   }
   ```

3. In `docker/cloudflared/config.yml`, replace the zero UUID with the tunnel UUID and every `app.example.com` with the same hostname. Leave the in-container credentials path unchanged. In `.env`, set `APP_ORIGIN=https://app.example.com` with no trailing slash. Set `CLOUDFLARED_CREDENTIALS_FILE` to the absolute host path of the matching UUID JSON file, using forward slashes on Windows. Keep it outside the repository. The account certificate and tunnel token are not needed inside the container.
4. **For an existing installation, preserve the current PostgreSQL database name, user and password.** The deployment defaults to database `logonexus`, whereas the development example uses `logonexus_dev`. Changing the environment does not rename an existing database or reset its password. On a new installation set a unique password before starting. Replace or clear all example provider keys.
5. Enable HTTPS redirection for the hostname at Cloudflare and bypass caching for API and private pages. See [proxy trust and upload limits](docker/cloudflared/PROXY_SECURITY.md).

### Use the same Google client as local development

Place exactly one Google web client file matching `client_secret*.json` in `documents/Test screets`. Run the following once on each deployment host and again if the filename changes.

```powershell
./scripts/configure-google-oauth.ps1
```

The script saves only the relative path as `GOOGLE_OAUTH_CLIENT_FILE` in the ignored `.env`. Compose mounts that single file read-only in the API container. The API reads `web.client_id` and `web.client_secret` at startup. After replacing the JSON, recreate the API container. Keep `GOOGLE_CLIENT_ID` and `GOOGLE_CLIENT_SECRET` empty for file-based login. A complete pair overrides the JSON, and an incomplete pair stops startup.

Register `https://app.example.com/api/auth/callback` for this client in Google Cloud Console, keeping the existing localhost redirect for development. Editing a downloaded JSON file does not update Google's registered redirects. If you only use email/password login, omit the path and both Google variables.

### Validate and start

Run these checks before switching traffic. The first match for the callback should be `http://api:8080`, and the tasks page should match `http://frontend:3000`.

```powershell
docker compose -f docker-compose.deploy.yml config --quiet
docker compose -f docker-compose.deploy.yml run --rm --no-deps cloudflared tunnel --config /etc/cloudflared/config.yml ingress validate
docker compose -f docker-compose.deploy.yml run --rm --no-deps cloudflared tunnel --config /etc/cloudflared/config.yml ingress rule https://app.example.com/api/auth/callback
docker compose -f docker-compose.deploy.yml run --rm --no-deps cloudflared tunnel --config /etc/cloudflared/config.yml ingress rule https://app.example.com/tasks
```

Use the same Compose project as the existing installation. Review any orphaned services first. `--remove-orphans` retires the previous proxy container and any other services no longer defined in that project. Keep the named volumes for the database, documents and key rings.

```powershell
docker compose -f docker-compose.deploy.yml up -d --build --remove-orphans --wait --wait-timeout 180
docker compose -f docker-compose.deploy.yml logs --tail 30 cloudflared
```

## Build checks

```powershell
dotnet build Logonexus.sln
dotnet ef migrations has-pending-model-changes -p src/Logonexus.Api -s src/Logonexus.Api
# In src/frontend:
pnpm run check
pnpm run build
```
