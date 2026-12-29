using ADOTabular;
using ADOTabular.Interfaces;
using DaxStudio.Core.Utils;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NSubstitute;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;

namespace DaxStudio.Tests
{
    [TestClass]
    public class ModelDmvReaderTests
    {
        private const long Import = 0, DirectQuery = 1, Default = 2, Dual = 4, DirectLake = 5;

        private readonly Dictionary<string, DataTable> _dmvs = new Dictionary<string, DataTable>();
        private readonly List<string> _queries = new List<string>();
        private IADOTabularConnection _connection;

        [TestInitialize]
        public void Setup()
        {
            _connection = Substitute.For<IADOTabularConnection>();
            var keywords = new ADOTabularKeywordCollection(_connection);
            _connection.Keywords.Returns(keywords);
            _connection.AllFunctions.Returns(Array.Empty<string>());

            Dmv("TMSCHEMA_TABLES", "ID,Name", new object[] { 1L, "Sales" }, new object[] { 2L, "Product" });
        }

        private void Dmv(string name, string columns, params object[][] rows)
        {
            var table = new DataTable();
            foreach (var column in columns.Split(',')) table.Columns.Add(column, typeof(object));
            foreach (var row in rows) table.Rows.Add(row);
            _dmvs[name] = table;
        }

        private DataTable Query(string query)
        {
            _queries.Add(query);
            return _dmvs.Single(d => query.Contains("$SYSTEM." + d.Key)).Value;
        }

        private ADOTabularTable[] LoadStorageModes(long defaultMode, params object[][] partitions)
        {
            Dmv("TMSCHEMA_MODEL", "DefaultMode", new object[] { defaultMode });
            Dmv("TMSCHEMA_PARTITIONS", "TableID,Mode", partitions);
            // the flags start as true to check that a previous value does not remain
            var tables = new[] { "Sales", "Product" }
                .Select(n => new ADOTabularTable(_connection, null, n, n, n, string.Empty, true, false, false) { HasDirectQueryPartitions = true, HasDirectLakePartitions = true })
                .ToArray();
            ModelDmvReader.LoadStorageModes(tables, Query);
            return tables;
        }

        [TestMethod]
        public void ImportModelClearsTheFlagsWithOneQuery()
        {
            var tables = LoadStorageModes(Import);

            Assert.IsFalse(tables.Any(t => t.HasDirectQueryPartitions || t.HasDirectLakePartitions));
            Assert.AreEqual(1, _queries.Count);
        }

        [TestMethod]
        public void DirectQueryAndDualAreDistinguished()
        {
            var tables = LoadStorageModes(Import, new object[] { 1L, DirectQuery }, new object[] { 2L, Dual });

            Assert.IsTrue(tables[0].HasDirectQueryPartitions);
            Assert.IsFalse(tables[1].HasDirectQueryPartitions);
        }

        [TestMethod]
        public void DefaultPartitionsUseTheModeOfTheModel()
        {
            Assert.IsTrue(LoadStorageModes(DirectQuery, new object[] { 1L, Default })[0].HasDirectQueryPartitions);
            Assert.IsFalse(LoadStorageModes(Import, new object[] { 1L, Default })[0].HasDirectQueryPartitions);
        }

        [TestMethod]
        public void DirectLakeIsFlagged()
        {
            var tables = LoadStorageModes(DirectLake, new object[] { 1L, DirectLake });

            Assert.IsTrue(tables[0].HasDirectLakePartitions);
            Assert.IsFalse(tables[0].HasDirectQueryPartitions);
            Assert.IsFalse(tables[1].HasDirectLakePartitions);
        }

        [TestMethod]
        public void RelationshipsKeepTheModelDirection()
        {
            Dmv("TMSCHEMA_COLUMNS", "ID,ExplicitName,InferredName", new object[] { 10L, "Key", DBNull.Value }, new object[] { 20L, DBNull.Value, "Id" });
            Dmv("TMSCHEMA_RELATIONSHIPS", "FromTableID,FromColumnID,ToTableID,ToColumnID", new object[] { 1L, 10L, 2L, 20L });

            var relationships = ModelDmvReader.ReadRelationships(Query);

            Assert.IsTrue(relationships.Contains(("Sales", "Key", "Product", "Id")));
            Assert.IsFalse(relationships.Contains(("Product", "Id", "Sales", "Key")));
        }
    }
}
