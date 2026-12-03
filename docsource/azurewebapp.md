## Overview

The [`AzureWebApp` store type](azurewebapp.md) represents a single Azure Web App (or deployment slot) and manages
the TLS/SSL certificates bound to its custom hostnames. Each inventoried/managed entry corresponds to a custom
hostname configured on the Web App, identified by its Alias. The Azure Web App Orchestrator extension implements the
Inventory, Management Add, and Management Remove job types for this store type.

This extension manages **"Bring Your Own Certificate" (BYOC) PFX certificates only** - the certificate type Azure
Web App lists under Certificates as "Bring your own certificates (.pfx)". Keyfactor Command supplies certificates to
this extension as PKCS#12 (PFX) with a private key, which are uploaded as `Microsoft.Web/certificates` resources and
bound to the target hostname. The following certificate types are **out of scope** and are not created, inventoried,
or managed by this extension:

- **App Service Managed Certificates** (the free, auto-renewed certificates Azure can issue for a custom domain).
  These are identified in Azure by a populated `CanonicalName` on the certificate resource and are skipped during
  Inventory so they are never reported or altered by this extension.
- **Public key only (.cer) certificate uploads.** This extension always requires a private key (PKCS#12/PFX); content
  that isn't a loadable PFX with a private key is rejected before being sent to Azure.

## Requirements

No additional Azure configuration is required beyond granting the Service Principal the
[role permissions](content.md#azure-service-principal-azure-resource-manager-authentication) described in the main
requirements section. Each custom hostname that will be managed must already be
added to the Web App as a [custom domain](https://learn.microsoft.com/en-us/azure/app-service/app-service-web-tutorial-custom-domain)
prior to binding a certificate to it with this extension.

This store type does not implement the Discovery job. Certificate stores must be created manually (or via API/kfutil)
for each Web App/slot that should be managed, using the Web App's Azure Resource Manager resource ID as the Store
Path.
