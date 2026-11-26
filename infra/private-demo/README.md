# Private demo (Container Apps)

Terraform for a private Golf Assist URL in **rg-ukgolfmap-uk-south** (its own site group). Foundry stays in **rg-shared-uk-south** and must not be touched.

**Do not run `terraform apply` or delete Azure resources until Damon has approved this recreate plan.** The first demo app (`ca-golf-assist` in `rg-shared-uk-south`) cannot be moved between resource groups reliably, so the intended path is: create a new environment + app here, confirm it works, then delete only the old app and its Container Apps environment.

The new app gets a **new URL**. The current `*.braveforest-99e6d572.uksouth.azurecontainerapps.io` hostname will not follow the app.

## Import the existing (empty) site resource group

`rg-ukgolfmap-uk-south` already exists. Import it so Terraform does not try to create it:

```bash
# After az login. Replace SUB with the subscription id.
cd infra/private-demo
terraform init
terraform import -var-file=secrets.tfvars azurerm_resource_group.rg /subscriptions/SUB/resourceGroups/rg-ukgolfmap-uk-south
```

Do **not** import the old app or environment in `rg-shared-uk-south`. Those stay as-is until you delete them after the new app is healthy.

## Secrets

Copy `example.tfvars` to a gitignored `secrets.tfvars` (never commit it). A filled copy is also backed up under `Documents\UKGolfMap` on Damon's PC. It needs:

- `subscription_id`
- `azure_openai_api_key` (Foundry key)
- `private_access_token` (header `X-GolfAssist-Token`)
- `admin_token` (for `/ops` and `/dashboard`)
- `registry_password` (classic GitHub PAT with `read:packages`, used to pull the private GHCR image)
- `container_image` pinned to the published tag (not only `:latest`)

## Apply (after approval)

```bash
az login
cd infra/private-demo
terraform init
terraform import -var-file=secrets.tfvars azurerm_resource_group.rg /subscriptions/SUB/resourceGroups/rg-ukgolfmap-uk-south
terraform plan  -var-file=secrets.tfvars
terraform apply -var-file=secrets.tfvars
```

`terraform output fqdn` is the new private URL. `/healthz` stays public; `/api` needs `X-GolfAssist-Token`.

## Clean up the old app (after the new one is verified)

Leave Foundry, the £10 budget, and `rg-shared-uk-south` itself alone. Delete only the old Container App and then its environment:

```bash
az containerapp show -n ca-golf-assist -g rg-shared-uk-south --query properties.environmentId -o tsv
az containerapp env list -g rg-shared-uk-south -o table
az containerapp delete -n ca-golf-assist -g rg-shared-uk-south --yes
# Use the environment *name* from the commands above, not the ID.
az containerapp env delete -n ENV_NAME -g rg-shared-uk-south --yes
```

If a Log Analytics workspace was created only for that old environment, review it before deleting. Do not delete `aif-shared-uksouth-damon` or other Foundry resources.
