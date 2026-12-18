//
// Copyright (c) Microsoft. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.
//

#nullable disable

using System.Linq;
using Microsoft.SqlServer.Management.SqlParser.Parser;
using Microsoft.SqlTools.LanguageService.LanguageServices;
using Microsoft.SqlTools.LanguageService.LanguageServices.Completion;
using NUnit.Framework;

namespace Microsoft.SqlTools.LanguageService.UnitTests.LanguageServices.Completion
{
    /// <summary>
    /// Tests for the token walk behind Peek/Go to Definition (vscode-mssql #21875).
    /// </summary>
    [TestFixture]
    public class PeekDefinitionTokensTests
    {
        private static ScriptParseInfo Parse(string contents)
        {
            return new ScriptParseInfo
            {
                ParseResult = Parser.Parse(contents, new ParseOptions("GO")),
            };
        }

        [Test]
        public void FirstTokenOfDocument_DoesNotReadBeforeStart()
        {
            // Cursor on "SELECT" at line 1, column 1: the backward walk used to call GetToken(-1)
            // and throw "Index was out of range".
            ScriptParseInfo parseInfo = Parse("SELECT * FROM sys.objects");

            var tokens = ScriptDocumentInfo.GetPeekDefinitionTokens(parseInfo, 1, 1);

            Assert.That(tokens, Is.Not.Null);
            Assert.That(tokens.Item2.Select(t => t.Text), Is.EqualTo(new[] { "SELECT" }));
        }

        [Test]
        public void SingleTokenDocument_DoesNotThrow()
        {
            ScriptParseInfo parseInfo = Parse("objects");

            var tokens = ScriptDocumentInfo.GetPeekDefinitionTokens(parseInfo, 1, 1);

            Assert.That(tokens, Is.Not.Null);
            Assert.That(tokens.Item2.Select(t => t.Text), Is.EqualTo(new[] { "objects" }));
        }

        [Test]
        public void MultipartNameAtStartOfDocument_CollectsAllParentTokens()
        {
            // "sys.objects" with the cursor on "objects": parents are objects, ".", sys (right to left).
            ScriptParseInfo parseInfo = Parse("sys.objects");

            var tokens = ScriptDocumentInfo.GetPeekDefinitionTokens(parseInfo, 1, 6);

            Assert.That(tokens, Is.Not.Null);
            Assert.That(tokens.Item2.Select(t => t.Text), Is.EqualTo(new[] { "objects", ".", "sys" }));
        }

        [Test]
        public void TokenAfterWhitespace_StopsAtWhitespace()
        {
            ScriptParseInfo parseInfo = Parse("SELECT * FROM sys.objects");

            // Cursor inside "objects" (column 20).
            var tokens = ScriptDocumentInfo.GetPeekDefinitionTokens(parseInfo, 1, 20);

            Assert.That(tokens, Is.Not.Null);
            Assert.That(tokens.Item2.Select(t => t.Text), Is.EqualTo(new[] { "objects", ".", "sys" }));
        }
    }
}
