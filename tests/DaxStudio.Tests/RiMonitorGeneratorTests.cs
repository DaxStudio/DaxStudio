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
        public void SingleRelationshipReturnsTableAndRelationshipRows()
        {
            var fact = Table("Fact");
            Relate(fact, "Key", Table("Dim"), "Id");

            var dax = Normalize(Generate(fact));

            StringAssert.Contains(dax, "CALCULATETABLE ( DISTINCT ( Fact[Key] ), ISBLANK ( Dim[Id] ), USERELATIONSHIP ( Fact[Key], Dim[Id] ) )");
            StringAssert.Contains(dax, "\"Level\", \"Table\", \"From\", \"Fact\", \"To\", \"\", \"Missing Keys\", COUNTROWS ( _Missing1 ) + 0, \"Invalid Rows\", _InvalidRows1 + 0");
            StringAssert.Contains(dax, "\"Level\", \"Relationship\", \"From\", \"Fact[Key]\", \"To\", \"Dim[Id]\"");
        }

        [TestMethod]
        public void SharedColumnCountsMissingKeysOnce()
        {
            var fact = Table("Fact");
            Relate(fact, "Key", Table("Dim1"), "Id");
            Relate(fact, "Key", Table("Dim2"), "Id");

            var dax = Normalize(Generate(fact));

            StringAssert.Contains(dax, "\"Missing Keys\", COUNTROWS ( DISTINCT ( UNION ( _Missing1, _Missing2 ) ) ) + 0, \"Invalid Rows\", _TableInvalidRows1 + 0");
            StringAssert.Contains(dax, "COUNTROWS ( Fact ) - CALCULATE ( COUNTROWS ( Fact ), NOT Fact[Key] IN _Missing1, NOT Fact[Key] IN _Missing2 )");
        }

        [TestMethod]
        public void DifferentColumnsAddTheirMissingKeys()
        {
            var fact = Table("Fact");
            Relate(fact, "Key", Table("Dim1"), "Id");
            Relate(fact, "Date", Table("Dim2"), "Date");

            var dax = Normalize(Generate(fact));

            StringAssert.Contains(dax, "\"Missing Keys\", COUNTROWS ( _Missing1 ) + COUNTROWS ( _Missing2 ) + 0");
            StringAssert.Contains(dax, "NOT Fact[Key] IN _Missing1, NOT Fact[Date] IN _Missing2");
        }

        [TestMethod]
        public void SeveralTablesUseUniqueVariables()
        {
            var fact1 = Table("Fact1");
            var fact2 = Table("Fact2");
            var dim = Table("Dim");
            Relate(fact1, "Key", dim, "Id");
            Relate(fact2, "Key", dim, "Id");

            var dax = Normalize(Generate(fact1, fact2, dim));

            StringAssert.Contains(dax, "VAR _Missing1 = CALCULATETABLE ( DISTINCT ( Fact1[Key] )");
            StringAssert.Contains(dax, "VAR _Missing2 = CALCULATETABLE ( DISTINCT ( Fact2[Key] )");
            StringAssert.Contains(dax, "VAR _InvalidRows2 = CALCULATE ( COUNTROWS ( Fact2 ), _Missing2 )");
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
        public void NothingToMonitorReturnsNull()
        {
            var fact = Table("Fact");
            Relate(fact, "Group", Table("Other"), "Group", "*");
            Relate(fact, "Date", Table("LocalDateTable", isPrivate: true), "Date");

            Assert.IsNull(RiMonitorGenerator.Generate(new[] { fact, Table("Dim") }));
        }
    }
}
