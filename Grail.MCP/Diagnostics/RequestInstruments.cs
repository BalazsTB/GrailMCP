namespace Grail.MCP.Diagnostics;

internal static class RequestInstruments
{
    public const string IndexProvider = "Grail-MCP-Index";
    public const string IndexSymbols = "grail.index.symbols";
    public const string Meter = "Grail.MCP";
    public const string Completed = "grail.server.requests.completed";
    public const string Active = "grail.server.requests.active";
    public const string MeanDuration = "grail.server.request.duration.mean";
    public const string MaxDuration = "grail.server.request.duration.max";
}
