## Overview

The Azure Web App Orchestrator extension remotely manages certificates bound to custom hostnames on
an [Azure Web App](https://learn.microsoft.com/en-us/azure/app-service/overview) (App Service), including
deployment slots. In Azure App Service, TLS/SSL is enabled for a custom domain by uploading a certificate as a
[`Microsoft.Web/certificates`](https://learn.microsoft.com/en-us/azure/app-service/configure-ssl-certificate) resource
and binding it to a hostname using [SNI SSL](https://learn.microsoft.com/en-us/azure/app-service/configure-ssl-bindings).
The Azure Web App Orchestrator extension automates this certificate lifecycle&mdash;uploading, binding, rebinding, and
removing certificates&mdash;directly from Keyfactor Command.

The extension implements the Inventory and Management Add/Remove job types via the single
[`AzureWebApp` store type](azurewebapp.md). Each Certificate Store instance represents a single Web App (or
deployment slot), and each certificate managed within that store is represented by the custom hostname it secures
(the hostname is used as the certificate's Alias).

> [!NOTE]
> Only Bring-Your-Own-Certificate (BYOC) PFX (PKCS#12) certificates are supported at this time. Azure App Service
> Managed Certificates (free, auto-renewed certificates issued by Azure for a custom domain) are not created,
> renewed, or otherwise managed by this extension, and are excluded from Inventory results.

## Requirements

### Azure Service Principal (Azure Resource Manager Authentication)

The Azure Web App Orchestrator extension uses
an [Azure Service Principal](https://learn.microsoft.com/en-us/entra/identity-platform/app-objects-and-service-principals?tabs=browser)
to authenticate to [Azure Resource Manager](https://learn.microsoft.com/en-us/azure/azure-resource-manager/management/overview)
(ARM) in order to manage Web App certificates and hostname bindings.
Follow [Microsoft's documentation](https://learn.microsoft.com/en-us/entra/identity-platform/howto-create-service-principal-portal)
to create a service principal. Both Client Secret authentication and Client Certificate authentication (mTLS) are
supported.

The Service Principal must be granted an Azure role, scoped to at minimum the resource group(s) containing the
target Web App(s), that includes the following permissions:

- `Microsoft.Web/sites/read`
- `Microsoft.Web/sites/write`
- `Microsoft.Web/certificates/read`
- `Microsoft.Web/certificates/write`
- `Microsoft.Web/certificates/delete`

The built-in [Website Contributor](https://learn.microsoft.com/en-us/azure/role-based-access-control/built-in-roles/web-and-mobile#website-contributor)
role satisfies these requirements. Alternatively, a [custom role](https://learn.microsoft.com/en-us/azure/role-based-access-control/custom-roles)
may be created with only the permissions listed above for least-privilege scenarios.

> [!NOTE]
> The custom hostname(s) managed by the extension must already be added to the Web App as a
> [custom domain](https://learn.microsoft.com/en-us/azure/app-service/app-service-web-tutorial-custom-domain) before
> a certificate can be bound to it. The orchestrator does not add or validate custom domains&mdash;it only manages the
> certificate uploaded to Azure and the binding between that certificate and an existing hostname.

#### Client Certificate or Client Secret

The Azure Web App Orchestrator extension supports
both [client certificate authentication](https://learn.microsoft.com/en-us/entra/identity-platform/certificate-credentials)
and client secret authentication against Microsoft Entra ID.

* **Client Secret&mdash;** Create a Client Secret for the Service Principal's App Registration in the Azure Portal
  (**App registrations** > *your app* > **Certificates & secrets** > **Client secrets**). This secret will be used
  as the **Server Password** field in the [Certificate Store Configuration](#certificate-store-configuration)
  section.
* **Client Certificate&mdash;** Create a client certificate key pair with the Client Authentication extended key
  usage and upload the _public key_ certificate (no private key) to the Service Principal's App Registration
  (**Certificates & secrets** > **Certificates**). The certificate (including the private key) will be used as the
  **ClientCertificate** field in the [Certificate Store Configuration](#certificate-store-configuration) section.

  The certificate must be a Base64-encoded PKCS#12 (PFX) file with a matching private key.

  If the private key is encrypted, the encryption password must be supplied in the **Server Password** field. If the
  private key is not encrypted, or Client Certificate authentication is not used, the **Server Password**/
  **ClientCertificate** fields must be set to "No Value" as appropriate.

### Azure Cloud

By default, the extension authenticates against the Azure Public Cloud. If your Azure resources are hosted in a
national/sovereign cloud, set the **Azure Global Cloud Authority Host** field to the appropriate value
(`public`, `china`, `germany`, or `government`) when configuring the Certificate Store.

## Extension Mechanics

### Inventory

The Inventory job inspects the hostname bindings ([`hostNameSslStates`](https://learn.microsoft.com/en-us/rest/api/appservice/web-apps/get#hostnamesslstate))
configured on the target Web App (or slot). Any hostname with an enabled SSL state (SNI or IP-based) is reported
back to Command as an inventoried certificate, using the hostname as the Alias. The certificate contents reported are
read from the corresponding `Microsoft.Web/certificates` resource (matched by thumbprint) in the same resource group
as the Web App. Hostnames bound to an App Service Managed Certificate (identified by Azure as auto-issued for a
specific custom domain) are not BYOC certificates and are skipped during Inventory.

### Management &ndash; Add

The Management Add job uploads the supplied PFX (PKCS#12) certificate as a new `Microsoft.Web/certificates` resource
in the same resource group and region as the Web App, and then creates (or updates, if **Overwrite**/Replace is used)
the hostname's binding to point at the newly uploaded certificate using [SNI SSL](https://learn.microsoft.com/en-us/azure/app-service/configure-ssl-bindings#sni-ssl).
If a different certificate was previously bound to that hostname, and no other hostname binding references it, the
orphaned `Microsoft.Web/certificates` resource is automatically removed.

> [!IMPORTANT]
> The certificate submitted for the Management Add job must be in PKCS#12 (PFX) format with a private key, and a
> **Private Key Password** must be supplied. The **Alias** must be the HTTPS hostname to bind the certificate to
> (e.g. `www.contoso.com`), and that hostname must already exist as a custom domain on the Web App. Only BYOC PFX
> certificates are supported; App Service Managed Certificates cannot be uploaded or managed through this extension.

### Management &ndash; Remove

The Management Remove job disables the HTTPS binding for the supplied hostname (Alias) and, if no other hostname
binding references the same certificate, removes the backing `Microsoft.Web/certificates` resource.

## Certificate Store Configuration

| Field | Description | Where to find it in Azure |
|-------|-------------|---------------------------|
| Client Machine | The Azure Tenant (directory) ID that owns the Web App. | **Microsoft Entra ID** > **Overview** > **Tenant ID**. Also shown on the Service Principal's App Registration **Overview** page as **Directory (tenant) ID**. |
| Store Path | The full Azure Resource Manager resource ID of the target Web App or deployment slot, e.g. `/subscriptions/{subId}/resourceGroups/{rg}/providers/Microsoft.Web/sites/{name}` (or `.../sites/{name}/slots/{slot}` for a deployment slot). | Open the Web App (or deployment slot) in the Azure Portal > **Overview** or **Properties** blade > copy the **Resource ID**. |
| Server Username | The Application (client) ID of the Service Principal used to authenticate to Azure Resource Manager. | **App registrations** > *your app* > **Overview** > **Application (client) ID**. |
| Server Password | The Client Secret for the Service Principal, or the password protecting the Client Certificate's private key. | **App registrations** > *your app* > **Certificates & secrets** > **Client secrets** > copy the secret **Value** immediately after creating it (it is not retrievable later). If using Client Certificate authentication with an encrypted private key, this is the PFX's private key password instead. |
| Client Certificate | The Base64-encoded PFX client certificate used for Client Certificate authentication (if used instead of a Client Secret). | This is generated locally (not retrieved from Azure); only the certificate's _public key_ is uploaded to **App registrations** > *your app* > **Certificates & secrets** > **Certificates**. See [Client Certificate or Client Secret](#client-certificate-or-client-secret). |
| Azure Cloud | The Azure Cloud instance hosting the tenant/subscription (`public`, `china`, `germany`, or `government`). | Determined by which Azure environment your subscription is deployed in; use `public` unless your organization specifically uses a national/sovereign cloud. |

> [!NOTE]
> The **Alias** is not a store-level field above—it is set per-certificate when creating an Inventory entry or submitting a
> Management Add/Remove job. The Alias **must be the exact custom domain hostname** (e.g. `www.contoso.com`) that the
> certificate should be bound to. That hostname must already be configured as a custom domain on the Web App—found in
> the Azure Portal under the Web App > **Custom domains**—before a certificate can be bound to it.
