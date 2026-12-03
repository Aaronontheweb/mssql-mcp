using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using MSSQL.MCP.Tools;

namespace MSSQL.MCP;

public class Program
{
    public static async Task Main(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);

        builder.Services.AddMcpServer(options =>
        {
            options.ServerInfo = new()
            {
                Name = "MSSQL MCP Server",
                Version = "1.0.0"
            };
            options.Capabilities = new ToolCapabilities();
        })
        .WithToolsFromAssembly();

        // Resolve tool name prefix: explicit MCP_TOOL_NAME_PREFIX wins,
        // otherwise derive from the database name in the connection string
        // so multiple instances against different databases don't collide.
        var toolNamePrefix = ResolveToolNamePrefix(builder.Configuration);

        // Register tools manually so we can apply the name prefix.
        builder.Services.AddSingleton<McpServerTool, SqlExecutionTool>();
        builder.Services.AddSingleton<McpServerTool, TableListTool>();
        builder.Services.AddSingleton<McpServerTool, SchemaListTool>();

        var app = builder.Build();

        var tools = app.Services.GetServices<McpServerTool>().ToList();
        var server = app.Services.GetRequiredService<IMcpServer>();

        foreach (var tool in tools)
        {
            var toolName = GetToolName(tool);
            var prefixedName = string.IsNullOrEmpty(toolNamePrefix) ? toolName : $"{toolNamePrefix}_{toolName}";
            await server.AddToolAsync(prefixedName, tool);
        }

        app.Logger.LogInformation("MSSQL MCP Server started. Tool name prefix: '{Prefix}'", string.IsNullOrEmpty(toolNamePrefix) ? "(none)" : toolNamePrefix);

        await app.RunAsync();
    }

    /// <summary>
    /// Resolves the tool name prefix. Explicit MCP_TOOL_NAME_PREFIX wins;
    /// otherwise the database name from MSSQL_CONNECTION_STRING is used.
    /// Returns null when no prefix should be applied.
    /// </summary>
    private static string? ResolveToolNamePrefix(IConfiguration configuration)
    {
        var explicitPrefix = configuration["MCP_TOOL_NAME_PREFIX"];
        if (!string.IsNullOrWhiteSpace(explicitPrefix))
        {
            return SanitizePrefix(explicitPrefix);
        }

        var connectionString = configuration.GetConnectionString("MSSQL_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return null;
        }

        try
        {
            var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString);
            if (!string.IsNullOrWhiteSpace(builder.InitialCatalog))
            {
                return SanitizePrefix(builder.InitialCatalog);
            }
        }
        catch
        {
            // Connection string is not parseable; fall through to no prefix.
        }

        return null;
    }

    /// <summary>
    /// Replaces characters that are not valid in MCP tool names (dots, spaces,
    /// dashes, ...) with underscores so the derived prefix is safe to use.
    /// </summary>
    private static string SanitizePrefix(string value)
    {
        return string.Join("_", value.Split(new[] { '.', ' ', '-', '_', '\\', '/' }, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string GetToolName(McpServerTool tool)
    {
        // The tool name is the method name with the "Tool" suffix removed,
        // matching the default naming used by WithToolsFromAssembly().
        var type = tool.GetType();
        var methods = type.GetMethods()
            .Where(m => m.GetCustomAttributes<ToolAttribute>().Any())
            .Select(m => m.Name)
            .ToList();

        return methods.Count == 1 ? methods[0] : type.Name;
    }
}
