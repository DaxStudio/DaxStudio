using System.Linq;
using Dax.Metadata;
using Dax.ViewModel;
using DaxStudio.UI.ViewModels;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DaxStudio.Tests
{
    [TestClass]
    public class VpaTableViewModelTests
    {
        private Model _model;
        private Table _sales;

        [TestInitialize]
        public void Setup()
        {
            _model = new Model();
            _sales = AddTable("Sales");
        }

        [TestMethod]
        public void RiViolationQueryIncludesOnlyRelationshipsWithMissingKeys()
        {
            AddRelationship("ProductKey", "Product", 3);
            AddRelationship("StoreKey", "Store", 0);
            AddRelationship("CustomerKey", "Customer", 1);

            var expected = @"// Values in: 'Sales'[ProductKey] missing in: 'Product'[ProductKey] 
EVALUATE 
CALCULATETABLE ( 
    DISTINCT ( 'Sales'[ProductKey] ), 
    ISBLANK( 'Product'[ProductKey] ),
    USERELATIONSHIP( 'Sales'[ProductKey], 'Product'[ProductKey] )
)

// Values in: 'Sales'[CustomerKey] missing in: 'Customer'[CustomerKey] 
EVALUATE 
CALCULATETABLE ( 
    DISTINCT ( 'Sales'[CustomerKey] ), 
    ISBLANK( 'Customer'[CustomerKey] ),
    USERELATIONSHIP( 'Sales'[CustomerKey], 'Customer'[CustomerKey] )
)";

            Assert.AreEqual(Normalize(expected), Normalize(GetQuery("Sales")));
        }

        [TestMethod]
        public void RiViolationQueryIsEmptyWithoutViolations()
        {
            AddRelationship("StoreKey", "Store", 0);

            Assert.AreEqual(string.Empty, GetQuery("Sales"));
        }

        [TestMethod]
        public void RiViolationQueryIsEmptyForTableOnTheOneSide()
        {
            AddRelationship("ProductKey", "Product", 3);

            Assert.AreEqual(string.Empty, GetQuery("Product"));
        }

        private string GetQuery(string tableName)
        {
            var table = new VpaModel(_model).Tables.Single(t => t.TableName == tableName);
            return new VpaTableViewModel(table, null, VpaSort.Relationship, null, null).RiViolationQuery;
        }

        private Table AddTable(string name)
        {
            var table = new Table(_model) { TableName = new DaxName(name) };
            _model.Tables.Add(table);
            return table;
        }

        private static Column AddColumn(Table table, string name)
        {
            var column = new Column(table) { ColumnName = new DaxName(name) };
            table.Columns.Add(column);
            return column;
        }

        private void AddRelationship(string keyName, string toTable, long missingKeys)
        {
            var from = AddColumn(_sales, keyName);
            var to = AddColumn(AddTable(toTable), keyName);
            _model.Relationships.Add(new Relationship(from, to) { MissingKeys = missingKeys });
        }

        private static string Normalize(string text) => text.Replace("\r\n", "\n");
    }
}
