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
using System.Threading;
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
    ///
    /// Immediately after a certificate is bound to a hostname (e.g. during a Management Add/Replace
    /// job), there can be a short window of eventual consistency between the ARM control-plane
    /// binding update and the Azure App Service front-end instances actually serving the new
    /// certificate over TLS. There is no ARM API that reports "front-end propagation complete";
    /// the only reliable signal is a live TLS probe of the hostname. To avoid surfacing a transient
    /// mismatch as an inventory failure, the probe is retried with a bounded backoff before giving up.
    /// </summary>
    private string GetPublicCertificateFromHostNameBinding(string hostName, string expectedThumbprint)
    {
        var delays = new[] { TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(15) };

        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return TryGetPublicCertificateFromHostNameBinding(hostName, expectedThumbprint);
            }
            catch (Exception ex) when (attempt < delays.Length)
            {
                _logger.LogWarning(
                    $"Certificate served by hostname [{hostName}] does not yet match the expected thumbprint [{expectedThumbprint}] (attempt {attempt + 1} of {delays.Length + 1}): {ex.Message} Retrying in {delays[attempt].TotalSeconds}s to allow for Azure front-end propagation.");
                Thread.Sleep(delays[attempt]);
            }
        }
    }

    private string TryGetPublicCertificateFromHostNameBinding(string hostName, string expectedThumbprint)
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

        // Validate the hostname/alias is already configured as a custom domain on the Web App
        // BEFORE uploading anything to Azure. Uploading the certificate first (and only
        // discovering afterwards that there is nothing to bind it to) leaves an orphaned
        // Microsoft.Web/certificates resource behind, and any subsequent retry then fails with a
        // confusing 409 Conflict because Azure will not allow a second certificate resource with
        // the same thumbprint to be created.
        HostNameSslState existingBinding = siteData.HostNameSslStates?
            .FirstOrDefault(b => string.Equals(b.Name, hostName, StringComparison.OrdinalIgnoreCase));

        if (existingBinding == null)
        {
            throw new Exception($"Hostname [{hostName}] is not configured as a custom domain on this Web App. " +
                "Add it as a custom domain (hostname binding) in Azure before attempting to bind a certificate to it. " +
                "No certificate was uploaded to Azure for this request.");
        }

        ResourceGroupResource resourceGroup = Arm.GetResourceGroupResource(
            ResourceIdentifier.Parse($"/subscriptions/{SiteResourceId.SubscriptionId}/resourceGroups/{SiteResourceId.ResourceGroupName}"));

        // If a previous attempt for this same certificate failed partway through (e.g. the bind
        // step failed after the certificate resource was created), Azure will have an existing
        // Microsoft.Web/certificates resource with this exact thumbprint that isn't bound to any
        // hostname. Clean it up proactively so this attempt doesn't hit a 409 Conflict trying to
        // upload the same certificate again.
        string incomingThumbprint = GetPfxThumbprint(pfxBytes, pfxPassword);
        if (!string.IsNullOrEmpty(incomingThumbprint))
        {
            RemoveOrphanedCertificateResource(resourceGroup, site, incomingThumbprint);
        }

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

        string previousThumbprint = existingBinding.ThumbprintString;

        // Azure returns an explicit Disabled (not null) for hostnames that don't yet have an
        // SSL binding, so a plain null-coalesce here would silently leave the binding disabled
        // on first-time binds. Only preserve an existing *enabled* SSL state; otherwise default
        // to SNI-based SSL, which is the correct behavior for a new BYO certificate bind.
        HostNameBindingSslState resolvedSslState =
            existingBinding.SslState is HostNameBindingSslState.SniEnabled or HostNameBindingSslState.IPBasedEnabled
                ? existingBinding.SslState.Value
                : HostNameBindingSslState.SniEnabled;

        var updatedBinding = new HostNameSslState
        {
            Name = hostName,
            ThumbprintString = newThumbprint,
            SslState = resolvedSslState,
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
        if (ex.Status == 409 && ex.Message.Contains("Another certificate exists with same thumbprint", StringComparison.OrdinalIgnoreCase))
        {
            return new Exception(
                $"Azure error {ex.Status} ({ex.ErrorCode ?? "unknown"}) while {operationDescription}: a certificate with this exact thumbprint " +
                "already exists as a Microsoft.Web/certificates resource in the resource group, but is not bound to any hostname on this Web App " +
                "(it is likely left over from a previous failed attempt, e.g. binding to a hostname/alias that doesn't exist as a custom domain). " +
                $"Remove the orphaned certificate resource from the resource group and retry. Original error: {ex.Message}", ex);
        }

        return new Exception($"Azure error {ex.Status} ({ex.ErrorCode ?? "unknown"}) while {operationDescription}: {ex.Message}", ex);
    }

    private static string GetPfxThumbprint(byte[] pfxBytes, string pfxPassword)
    {
        try
        {
            using var cert = new X509Certificate2(pfxBytes, pfxPassword);
            return cert.Thumbprint;
        }
        catch (Exception)
        {
            return null;
        }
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
