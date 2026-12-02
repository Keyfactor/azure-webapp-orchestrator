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

using Keyfactor.Orchestrators.Extensions;
using System.Collections.Generic;

namespace AzureWebAppOrchestrator.Client;

public class OperationResult<T>
{
    public bool Success { get; set; } = true;
    public string ErrorMessage { get; set; } = string.Empty;
    public T Result { get; set; }
}

public interface IAzureWebAppClient
{
    /// <summary>
    /// Returns the set of hostname bindings currently configured on the target Web App (or slot) along
    /// with the certificate metadata (thumbprint and public certificate bytes) bound to each hostname.
    /// </summary>
    OperationResult<IEnumerable<CurrentInventoryItem>> GetHostNameBindingCertificates();

    /// <summary>
    /// Uploads (or replaces) a PFX certificate as a Microsoft.Web/certificates resource in the same
    /// resource group/region as the Web App, and binds it to the supplied hostname using SNI.
    /// </summary>
    void AddOrReplaceCertificateAndBinding(string hostName, byte[] pfxBytes, string pfxPassword);

    /// <summary>
    /// Removes the HTTPS binding for the supplied hostname and (if no other binding references it)
    /// removes the backing Microsoft.Web/certificates resource.
    /// </summary>
    void RemoveCertificateAndBinding(string hostName);
}
