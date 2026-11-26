# Private demo (Container Apps)

Planning-only Terraform for a private Golf Assist URL. **Do not plan or apply until Damon has approved the cost.**

Read [docs/azure-private-app.md](../../docs/azure-private-app.md) for the cost estimate, access model, and sources.

```bash
terraform init -backend=false
terraform validate
```

Copy `example.tfvars` to a gitignored `secrets.tfvars` before any future apply. Never commit secrets or state.
