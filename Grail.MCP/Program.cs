using Grail.MCP.Configuration;
using Grail.MCP.Control;
using Grail.MCP.Hosting;
using Microsoft.AspNetCore.Connections;

try
{
    // The lifetime of the kernel handle is the guard, so async shutdown can dispose it on any thread.
    using var instance = new Mutex(false, @"Global\Grail.MCP.Server", out var firstInstance);
    if (!firstInstance)
    {
        Console.Error.WriteLine($"Grail.MCP is already running at {LocalServer.Endpoint}.");
        return 0;
    }

    var settings = ServerSettings.Load();
    var solutionPath = settings.SolutionPath;
    var configError = ConfigValidator.Validate(solutionPath);
    if (configError is not null)
    {
        Console.Error.WriteLine($"{configError} Server settings: {ServerSettings.FilePath}");
        return 1;
    }

    await using var app = LocalServer.Create(solutionPath, LocalServer.Port, ControlChannel.Name, settings.NotesPath);
    await app.StartAsync();
    await app.WaitForShutdownAsync();
    return 0;
}
catch (IOException ex) when (ex.InnerException is AddressInUseException)
{
    Console.Error.WriteLine($"Grail.MCP cannot start. Another listener is using {LocalServer.Endpoint}.");
    return 1;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
{
    Console.Error.WriteLine($"Grail.MCP could not start: {ex.Message}");
    return 1;
}
