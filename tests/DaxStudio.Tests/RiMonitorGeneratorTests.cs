using ADOTabular;
using ADOTabular.Interfaces;
using DaxStudio.Core.Utils;
using DaxStudio.Parsers.Dax;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NSubstitute;
using System;
using System.Text.RegularExpressions;

namespace DaxStudio.Tests
{
    [TestClass]
    public class RiMonitorGeneratorTests
    {
        private IADOTabularConnection _connection;

        [TestInitialize]
        public void Setup()
        {
            _connection = Substitute.For<IADOTabularConnection>();
            var keywords = new ADOTabularKeywordCollection(_connection);
            _connection.Keywords.Returns(keywords);
            _connection.AllFunctions.Returns(Array.Empty<string>());
        }

        private ADOTabularTable Table(string name, bool isPrivate = false) =>
            new ADOTabularTable(_connection, null, name, name, name, string.Empty, true, isPrivate, false);

        private static void Relate(ADOTabularTable from, string fromColumn, ADOTabularTable to, string toColumn, string toMultiplicity = "0..1")
        {
            from.Relationships.Add(new ADOTabularRelationship
            {
                FromTable = from,
                FromColumn = fromColumn,
                FromColumnMultiplicity = "*",
                ToTable = to,
                ToColumn = toColumn,
                ToColumnMultiplicity = toMultiplicity
            });
        }

        private static string Generate(params ADOTabularTable[] tables)
        {
            var dax = RiMonitorGenerator.Generate(tables);
            var result = new DaxParserService(null).Parse(dax);
            Assert.IsTrue(result.Success, $"The generated DAX has syntax errors:\n{dax}");
            return dax;
        }

        private static string Normalize(string dax) => Regex.Replace(dax, @"\s+", " ");

        [TestMethod]
        public void SingleRelationshipReturnsOneRowWithoutUnion()
        {
            var fact = Table("Fact");
            Relate(fact, "Key", Table("Dim"), "Id");

            var dax = Normalize(Generate(fact));

            StringAssert.Contains(dax, "CALCULATETABLE ( DISTINCT ( Fact[Key] ), ISBLANK ( Dim[Id] ), USERELATIONSHIP ( Fact[Key], Dim[Id] ) )");
            StringAssert.Contains(dax, "\"From\", \"Fact[Key]\", \"To\", \"Dim[Id]\", \"Missing Keys\", COUNTROWS ( _Missing1 ) + 0, \"Sample\"");
            Assert.IsFalse(dax.Contains("UNION"));
        }

        [TestMethod]
        public void SeveralRelationshipsUseUniqueVariables()
        {
            var fact1 = Table("Fact1");
            var fact2 = Table("Fact2");
            var dim = Table("Dim");
            Relate(fact1, "Key", dim, "Id");
            Relate(fact2, "Key", dim, "Id");

            var dax = Normalize(Generate(fact1, fact2, dim));

            StringAssert.Contains(dax, "VAR _Missing1 = CALCULATETABLE ( DISTINCT ( Fact1[Key] )");
            StringAssert.Contains(dax, "VAR _Missing2 = CALCULATETABLE ( DISTINCT ( Fact2[Key] )");
            StringAssert.Contains(dax, "UNION ( ROW (");
        }

        [TestMethod]
        public void TableRowsAreNotCounted()
        {
            var fact = Table("Fact");
            Relate(fact, "Key", Table("Dim"), "Id");

            Assert.IsFalse(Generate(fact).Contains("COUNTROWS ( Fact )"));
        }

        [TestMethod]
        public void TextKeysAreQuotedInTheSample()
        {
            var fact = Table("Fact");
            Relate(fact, "Key", Table("Dim"), "Id");

            StringAssert.Contains(Normalize(Generate(fact)), "ISTEXT ( Fact[Key] ), \"\"\"\" & SUBSTITUTE ( Fact[Key], \"\"\"\", \"\"\"\"\"\" ) & \"\"\"\"");
        }

