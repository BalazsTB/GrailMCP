using Grail.MCP.Diagnostics;
using Grail.MCP.Indexing;
using Grail.MCP.Tools;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Grail.MCP.Hosting;

/// <summary>
/// Hosts the MCP tools, library index and dashboard counters for all local clients.
/// </summary>
internal static class LocalServer
{
    public const int Port = 48765;
    public static string Endpoint => $"http://127.0.0.1:{Port}/mcp";

    private const string ServerInstructions =
        "This server describes the configured C# library. " +
        "Before you write reusable code (helpers, extension methods, base classes, dialogs, settings, communication), " +
        "call search_library to check whether the library already provides it. " +
        "Call find_extension_methods for a type that you already have, to see the library extensions you can call on it. " +
        "Call get_type_members before you derive from a library base class, to see the members you inherit. " +
        "Use get_symbol and get_source for details.";

    /// <summary>
    /// Creates the HTTP host. A port of zero lets integration tests use an isolated loopback listener.
    /// </summary>
    public static WebApplication Create(string solutionPath, int port)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}").PreferHostingUrls(true);
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

        builder.Services.AddSingleton(new IndexOptions(Path.GetFullPath(solutionPath), TimeSpan.FromSeconds(120)));
        builder.Services.AddSingleton<SolutionLoader>();
        builder.Services.AddSingleton(sp => new IndexProvider(
            sp.GetRequiredService<IndexOptions>(),
            sp.GetRequiredService<SolutionLoader>().LoadAsync,
            sp.GetRequiredService<ILogger<IndexProvider>>()));
        builder.Services.AddSingleton<IIndexSource>(sp => sp.GetRequiredService<IndexProvider>());

        builder.Services.AddSingleton<RequestMetrics>();
        builder.Services.AddMcpServer(options =>
        {
            options.ServerInfo = new Implementation { Name = "Grail.MCP", Version = "1.0.0" };
            options.ServerInstructions = ServerInstructions;
        }).WithHttpTransport().WithTools<LibraryTools>();
        builder.Services.AddOptions<McpServerOptions>().Configure<RequestMetrics>((options, metrics) =>
            options.Filters.Message.IncomingFilters.Add(metrics.Measure));

        var app = builder.Build();
        app.Services.GetRequiredService<RequestMetrics>(); // Publish zero-valued counters before any client connects.
        var index = app.Services.GetRequiredService<IndexProvider>();
        app.Lifetime.ApplicationStarted.Register(() => index.Start(app.Lifetime.ApplicationStopping));
        app.Use(ValidateLocalRequest);
        app.MapMcp("/mcp");
        return app;
    }

    /// <summary>
    /// Accepts native clients without Origin and browser requests from this local endpoint.
    /// </summary>
    private static Task ValidateLocalRequest(HttpContext context, RequestDelegate next)
    {
        var port = context.Connection.LocalPort;
        var host = context.Request.Host;
        var origins = context.Request.Headers.Origin;
        var localHost = host.Port == port && (host.Host == "127.0.0.1" ||
            string.Equals(host.Host, "localhost", StringComparison.OrdinalIgnoreCase));
        var localOrigin = origins.Count == 0 || (origins.Count == 1 &&
            (string.Equals(origins[0], $"http://127.0.0.1:{port}", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(origins[0], $"http://localhost:{port}", StringComparison.OrdinalIgnoreCase)));
        if (localHost && localOrigin)
            return next(context);

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }
}
