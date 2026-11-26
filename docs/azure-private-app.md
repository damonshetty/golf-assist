# Private Golf Assist on Azure Container Apps — plan for approval

Prepared 26 November 2026 (Europe/London). **No Azure resources have been created and nothing has been applied.** This is a cost estimate and a Terraform draft so Damon can say yes or no before any spend.

Goal: put the existing Golf Assist API on a private Azure URL (Container Apps Consumption, scale to zero, UK South) for light personal use, using the Foundry account already in `rg-shared-uk-south`.

## Recommendation

Use a **new site resource group** `rg-ukgolfmap-uk-south`, not the shared Foundry group. That keeps this demo isolated from the existing AI account and the £10 subscription budget already in place.

- Plan: Container Apps **Consumption**, `min_replicas = 0` (scale to zero).
- Size: 0.25 vCPU, 0.5 GiB, port 8080.
- Registry: **GitHub Container Registry** (`ghcr.io/damonshetty/golf-assist`). The repo is already private. ACR Basic is an optional paid alternative (`use_acr = true`).
- Secrets: the Foundry key, admin token, and private access token are Container Apps secrets, passed at apply time from a **gitignored** `secrets.tfvars`. They must not go in git.
- Access: no custom public DNS. The default `*.azurecontainerapps.io` hostname is used. `/api`, `/mcp` and `/hooks` require `X-GolfAssist-Token` when `GolfAssist:Private:Token` is set. `/healthz` stays open for probes. `/ops` and `/dashboard` stay on the existing admin token. Optional ingress IP allow-list via `allowed_ip_cidrs`. Entra ID Easy Auth is not in this Terraform (azurerm 4.x has no first-class Container Apps auth resource); it can be added later in the portal or with AzAPI.

Do **not** apply the existing full-stack `infra/` root. That stack also sketches Search, Service Bus, Key Vault and an import of the Foundry account. Applying it would be broader than this demo and risks drift on resources Damon already created.

## Monthly cost for light personal use (ex VAT)

Assumption used below: about **200 requests a month**, each replica awake about **10 seconds** including a cold start, at 0.25 vCPU and 0.5 GiB. Scale to zero when idle. Prices checked **26 November 2026** from the Azure Retail Prices API (UK South, currency GBP) and the official pricing pages. Microsoft may add 20% VAT on a UK invoice. The Free Trial credit, if still active, is temporary and is not assumed here.

| Item | Light-use estimate | Notes |
| --- | --- | --- |
| Container Apps compute + requests | **£0** | Usage (~500 vCPU-s, ~1,000 GiB-s, 200 requests) sits well inside the monthly free grant of **180,000 vCPU-seconds, 360,000 GiB-seconds and 2 million requests per subscription**. No charge while scaled to zero. |
| Log Analytics + Application Insights | **£0** | Analytics Logs: first **5 GB per billing account per month** are free. This stack caps workspace ingestion at 0.2 GB/day. Light personal use should stay inside the grant. |
| GHCR (recommended) | **£0** (currently) | GitHub says container image storage and bandwidth for the Container registry are currently free, with at least one month's notice before any change. Other GitHub Packages quotas do not apply to GHCR images. |
| ACR Basic (optional, not default) | **~£3.76 / 30-day month** | £0.125258 per day (Retail API, UK South). Always on, even if the app is scaled to zero. |
| Foundry tokens (already exist) | typically **£0.01–£1.50** | Global Standard `gpt-4.1-mini` / `text-embedding-3-small`. A couple of hundred short questions is pennies; long chats or retries cost more. Not a new Azure resource. |
| **Recommended monthly total** | **about £0–£1.50** ex VAT | GHCR + scale to zero + light Foundry use. |
| **If ACR Basic is chosen instead** | **about £3.76–£5.30** ex VAT | ACR base charge plus the same token use. |

### Unit prices used (UK South, 26 Nov 2026)

Container Apps Consumption (Retail API GBP, same metres as the official page):

- Active vCPU: £0.000026 per second (USD $0.000034 / s, or $0.1224 / vCPU-hour)
- Active memory: £0.000003 per GiB-second (USD $0.000004 / GiB-s, or $0.0144 / GiB-hour)
- Idle vCPU: £0.000003 per second (USD $0.000004 / s) — only if `min_replicas` is raised above zero
- Requests: £0.300741 per million (USD $0.40 / million)

ACR Basic registry unit: £0.125258 / day.

Log Analytics Analytics Logs ingestion: first 5 GB/month free, then £2.165 / GB (USD $2.88 / GB appeared on the same query; the £ figure is the GBP Retail API list price).

GBP/USD cross-check from Service Bus Standard base in the same API: £7.518514 / $10 ≈ 0.75185.

### What would cost more (do not do this for a demo)

