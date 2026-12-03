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
    "Resource hits include their merge URI. Use find_usages for verified XAML or C# examples. " +
    "For an unfamiliar control, search once, then use get_xaml_example for its xmlns and primary binding, " +
    "and get_type_members with names and xamlSettableOnly for all requested defaults and binding facts together. " +
    "Go directly to get_symbol for known names, a nested enum or a batch comparison.";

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

var searchBackend = Environment.GetEnvironmentVariable("BASE_LIBRARY_SEARCH")?.Trim().ToLowerInvariant() ?? "fts5";
if (searchBackend is not ("memory" or "fts5"))
{
    Console.Error.WriteLine("BASE_LIBRARY_SEARCH must be memory or fts5.");
    return 1;
}
var noteRoots = ConfigValidator.NoteRoots(Environment.GetEnvironmentVariable("BASE_LIBRARY_NOTES"), solutionPath!, Console.Error.WriteLine);
builder.Services.AddSingleton(new IndexOptions(Path.GetFullPath(solutionPath!), TimeSpan.FromSeconds(120), searchBackend == "fts5", noteRoots));
builder.Services.AddSingleton<SolutionLoader>();
builder.Services.AddSingleton(sp => new IndexProvider(
    sp.GetRequiredService<IndexOptions>(),
    sp.GetRequiredService<SolutionLoader>().LoadAsync,
    sp.GetRequiredService<ILogger<IndexProvider>>()));
builder.Services.AddSingleton<IIndexSource>(sp => sp.GetRequiredService<IndexProvider>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<IndexProvider>());

var mcp = builder.Services
    .AddMcpServer(options =>
    {
        options.ServerInfo = new Implementation { Name = "library-mcp", Version = "1.0.0" };
        options.ServerInstructions = noteRoots.Count == 0 ? serverInstructions : serverInstructions +
            " For project guidance, search_library with kind Context returns note sections. " +
            "Call read_context with the note ID and optional section ID to read the instructions.";
    })
    .WithStdioServerTransport()
    .WithTools<LibraryTools>();
if (noteRoots.Count > 0) mcp.WithContextResources();

await builder.Build().RunAsync();
return 0;
