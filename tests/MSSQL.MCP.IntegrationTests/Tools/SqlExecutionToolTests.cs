using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.SqlServer.Management.Smo;
using ModelContextProtocol.Server;
using MSSQL.MCP.IntegrationTests.Fixtures;
using MSSQL.MCP.Tools;
using Xunit;

namespace MSSQL.MCP.IntegrationTests.Tools;

public class SqlExecutionToolTests : IClassFixture<DatabaseTestFixture>
{
    private readonly DatabaseTestFixture _fixture;
    private readonly SqlExecutionTool _tool;

    public SqlExecutionToolTests(DatabaseTestFixture fixture)
    {
        _fixture = fixture;
        _tool = new SqlExecutionTool(fixture.Configuration);
    }

    [Fact]
    public async Task ExecuteSql_SelectQuery_ReturnsFormattedTable()
    {
        var result = await _tool.ExecuteSql("SELECT 1 AS Number, 'test' AS Text");

        Assert.Contains("Number", result);
        Assert.Contains("Text", result);
        Assert.Contains("1", result);
        Assert.Contains("test", result);
    }

    [Fact]
    public async Task ExecuteSql_WithCte_ReturnsResults()
    {
        var result = await _tool.ExecuteSql("WITH cte AS (SELECT 42 AS Answer) SELECT Answer FROM cte");

        Assert.Contains("Answer", result);
        Assert.Contains("42", result);
    }

    [Fact]
    public async Task ExecuteSql_InsertQuery_ReturnsRowsAffected()
    {
        var result = await _tool.ExecuteSql("INSERT INTO TestTable (Name) VALUES ('insert-test')");

        Assert.Contains("Rows affected: 1", result);
    }

    [Fact]
    public async Task ExecuteSql_UpdateQuery_ReturnsRowsAffected()
    {
        await _tool.ExecuteSql("INSERT INTO TestTable (Name) VALUES ('update-test')");

        var result = await _tool.ExecuteSql("UPDATE TestTable SET Name = 'updated' WHERE Name = 'update-test'");

        Assert.Contains("Rows affected: 1", result);
    }

    [Fact]
    public async Task ExecuteSql_DeleteQuery_ReturnsRowsAffected()
    {
        await _tool.ExecuteSql("INSERT INTO TestTable (Name) VALUES ('delete-test')");

        var result = await _tool.ExecuteSql("DELETE FROM TestTable WHERE Name = 'delete-test'");

        Assert.Contains("Rows affected: 1", result);
    }

    [Fact]
    public async Task ExecuteSql_MergeQuery_ReturnsRowsAffected()
    {
        await _tool.ExecuteSql("INSERT INTO TestTable (Name) VALUES ('merge-target')");

        var result = await _tool.ExecuteSql(
            "MERGE TestTable AS target " +
            "USING (SELECT 'merge-target' AS Name) AS source " +
            "ON target.Name = source.Name " +
            "WHEN MATCHED THEN UPDATE SET Name = 'merge-updated'");

        Assert.Contains("Rows affected: 1", result);
    }

    [Fact]
    public async Task ExecuteSql_CreateTable_ReturnsSuccess()
    {
        var result = await _tool.ExecuteSql("CREATE TABLE DdlTestTable (Id INT, Name NVARCHAR(100))");

        Assert.Contains("Query executed successfully", result);

        // Cleanup
        await _tool.ExecuteSql("DROP TABLE DdlTestTable");
    }

    [Fact]
    public async Task ExecuteSql_AlterTable_ReturnsSuccess()
    {
        await _tool.ExecuteSql("CREATE TABLE DdlAlterTable (Id INT)");

        var result = await _tool.ExecuteSql("ALTER TABLE DdlAlterTable ADD Name NVARCHAR(100)");

        Assert.Contains("Query executed successfully", result);

        // Cleanup
        await _tool.ExecuteSql("DROP TABLE DdlAlterTable");
    }

    [Fact]
    public async Task ExecuteSql_DropTable_ReturnsSuccess()
    {
        await _tool.ExecuteSql("CREATE TABLE DdlDropTable (Id INT)");

        var result = await _tool.ExecuteSql("DROP TABLE DdlDropTable");

        Assert.Contains("Query executed successfully", result);
    }

    [Fact]
    public async Task ExecuteSql_TruncateTable_ReturnsSuccess()
    {
        await _tool.ExecuteSql("INSERT INTO TestTable (Name) VALUES ('truncate-test')");

        var result = await _tool.ExecuteSql("TRUNCATE TABLE TestTable");

        Assert.Contains("Query executed successfully", result);
    }

    [Fact]
    public async Task ExecuteSql_ExecStoredProcedure_ReturnsResultSet()
    {
        // Regression test: EXEC was previously routed to ExecuteNonQueryAsync,
        // which discards any result set the stored procedure returns.
        var result = await _tool.ExecuteSql("EXEC GetTestTableCount");

        Assert.Contains("Count", result);
        Assert.DoesNotContain("Rows affected", result);
    }

    [Fact]
    public async Task ExecuteSql_ExecStoredProcedureWithoutResultSet_ReturnsSuccess()
    {
        // A stored procedure that performs DML but returns no result set
        // should still report success (no result set to format).
        var result = await _tool.ExecuteSql("EXEC InsertTestRow @Name = N'exec-no-resultset'");

        Assert.Contains("Query executed successfully", result);
    }

    [Fact]
    public async Task ExecuteSql_IfBlockWithSelect_ReturnsResultSet()
    {
        // Regression test: IF/BEGIN/WHILE/PRINT were not in the allowed start
        // keywords, and even when run their result sets were discarded.
        var result = await _tool.ExecuteSql(
            "IF 1 = 1 BEGIN SELECT 1 AS Number, 'in-if-block' AS Text END");

        Assert.Contains("Number", result);
        Assert.Contains("in-if-block", result);
    }

    [Fact]
    public async Task ExecuteSql_IfBlockWithoutResultSet_ReturnsSuccess()
    {
        // A control-flow block that performs DML but returns no result set
        // should report success.
        var result = await _tool.ExecuteSql(
            "IF 1 = 1 BEGIN INSERT INTO TestTable (Name) VALUES (N'if-no-resultset') END");

        Assert.Contains("Query executed successfully", result);
    }

    [Fact]
    public async Task ExecuteSql_InvalidQuery_ReturnsError()
    {
        var result = await _tool.ExecuteSql("INVALID SQL SYNTAX");

        Assert.Contains("Error", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteSql_MultipleStatements_ReturnsFirstResultSet()
    {
        var result = await _tool.ExecuteSql("SELECT 1 AS First; SELECT 2 AS Second");

        // Should return the first result set
        Assert.Contains("First", result);
        Assert.Contains("1", result);
    }
}
