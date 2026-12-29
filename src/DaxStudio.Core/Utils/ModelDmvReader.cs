using ADOTabular;
using ADOTabular.Extensions;
using Microsoft.AnalysisServices.Tabular;
using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;

namespace DaxStudio.Core.Utils
{
    /// <summary>
    /// Reads the details that the CSDL metadata does not have from the TMSCHEMA DMVs.
    /// </summary>
    internal static class ModelDmvReader
    {
        /// <summary>
        /// Flags the tables with DirectQuery or Direct Lake partitions.
        /// </summary>
        public static void LoadStorageModes(IEnumerable<ADOTabularTable> tables, Func<string, DataTable> query)
        {
            // import partitions are the most common, so they are left out to keep the result small
            var partitions = query($"select [TableID], [Mode] from $SYSTEM.TMSCHEMA_PARTITIONS where [Mode] <> {(int)ModeType.Import}").AsEnumerable().ToList();
            var defaultMode = ModeType.Import;
            var tableNames = new Dictionary<string, string>();
            if (partitions.Count > 0)
            {
                defaultMode = ToMode(query("select [DefaultMode] from $SYSTEM.TMSCHEMA_MODEL").Rows[0]["DefaultMode"]);
                tableNames = ReadTableNames(query);
            }
            var modesByTable = partitions
                .Select(p => (Table: tableNames[p["TableID"].ToString()], Mode: ToMode(p["Mode"])))
                .ToLookup(p => p.Table, p => p.Mode == ModeType.Default ? defaultMode : p.Mode);

            // also clears the flags, because the mode of a table can change after it was loaded
            foreach (var table in tables)
            {
                table.HasDirectQueryPartitions = modesByTable[table.Name].Contains(ModeType.DirectQuery);
                table.HasDirectLakePartitions = modesByTable[table.Name].Contains(ModeType.DirectLake);
            }
        }

        /// <summary>
        /// Returns the From and To columns of each relationship, in the direction defined in the model.
        /// </summary>
        public static HashSet<(string FromTable, string FromColumn, string ToTable, string ToColumn)> ReadRelationships(Func<string, DataTable> query)
        {
            var tables = ReadTableNames(query);
            var columns = query("select [ID], [ExplicitName], [InferredName] from $SYSTEM.TMSCHEMA_COLUMNS").AsEnumerable()
                .ToDictionary(r => r["ID"].ToString(), r => r["ExplicitName"].ToString() is var name && name.Length > 0 ? name : r["InferredName"].ToString());

            return new HashSet<(string, string, string, string)>(
                query("select [FromTableID], [FromColumnID], [ToTableID], [ToColumnID] from $SYSTEM.TMSCHEMA_RELATIONSHIPS").AsEnumerable()
                    .Select(r => (
                        tables[r["FromTableID"].ToString()], columns[r["FromColumnID"].ToString()],
                        tables[r["ToTableID"].ToString()], columns[r["ToColumnID"].ToString()])));
        }

        private static Dictionary<string, string> ReadTableNames(Func<string, DataTable> query) =>
            query("select [ID], [Name] from $SYSTEM.TMSCHEMA_TABLES").AsEnumerable()
                .ToDictionary(r => r["ID"].ToString(), r => r["Name"].ToString().CleanTableName());

        private static ModeType ToMode(object value) => (ModeType)Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }
}
