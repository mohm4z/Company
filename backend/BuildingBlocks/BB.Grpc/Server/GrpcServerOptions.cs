namespace BB.Grpc.Server;

/// <summary>Settings of the "Grpc" section for a service that serves gRPC (docs/plans/INTEGRATION-PLAN.md §5.2).</summary>
public sealed class GrpcServerOptions
{
    public const string SectionName = "Grpc";

    /// <summary>
    /// The gRPC port: its own Kestrel endpoint, HTTP/2 only (h2c). Containers use 8081 (the Helm chart's
    /// <c>grpc.port</c>); local development ports are in docs/plans/INTEGRATION-PLAN.md §2 (Sales: 5086). REST, health and
    /// metrics stay on the HTTP/1.1 port.
    /// </summary>
    public int Port { get; set; } = 8081;

    public ShutdownSettings Shutdown { get; set; } = new();

    /// <summary>Largest request or response message, both ways.</summary>
    public int MaxMessageSize { get; set; } = 4 * 1024 * 1024;

    public sealed class ShutdownSettings
    {
        /// <summary>
        /// On SIGTERM, keep serving this long before Kestrel stops (sends GOAWAY and finishes running calls), so callers
        /// that still have this pod in their list move away first. In Kubernetes the chart's <c>preStop</c> sleep does
        /// this before SIGTERM, so it stays 0 there; set it where no preStop hook exists.
        /// </summary>
        public TimeSpan DrainDelay { get; set; } = TimeSpan.Zero;

        /// <summary>How long running calls may finish after the drain delay.</summary>
        public TimeSpan CallsTimeout { get; set; } = TimeSpan.FromSeconds(30);
    }
}