- Setting `min_replicas = 1` keeps a replica around all month. After the free grant, idle at this size is about **£4.30 / month** ex VAT, before any active time. Keep scale to zero.
- A consumption environment **private endpoint** or planned-maintenance metre is listed at $0.10 / hour (~£55 / month). This draft does not enable those.
- Applying the full `infra/` stack would add AI Search Basic (~£55 / month) and Service Bus Standard (£7.52 / month) if those resources are created. This demo does not create them.
- The existing **£10 / month subscription budget** (`ukgolfmap-monthly`) already emails Damon at 50 / 80 / 100%. Leave it in place.

Free Trial credits, if any remain, only defer the bill. They should not be treated as a permanent £0.

## How access stays private

1. No custom domain. The URL is the generated Container Apps FQDN only.
2. App-level token: set `private_access_token` in the gitignored tfvars. Callers send `X-GolfAssist-Token` (or `Authorization: Bearer …`). `/healthz` remains public so Azure probes work. `/ops` still needs the admin token.
3. Optional IP allow-list: set `allowed_ip_cidrs` (for example a home IP `/32`). Azure treats listed ranges as Allow and denies the rest.
4. Later: Entra ID Easy Auth in the portal or via AzAPI, plus (better than a key) a managed identity from the app to the Foundry account. The first path uses the existing API key in a Container Apps secret because local auth is already on.

The hostname is still technically public. The token (and optional IP list) is what makes a leaked URL unusable. Treat the token like a password.

## Secrets

- Copy `infra/private-demo/example.tfvars` to `infra/private-demo/secrets.tfvars` (gitignored) and fill `azure_openai_api_key`, `admin_token`, `private_access_token`, and a GHCR PAT with `read:packages` if the image is private.
- Terraform state will contain secret values. Keep state off git (local only, or a locked Azure storage backend later). Do not commit `*.tfstate` or `secrets.tfvars`.
- Do not put the Foundry key in the image, in git, or in a non-secret environment value.

## Image and Dockerfile

`Dockerfile` already exists (multi-stage .NET 10, port 8080). A `.dockerignore` excludes `.env*`, keys, git metadata and Terraform state.

`data/launch92/courses.json` is gitignored, so a CI checkout will not contain the 92-course snapshot. The first image should be built from a machine that already has that file (the box does). Terraform sets `GolfAssist__DataPath` to `/app/data/launch92/courses.json`. If that file is missing from the image, the app will not start.

Suggested build (not run until approved):

```bash
# from the repo root, with data/launch92/courses.json present
docker build -t ghcr.io/damonshetty/golf-assist:latest .
docker push ghcr.io/damonshetty/golf-assist:latest
```

## Terraform (validate only, not applied)

Root: `infra/private-demo/`. Provider: `azurerm ~> 4.0`.

Creates, if later applied: resource group `rg-ukgolfmap-uk-south`, Log Analytics (0.2 GB/day cap), Application Insights, a user-assigned identity, a Consumption Container Apps environment, and the app (`cae-golfassist` / `ca-golfassist`). Optional ACR Basic is off by default.

```bash
cd infra/private-demo
terraform init -backend=false
terraform validate
# Do not run plan or apply until Damon says yes.
```

## Sources (checked 26 November 2026)

- [Azure Container Apps pricing](https://azure.microsoft.com/en-gb/pricing/details/container-apps/) — Consumption plan, free grant, scale-to-zero, active/idle/request metres.
- [Billing in Azure Container Apps](https://learn.microsoft.com/en-us/azure/container-apps/billing) — 180,000 vCPU-s, 360,000 GiB-s, 2 million requests per subscription per month; no compute charge at zero replicas.
- [Azure Container Registry pricing](https://azure.microsoft.com/en-gb/pricing/details/container-registry) — Basic daily rate (GBP figure from the Retail Prices API, UK South).
- [Azure Monitor pricing](https://azure.microsoft.com/pricing/details/monitor/) — Analytics Logs, first 5 GB/month per billing account free.
- [GitHub Packages billing](https://docs.github.com/en/billing/concepts/product-billing/github-packages) — note that Container registry image storage and bandwidth are currently free.
- Azure Retail Prices API, `api-version=2023-01-01-preview`, `armRegionName eq 'uksouth'`, `currencyCode=GBP` (and USD for the published dollar unit prices), queried 26 November 2026.

## What Damon would need to approve later

This document and the Terraform are not permission to spend. A later yes would cover: building and pushing the image (including the gitignored 92-course file), filling `secrets.tfvars`, running `terraform apply` on `infra/private-demo` only, and pasting the Foundry key into the Container Apps secret. Entra Easy Auth, a custom domain, and wiring the widget on ukgolfmap.co.uk are out of scope until asked.

## Recreate in rg-ukgolfmap-uk-south (26 November 2026)

The first running app was created in `rg-shared-uk-south` as `ca-golf-assist`. Best practice is a dedicated site group. Container Apps cannot be moved between resource groups reliably, so the next step (when approved) is to create a new environment and app with `infra/private-demo` in the already-empty `rg-ukgolfmap-uk-south`, then delete only the old app and its environment. Foundry stays in the shared group. The public Container Apps URL will change. See `infra/private-demo/README.md`.
