<h1 align="center" style="border-bottom: none">
	Azure Web App Universal Orchestrator Extension
</h1>

<p align="center">
  <!-- Badges -->
<img src="https://img.shields.io/badge/integration_status-production-3D1973?style=flat-square" alt="Integration Status: production" />
<a href="https://github.com/Keyfactor/azure-webapp-orchestrator/releases"><img src="https://img.shields.io/github/v/release/Keyfactor/azure-webapp-orchestrator?style=flat-square" alt="Release" /></a>
<img src="https://img.shields.io/github/issues/Keyfactor/azure-webapp-orchestrator?style=flat-square" alt="Issues" />
<img src="https://img.shields.io/github/downloads/Keyfactor/azure-webapp-orchestrator/total?style=flat-square&label=downloads&color=28B905" alt="GitHub Downloads (all assets, all releases)" />
</p>

<p align="center">
  <!-- TOC -->
  <a href="#support">
	<b>Support</b>
  </a>
  ·
  <a href="#installation">
	<b>Installation</b>
  </a>
  ·
  <a href="#license">
	<b>License</b>
  </a>
  ·
  <a href="https://github.com/orgs/Keyfactor/repositories?q=orchestrator">
	<b>Related Integrations</b>
  </a>
</p>

## Overview

The Azure Web App Orchestrator extension remotely manages certificates bound to custom hostnames on
an [Azure Web App](https://learn.microsoft.com/en-us/azure/app-service/overview) (App Service), including
deployment slots. In Azure App Service, TLS/SSL is enabled for a custom domain by uploading a certificate as a
[`Microsoft.Web/certificates`](https://learn.microsoft.com/en-us/azure/app-service/configure-ssl-certificate) resource
and binding it to a hostname using [SNI SSL](https://learn.microsoft.com/en-us/azure/app-service/configure-ssl-bindings).
The Azure Web App Orchestrator extension automates this certificate lifecycle&mdash;uploading, binding, rebinding, and
removing certificates&mdash;directly from Keyfactor Command.

The extension implements the Inventory, Management Add, and Management Remove job types via the single
[`AzureWebApp` store type](docsource/azurewebapp.md). Each Certificate Store instance represents a single Web App
(or deployment slot), and each certificate managed within that store is represented by the custom hostname it
secures (the hostname is used as the certificate's Alias).

> [!NOTE]
> Only Bring-Your-Own-Certificate (BYOC) PFX (PKCS#12) certificates are supported at this time. Azure App Service
> Managed Certificates (free, auto-renewed certificates issued by Azure for a custom domain) are not created,
> renewed, or otherwise managed by this extension, and are excluded from Inventory results.

## Compatibility

This integration is compatible with Keyfactor Universal Orchestrator version 10.4 and later.

## Support

The Azure Web App Universal Orchestrator extension is supported by Keyfactor. If you require support for any issues
or have a feature request, please open a support ticket by either contacting your Keyfactor representative or via
the Keyfactor Support Portal at https://support.keyfactor.com.

> If you want to contribute bug fixes or additional enhancements, use the **[Pull requests](../../pulls)** tab.

## Requirements & Prerequisites

Before installing the Azure Web App Universal Orchestrator extension, we recommend that you
install [kfutil](https://github.com/Keyfactor/kfutil). Kfutil is a command-line tool that simplifies the process of
creating store types, installing extensions, and instantiating certificate stores in Keyfactor Command.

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
back to Command as an inventoried certificate, using the hostname as the Alias. The certificate contents reported
are read from the corresponding `Microsoft.Web/certificates` resource (matched by thumbprint) in the same resource
group as the Web App. Hostnames bound to an App Service Managed Certificate (identified by Azure as auto-issued for
a specific custom domain) are not BYOC certificates and are skipped during Inventory.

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

## Installation

1. **Download the latest Azure Web App Universal Orchestrator extension from the [releases page](../../releases/latest).**

   Unzip the archive containing extension assemblies to a known location.

   > If you don't see an asset matching your Universal Orchestrator version/architecture, you may need to build the
   > extension from source following the [build instructions](#building) below.

2. **Locate the Universal Orchestrator extensions directory.**

   * Default on Windows: `C:\Program Files\Keyfactor\Keyfactor Orchestrator\extensions`
   * Default on Linux: `/opt/keyfactor/orchestrator/extensions`

3. **Create a new directory for the Azure Web App Orchestrator extension inside the extensions directory (e.g. `AzureWebAppOrchestrator`), and copy the contents of the unzipped archive into it.**

4. **Restart the Universal Orchestrator service.**

   Restarting the service allows the Universal Orchestrator to pick up the new extension. Confirm that the
   extension loaded successfully by checking the Universal Orchestrator logs.

5. **(Optional) PAM Provider**

   The Azure Web App Orchestrator extension supports the Keyfactor [PAM Provider](https://github.com/orgs/Keyfactor/repositories?q=pam) framework for the **Server Password** and **ClientCertificate** fields. If you want to use a PAM provider for these fields, install the appropriate PAM provider extension to the Universal Orchestrator _before_ creating Certificate Stores, and configure the field with the appropriate PAM syntax. See [PAM Provider Eligible Fields](#pam-provider-eligible-fields) below for more information.

Refer to the [Keyfactor Command Universal Orchestrator documentation](https://software.keyfactor.com/Core-OnPrem/Current/Content/ReferenceGuide/Certificate%20Stores.htm) for more information on extension installation.

## Certificate Store Types

To use the Azure Web App Universal Orchestrator extension, you **must** create the `AzureWebApp` Certificate Store
Type. This only needs to happen _once_ per Keyfactor Command instance.

### AzureWebApp

<details>
<summary>Click to expand details</summary>

The `AzureWebApp` store type represents a single Azure Web App (or deployment slot) and manages the TLS/SSL
certificates bound to its custom hostnames. Each inventoried/managed entry corresponds to a custom hostname
configured on the Web App, identified by its Alias.

No additional Azure configuration is required beyond granting the Service Principal the role permissions described
in the [Requirements](#azure-service-principal-azure-resource-manager-authentication) section. Each custom hostname
that will be managed must already be added to the Web App as a custom domain prior to binding a certificate to it
with this extension.

This store type does not implement the Discovery job. Certificate stores must be created manually (or via API/kfutil)
for each Web App/slot that should be managed, using the Web App's Azure Resource Manager resource ID as the Store
Path.

#### Supported Operations

| Operation    | Is Supported |
|--------------|--------------|
| Add          | ✅ Checked |
| Remove       | ✅ Checked |
| Discovery    | 🔲 Unchecked |
| Reenrollment | 🔲 Unchecked |
| Create       | 🔲 Unchecked |

#### Store Type Creation

##### Using kfutil:

`kfutil` is a custom CLI for the Keyfactor Command API and can be used to create certificate store types.
For more information on [kfutil](https://github.com/Keyfactor/kfutil) check out the [docs](https://github.com/Keyfactor/kfutil?tab=readme-ov-file#quickstart)

<details>
<summary>Click to expand AzureWebApp kfutil details</summary>

##### Using online definition from GitHub:

This will reach out to GitHub and pull the latest store-type definition
```shell
# Azure Web App
kfutil store-types create AzureWebApp
```

##### Offline creation using integration-manifest file:

If required, it is possible to create store types from the [integration-manifest.json](./integration-manifest.json)
included in this repo. You would first download the [integration-manifest.json](./integration-manifest.json) and
then run the following command in your offline environment.
```shell
kfutil store-types create --from-file integration-manifest.json
```
</details>

#### Manual Creation

Below are instructions on how to create the `AzureWebApp` store type manually in the Keyfactor Command Portal

<details>
<summary>Click to expand manual AzureWebApp details</summary>

Create a store type called `AzureWebApp` with the attributes in the tables below:

##### Basic Tab

| Attribute | Value | Description |
| --------- | ----- | ----- |
| Name | Azure Web App | Display name for the store type (may be customized) |
| Short Name | AzureWebApp | Short display name for the store type |
| Capability | AzureWebApp | Store type name orchestrator will register with. Check the box to allow entry of value |
| Supports Add | ✅ Checked | Indicates that the Store Type supports Management Add |
| Supports Remove | ✅ Checked | Indicates that the Store Type supports Management Remove |
| Supports Discovery | 🔲 Unchecked | Indicates that the Store Type supports Discovery |
| Supports Reenrollment | 🔲 Unchecked | Indicates that the Store Type supports Reenrollment |
| Supports Create | 🔲 Unchecked | Indicates that the Store Type supports store creation |
| Needs Server | ✅ Checked | Determines if a target server name is required when creating store |
| Blueprint Allowed | 🔲 Unchecked | Determines if store type may be included in an Orchestrator blueprint |
| Uses PowerShell | 🔲 Unchecked | Determines if underlying implementation is PowerShell |
| Requires Store Password | 🔲 Unchecked | Enables users to optionally specify a store password when defining a Certificate Store. |
| Supports Entry Password | 🔲 Unchecked | Determines if an individual entry within a store can have a password. |

##### Advanced Tab

| Attribute | Value | Description |
| --------- | ----- | ----- |
| Supports Custom Alias | Forbidden | Determines if an individual entry within a store can have a custom Alias. |
| Private Key Handling | Required | This determines if Keyfactor can send the private key associated with a certificate to the store. |
| PFX Password Style | Default | 'Default' - PFX password is randomly generated, 'Custom' - PFX password may be specified when the enrollment job is created (Requires the Allow Custom Password application setting to be enabled.) |

##### Custom Fields Tab

Custom fields operate at the store level and are used to control how the orchestrator connects to the remote target server. Below are the required custom fields for the `AzureWebApp` store type.

| Name | Display Name | Type | Default Value | Required | Description |
| ---- | ------------ | ---- | -------------- | -------- | ----------- |
| ServerUsername | Server Username | Secret |  | ✅ Checked | The Application ID of the Service Principal used to authenticate with Azure Resource Manager for managing Web App certificates. |
| ServerPassword | Server Password | Secret |  | 🔲 Unchecked | A Client Secret that the extension will use to authenticate with Azure Resource Manager for managing Web App certificates, OR the password that encrypts the private key in ClientCertificate. If Client Cert Auth is used _and_ the Client Certificate's private key is not encrypted, you **must** select 'No Value' for this field. |
| ClientCertificate | Client Certificate | Secret |  | 🔲 Unchecked | The client certificate used to authenticate with Azure Resource Manager for managing Web App certificates. See the [requirements](#client-certificate-or-client-secret) for more information. If Client Certificate Auth is not used, you **must** select 'No Value' for this field. |
| AzureCloud | Azure Global Cloud Authority Host | Multiple Choice | public,china,germany,government | 🔲 Unchecked | Specifies the Azure Cloud instance used by the organization. |

</details>
</details>

## Certificate Store Configuration

After creating the `AzureWebApp` store type and installing the Azure Web App Universal Orchestrator extension, you
can create new Certificate Stores. Below is a summary of each configuration field; a Certificate Store represents a
single Web App (or deployment slot).

| Field | Description | Where to find it in Azure |
|-------|-------------|---------------------------|
| Client Machine | The Azure Tenant (directory) ID that owns the Web App. | **Microsoft Entra ID** > **Overview** > **Tenant ID**. Also shown on the Service Principal's App Registration **Overview** page as **Directory (tenant) ID**. |
| Store Path | The full Azure Resource Manager resource ID of the target Web App or deployment slot, e.g. `/subscriptions/{subId}/resourceGroups/{rg}/providers/Microsoft.Web/sites/{name}` (or `.../sites/{name}/slots/{slot}` for a deployment slot). | Open the Web App (or deployment slot) in the Azure Portal > **Overview** or **Properties** blade > copy the **Resource ID**. |
| Server Username | The Application (client) ID of the Service Principal used to authenticate to Azure Resource Manager. | **Microsoft Entra ID** > **App registrations** > *your app* > **Overview** > **Application (client) ID**. |
| Server Password | The Client Secret for the Service Principal, or the password protecting the Client Certificate's private key. | **App registrations** > *your app* > **Certificates & secrets** > **Client secrets** > copy the secret **Value** immediately after creating it (it is not retrievable later). If using Client Certificate authentication with an encrypted private key, this is the PFX's private key password instead. |
| Client Certificate | The Base64-encoded PFX client certificate used for Client Certificate authentication (if used instead of a Client Secret). | This is generated locally (not retrieved from Azure); only the certificate's _public key_ is uploaded to **App registrations** > *your app* > **Certificates & secrets** > **Certificates**. See [Client Certificate or Client Secret](#client-certificate-or-client-secret). |
| Azure Cloud | The Azure Cloud instance hosting the tenant/subscription (`public`, `china`, `germany`, or `government`). | Determined by which Azure environment your subscription is deployed in; use `public` unless your organization specifically uses a national/sovereign cloud. |

> [!NOTE]
> The **Alias** is not a store-level field above—it is set per-certificate when creating an Inventory entry or submitting a
> Management Add/Remove job. The Alias **must be the exact custom domain hostname** (e.g. `www.contoso.com`) that the
> certificate should be bound to. That hostname must already be configured as a custom domain on the Web App—found in
> the Azure Portal under the Web App > **Custom domains**—before a certificate can be bound to it.

### Using kfutil CLI

<details>
<summary>Click to expand details</summary>

1. **Generate a CSV template for the AzureWebApp certificate store**

	```shell
	kfutil stores import generate-template --store-type-name AzureWebApp --outpath AzureWebApp.csv
	```
2. **Populate the generated CSV file**

	Open the CSV file, and reference the table below to populate parameters for each **Attribute**.

   | Attribute | Description |
   | --------- | ----------- |
   | Category | Select "Azure Web App" or the customized certificate store name from the previous step. |
   | Container | Optional container to associate certificate store with. |
   | Client Machine | The Azure Tenant (directory) ID that owns the Web App. |
   | Store Path | The Azure Resource Manager resource ID of the target Web App or deployment slot that will be managed by the Azure Web App Orchestrator extension. |
   | Orchestrator | Select an approved orchestrator capable of managing `AzureWebApp` certificates. Specifically, one with the `AzureWebApp` capability. |
   | Properties.ServerUsername | The Application ID of the Service Principal used to authenticate with Azure Resource Manager for managing Web App certificates. |
   | Properties.ServerPassword | A Client Secret that the extension will use to authenticate with Azure Resource Manager for managing Web App certificates, OR the password that encrypts the private key in ClientCertificate. If Client Cert Auth is used _and_ the Client Certificate's private key is not encrypted, you **must** select 'No Value' for this field. |
   | Properties.ClientCertificate | The client certificate used to authenticate with Azure Resource Manager for managing Web App certificates. See the [requirements](#client-certificate-or-client-secret) for more information. If Client Certificate Auth is not used, you **must** select 'No Value' for this field. |
   | Properties.AzureCloud | Specifies the Azure Cloud instance used by the organization. |

3. **Import the CSV file to create the certificate stores**

	```shell
	kfutil stores import csv --store-type-name AzureWebApp --file AzureWebApp.csv
	```

</details>

#### PAM Provider Eligible Fields

<details>
<summary>Attributes eligible for retrieval by a PAM Provider on the Universal Orchestrator</summary>

If a PAM provider was installed _on the Universal Orchestrator_ in the [Installation](#installation) section, the
following parameters can be configured for retrieval _on the Universal Orchestrator_.

   | Attribute | Description |
   | --------- | ----------- |
   | ServerPassword | A Client Secret that the extension will use to authenticate with Azure Resource Manager for managing Web App certificates, OR the password that encrypts the private key in ClientCertificate. |
   | ClientCertificate | The client certificate used to authenticate with Azure Resource Manager for managing Web App certificates. |

Please refer to the **Universal Orchestrator (remote)** usage section ([PAM providers on the Keyfactor Integration Catalog](https://keyfactor.github.io/integrations-catalog/content/pam)) for your selected PAM provider for instructions on how to load attributes orchestrator-side.
> Any secret can be rendered by a PAM provider _installed on the Keyfactor Command server_. The above parameters are specific to attributes that can be fetched by an installed PAM provider running on the Universal Orchestrator server itself.

</details>

> The content in this section can be supplemented by the [official Command documentation](https://software.keyfactor.com/Core-OnPrem/Current/Content/ReferenceGuide/Certificate%20Stores.htm?Highlight=certificate%20store).

## License

Apache License 2.0, see [LICENSE](LICENSE).

## Related Integrations

See all [Keyfactor Universal Orchestrator extensions](https://github.com/orgs/Keyfactor/repositories?q=orchestrator).
