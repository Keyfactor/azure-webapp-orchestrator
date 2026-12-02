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
using Keyfactor.Orchestrators.Extensions;
using Newtonsoft.Json;
using System;
using Xunit;

namespace AzureWebAppOrchestrator.Tests;

public class WebAppJobClientBuilderTests
{
    private static string BuildProperties(string serverUsername = "app-id", string clientCertificate = null, string azureCloud = null)
    {
        return JsonConvert.SerializeObject(new
        {
            ServerUsername = serverUsername,
            ServerPassword = "secret",
            ClientCertificate = clientCertificate,
            AzureCloud = azureCloud
        });
    }

    private static CertificateStore CreateStore(string clientMachine = "tenant-id", string storePath = "/subscriptions/11111111-1111-1111-1111-111111111111/resourceGroups/rg/providers/Microsoft.Web/sites/site", string properties = null)
    {
        return new CertificateStore
        {
            ClientMachine = clientMachine,
            StorePath = storePath,
            Properties = properties ?? BuildProperties()
        };
    }

    [Fact]
    public void WithCertificateStoreDetails_ValidDetails_BuildsClient()
    {
        var builder = new WebAppJobClientBuilder();

        IAzureWebAppClient client = builder
            .WithCertificateStoreDetails(CreateStore())
            .Build();

        Assert.NotNull(client);
        var webAppClient = Assert.IsType<WebAppClient>(client);
        Assert.Equal("11111111-1111-1111-1111-111111111111", webAppClient.SiteResourceId.SubscriptionId);
    }

    [Fact]
    public void WithCertificateStoreDetails_MissingClientMachine_Throws()
    {
        var builder = new WebAppJobClientBuilder();
        var store = CreateStore(clientMachine: null);

        var ex = Assert.Throws<Exception>(() => builder.WithCertificateStoreDetails(store));
        Assert.Contains("ClientMachine", ex.Message);
    }

    [Fact]
    public void WithCertificateStoreDetails_MissingStorePath_Throws()
    {
        var builder = new WebAppJobClientBuilder();
        var store = CreateStore(storePath: null);

        var ex = Assert.Throws<Exception>(() => builder.WithCertificateStoreDetails(store));
        Assert.Contains("StorePath", ex.Message);
    }

    [Fact]
    public void WithCertificateStoreDetails_MissingServerUsername_Throws()
    {
        var builder = new WebAppJobClientBuilder();
        var store = CreateStore(properties: BuildProperties(serverUsername: null));

        var ex = Assert.Throws<Exception>(() => builder.WithCertificateStoreDetails(store));
        Assert.Contains("ServerUsername", ex.Message);
    }

    [Theory]
    [InlineData("public")]
    [InlineData("china")]
    [InlineData("germany")]
    [InlineData("government")]
    [InlineData(null)]
    public void WithAzureCloud_AcceptsKnownValues(string azureCloud)
    {
        var builder = new WebAppJobClientBuilder();

        IAzureWebAppClient client = builder
            .WithCertificateStoreDetails(CreateStore(properties: BuildProperties(azureCloud: azureCloud)))
            .Build();

        Assert.NotNull(client);
    }

    [Fact]
    public void WithAzureCloud_UnknownValue_Throws()
    {
        var builder = new WebAppJobClientBuilder();

        var ex = Assert.Throws<Exception>(() => builder.WithAzureCloud("not-a-cloud"));
        Assert.Contains("Unknown Azure Cloud", ex.Message);
    }
}
