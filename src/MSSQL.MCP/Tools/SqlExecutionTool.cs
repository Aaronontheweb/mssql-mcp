using System.ComponentModel;
using System.Data;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using ModelContextProtocol.Server;

namespace MSSQL.MCP.Tools;

/// <summary>
/// MCP tool for executing SQL queries against a Microsoft SQL Server database.
/// </summary>
[McpServerToolType]
public class SqlExecutionTool
{
    private readonly string _connectionString;
    private readonly int _maxRows;

    public SqlExecutionTool(IConfiguration configuration)
    {
        _connectionString = configuration.GetConnectionString("MSSQL_CONNECTION_STRING")
            ?? throw new InvalidOperationException("MSSQL_CONNECTION_STRING is not configured.");
        _maxRows = configuration.GetValue("MSSQL_MAX_ROWS", 1000);
    }

    [McpServerTool, Description("Executes a SQL query against the configured Microsoft SQL Server database and returns the results as a formatted table. Supports SELECT, INSERT, UPDATE, DELETE, and other T-SQL statements.")]
    public async Task<string> ExecuteSql(
        [Description("The SQL query to execute. Must be a valid T-SQL statement.")]
        string query)
    {
        using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        using var command = new SqlCommand(query, connection);
        command.CommandTimeout = 30;

        // Determine query type based on the first keyword
        var trimmedQuery = query.TrimStart();
        var isSelectQuery = Regex.IsMatch(trimmedQuery, @"^(SELECT|WITH)\b", RegexOptions.IgnoreCase);
        var isExecQuery = Regex.IsMatch(trimmedQuery, @"^EXEC(UTE)?\b", RegexOptions.IgnoreCase);
        var isControlFlowQuery = Regex.IsMatch(trimmedQuery, @"^(IF|BEGIN|WHILE|PRINT)\b", RegexOptions.IgnoreCase);
        var isDmlQuery = Regex.IsMatch(trimmedQuery, @"^(INSERT|UPDATE|DELETE|MERGE)\b", RegexOptions.IgnoreCase);
        var isDdlQuery = Regex.IsMatch(trimmedQuery, @"^(CREATE|ALTER|DROP|TRUNCATE)\b", RegexOptions.IgnoreCase);

        // SELECT, WITH (CTEs), EXEC/EXECUTE, and control-flow statements (IF/BEGIN/WHILE/PRINT)
        // may return result sets, so use ExecuteReaderAsync to capture them.
        if (isSelectQuery || isExecQuery || isControlFlowQuery)
        {
            using var reader = await command.ExecuteReaderAsync();
            if (!reader.HasRows)
            {
                return "Query executed successfully.";
            }

            var table = new DataTable();
            table.Load(reader);
            return FormatTable(table, _maxRows);
        }

        // DML and DDL statements: use ExecuteNonQueryAsync for reliable RowsAffected
        var rowsAffected = await command.ExecuteNonQueryAsync();
        return $"Query executed successfully. Rows affected: {rowsAffected}";
    }

    private string FormatTable(DataTable table, int maxRows)
    {
        if (table.Rows.Count == 0)
        {
            return "No rows returned.";
        }

        var sb = new System.Text.StringBuilder();

        // Header
        var headers = table.Columns.Cast<System.Data.DataColumn>().Select(c => c.ColumnName).ToList();
        sb.AppendLine(string.Join("\t", headers));

        // Rows
        var rowsToReturn = Math.Min(table.Rows.Count, maxRows);
        for (var i = 0; i < rowsToReturn; i++)
        {
            var values = table.Rows[i].ItemArray.Select(v => v?.ToString() ?? "NULL");
            sb.AppendLine(string.Join("\t", values));
        }

        if (table.Rows.Count > maxRows)
        {
            sb.AppendLine($"\n... ({table.Rows.Count - maxRows} more rows not shown. Use MSSQL_MAX_ROWS to increase the limit.)");
        }

        return sb.ToString();
    }
}
