# Keeping a Golf Assist replica warm in the daytime

The live chat can show "Golf Assist is unavailable" when `ca-golf-assist` has scaled to zero and a request has to wait for a cold start.

`daytime_warm` (default **false**) adds a KEDA cron scale rule for one replica from 07:00 to 23:00 Europe/London, then lets the app scale to zero overnight. The existing maximum of 2 replicas is unchanged. Because any custom scale rule replaces Azure's implicit HTTP rule, the HTTP rule (10 concurrent requests, Azure's default) is also declared when the switch is on. The replica count is whichever rule asks for more, then clamped between the minimum of 0 and the maximum of 2. Overnight the cron rule asks for 0, and a real request can still wake one replica through the HTTP rule.

Leave the switch off unless you want that daytime replica. An apply (or a plan) with the default leaves the scale block as it is today: minimum 0, maximum 2, no explicit rules.

The live site Container App is not imported into this Terraform stack (`infra/IMPORT.md`). Do **not** `terraform apply` the site resources to turn this on. Use the Cloud Shell steps below, which only change scale rules on the existing app. No new resources, no bigger SKU, no image change.

## Turn it on (Azure Cloud Shell)

This exports the live app, adds the two scale rules on a copy of that config, and writes the result back. Review the scale section before the update.

```bash
az containerapp show -n ca-golf-assist -g rg-ukgolfmap-uk-south -o yaml > /tmp/ca-golf-assist.yaml

python3 << 'PY'
from pathlib import Path
import sys
try:
    import yaml
except ImportError:
    sys.exit("PyYAML is missing in this shell. Run: pip install pyyaml")

path = Path("/tmp/ca-golf-assist.yaml")
doc = yaml.safe_load(path.read_text())
scale = doc["properties"]["template"].setdefault("scale", {})
scale["minReplicas"] = 0
scale["maxReplicas"] = 2
scale["rules"] = [
    {
        "name": "http",
        "http": {"metadata": {"concurrentRequests": "10"}},
    },
    {
        "name": "daytime",
        "custom": {
            "type": "cron",
            "metadata": {
                "timezone": "Europe/London",
                "start": "0 7 * * *",
                "end": "0 23 * * *",
                "desiredReplicas": "1",
            },
        },
    },
]
path.write_text(yaml.safe_dump(doc, sort_keys=False))
print(yaml.safe_dump(scale, sort_keys=False))
PY

# If the printed scale block looks right (min 0, max 2, http + daytime cron):
az containerapp update -n ca-golf-assist -g rg-ukgolfmap-uk-south --yaml /tmp/ca-golf-assist.yaml

az containerapp show -n ca-golf-assist -g rg-ukgolfmap-uk-south --query "properties.template.scale" -o json
```

A later `terraform apply` of this stack, if the site app is ever imported, still defaults `daytime_warm` to false and would remove the cron rule unless the gitignored tfvars file sets `daytime_warm = true`.

## Turn it off / roll back (Azure Cloud Shell)

