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

using AzureWebAppOrchestrator;
using AzureWebAppOrchestrator.AzureWebAppJobs;
using AzureWebAppOrchestrator.Client;
using Keyfactor.Orchestrators.Common.Enums;
using Keyfactor.Orchestrators.Extensions;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Xunit;
using Xunit.Abstractions;

namespace AzureWebAppOrchestrator.Tests.Integration;

/// <summary>
/// Opt-in tests that exercise the extension against a REAL Azure Web App.
///
/// No secrets are hardcoded or committed here - every connection value is read from
/// environment variables that you set locally before running these tests. Nothing you
/// type into your shell to set these variables is captured in source control or chat
/// history.
///
/// Required environment variables:
///   AZURE_IT_TENANT_ID              - Azure AD tenant (directory) ID
///   AZURE_IT_APPLICATION_ID         - Service Principal application (client) ID
///   AZURE_IT_SITE_RESOURCE_ID       - Full ARM resource ID of the Web App (or slot), e.g.
///                                     /subscriptions/{sub}/resourceGroups/{rg}/providers/Microsoft.Web/sites/{name}
///   AZURE_IT_HOSTNAME               - An HTTPS custom hostname already bound to the Web App
///                                     (required only for AddCertificate_AgainstLiveWebApp_Succeeds)
///
/// Exactly one of the following must also be set to authenticate:
///   AZURE_IT_CLIENT_SECRET              - Service Principal client secret, OR
///   AZURE_IT_CLIENT_CERTIFICATE_BASE64  - Base64 PFX of a client certificate (see also
///                                         AZURE_IT_CLIENT_CERTIFICATE_PASSWORD if it is
///                                         password-protected)
///
/// Optional:
///   AZURE_IT_AZURE_CLOUD             - public (default) | china | germany | government
///
/// PowerShell example (run in your own terminal, never pasted into chat):
///   $env:AZURE_IT_TENANT_ID = "00000000-0000-0000-0000-000000000000"
///   $env:AZURE_IT_APPLICATION_ID = "11111111-1111-1111-1111-111111111111"
///   $env:AZURE_IT_CLIENT_SECRET = "..."
///   $env:AZURE_IT_SITE_RESOURCE_ID = "/subscriptions/.../resourceGroups/.../providers/Microsoft.Web/sites/my-site"
///   $env:AZURE_IT_HOSTNAME = "www.contoso.com"
///
/// Then run just this category, e.g. from Test Explorer filtered to "Category=Integration",
/// or: dotnet test --filter Category=Integration
/// </summary>
[Trait("Category", "Integration")]
public class LiveAzureWebAppTests
{
    private readonly ITestOutputHelper _output;

