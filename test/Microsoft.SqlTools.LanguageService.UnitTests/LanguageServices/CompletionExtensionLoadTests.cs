//
// Copyright (c) Microsoft. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.
//

#nullable disable

using System.IO;
using System.Threading.Tasks;
using Microsoft.SqlTools.Extensibility;
using Microsoft.SqlTools.Hosting.Protocol;
using Microsoft.SqlTools.LanguageService.LanguageServices;
using Microsoft.SqlTools.LanguageService.LanguageServices.Completion.Extension;
using Moq;
using NUnit.Framework;

namespace Microsoft.SqlTools.LanguageService.UnitTests.LanguageServices
{
    /// <summary>
    /// completion/extLoad must answer with an error, not fail the request, when the extension can't be
    /// loaded (vscode-mssql #23018).
    /// </summary>
    [TestFixture]
    public class CompletionExtensionLoadTests
    {
        [Test]
        public async Task LoadRequestForMissingAssembly_SendsError()
        {
            using TSqlLanguageService service = new TSqlLanguageService
            {
                ServiceHostInstance = Mock.Of<ILanguageServiceHost>(host =>
                    host.ProviderName == "MSSQL" &&
                    host.ServiceProvider == ExtensionServiceProvider.CreateDefaultServiceProvider()),
            };
            var requestContext = new Mock<RequestContext<bool>>();
            requestContext.Setup(rc => rc.SendError(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string>())).Returns(Task.CompletedTask);

            var param = new CompletionExtensionParams
            {
                AssemblyPath = Path.Combine(Path.GetTempPath(), "does-not-exist", "OldCompletionExtension.dll"),
                TypeName = "OldCompletionExtension.Extension",
            };

            Assert.DoesNotThrowAsync(() => service.HandleCompletionExtLoadRequest(param, requestContext.Object));
            requestContext.Verify(rc => rc.SendError(It.Is<string>(m => m.Contains("OldCompletionExtension.dll")), It.IsAny<int>(), It.IsAny<string>()), Times.Once);
            requestContext.Verify(rc => rc.SendResult(It.IsAny<bool>()), Times.Never);
        }
    }
}
