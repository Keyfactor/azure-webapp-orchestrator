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

using AzureWebAppOrchestrator.AzureWebAppJobs;
using AzureWebAppOrchestrator.Client;
using Keyfactor.Orchestrators.Common.Enums;
using Keyfactor.Orchestrators.Extensions;
using Moq;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace AzureWebAppOrchestrator.Tests.AzureWebAppJobs;

public class InventoryTests
{
    private static InventoryJobConfiguration CreateConfig()
    {
        return new InventoryJobConfiguration
        {
            JobHistoryId = 1
        };
    }

    [Fact]
    public void ProcessJob_ReturnsSuccess_WhenClientSucceeds()
    {
        var items = new List<CurrentInventoryItem>
        {
            new CurrentInventoryItem
            {
                Alias = "www.contoso.com",
                Certificates = new List<string> { "cert-base64" },
                PrivateKeyEntry = false,
                UseChainLevel = false,
                ItemStatus = OrchestratorInventoryItemStatus.Unknown
            }
        };

        var mockClient = new Mock<IAzureWebAppClient>();
        mockClient.Setup(c => c.GetHostNameBindingCertificates())
            .Returns(new OperationResult<IEnumerable<CurrentInventoryItem>> { Success = true, Result = items });

        var inventory = new Inventory { Client = mockClient.Object };

        List<CurrentInventoryItem> reportedItems = null;
        JobResult result = inventory.ProcessJob(CreateConfig(), list =>
        {
            reportedItems = list.ToList();
            return true;
        });

        Assert.Equal(OrchestratorJobStatusJobResult.Success, result.Result);
        Assert.NotNull(reportedItems);
        Assert.Single(reportedItems);
        Assert.Equal("www.contoso.com", reportedItems[0].Alias);
        mockClient.Verify(c => c.GetHostNameBindingCertificates(), Times.Once);
    }

    [Fact]
    public void ProcessJob_ReturnsWarning_WhenClientReportsPartialFailure()
    {
        var mockClient = new Mock<IAzureWebAppClient>();
        mockClient.Setup(c => c.GetHostNameBindingCertificates())
            .Returns(new OperationResult<IEnumerable<CurrentInventoryItem>>
            {
                Success = false,
                ErrorMessage = "Could not locate certificate contents",
                Result = new List<CurrentInventoryItem>()
            });

        var inventory = new Inventory { Client = mockClient.Object };

        JobResult result = inventory.ProcessJob(CreateConfig(), list => true);

        Assert.Equal(OrchestratorJobStatusJobResult.Warning, result.Result);
        Assert.Contains("Could not locate certificate contents", result.FailureMessage);
    }

    [Fact]
    public void ProcessJob_ReturnsFailure_WhenClientThrows()
    {
        var mockClient = new Mock<IAzureWebAppClient>();
        mockClient.Setup(c => c.GetHostNameBindingCertificates())
            .Throws(new System.Exception("boom"));

        var inventory = new Inventory { Client = mockClient.Object };

        JobResult result = inventory.ProcessJob(CreateConfig(), list => true);

        Assert.Equal(OrchestratorJobStatusJobResult.Failure, result.Result);
        Assert.Contains("boom", result.FailureMessage);
    }
}
