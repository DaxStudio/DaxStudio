using ADOTabular;
using ADOTabular.Interfaces;
using DaxStudio.Core.Utils;
using DaxStudio.Parsers.Dax;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NSubstitute;
using System;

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

        [TestMethod]
        public void EachRelationshipAddsTwoLines()
        {
            var fact = Table("Fact");
            Relate(fact, "Key", Table("Dim1"), "Id");
            var oneRelationship = Generate(fact).Split('\n').Length;
            Relate(fact, "Key", Table("Dim2"), "Id");

            var dax = Generate(fact);

            Assert.AreEqual(oneRelationship + 2, dax.Split('\n').Length);
            StringAssert.Contains(dax, "// Sample stores real key values and does not inherit RLS.");
            StringAssert.Contains(dax, "VAR _K1 = CALCULATETABLE ( DISTINCT ( Fact[Key] ), ISBLANK ( Dim1[Id] ), USERELATIONSHIP ( Fact[Key], Dim1[Id] ) )");
            StringAssert.Contains(dax, "( \"Fact[Key]\", \"Dim2[Id]\", COUNTX ( _K2, 1 ) + 0, CONCATENATEX ( TOPN ( _SampleSize, _K2 ), COALESCE ( Fact[Key], _BlankText ), _Delimiter ) )");
            StringAssert.Contains(dax, "VAR _SampleSize = 10\r\nVAR _Delimiter = \", \"\r\nVAR _BlankText = \"(Blank)\"\r\nVAR _K1 = ");
        }

        [TestMethod]
        public void SeveralTablesUseUniqueVariables()
        {
            var fact1 = Table("Fact1");
            var fact2 = Table("Fact2");
            var dim = Table("Dim");
            Relate(fact1, "Key", dim, "Id");
            Relate(fact2, "Key", dim, "Id");

            var dax = Generate(fact1, fact2, dim);

            StringAssert.Contains(dax, "VAR _K1 = CALCULATETABLE ( DISTINCT ( Fact1[Key] )");
            StringAssert.Contains(dax, "VAR _K2 = CALCULATETABLE ( DISTINCT ( Fact2[Key] )");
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
            StringAssert.Contains(dax, "( \"'Bob''s \"\"Fact\"\"'[Key [x]]]\"");
        }

        [TestMethod]
        public void ManyToManyIsReportedButNotMonitored()
        {
            var fact = Table("Fact");
            Relate(fact, "Key", Table("Dim"), "Id");
            Relate(fact, "Group", Table("Other"), "Group", "*");

            var dax = Generate(fact);

            StringAssert.Contains(dax, "// Not monitored: 1 many-to-many");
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
            StringAssert.Contains(dax, "// Not monitored: 2 DirectQuery");
            Assert.IsFalse(dax.Contains("ISBLANK ( DirectQueryDim[Id] )"));
            Assert.IsFalse(dax.Contains("DISTINCT ( DirectQueryFact[Key] )"));
            Assert.IsNull(RiMonitorGenerator.Generate(new[] { directQueryFact }));
        }

        [TestMethod]
        public void DirectLakeWarningIsOnlyAddedWhenNeeded()
        {
            var fact = Table("Fact");
            Relate(fact, "Key", Table("Dim"), "Id");
            Assert.IsFalse(Generate(fact).Contains("Direct Lake"));

            fact.HasDirectLakePartitions = true;
            StringAssert.Contains(Generate(fact), "// Direct Lake:");
        }

        [TestMethod]
        public void CanMonitorOnlyTablesWithSupportedRelationships()
        {
            var fact = Table("Fact");
            var bridge = Table("Bridge");
            var directQueryFact = Table("DirectQueryFact");
            var dim = Table("Dim");
            directQueryFact.HasDirectQueryPartitions = true;
            Relate(fact, "Key", dim, "Id");
            Relate(bridge, "Group", dim, "Group", "*");
            Relate(directQueryFact, "Key", dim, "Id");

            Assert.IsTrue(RiMonitorGenerator.CanMonitor(fact));
            Assert.IsFalse(RiMonitorGenerator.CanMonitor(bridge));
            Assert.IsFalse(RiMonitorGenerator.CanMonitor(directQueryFact));
            Assert.IsFalse(RiMonitorGenerator.CanMonitor(dim));
        }

        [TestMethod]
        public void RelationshipsWithUnknownTablesAreIgnored()
        {
            var fact = Table("Fact");
            Relate(fact, "Key", null, "Id");

            Assert.IsFalse(RiMonitorGenerator.CanMonitor(fact));
            Assert.IsFalse(RiMonitorGenerator.HasMirror(fact.Relationships[0]));
            Assert.IsNull(RiMonitorGenerator.Generate(new[] { fact }));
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
