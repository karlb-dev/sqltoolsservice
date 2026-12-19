//
// Copyright (c) Microsoft. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.
//

#nullable disable

using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.SqlTools.Extensibility;
using Microsoft.SqlTools.LanguageService.Formatter;
using NUnit.Framework;

namespace Microsoft.SqlTools.ServiceLayer.UnitTests.Extensibility
{
    /// <summary>
    /// A third-party extension assembly built against an older SQL Tools Service contract can fail to load
    /// its types (vscode-mssql #23018: the deprecated IntelliCode SQL completion plug-in). Adding it must not
    /// break lookups of other services such as Object Explorer node factories.
    /// </summary>
    [TestFixture]
    public class IncompatibleExtensionAssemblyTests
    {
        [Test]
        public void AddingAssemblyWithUnloadableTypes_DoesNotBreakOtherServices()
        {
            ExtensionServiceProvider serviceProvider = ExtensionServiceProvider.CreateDefaultServiceProvider();

            Assert.That(
                () => serviceProvider.AddAssembliesToConfiguration<MyExportType>(new Assembly[] { new UnloadableAssembly() }),
                Throws.InstanceOf<ReflectionTypeLoadException>());

            // A contract that hasn't been looked up yet is resolved from the provider's configuration.
            // It must not include the assembly that failed to load.
            Assert.That(serviceProvider.GetServices<ASTNodeFormatterFactory>(), Is.Not.Empty);
        }

        [Test]
        public void AddingAssemblyWithUnloadableTypes_KeepsExistingRegistration()
        {
            ExtensionServiceProvider serviceProvider = ExtensionServiceProvider.CreateDefaultServiceProvider();
            serviceProvider.AddAssembliesToConfiguration<MyExportType>(new[] { GetType().Assembly });
            int before = new List<MyExportType>(serviceProvider.GetServices<MyExportType>()).Count;

            Assert.That(
                () => serviceProvider.AddAssembliesToConfiguration<MyExportType>(new Assembly[] { new UnloadableAssembly() }),
                Throws.InstanceOf<ReflectionTypeLoadException>());

            Assert.That(new List<MyExportType>(serviceProvider.GetServices<MyExportType>()).Count, Is.EqualTo(before));
        }

        /// <summary>
        /// Stands in for an extension DLL whose types reference contracts that no longer exist.
        /// </summary>
        private sealed class UnloadableAssembly : Assembly
        {
            private static ReflectionTypeLoadException LoadFailure() =>
                new ReflectionTypeLoadException(
                    new Type[] { null },
                    new Exception[] { new TypeLoadException("Could not load type 'OldContract' from assembly 'OldAssembly'.") });

            public override string FullName => "UnloadableExtension, Version=1.0.0.0";

            public override IEnumerable<TypeInfo> DefinedTypes => throw LoadFailure();

            public override Type[] GetTypes() => throw LoadFailure();

            public override Type[] GetExportedTypes() => throw LoadFailure();
        }
    }
}
