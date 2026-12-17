# SupportFlow on Azure

**Status — local validation only.** The production image, database initialization and Bicep templates have local checks. Azure networking, identity, storage, resource availability and pricing still need a live rehearsal. GitHub Actions runs tests only.

## Local checks with no Azure account

Use PowerShell 7.2 or later, Docker Desktop in Linux mode and the .NET 10 SDK. For the static checks, install the standalone [Bicep CLI](https://learn.microsoft.com/azure/azure-resource-manager/bicep/install). The initial image build and package restore may download public dependencies. The infrastructure check compiles local modules with `--no-restore`.

```powershell
dotnet restore
.\Test-Docker.ps1
.\Test-Production.ps1
.\Test-Infrastructure.ps1
```

The production rehearsal creates a uniquely named Compose project with SQL Server 2022 Developer Edition, random credentials, a private volume and an ephemeral port on `127.0.0.1`. It does not reuse the development database, bind the SQL port or mount existing attachments. It uses HTTP on loopback to simulate the connection behind a TLS terminator. Never send these requests over an untrusted network. Only the Azure rehearsal can verify the public HTTPS boundary.

The script builds the runtime image, checks the non-root user and image contents, migrates an empty database, creates one administrator, and creates two requesters and a technician through the API. It checks that Swagger is unavailable, confirms a ticket with a PNG, repeats the bootstrap with a different password, replaces the API container, then checks the original login, five events, file bytes and access denial. It removes the test containers and volume on exit. The local image remains available as `supportflow-api:production-check`.

`Test-Infrastructure.ps1 -Bicep <path-to-bicep>` also accepts a standalone compiler path. It checks the compiled ARM template, input bindings, ingress, SQL authentication, file storage and secret handling. It exercises both phases and rejects unsafe or malformed inputs. It never contacts a subscription.

## Design

| Component | Purpose |
| --- | --- |
| Azure Developer CLI and Bicep | Create the foundation first, then publish the app by immutable digest after database setup. |
| Container Registry Basic | Hold the Linux image tagged by the Git commit. Admin credentials are disabled. |
| Container Apps Consumption | Run one replica on port 8080 behind HTTPS ingress. Allow one presenter IPv4 address as a `/32`. Protected operations still require JWT. |
| User-assigned managed identity | Pull the image with AcrPull and use Microsoft Entra authentication for Azure SQL. |
| Azure SQL Database Basic | Store tickets and users. Permit the app subnet and the presenter's single address for database administration. |
| Azure Files | Persist private attachments on a dedicated SMB share. The environment uses the storage key for the mount. The key is never an app setting or a template output. The storage firewall permits the app subnet. |

The setup deliberately separates the initial migration from the web process. Only `--bootstrap-demo` receives a database administrator token and an initial password. The runtime principal has table-specific read and write grants, no schema-management rights and no update or delete grant on history. The local test uses an SQL login with those grants. In Azure the bootstrap maps the managed identity's **client ID** to a contained database principal. See [Microsoft's SQL user syntax](https://learn.microsoft.com/sql/t-sql/statements/create-user-transact-sql) and [managed identity connections](https://learn.microsoft.com/sql/connect/ado-net/sql/azure-active-directory-authentication).

The service runs in `Production`. It never loads the shared Development password or exposes Swagger. `Hosting__HttpsAtIngress=true` assumes a trusted HTTPS boundary that does not allow insecure ingress. Use the [local Swagger guide](../README.md#walk-through-the-api-in-swagger) to prepare requests, then use an HTTPS client for the cloud rehearsal.

## Stop here for local validation

**Everything below is a future, billable deployment procedure.** Do not run it until the subscription owner approves the region, expected cost, time window and cleanup owner. Check quotas, provider registrations, credits, and prices for the registry, Container Apps environment, SQL, storage, traffic and logging. Budget alerts do not stop spending. One replica stays up while the API is deployed.

Use a dedicated environment in an Azure public cloud subscription with no shared resources. Verify both the environment name and resource group are unused. The Bicep template targets a subscription, creates a dedicated resource group and grants a scoped role. The operator needs permission to deploy at that scope, create role assignments and push to the registry. Use a Microsoft Entra **user** account that can administer the new SQL server. Use a stable public IPv4 address with direct SQL connectivity. Corporate VPNs or firewalls can change the outbound IP or block SQL.

Run from a clean checkout in one private PowerShell session. Stop at any failed command. Never paste tokens, environment dumps, connection strings or real credentials into commits, issues, videos or CI logs. Keep `.azure/` private. The following commands use the Azure CLI (`az`) for identity and registry access, the [Azure Developer CLI](https://learn.microsoft.com/azure/developer/azure-developer-cli/get-started) (`azd`) for infrastructure, and Docker for the image. Use `azd provision` for each pass. There is no automatic `azd up` or CI deployment.

### 1. Sign in and prepare the foundation

```powershell
$ErrorActionPreference = 'Stop'
$subscription = Read-Host 'Approved subscription ID'
$region = Read-Host 'Approved Azure region'
$environment = Read-Host 'New environment name, e.g. sf-demo-01'
$ip = Read-Host 'Your public IPv4 address, no CIDR suffix'
az login
az account set --subscription $subscription
azd auth login
azd env new $environment --subscription $subscription --location $region
azd env set SUPPORTFLOW_PRESENTER_IP $ip
azd env set SUPPORTFLOW_ADMIN_OBJECT_ID (az ad signed-in-user show --query id -o tsv)
azd env set SUPPORTFLOW_ADMIN_LOGIN (az ad signed-in-user show --query userPrincipalName -o tsv)
azd env set SUPPORTFLOW_IMAGE_DIGEST foundation
$env:SUPPORTFLOW_JWT_KEY = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
azd provision --environment $environment
if ($LASTEXITCODE) { throw 'Provision failed. Check resources before retrying.' }
```

Keep the signing key in this process for both passes. Do not use `azd env set` for it. If you need to resume later, regenerate the key and expect previously issued JWTs to become invalid. The preprovision hook validates the inputs locally. The first pass creates the SQL database, network, registry, identity, storage and Container Apps environment. The application itself is absent until a digest is provided.

### 2. Build and publish the exact image, then initialize the database

```powershell
if (git status --porcelain) { throw 'Use a clean checkout.' }
$sha = git rev-parse HEAD
$registry = azd env get-value AZURE_CONTAINER_REGISTRY_NAME
$hostName = azd env get-value AZURE_CONTAINER_REGISTRY_ENDPOINT
$sqlHost = azd env get-value SUPPORTFLOW_SQL_HOST
$clientId = azd env get-value SUPPORTFLOW_RUNTIME_CLIENT_ID
$image = "$hostName/supportflow:$sha"
az acr login --name $registry
if ($LASTEXITCODE) { throw 'Registry login failed.' }
docker build --platform linux/amd64 -t $image .
if ($LASTEXITCODE) { throw 'Image build failed.' }
docker push $image
if ($LASTEXITCODE) { throw 'Image push failed.' }
$digest = az acr repository show --name $registry --image "supportflow:$sha" --query digest -o tsv
if ($digest -cnotmatch '^sha256:[a-f0-9]{64}$') { throw 'Registry digest missing.' }

try {
    $env:Bootstrap__ConnectionString = "Server=$sqlHost;Database=SupportFlow;Encrypt=True;TrustServerCertificate=False"
    $env:Bootstrap__RuntimeClientId = $clientId
    $env:Bootstrap__SqlAccessToken = az account get-access-token --resource https://database.windows.net/ --query accessToken -o tsv
    if ($LASTEXITCODE -or !$env:Bootstrap__SqlAccessToken) { throw 'No SQL token.' }
    $env:Bootstrap__AdminPassword = Read-Host 'Unique admin password from your password manager (24+ characters)' -MaskInput
    docker run --rm --env Bootstrap__ConnectionString --env Bootstrap__RuntimeClientId `
        --env Bootstrap__SqlAccessToken --env Bootstrap__AdminPassword $image --bootstrap-demo
    if ($LASTEXITCODE) { throw 'Bootstrap failed. Do not deploy the API.' }
}
finally {
    Remove-Item Env:Bootstrap__ConnectionString, Env:Bootstrap__RuntimeClientId, Env:Bootstrap__SqlAccessToken, Env:Bootstrap__AdminPassword -ErrorAction SilentlyContinue
}
```

The migration command requires an existing database named `SupportFlow`. It creates `admin@example.com` only if the users table is empty. Repeating it preserves passwords. A mismatched runtime identity must be investigated before retrying. Keep the administrator password in the password manager. If SQL refuses a new connection, verify the active tenant, firewall rule, client IP, SQL readiness and outbound TCP connectivity.

### 3. Enable the API and verify the deployment

```powershell
azd env set SUPPORTFLOW_IMAGE_DIGEST $digest
if ($LASTEXITCODE) { throw 'Failed to select image.' }
azd provision --environment $environment
if ($LASTEXITCODE) { throw 'App provisioning failed.' }
$endpoint = azd env get-value SUPPORTFLOW_API_URL
if ($endpoint -notmatch '^https://') { throw 'No HTTPS endpoint.' }
(Invoke-WebRequest "$endpoint/api/v1/auth/me" -SkipHttpErrorCheck).StatusCode
```

Expect 401 from the allowed IP without a token. Verify that another address cannot reach the API. Check the active image digest and replica count in Container Apps. Validate TLS without bypassing certificate verification. Check that Swagger stays unavailable.

1. Sign in through `POST /api/v1/auth/login`. As the initial administrator, create a category, two requesters and a technician with distinct credentials.
2. Repeat the [acceptance walkthrough](../README.md#reproduce-the-local-mvp-acceptance-check) using those accounts. Restart the running revision with the same storage. Verify the two solutions, history, authorization and attachment hash.
3. Verify that exclusive locks on `.pending` markers work on the [Azure Files mount](https://learn.microsoft.com/azure/container-apps/storage-mounts) and that recovery preserves committed files. Keep the replica limit at one. Do not assume local Docker volumes prove SMB semantics.
4. Capture the commit, CI run, deployed revision, sanitized HTTPS responses and a short recording. Avoid recording logins or the portal's account details. Record any failure before cleanup.

### 4. Remove the temporary environment

Run cleanup even if a later deployment step failed. Confirm the selected subscription, environment and resource list first. Deleting this group removes its database and uploaded data.

```powershell
$group = "rg-supportflow-$environment"
az account show --query name -o tsv
az resource list --resource-group $group --query "[].{Name:name,Type:type}" -o table
azd down --environment $environment
az group exists --name $group --subscription $subscription
Remove-Item Env:SUPPORTFLOW_JWT_KEY -ErrorAction SilentlyContinue
```

Expect `false` from the last Azure check. If deletion is incomplete, inspect the remaining resources before taking further action. Verify costs and any retained resources in the subscription. Keep the walkthrough and redacted evidence instead of leaving the API running.
