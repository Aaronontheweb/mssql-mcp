using System.Reflection;
using System.Text.RegularExpressions;
using Akka.Hosting;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using MSSQL.MCP.Actors;
using MSSQL.MCP.Configuration;
using MSSQL.MCP.Database;

// Build the MCP tools with an optional name prefix (MCP_TOOL_NAME_PREFIX) so
// that multiple instances of this server can run side by side against
// different databases without their tool names colliding. The tool target is
// resolved from DI at invocation time.
static IEnumerable<McpServerTool> BuildMcpTools(IReadOnlyCollection<Type> toolTypes)
{
    var prefix = ResolveToolNamePrefix();

    var tools = new List<McpServerTool>();
    foreach (var toolType in toolTypes)
    {
        foreach (var method in toolType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (method.GetCustomAttribute<McpServerToolAttribute>() is null)
            {
                continue;
            }

            var baseName = method.Name;
            var name = string.IsNullOrEmpty(prefix) ? baseName : $"{prefix}_{baseName}";

            tools.Add(McpServerTool.Create(
                method,
                createTargetFunc: ctx => ctx.Services!.GetRequiredService(toolType),
                options: new McpServerToolCreateOptions { Name = name }));
        }
    }

    return tools;
}

// Resolve the tool name prefix used to disambiguate multiple server instances.
// Priority:
//   1. MCP_TOOL_NAME_PREFIX environment variable (explicit, wins).
//   2. The database name from MSSQL_CONNECTION_STRING (auto-derived), so two
//      instances pointing at different databases get distinct tool names
//      without any extra configuration.
//   3. No prefix (single-instance setups keep the original tool names).
static string? ResolveToolNamePrefix()
{
    var explicitPrefix = Environment.GetEnvironmentVariable("MCP_TOOL_NAME_PREFIX");
    if (!string.IsNullOrWhiteSpace(explicitPrefix))
    {
        return explicitPrefix;
    }

    var connectionString = Environment.GetEnvironmentVariable("MSSQL_CONNECTION_STRING");
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        return null;
    }

    try
    {
        var builder = new SqlConnectionStringBuilder(connectionString);
        var database = builder.InitialCatalog;
        if (string.IsNullOrWhiteSpace(database))
        {
            return null;
        }

        // Sanitize: keep only letters/digits/underscore so the prefix is a
        // safe, stable identifier (e.g. "Dev.Migration.MackRides" -> "Dev_Migration_MackRides").
        return Regex.Replace(database, "[^0-9A-Za-z_]+", "_").Trim('_');
    }
    catch
    {
        // Malformed connection string: fall back to no prefix. The options
        // validator will report the real problem at startup.
        return null;
    }
}

var hostBuilder = new HostBuilder();

hostBuilder
    .ConfigureAppConfiguration((context, builder) =>
    {
        builder.AddEnvironmentVariables();
        // Map MSSQL_CONNECTION_STRING to Database:ConnectionString
        builder.AddInMemoryCollection([
            new KeyValuePair<string, string?>("Database:ConnectionString", 
                Environment.GetEnvironmentVariable("MSSQL_CONNECTION_STRING"))
        ]);
    })
    .ConfigureServices((context, services) =>
{
    // Configure logging to stderr for MCP protocol compatibility
    services.AddLogging(builder =>
    {
        builder.AddConsole(consoleLogOptions =>
        {
            consoleLogOptions.LogToStandardErrorThreshold = Microsoft.Extensions.Logging.LogLevel.Trace;
        });
    });

    // Configure Database options with validation
    services.AddSingleton<IValidateOptions<DatabaseOptions>, DatabaseOptionsValidator>();
    services.AddOptionsWithValidateOnStart<DatabaseOptions>()
        .BindConfiguration("Database");

    // Register SQL Connection Factory
    services.AddSingleton<ISqlConnectionFactory, SqlConnectionFactory>();

    // Discover all MCP tool types in this assembly.
    var toolTypes = Assembly.GetExecutingAssembly().GetTypes()
        .Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() is not null)
        .ToList();

    // Register each tool type as a transient service so it can be resolved
    // from DI at invocation time.
    foreach (var toolType in toolTypes)
    {
        services.AddTransient(toolType);
    }

    // Add MCP Server. Tool names are prefixed with MCP_TOOL_NAME_PREFIX (if set)
    // so multiple instances can run side by side without name collisions.
    services.AddMcpServer()
        .WithStdioServerTransport()
        .WithTools(BuildMcpTools(toolTypes));

    // Add Akka.NET
    services.AddAkka("MSSQLMcpActorSystem", (builder, sp) =>
    {
        builder
            .ConfigureLoggers(configBuilder =>
            {
                configBuilder.ClearLoggers();
                configBuilder.AddLoggerFactory();
            })
            .WithActors((system, registry, resolver) =>
            {
                // Database validation actor - tests actual connection
                var dbValidationActorProps = resolver.Props<DatabaseValidationActor>();
                var dbValidationActor = system.ActorOf(dbValidationActorProps, "database-validation");
                
                // We would normally register this actor in the registry, but since it dies immediately after validation,
                // there's not much point in keeping it around.
            });
    });
});

var host = hostBuilder.Build();

await host.RunAsync();
