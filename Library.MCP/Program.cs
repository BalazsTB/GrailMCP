using Library.MCP.Configuration;
using Library.MCP.Indexing;
using Library.MCP.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

const string serverInstructions =
    "This server describes the configured C# library and its reusable WPF XAML. " +
    "Before you write reusable code (helpers, extension methods, base classes, dialogs, settings, communication), " +
    "call search_library to check whether the library already provides it. " +
    "Call find_extension_methods for a type that you already have, to see the library extensions you can call on it. " +
    "Call get_type_members before you derive from a library base class, to see the members you inherit. " +
    "For WPF views and resources, search_library returns the project, logical XAML path and entry ID. " +
    "Pass the ID to get_source for its markup. A dictionary resource’s get_symbol details include the URI to merge. " +
    "Use get_symbol and get_source for C# declaration details.";

var solutionPath = Environment.GetEnvironmentVariable(ConfigValidator.VariableName);
var configError = ConfigValidator.Validate(solutionPath);
if (configError is not null)
{
    Console.Error.WriteLine(configError);
    return 1;
}

// Use the app folder as the content root, so that no appsettings file or file watcher from the client's working directory applies.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

builder.Logging.ClearProviders();
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

builder.Services.AddSingleton(new IndexOptions(Path.GetFullPath(solutionPath!), TimeSpan.FromSeconds(120)));
builder.Services.AddSingleton<SolutionLoader>();
builder.Services.AddSingleton(sp => new IndexProvider(
    sp.GetRequiredService<IndexOptions>(),
    sp.GetRequiredService<SolutionLoader>().LoadAsync,
    sp.GetRequiredService<ILogger<IndexProvider>>()));
builder.Services.AddSingleton<IIndexSource>(sp => sp.GetRequiredService<IndexProvider>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<IndexProvider>());

builder.Services
    .AddMcpServer(options =>
    {
        options.ServerInfo = new Implementation { Name = "library-mcp", Version = "1.0.0" };
        options.ServerInstructions = serverInstructions;
    })
    .WithStdioServerTransport()
    .WithTools<LibraryTools>();

await builder.Build().RunAsync();
return 0;
