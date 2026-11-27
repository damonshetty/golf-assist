# Copy to a gitignored file such as secrets.tfvars and fill the blanks. Never commit real secrets.
#   cp example.tfvars secrets.tfvars
# The site resource group rg-ukgolfmap-uk-south already exists (empty). Import it before apply.
# Do not apply this stack into rg-shared-uk-south (Foundry stays there).
# After apply, the Container Apps URL will be a new *.azurecontainerapps.io hostname.

subscription_id       = "00000000-0000-0000-0000-000000000000"
resource_group_name   = "rg-ukgolfmap-uk-south"
location              = "uksouth"
container_image       = "ghcr.io/damonshetty/golf-assist:31cc8e1"
registry_server       = "ghcr.io"
registry_username     = "damonshetty"
registry_password     = ""
use_acr               = false
azure_openai_endpoint = "https://aif-shared-uksouth-damon.services.ai.azure.com/"
azure_openai_api_key  = ""
admin_token           = ""
private_access_token  = ""
listing_base_url      = "https://ukgolfmap.co.uk"
allowed_ip_cidrs      = []
