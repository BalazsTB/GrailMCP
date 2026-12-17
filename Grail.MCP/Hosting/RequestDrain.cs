namespace Grail.MCP.Hosting;

/// <summary>
/// Allows admitted HTTP responses to finish before signalling the host and its index to stop.
/// </summary>
internal sealed class RequestDrain(IHostApplicationLifetime lifetime)
{
    private readonly Lock _lock = new();
    private int _active;
    private bool _stopping;

    public bool Stopping { get { lock (_lock) return _stopping; } }

    /// <summary>
    /// Closes admission to new work and signals shutdown when the last request completes.
    /// </summary>
    public void RequestStop()
    {
        lock (_lock)
        {
            _stopping = true;
            if (_active != 0) return;
        }
        lifetime.StopApplication();
    }

    /// <summary>
    /// Tracks each request through completion of its HTTP handler, including streamed MCP responses.
    /// </summary>
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        lock (_lock)
        {
            if (_stopping)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }
            _active++;
        }
        try { await next(context); }
        finally
        {
            bool finished;
            lock (_lock) finished = --_active == 0 && _stopping;
            if (finished) lifetime.StopApplication();
        }
    }
}
