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

using AzureWebAppOrchestrator.Client;
using Keyfactor.Logging;
using Keyfactor.Orchestrators.Common.Enums;
using Keyfactor.Orchestrators.Extensions;
using Keyfactor.Orchestrators.Extensions.Interfaces;
using Microsoft.Extensions.Logging;
using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace AzureWebAppOrchestrator.AzureWebAppJobs;

public class Management : IManagementJobExtension
{
    public IAzureWebAppClient Client { get; set; }
    public string ExtensionName => "AzureWebApp";

    private readonly ILogger _logger = LogHandler.GetClassLogger<Management>();

    public IPAMSecretResolver _resolver;
    public Management(IPAMSecretResolver resolver)
    {
        _resolver = resolver;
    }

    public Management()
    {

    }

    public JobResult ProcessJob(ManagementJobConfiguration config)
    {
        _logger.LogDebug("Beginning Azure Web App Management Job");

        if (Client == null)
        {
            var clientBuilder = new WebAppJobClientBuilder { resolver = _resolver };

            Client = clientBuilder
                .WithCertificateStoreDetails(config.CertificateStoreDetails)
                .Build();
        }

        JobResult result = new JobResult
        {
            Result = OrchestratorJobStatusJobResult.Failure,
            JobHistoryId = config.JobHistoryId
        };

        try
        {
            var operation = DetermineOperation(config);
            result.Result = operation switch
            {
                OperationType.Replace => ReplaceCertificate(config),
                OperationType.Add => AddCertificate(config),
                OperationType.Remove => RemoveCertificate(config),
                OperationType.DoNothing => OrchestratorJobStatusJobResult.Success,
                _ => throw new Exception($"Invalid Management operation type [{config.OperationType}]")
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, $"Error processing job: {ex.Message}");
            result.FailureMessage = ex.Message;
        }

        return result;
    }

    private enum OperationType
    {
        Add,
        Remove,
        Replace,
        DoNothing,
        None
    }

    private OperationType DetermineOperation(ManagementJobConfiguration config)
    {
        if (config.OperationType == CertStoreOperationType.Add && config.Overwrite)
            return OperationType.Replace;

        if (config.OperationType == CertStoreOperationType.Add)
            return OperationType.Add;

        if (config.OperationType == CertStoreOperationType.Remove)
            return OperationType.Remove;

        return OperationType.None;
    }

    private OrchestratorJobStatusJobResult AddCertificate(ManagementJobConfiguration config)
    {
        _logger.LogDebug("Beginning AddCertificate (deploy + bind) operation");

        // Command only returns PKCS#12 contents when a private key password is provided.
        if (string.IsNullOrWhiteSpace(config.JobCertificate.PrivateKeyPassword))
        {
            throw new Exception("Certificate must be in PKCS#12 (PFX) format - no private key password provided.");
        }

        if (string.IsNullOrWhiteSpace(config.JobCertificate.Alias))
        {
            throw new Exception("Certificate alias (the HTTPS hostname to bind, e.g. www.contoso.com) is required.");
        }

        byte[] pfxBytes = Convert.FromBase64String(config.JobCertificate.Contents);

        // This extension only supports "bring your own" PKCS#12 (PFX) certificates - verify the
        // content is actually a loadable PFX with a private key before sending it to Azure, so a
        // clear, actionable error is raised instead of an opaque Azure-side failure.
        try
        {
            using X509Certificate2 parsed = new X509Certificate2(pfxBytes, config.JobCertificate.PrivateKeyPassword, X509KeyStorageFlags.EphemeralKeySet);
            if (!parsed.HasPrivateKey)
            {
                throw new Exception("Certificate content does not include a private key. This extension only supports bring-your-own PKCS#12 (PFX) certificates with a private key.");
            }
        }
        catch (CryptographicException ex)
        {
            throw new Exception("Certificate content could not be parsed as a PKCS#12 (PFX) certificate. This extension only supports bring-your-own PFX certificates.", ex);
        }

        _logger.LogTrace($"Deploying certificate and binding to hostname [{config.JobCertificate.Alias}]");

        Client.AddOrReplaceCertificateAndBinding(
                config.JobCertificate.Alias,
                pfxBytes,
                config.JobCertificate.PrivateKeyPassword
                );

        _logger.LogDebug("AddCertificate operation complete");

        return OrchestratorJobStatusJobResult.Success;
    }

    private OrchestratorJobStatusJobResult ReplaceCertificate(ManagementJobConfiguration config)
    {
        _logger.LogDebug("Beginning ReplaceCertificate operation");

        // AddOrReplaceCertificateAndBinding uploads the new certificate, re-points the existing
        // HTTPS binding at it, and cleans up the previously bound certificate resource.
        AddCertificate(config);

        _logger.LogDebug("ReplaceCertificate operation complete");

        return OrchestratorJobStatusJobResult.Success;
    }

    private OrchestratorJobStatusJobResult RemoveCertificate(ManagementJobConfiguration config)
    {
        _logger.LogDebug("Beginning RemoveCertificate operation");

        if (string.IsNullOrWhiteSpace(config.JobCertificate.Alias))
        {
            throw new Exception("Certificate alias (the HTTPS hostname bound to the certificate) is required.");
        }

        _logger.LogTrace($"Removing HTTPS binding and certificate for hostname [{config.JobCertificate.Alias}]");

        Client.RemoveCertificateAndBinding(config.JobCertificate.Alias);

        _logger.LogDebug("RemoveCertificate operation complete");

        return OrchestratorJobStatusJobResult.Success;
    }
}
