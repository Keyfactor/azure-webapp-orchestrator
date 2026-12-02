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
using System.Collections.Generic;
using System.Linq;

namespace AzureWebAppOrchestrator.AzureWebAppJobs;

public class Inventory : IInventoryJobExtension
{
    public IAzureWebAppClient Client { get; set; }
    public string ExtensionName => "AzureWebApp";

    private readonly ILogger _logger = LogHandler.GetClassLogger<Inventory>();

    public IPAMSecretResolver _resolver;
    public Inventory(IPAMSecretResolver resolver)
    {
        _resolver = resolver;
    }

    public Inventory()
    {

    }

    public JobResult ProcessJob(InventoryJobConfiguration config, SubmitInventoryUpdate cb)
    {
        _logger.LogDebug("Beginning Azure Web App Inventory Job");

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

        List<CurrentInventoryItem> inventoryItems;

        try
        {
            OperationResult<IEnumerable<CurrentInventoryItem>> inventoryResult = Client.GetHostNameBindingCertificates();
            if (!inventoryResult.Success)
            {
                // Partial success - some bindings may still have been returned.
                result.FailureMessage += inventoryResult.ErrorMessage;
                result.Result = OrchestratorJobStatusJobResult.Warning;
                _logger.LogWarning(result.FailureMessage);
            }
            else
            {
                result.Result = OrchestratorJobStatusJobResult.Success;
            }

            inventoryItems = inventoryResult.Result.ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting Web App HTTPS binding certificates:\n" + ex.Message);
            result.FailureMessage = "Error getting Web App HTTPS binding certificates:\n" + ex.Message;
            return result;
        }

        _logger.LogDebug($"Found {inventoryItems.Count} HTTPS hostname bindings on the Web App.");

        cb(inventoryItems);

        return result;
    }
}
