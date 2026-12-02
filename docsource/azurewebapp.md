## Overview

The [`AzureWebApp` store type](azurewebapp.md) represents a single Azure Web App (or deployment slot) and manages
the TLS/SSL certificates bound to its custom hostnames. Each inventoried/managed entry corresponds to a custom
hostname configured on the Web App, identified by its Alias. The Azure Web App Orchestrator extension implements the
Inventory, Management Add, and Management Remove job types for this store type.

## Requirements

No additional Azure configuration is required beyond granting the Service Principal the
[role permissions](content.md#azure-service-principal-azure-resource-manager-authentication) described in the main
requirements section. Each custom hostname that will be managed must already be
added to the Web App as a [custom domain](https://learn.microsoft.com/en-us/azure/app-service/app-service-web-tutorial-custom-domain)
prior to binding a certificate to it with this extension.

This store type does not implement the Discovery job. Certificate stores must be created manually (or via API/kfutil)
for each Web App/slot that should be managed, using the Web App's Azure Resource Manager resource ID as the Store
Path.
