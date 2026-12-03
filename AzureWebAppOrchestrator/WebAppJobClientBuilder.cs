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

using Azure.Core;
using Azure.Identity;
using AzureWebAppOrchestrator.Client;
using Keyfactor.Logging;
using Keyfactor.Orchestrators.Extensions;
using Keyfactor.Orchestrators.Extensions.Interfaces;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using System;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace AzureWebAppOrchestrator;

public class WebAppJobClientBuilder
{
    private readonly ILogger _logger = LogHandler.GetClassLogger<WebAppJobClientBuilder>();
    public IPAMSecretResolver resolver;

    public record CertificateStoreProperties
    {
        public string ServerUsername { get; init; }
        public string ServerPassword { get; init; }
        public string ClientCertificate { get; init; }
        public string AzureCloud { get; init; }
    }

    private string _tenantId;
    private string _applicationId;
    private string _clientSecret;
    private X509Certificate2 _clientCertificate;
    private Uri _azureAuthorityHost = AzureAuthorityHosts.AzurePublicCloud;
    private string _siteResourceId;

    public WebAppJobClientBuilder WithCertificateStoreDetails(CertificateStore details)
    {
        _logger.LogDebug($"Builder - Setting values from Certificate Store Details: ClientMachine:{details.ClientMachine}, StorePath:{details.StorePath}");

        var masked = Regex.Replace(
            details.Properties,
            @"(?<=""ServerPassword"":"")[^""]*(?="")",
            "****");
        _logger.LogDebug($"Builder - Property values from Certificate Store: {masked}");

        CertificateStoreProperties properties = JsonConvert.DeserializeObject<CertificateStoreProperties>(details.Properties);

        string serverUserName = PAMUtilities.ResolvePAMField(_logger, resolver, "Server UserName", properties.ServerUsername);
        string serverPassword = PAMUtilities.ResolvePAMField(_logger, resolver, "Server Password", properties.ServerPassword);

        if (string.IsNullOrEmpty(details.ClientMachine)) throw new Exception("ClientMachine (Tenant ID) is required");
        if (string.IsNullOrEmpty(details.StorePath)) throw new Exception("StorePath (Web App resource ID) is required");
        if (string.IsNullOrEmpty(properties.ServerUsername)) throw new Exception("ServerUsername (Application ID) is required");

        _tenantId = details.ClientMachine;
        _applicationId = serverUserName;
        _siteResourceId = details.StorePath.Trim();
        WithAzureCloud(properties.AzureCloud);

        if (string.IsNullOrWhiteSpace(properties.ClientCertificate))
        {
            _logger.LogDebug("Client certificate not present - Using Client Secret authentication");
            _clientSecret = serverPassword;
        }
        else
        {
            _logger.LogDebug("Client certificate present - Using Client Certificate authentication");
            _clientCertificate = SerializeClientCertificate(properties.ClientCertificate, serverPassword);
        }

        return this;
    }

    public WebAppJobClientBuilder WithAzureCloud(string azureCloud)
    {
        if (string.IsNullOrWhiteSpace(azureCloud))
        {
            _azureAuthorityHost = AzureAuthorityHosts.AzurePublicCloud;
            return this;
        }

        _azureAuthorityHost = azureCloud.Trim().ToLowerInvariant() switch
        {
            "public" => AzureAuthorityHosts.AzurePublicCloud,
            "china" => AzureAuthorityHosts.AzureChina,
            "germany" => AzureAuthorityHosts.AzureGermany,
            "government" => AzureAuthorityHosts.AzureGovernment,
            _ => throw new Exception($"Unknown Azure Cloud [{azureCloud}]")
        };

        return this;
    }

    private static X509Certificate2 SerializeClientCertificate(string base64Certificate, string certificatePassword)
    {
        byte[] certBytes = Convert.FromBase64String(base64Certificate);
        return string.IsNullOrEmpty(certificatePassword)
            ? new X509Certificate2(certBytes)
            : new X509Certificate2(certBytes, certificatePassword);
    }

    public IAzureWebAppClient Build()
    {
        _logger.LogTrace(_clientCertificate != null
            ? "Builder - Constructing ClientCertificateCredential for authentication"
            : "Builder - Constructing ClientSecretCredential for authentication");

        TokenCredential credential = _clientCertificate != null
            ? new ClientCertificateCredential(_tenantId, _applicationId, _clientCertificate, new ClientCertificateCredentialOptions { AuthorityHost = _azureAuthorityHost })
            : new ClientSecretCredential(_tenantId, _applicationId, _clientSecret, new ClientSecretCredentialOptions { AuthorityHost = _azureAuthorityHost });

        return new WebAppClient
        {
            Credential = credential,
            AzureAuthorityHost = _azureAuthorityHost,
            SiteResourceId = Azure.Core.ResourceIdentifier.Parse(_siteResourceId)
        };
    }
}