        [TestMethod]
        public void OneToOneIsMonitoredInTheModelDirection()
        {
            var from = Table("From");
            var to = Table("To");
            Relate(from, "Key", to, "Id");
            Relate(to, "Id", from, "Key");

            Assert.IsTrue(RiMonitorGenerator.HasMirror(from.Relationships[0]));
            var dax = RiMonitorGenerator.Generate(new[] { from, to }, isReversed: r => r.FromTable == to);

            StringAssert.Contains(dax, $"DISTINCT ( {from.DaxName}[Key] )");
            Assert.IsFalse(dax.Contains($"DISTINCT ( {to.DaxName}[Id] )"));
        }

        [TestMethod]
        public void SpecialCharactersAreEscaped()
        {
            var fact = Table("Bob's \"Fact\"");
            Relate(fact, "Key [x]", Table("Dim"), "Id");

            var dax = Generate(fact);

            StringAssert.Contains(dax, "DISTINCT ( 'Bob''s \"Fact\"'[Key [x]]] )");
            StringAssert.Contains(dax, "\"From\", \"'Bob''s \"\"Fact\"\"'[Key [x]]]\"");
        }

        [TestMethod]
        public void ManyToManyIsReportedButNotMonitored()
        {
            var fact = Table("Fact");
            Relate(fact, "Key", Table("Dim"), "Id");
            Relate(fact, "Group", Table("Other"), "Group", "*");

            var dax = Generate(fact);

            StringAssert.Contains(dax, "// Not monitored (many-to-many): Fact[Group] -> Other[Group]");
            Assert.IsFalse(dax.Contains("ISBLANK ( Other[Group] )"));
        }

        [TestMethod]
        public void DirectQueryOnEitherSideIsReportedButNotMonitored()
        {
            var importFact = Table("ImportFact");
            var importDim = Table("ImportDim");
            var directQueryFact = Table("DirectQueryFact");
            var directQueryDim = Table("DirectQueryDim");
            directQueryFact.HasDirectQueryPartitions = true;
            directQueryDim.HasDirectQueryPartitions = true;
            Relate(importFact, "Key", importDim, "Id");
            Relate(importFact, "Other", directQueryDim, "Id");
            Relate(directQueryFact, "Key", importDim, "Id");

            var dax = Generate(importFact, directQueryFact);

            StringAssert.Contains(dax, "DISTINCT ( ImportFact[Key] )");
            StringAssert.Contains(dax, "// Not monitored (DirectQuery): ImportFact[Other] -> DirectQueryDim[Id]");
            StringAssert.Contains(dax, "// Not monitored (DirectQuery): DirectQueryFact[Key] -> ImportDim[Id]");
            Assert.IsFalse(dax.Contains("ISBLANK ( DirectQueryDim[Id] )"));
            Assert.IsFalse(dax.Contains("DISTINCT ( DirectQueryFact[Key] )"));
            Assert.IsNull(RiMonitorGenerator.Generate(new[] { directQueryFact }));
        }

        [TestMethod]
        public void StorageModeWarningsAreOnlyAddedWhenNeeded()
        {
            var fact = Table("Fact");
            Relate(fact, "Key", Table("Dim"), "Id");

            var import = Generate(fact);
            Assert.IsFalse(import.Contains("Direct Lake"));
            Assert.IsFalse(import.Contains("could not be read"));
            StringAssert.Contains(RiMonitorGenerator.Generate(new[] { fact }, storageModesLoaded: false), "could not be read");

            fact.HasDirectLakePartitions = true;
            StringAssert.Contains(Generate(fact), "// Direct Lake:");
        }

        [TestMethod]
        public void NothingToMonitorReturnsNull()
        {
            var fact = Table("Fact");
            Relate(fact, "Group", Table("Other"), "Group", "*");
            Relate(fact, "Date", Table("LocalDateTable", isPrivate: true), "Date");

            Assert.IsNull(RiMonitorGenerator.Generate(new[] { fact, Table("Dim") }));
        }
    }
}
