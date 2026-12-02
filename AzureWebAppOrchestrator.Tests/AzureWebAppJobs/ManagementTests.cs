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
using System;
using System.Text;
using Xunit;

namespace AzureWebAppOrchestrator.Tests.AzureWebAppJobs;

public class ManagementTests
{
    private static ManagementJobConfiguration CreateConfig(CertStoreOperationType operationType, bool overwrite = false, string alias = "www.contoso.com", string privateKeyPassword = "password")
    {
        return new ManagementJobConfiguration
        {
            JobHistoryId = 1,
            OperationType = operationType,
            Overwrite = overwrite,
            JobCertificate = new ManagementJobCertificate
            {
                Alias = alias,
                PrivateKeyPassword = privateKeyPassword,
                Contents = Convert.ToBase64String(Encoding.UTF8.GetBytes("fake-pfx-bytes"))
            }
        };
    }

    [Fact]
    public void ProcessJob_Add_InvokesAddOrReplaceCertificateAndBinding()
    {
        var mockClient = new Mock<IAzureWebAppClient>();
        var management = new Management { Client = mockClient.Object };

        JobResult result = management.ProcessJob(CreateConfig(CertStoreOperationType.Add));

        Assert.Equal(OrchestratorJobStatusJobResult.Success, result.Result);
        mockClient.Verify(c => c.AddOrReplaceCertificateAndBinding("www.contoso.com", It.IsAny<byte[]>(), "password"), Times.Once);
    }

    [Fact]
    public void ProcessJob_AddWithOverwrite_InvokesAddOrReplaceCertificateAndBinding()
    {
        var mockClient = new Mock<IAzureWebAppClient>();
        var management = new Management { Client = mockClient.Object };

        JobResult result = management.ProcessJob(CreateConfig(CertStoreOperationType.Add, overwrite: true));

        Assert.Equal(OrchestratorJobStatusJobResult.Success, result.Result);
        mockClient.Verify(c => c.AddOrReplaceCertificateAndBinding("www.contoso.com", It.IsAny<byte[]>(), "password"), Times.Once);
    }

    [Fact]
    public void ProcessJob_Remove_InvokesRemoveCertificateAndBinding()
    {
        var mockClient = new Mock<IAzureWebAppClient>();
        var management = new Management { Client = mockClient.Object };

        JobResult result = management.ProcessJob(CreateConfig(CertStoreOperationType.Remove));

        Assert.Equal(OrchestratorJobStatusJobResult.Success, result.Result);
        mockClient.Verify(c => c.RemoveCertificateAndBinding("www.contoso.com"), Times.Once);
    }

    [Fact]
    public void ProcessJob_Add_MissingPrivateKeyPassword_ReturnsFailure()
    {
        var mockClient = new Mock<IAzureWebAppClient>();
        var management = new Management { Client = mockClient.Object };
        var config = CreateConfig(CertStoreOperationType.Add, privateKeyPassword: null);

        JobResult result = management.ProcessJob(config);

        Assert.Equal(OrchestratorJobStatusJobResult.Failure, result.Result);
        mockClient.Verify(c => c.AddOrReplaceCertificateAndBinding(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void ProcessJob_Add_MissingAlias_ReturnsFailure()
    {
        var mockClient = new Mock<IAzureWebAppClient>();
        var management = new Management { Client = mockClient.Object };
        var config = CreateConfig(CertStoreOperationType.Add, alias: null);

        JobResult result = management.ProcessJob(config);

        Assert.Equal(OrchestratorJobStatusJobResult.Failure, result.Result);
    }

    [Fact]
    public void ProcessJob_Remove_MissingAlias_ReturnsFailure()
    {
        var mockClient = new Mock<IAzureWebAppClient>();
        var management = new Management { Client = mockClient.Object };
        var config = CreateConfig(CertStoreOperationType.Remove, alias: null);

        JobResult result = management.ProcessJob(config);

        Assert.Equal(OrchestratorJobStatusJobResult.Failure, result.Result);
        mockClient.Verify(c => c.RemoveCertificateAndBinding(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void ProcessJob_ClientThrows_ReturnsFailureWithMessage()
    {
        var mockClient = new Mock<IAzureWebAppClient>();
        mockClient.Setup(c => c.AddOrReplaceCertificateAndBinding(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<string>()))
            .Throws(new Exception("boom"));

        var management = new Management { Client = mockClient.Object };

        JobResult result = management.ProcessJob(CreateConfig(CertStoreOperationType.Add));

        Assert.Equal(OrchestratorJobStatusJobResult.Failure, result.Result);
        Assert.Equal("boom", result.FailureMessage);
    }
}
