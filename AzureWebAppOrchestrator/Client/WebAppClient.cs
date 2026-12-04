// Copyright 2025 Keyfactor
// 
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
// 
//     http://www.apache.org/licenses/LICENSE-2.0
// 
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using Azure;
using Azure.Core;
using Azure.Identity;
using Azure.ResourceManager;
using Azure.ResourceManager.AppService;
using Azure.ResourceManager.AppService.Models;
using Azure.ResourceManager.Resources;
using Keyfactor.Logging;
using Keyfactor.Orchestrators.Extensions;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace AzureWebAppOrchestrator.Client;

public class WebAppClient : IAzureWebAppClient
{
    private readonly ILogger _logger = LogHandler.GetClassLogger<WebAppClient>();

    /// <summary>
    /// The fully qualified ARM resource ID of the target Web App (or deployment slot), e.g.
    /// /subscriptions/{subId}/resourceGroups/{rg}/providers/Microsoft.Web/sites/{name}
    /// or
    /// /subscriptions/{subId}/resourceGroups/{rg}/providers/Microsoft.Web/sites/{name}/slots/{slot}
    /// </summary>
    public ResourceIdentifier SiteResourceId { get; set; }

    public TokenCredential Credential { get; set; }

    public Uri AzureAuthorityHost { get; set; }

    private ArmClient _armClient;
    private ArmClient Arm => _armClient ??= new ArmClient(Credential, default, new ArmClientOptions
    {
        Environment = ResolveArmEnvironment()
    });

    private ArmEnvironment ResolveArmEnvironment()
    {
        if (AzureAuthorityHost == null) return ArmEnvironment.AzurePublicCloud;
        if (AzureAuthorityHost == AzureAuthorityHosts.AzureChina) return ArmEnvironment.AzureChina;
        if (AzureAuthorityHost == AzureAuthorityHosts.AzureGermany) return ArmEnvironment.AzureGermany;
        if (AzureAuthorityHost == AzureAuthorityHosts.AzureGovernment) return ArmEnvironment.AzureGovernment;
        return ArmEnvironment.AzurePublicCloud;
    }

    private WebSiteResource GetSite()
    {
        return Arm.GetWebSiteResource(SiteResourceId);
    }

    public OperationResult<IEnumerable<CurrentInventoryItem>> GetHostNameBindingCertificates()
    {
        try
        {
            return GetHostNameBindingCertificatesImpl();
        }
        catch (RequestFailedException ex)
        {
            throw WrapAzureException(ex, "retrieving Web App hostname bindings/certificates");
        }
    }

    private OperationResult<IEnumerable<CurrentInventoryItem>> GetHostNameBindingCertificatesImpl()
    {
        var result = new OperationResult<IEnumerable<CurrentInventoryItem>> { Result = new List<CurrentInventoryItem>() };
        var items = new List<CurrentInventoryItem>();

        WebSiteResource site = GetSite();
        WebSiteData siteData = site.Get().Value.Data;

        ResourceGroupResource resourceGroup = Arm.GetResourceGroupResource(
            ResourceIdentifier.Parse($"/subscriptions/{SiteResourceId.SubscriptionId}/resourceGroups/{SiteResourceId.ResourceGroupName}"));

        // Build the set of thumbprints that correspond to bring-your-own (uploaded PFX)
        // certificates in the Microsoft.Web/certificates resources that live in the same
        // resource group as the Web App. Note: Azure never returns the raw certificate bytes
        // (CerBlob/PfxBlob) on a GET of a certificate resource - those fields are only ever
        // populated on the request body when the certificate is created. So the actual public
        // certificate bytes are retrieved separately below by connecting to the hostname's TLS
        // binding. App Service Managed Certificates are identified by a populated CanonicalName
        // (the custom domain they were auto-issued for) and are not managed by this extension,
        // so they are skipped here.
        var validByoThumbprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (AppCertificateResource cert in resourceGroup.GetAppCertificates())
        {
            try
            {
                AppCertificateData data = cert.Data;

                if (!string.IsNullOrEmpty(data.CanonicalName))
                {
                    _logger.LogTrace($"Skipping certificate resource [{cert.Id}] - appears to be an App Service Managed Certificate (CanonicalName=[{data.CanonicalName}]), not a BYO PFX certificate.");
                    continue;
                }

                string certThumbprint = data.ThumbprintString;
                if (string.IsNullOrEmpty(certThumbprint)) continue;
                validByoThumbprints.Add(certThumbprint);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, $"Unable to read certificate resource [{cert.Id}]: {ex.Message}");
            }
        }

