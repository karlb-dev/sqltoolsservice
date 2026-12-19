//
// Copyright (c) Microsoft. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.
//

#nullable disable

using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Microsoft.SqlTools.ServiceLayer.Connection;
using Microsoft.SqlTools.ServiceLayer.UnitTests.Utility;
using Moq;
using NUnit.Framework;

namespace Microsoft.SqlTools.ServiceLayer.UnitTests.Connection
{
    /// <summary>
    /// ListDatabases tries master first and falls back to the connection's own database when the
    /// login can't use master (vscode-mssql #22034: contained/SQL logins on Azure SQL get error 916/4060).
    /// </summary>
    [TestFixture]
    public class ListDatabasesFallbackTests
    {
        private const string UserDatabase = "databaseName";

        [TestCase(916)]
        [TestCase(4060)]
        [TestCase(18456)]
        [TestCase(40532)]
        public void FallsBackToUserDatabase_WhenMasterIsNotAccessible(int errorNumber)
        {
            ConnectionInfo info = CreateConnectionInfo(out ISqlConnectionFactory factory, masterError: errorNumber);

            var response = ListDatabaseRequestHandlerFactory.getHandler(includeDetails: false, isSqlDB: true).HandleRequest(factory, info);

            Assert.That(response.DatabaseNames, Is.EqualTo(new[] { "master", UserDatabase }));
        }

        [TestCase(916)]
        [TestCase(4060)]
        public async Task FallsBackToUserDatabaseAsync_WhenMasterIsNotAccessible(int errorNumber)
        {
            ConnectionInfo info = CreateConnectionInfo(out ISqlConnectionFactory factory, masterError: errorNumber);

            var response = await ListDatabaseRequestHandlerFactory.getHandler(includeDetails: false, isSqlDB: true).HandleRequestAsync(factory, info);

            Assert.That(response.DatabaseNames, Is.EqualTo(new[] { "master", UserDatabase }));
        }

        [Test]
        public void FallsBack_WhenAccessErrorIsNotTheFirstError()
        {
            // SqlException.Number is the first error's number; the access error may come second.
            ConnectionInfo info = CreateConnectionInfo(out ISqlConnectionFactory factory, masterErrors: new[] { 5701, 916 });

            var response = ListDatabaseRequestHandlerFactory.getHandler(includeDetails: false, isSqlDB: true).HandleRequest(factory, info);

            Assert.That(response.DatabaseNames, Is.EqualTo(new[] { "master", UserDatabase }));
        }

        [Test]
        public void OtherErrorsFromMaster_AreNotSwallowed()
        {
            // 208 = invalid object name: not an access problem, so it should surface.
            ConnectionInfo info = CreateConnectionInfo(out ISqlConnectionFactory factory, masterError: 208);

            var ex = Assert.Throws<SqlException>(() =>
                ListDatabaseRequestHandlerFactory.getHandler(includeDetails: false, isSqlDB: true).HandleRequest(factory, info));
            Assert.That(ex.Number, Is.EqualTo(208));
        }

        [Test]
        public void ErrorFromUserDatabase_StillSurfaces()
        {
            ConnectionInfo info = CreateConnectionInfo(out ISqlConnectionFactory factory, masterError: 916, userDatabaseError: 916);

            var ex = Assert.Throws<SqlException>(() =>
                ListDatabaseRequestHandlerFactory.getHandler(includeDetails: false, isSqlDB: true).HandleRequest(factory, info));
            Assert.That(ex.Number, Is.EqualTo(916));
        }

        private static ConnectionInfo CreateConnectionInfo(
            out ISqlConnectionFactory factory,
            int? masterError = null,
            int[] masterErrors = null,
            int? userDatabaseError = null)
        {
            int[] masterNumbers = masterErrors ?? (masterError.HasValue ? new[] { masterError.Value } : Array.Empty<int>());
            var rows = new TestResultSet(new[] { new TestDbColumn("name") }, new[] { new object[] { "master" }, new object[] { UserDatabase } });

            var mockFactory = new Mock<ISqlConnectionFactory>();
            mockFactory
                .Setup(f => f.CreateSqlConnection(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<SqlRetryLogicBaseProvider>()))
                .Returns<string, string, SqlRetryLogicBaseProvider>((connectionString, token, retry) =>
                {
                    var builder = new SqlConnectionStringBuilder(connectionString);
                    if (string.Equals(builder.InitialCatalog, "master", StringComparison.OrdinalIgnoreCase) && masterNumbers.Length > 0)
                    {
                        throw CreateSqlException(masterNumbers);
                    }
                    if (string.Equals(builder.InitialCatalog, UserDatabase, StringComparison.OrdinalIgnoreCase) && userDatabaseError.HasValue)
                    {
                        throw CreateSqlException(userDatabaseError.Value);
                    }
                    return new ConnectionServiceTests().CreateMockDbConnection(new[] { rows });
                });

            factory = mockFactory.Object;
            return new ConnectionInfo(factory, "file://my/sample/file.sql", TestObjects.GetTestConnectionDetails());
        }

        /// <summary>
        /// SqlException has no public constructor, so build one through SqlClient's internal factory.
        /// </summary>
        private static SqlException CreateSqlException(params int[] numbers)
        {
            const BindingFlags NonPublic = BindingFlags.NonPublic | BindingFlags.Instance;
            var errors = (SqlErrorCollection)Activator.CreateInstance(typeof(SqlErrorCollection), nonPublic: true);
            MethodInfo add = typeof(SqlErrorCollection).GetMethod("Add", NonPublic);

            foreach (int number in numbers)
            {
                ConstructorInfo ctor = typeof(SqlError).GetConstructors(NonPublic)
                    .OrderByDescending(c => c.GetParameters().Length)
                    .First(c => c.GetParameters().Length >= 7 && c.GetParameters()[0].ParameterType == typeof(int));
                object[] args = ctor.GetParameters().Select((p, i) => DefaultArgument(p.ParameterType, i, number)).ToArray();
                add.Invoke(errors, new[] { ctor.Invoke(args) });
            }

            MethodInfo create = typeof(SqlException).GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
                .First(m => m.Name == "CreateException"
                    && m.GetParameters().Length == 2
                    && m.GetParameters()[0].ParameterType == typeof(SqlErrorCollection)
                    && m.GetParameters()[1].ParameterType == typeof(string));
            return (SqlException)create.Invoke(null, new object[] { errors, "17.0.0" });
        }

        private static object DefaultArgument(Type type, int position, int number)
        {
            if (position == 0) return number;                       // infoNumber
            if (type == typeof(byte)) return (byte)(position == 1 ? 1 : 14); // state, class
            if (type == typeof(string)) return $"error {number}";
            if (type == typeof(int)) return 0;
            if (type == typeof(uint)) return 0u;
            return type.IsValueType ? Activator.CreateInstance(type) : null;
        }
    }
}
