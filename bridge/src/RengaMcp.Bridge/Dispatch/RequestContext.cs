using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Connection;
using RengaMcp.Bridge.Protocol;
using RengaMcp.Bridge.Services;

namespace RengaMcp.Bridge.Dispatch;

/// <summary>
/// Everything a method handler needs. Created on the worker thread for one request and
/// disposed afterwards (which releases all COM wrappers obtained during the request).
/// </summary>
public sealed class RequestContext : IDisposable
{
    private readonly IApplicationProvider provider;
    private readonly ComScope scope = new();
    private RengaSession? session;

    public RequestContext(Params parameters, BridgeOptions options, IApplicationProvider provider, CancellationToken cancellation)
    {
        Params = parameters;
        Cancellation = cancellation;
        Options = options;
        this.provider = provider;
    }

    public Params Params { get; }

    public CancellationToken Cancellation { get; }

    public BridgeOptions Options { get; }

    public IApplicationProvider Provider => provider;

    /// <summary>Lazily connects to Renga and returns the session for this request.</summary>
    public RengaSession Renga => session ??= new RengaSession(provider.GetApplication(scope), Options, Cancellation);

    /// <summary>The session if the handler connected to Renga, otherwise null (does not connect).</summary>
    public RengaSession? SessionIfCreated => session;

    public void Dispose() => scope.Dispose();
}