        foreach (HostNameSslState binding in siteData.HostNameSslStates ?? Enumerable.Empty<HostNameSslState>())
        {
            if (binding.SslState == null || binding.SslState == HostNameBindingSslState.Disabled) continue;

            string bindingThumbprint = binding.ThumbprintString;
            if (string.IsNullOrEmpty(bindingThumbprint)) continue;

            if (!validByoThumbprints.Contains(bindingThumbprint))
            {
                result.Success = false;
                result.ErrorMessage += $"Thumbprint [{bindingThumbprint}] bound to hostname [{binding.Name}] does not correspond to a bring-your-own certificate resource. ";
                continue;
            }

            string certBase64;
            try
            {
                certBase64 = GetPublicCertificateFromHostNameBinding(binding.Name, bindingThumbprint);
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage += $"Could not retrieve certificate contents from TLS binding for hostname [{binding.Name}]: {ex.Message}. ";
                continue;
            }

            items.Add(new CurrentInventoryItem
            {
                Alias = binding.Name,
                Certificates = new List<string> { certBase64 },
                PrivateKeyEntry = false,
                UseChainLevel = false,
                ItemStatus = Keyfactor.Orchestrators.Common.Enums.OrchestratorInventoryItemStatus.Unknown
            });
        }

        result.Result = items;
        return result;
    }

    /// <summary>
    /// Connects to the given hostname over TLS (port 443) and retrieves the public certificate
    /// currently presented by the server, verifying it matches the expected thumbprint reported
    /// by the Web App's hostname SSL binding. This is necessary because Azure does not return the
    /// raw certificate bytes (CerBlob/PfxBlob) when reading back a Microsoft.Web/certificates
    /// resource.
    /// </summary>
    private string GetPublicCertificateFromHostNameBinding(string hostName, string expectedThumbprint)
    {
        using var tcpClient = new TcpClient();
        tcpClient.Connect(hostName, 443);

        using var sslStream = new SslStream(tcpClient.GetStream(), leaveInnerStreamOpen: false,
            userCertificateValidationCallback: (_, _, _, _) => true);
        sslStream.AuthenticateAsClient(hostName);

        using X509Certificate2 remoteCert = new X509Certificate2(sslStream.RemoteCertificate);

        if (!string.Equals(remoteCert.Thumbprint, expectedThumbprint, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Certificate presented by [{hostName}] (thumbprint [{remoteCert.Thumbprint}]) does not match the expected thumbprint [{expectedThumbprint}] from the hostname SSL binding.");
        }

        return Convert.ToBase64String(remoteCert.RawData);
    }

    public void AddOrReplaceCertificateAndBinding(string hostName, byte[] pfxBytes, string pfxPassword)
    {
        try
        {
            AddOrReplaceCertificateAndBindingImpl(hostName, pfxBytes, pfxPassword);
        }
        catch (RequestFailedException ex)
        {
            throw WrapAzureException(ex, $"uploading/binding certificate for hostname [{hostName}]");
        }
    }

    private void AddOrReplaceCertificateAndBindingImpl(string hostName, byte[] pfxBytes, string pfxPassword)
    {
        if (string.IsNullOrWhiteSpace(hostName)) throw new Exception("A hostname (alias) is required to bind a certificate to a Web App.");

        WebSiteResource site = GetSite();
        WebSiteData siteData = site.Get().Value.Data;

        ResourceGroupResource resourceGroup = Arm.GetResourceGroupResource(
            ResourceIdentifier.Parse($"/subscriptions/{SiteResourceId.SubscriptionId}/resourceGroups/{SiteResourceId.ResourceGroupName}"));

        string certificateName = $"{hostName}-{Guid.NewGuid():N}".Substring(0, Math.Min(60, $"{hostName}-{Guid.NewGuid():N}".Length));

        var certData = new AppCertificateData(siteData.Location)
        {
            PfxBlob = pfxBytes,
            Password = pfxPassword,
            ServerFarmId = siteData.AppServicePlanId
        };

        _logger.LogDebug($"Uploading new certificate resource [{certificateName}] to resource group [{resourceGroup.Id.Name}]");

        AppCertificateResource newCert = resourceGroup.GetAppCertificates()
            .CreateOrUpdate(WaitUntil.Completed, certificateName, certData).Value;

        string newThumbprint = newCert.Data.ThumbprintString;

        _logger.LogDebug($"Updating hostname binding [{hostName}] to use thumbprint [{newThumbprint}]");

        HostNameSslState existingBinding = siteData.HostNameSslStates?
            .FirstOrDefault(b => string.Equals(b.Name, hostName, StringComparison.OrdinalIgnoreCase));

        if (existingBinding == null)
        {
            throw new Exception($"Hostname [{hostName}] is not configured as a custom domain on this Web App. " +
                "Add it as a custom domain (hostname binding) in Azure before attempting to bind a certificate to it.");
        }

        string previousThumbprint = existingBinding.ThumbprintString;

        var updatedBinding = new HostNameSslState
        {
            Name = hostName,
            ThumbprintString = newThumbprint,
            SslState = existingBinding.SslState ?? HostNameBindingSslState.SniEnabled,
            HostType = existingBinding.HostType,
            ToUpdate = true
        };

        var patch = new SitePatchInfo();
        patch.HostNameSslStates.Add(updatedBinding);

        site.Update(patch);

        // Clean up the certificate resource that was previously bound to this hostname, if any,
        // and if it is not referenced by any other hostname binding.
        if (!string.IsNullOrEmpty(previousThumbprint) && !string.Equals(previousThumbprint, newThumbprint, StringComparison.OrdinalIgnoreCase))
        {
            RemoveOrphanedCertificateResource(resourceGroup, site, previousThumbprint);
        }
    }

    public void RemoveCertificateAndBinding(string hostName)
    {
        try
        {
            RemoveCertificateAndBindingImpl(hostName);
        }
        catch (RequestFailedException ex)
        {
            throw WrapAzureException(ex, $"removing certificate binding for hostname [{hostName}]");
        }
    }

    private void RemoveCertificateAndBindingImpl(string hostName)
    {
        if (string.IsNullOrWhiteSpace(hostName)) throw new Exception("A hostname (alias) is required to remove a certificate binding from a Web App.");

        WebSiteResource site = GetSite();
        WebSiteData siteData = site.Get().Value.Data;

        ResourceGroupResource resourceGroup = Arm.GetResourceGroupResource(
            ResourceIdentifier.Parse($"/subscriptions/{SiteResourceId.SubscriptionId}/resourceGroups/{SiteResourceId.ResourceGroupName}"));

        HostNameSslState existingBinding = siteData.HostNameSslStates?
            .FirstOrDefault(b => string.Equals(b.Name, hostName, StringComparison.OrdinalIgnoreCase));

        if (existingBinding == null)
        {
            throw new Exception($"No HTTPS binding found for hostname [{hostName}].");
        }

        string previousThumbprint = existingBinding.ThumbprintString;

        var updatedBinding = new HostNameSslState
        {
            Name = hostName,
            SslState = HostNameBindingSslState.Disabled,
            HostType = existingBinding.HostType,
            ToUpdate = true
        };

        var patch = new SitePatchInfo();
        patch.HostNameSslStates.Add(updatedBinding);

        site.Update(patch);

        if (!string.IsNullOrEmpty(previousThumbprint))
        {
            RemoveOrphanedCertificateResource(resourceGroup, site, previousThumbprint);
        }
    }

    private static Exception WrapAzureException(RequestFailedException ex, string operationDescription)
    {
        return new Exception($"Azure error {ex.Status} ({ex.ErrorCode ?? "unknown"}) while {operationDescription}: {ex.Message}", ex);
    }

    private void RemoveOrphanedCertificateResource(ResourceGroupResource resourceGroup, WebSiteResource site, string thumbprint)
    {
        try
        {
            WebSiteData refreshedSiteData = site.Get().Value.Data;
            bool stillInUse = refreshedSiteData.HostNameSslStates?
                .Any(b => string.Equals(b.ThumbprintString, thumbprint, StringComparison.OrdinalIgnoreCase)) ?? false;

            if (stillInUse) return;

            AppCertificateResource orphan = resourceGroup.GetAppCertificates()
                .FirstOrDefault(c => string.Equals(c.Data.ThumbprintString, thumbprint, StringComparison.OrdinalIgnoreCase));

            orphan?.Delete(WaitUntil.Completed);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, $"Unable to clean up previous certificate resource for thumbprint [{thumbprint}]: {ex.Message}");
        }
    }

    }