This removes the explicit scale rules and leaves minimum 0 and maximum 2, which is the current live shape (Azure's implicit HTTP rule).

```bash
az containerapp show -n ca-golf-assist -g rg-ukgolfmap-uk-south -o yaml > /tmp/ca-golf-assist.yaml

python3 << 'PY'
from pathlib import Path
import sys
try:
    import yaml
except ImportError:
    sys.exit("PyYAML is missing in this shell. Run: pip install pyyaml")

path = Path("/tmp/ca-golf-assist.yaml")
doc = yaml.safe_load(path.read_text())
scale = doc["properties"]["template"].setdefault("scale", {})
scale["minReplicas"] = 0
scale["maxReplicas"] = 2
scale.pop("rules", None)
path.write_text(yaml.safe_dump(doc, sort_keys=False))
print(yaml.safe_dump(scale, sort_keys=False))
PY

az containerapp update -n ca-golf-assist -g rg-ukgolfmap-uk-south --yaml /tmp/ca-golf-assist.yaml

az containerapp show -n ca-golf-assist -g rg-ukgolfmap-uk-south --query "properties.template.scale" -o json
```

## What it should cost

These are list prices, not a quote. Azure retail prices for UK South were read on 1 Dec 2026 (Europe/London) from `https://prices.azure.com/api/retail/prices` with `serviceName eq 'Azure Container Apps'` and `armRegionName eq 'uksouth'`. The meters below have been current since 2022-06-01:

| Meter (skuName Standard) | unitPrice | unitOfMeasure | currency |
| --- | --- | --- | --- |
| Standard vCPU Idle Usage | 0.000004 | 1 Second | USD |
| Standard Memory Idle Usage | 0.000004 | 1 GiB Second | USD |
| Standard vCPU Active Usage | 0.000034 | 1 Second | USD |
| Standard Memory Active Usage | 0.000004 | 1 GiB Second | USD |
| Standard Requests | 0.40 | 1M | USD |

The app size in `infra/app.tf` is **0.25 vCPU and 0.5 GiB**, one replica in the daytime window.

The monthly free grant is one pool for the whole subscription, not per app: 180,000 vCPU-seconds, 360,000 GiB-seconds and 2 million requests ([Container Apps pricing](https://azure.microsoft.com/en-gb/pricing/details/container-apps/), [billing](https://learn.microsoft.com/en-us/azure/container-apps/billing)). Best on the Planet's keep-warm (`ca-forecast` and `ca-mcp` in the same subscription) spends that same grant. A quiet interview month stays inside the 2 million request grant.

A replica that is up but not handling requests, and is below the active thresholds (0.01 vCPU and 1,000 bytes/s), is billed at the **idle** rate. While it is starting, handling a request, or above those thresholds, it is billed at the **active** rate. Overnight seconds with no replica are not billed.

07:00 to 23:00 is 16 hours. A 30-day month of that window is 30 × 16 × 3,600 = 1,728,000 seconds.

- vCPU-seconds = 0.25 × 1,728,000 = 432,000
- GiB-seconds = 0.5 × 1,728,000 = 864,000

### Golf Assist only

Idle rate, if the free grant is already used (by Best on the Planet or anything else):

- vCPU: 432,000 × 0.000004 = $1.728
- memory: 864,000 × 0.000004 = $3.456
- together: **$5.184**

Idle rate, if nothing else on the subscription uses the grant, so this app takes it first:

- vCPU: (432,000 − 180,000) × 0.000004 = $1.008
- memory: (864,000 − 360,000) × 0.000004 = $2.016
- together: **$3.024**

Active rate for the same 16-hour window, if the replica were busy the whole time (an upper bound, not a typical chat day):

- before the grant: 432,000 × 0.000034 + 864,000 × 0.000004 = **$18.144**
- after this app takes the whole grant: (432,000 − 180,000) × 0.000034 + (864,000 − 360,000) × 0.000004 = **$10.584**

A normal daytime keep-warm month is closer to the idle figures. Overnight requests are billed at the active rate only for the time that replica is awake, and are not in these totals.

### Shared with Best on the Planet

[BOTP PR #50](https://github.com/damonshetty/bestontheplanet/pull/50) sizes both `ca-forecast` and `ca-mcp` at 0.25 vCPU and 0.5 GiB, the same 07:00–23:00 Europe/London window, and the same UK South idle meters. For those two apps together, 30 × 16 hours at idle is **$10.368** if the grant is already gone, or **$8.208** if they take the whole grant.

If Golf Assist and both BOTP apps keep one replica warm in that window at the same time:

- vCPU-seconds = 3 × 0.25 × 1,728,000 = 1,296,000
- GiB-seconds = 3 × 0.5 × 1,728,000 = 2,592,000
- idle, grant already used: 1,296,000 × 0.000004 + 2,592,000 × 0.000004 = **$15.552**
- idle, after the shared grant is applied once: (1,296,000 − 180,000) × 0.000004 + (2,592,000 − 360,000) × 0.000004 = **$13.392**

The $3.024 "Golf Assist after the grant" figure is only valid if BOTP keep-warm is off. If both are on, use the combined **$13.392–$15.552** idle range for a 30-day month.

The retail meters are US dollars. The subscription budget `ukgolfmap-monthly` is 10 in the subscription's billing currency, with mail at 50%, 80% and 100%. The budget does not stop the apps. If the subscription bills in US dollars, Golf Assist daytime-only idle ($3.02–$5.18) sits under 10, but the three-app combined idle month ($13.39–$15.55) is above that budget, so the alert should fire. If it bills in another currency, Azure converts the dollar list price. Look at the currency in Cost Management rather than treating 10 as pounds. This is list price, not a quote.