    public LiveAzureWebAppTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private static string RequireEnv(string name)
    {
        string value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException(
                $"Environment variable [{name}] is required to run live Azure Web App integration tests. " +
                "Set it in your own shell session before running tests in the 'Integration' category - " +
                "see the summary comment on LiveAzureWebAppTests for the full list.");
        }
        return value;
    }

    private static string OptionalEnv(string name, string defaultValue = null)
    {
        string value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? defaultValue : value;
    }

    private static CertificateStore BuildCertificateStore()
    {
        string tenantId = RequireEnv("AZURE_IT_TENANT_ID");
        string siteResourceId = RequireEnv("AZURE_IT_SITE_RESOURCE_ID");
        string applicationId = RequireEnv("AZURE_IT_APPLICATION_ID");

        string clientSecret = OptionalEnv("AZURE_IT_CLIENT_SECRET");
        string clientCertificateBase64 = OptionalEnv("AZURE_IT_CLIENT_CERTIFICATE_BASE64");

        if (string.IsNullOrEmpty(clientSecret) && string.IsNullOrEmpty(clientCertificateBase64))
        {
            throw new InvalidOperationException(
                "Either AZURE_IT_CLIENT_SECRET or AZURE_IT_CLIENT_CERTIFICATE_BASE64 must be set to authenticate " +
                "against Azure for live integration tests.");
        }

        string azureCloud = OptionalEnv("AZURE_IT_AZURE_CLOUD", "public");

        // Mirrors WebAppJobClientBuilder.CertificateStoreProperties - if the client certificate is
        // password protected, its password is passed via ServerPassword (same contract the real
        // certificate store definition uses).
        string serverPassword = !string.IsNullOrEmpty(clientCertificateBase64)
            ? OptionalEnv("AZURE_IT_CLIENT_CERTIFICATE_PASSWORD", string.Empty)
            : clientSecret;

        var properties = new
        {
            ServerUsername = applicationId,
            ServerPassword = serverPassword,
            ClientCertificate = clientCertificateBase64,
            AzureCloud = azureCloud
        };

        return new CertificateStore
        {
            ClientMachine = tenantId,
            StorePath = siteResourceId,
            Properties = JsonConvert.SerializeObject(properties)
        };
    }

    private static IAzureWebAppClient BuildClient()
    {
        CertificateStore store = BuildCertificateStore();
        return new WebAppJobClientBuilder()
            .WithCertificateStoreDetails(store)
            .Build();
    }

    /// <summary>
    /// Generates a throwaway self-signed PKCS#12 (PFX) certificate for the configured hostname and
    /// returns it as a base64 string - exactly the format Keyfactor Command supplies to this
    /// extension's Management Add job (<c>ManagementJobCertificate.Contents</c>). Azure does not
    /// validate the certificate's chain of trust when it is uploaded as a
    /// Microsoft.Web/certificates resource, so a self-signed certificate is sufficient to exercise
    /// the upload + bind flow end-to-end without needing a real CA-issued certificate.
    /// </summary>
    private static (string Base64Pfx, string Password) CreateTestPfx(string hostName)
    {
        const string password = "Integration-Test-P@ssw0rd!";

        using RSA rsa = RSA.Create(2048);
        var request = new CertificateRequest($"CN={hostName}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        // Azure (and modern cert validation in general) expects the hostname in the Subject
        // Alternative Name extension, not just the legacy CN - add it so the generated test
        // certificate matches what a real CA/Command-issued certificate for this hostname would
        // contain, and binds/validates as expected against the custom domain.
        var sanBuilder = new SubjectAlternativeNameBuilder();
        sanBuilder.AddDnsName(hostName);
        request.CertificateExtensions.Add(sanBuilder.Build());

        request.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: false));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: false));
        request.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, critical: false)); // Server Authentication

        using X509Certificate2 cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));

        byte[] pfxBytes = cert.Export(X509ContentType.Pfx, password);
        return (Convert.ToBase64String(pfxBytes), password);
    }

    [Fact]
    public void Inventory_AgainstLiveWebApp_Succeeds()
    {
        var inventory = new Inventory { Client = BuildClient() };

        var config = new InventoryJobConfiguration
        {
            JobHistoryId = 1
        };

        List<CurrentInventoryItem> reportedItems = null;

        JobResult result = inventory.ProcessJob(config, items =>
        {
            reportedItems = items.ToList();
            return true;
        });

        foreach (CurrentInventoryItem item in reportedItems ?? new List<CurrentInventoryItem>())
        {
            _output.WriteLine($"Found binding: Alias=[{item.Alias}]");
        }

        Assert.True(
            result.Result == OrchestratorJobStatusJobResult.Success || result.Result == OrchestratorJobStatusJobResult.Warning,
            $"Inventory failed: {result.FailureMessage}");
        Assert.NotNull(reportedItems);
    }

    [Fact]
    public void AddCertificate_AgainstLiveWebApp_Succeeds()
    {
        string hostName = RequireEnv("AZURE_IT_HOSTNAME");
        (string base64Pfx, string password) = CreateTestPfx(hostName);

        var management = new Management { Client = BuildClient() };

        var config = new ManagementJobConfiguration
        {
            JobHistoryId = 1,
            OperationType = CertStoreOperationType.Add,
            Overwrite = true,
            JobCertificate = new ManagementJobCertificate
            {
                Alias = hostName,
                PrivateKeyPassword = password,
                Contents = base64Pfx
            }
        };

        JobResult result = management.ProcessJob(config);

        _output.WriteLine($"Management Add result: {result.Result} {result.FailureMessage}");

        Assert.Equal(OrchestratorJobStatusJobResult.Success, result.Result);
    }
}
