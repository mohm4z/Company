extern alias mockpartner;
extern alias salesapi;

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using BB.Application.Security;
using BB.Grpc.Server;
using BB.Security.ServiceCallers;
using BB.Security.ServiceTokens;
using Grpc.AspNetCore.Server;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Integration.Application;
using Integration.Connectors.Abstractions.Registration;
using Integration.Connectors.MockPartner;
using Integration.Infrastructure;
using Integration.Infrastructure.Inbound;
using Integration.Infrastructure.Inbound.Queries;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Sales.Application;
using Sales.Domain.Customers;
using Sales.Infrastructure;
using Sales.Infrastructure.Persistence;
using MockPartnerEntryPoint = mockpartner::MockPartner.MockPartnerEntryPoint;
using SalesInternalGrpcService = salesapi::Sales.Api.GrpcServices.SalesInternalGrpcService;

namespace Integration.IntegrationTests.Live;

/// <summary>
/// Phase I6 of docs/plans/INTEGRATION-PLAN.md: partner queries (§9 "Query", §16 flow 4). The real MockPartner app signs and
/// sends <c>GET /partners/v1/queries/customer-status</c> (<c>/admin/query-customer</c>) to a real Integration.Gateway host
/// (the same registrations as its Program), which answers through Sales' <b>real</b> internal gRPC service
/// (<c>SalesInternalGrpcService</c> with Sales' read store on the SALES schema, served by BB.Grpc on a Kestrel h2c port)
/// with its BB.Grpc client. Only the service token is a test one (<c>test-service:&lt;client&gt;:&lt;scope&gt;</c>, see
/// <see cref="IntegrationApiFactory.ServiceToken"/>); a recording interceptor on the Sales side sees each call's caller and
/// deadline and can make Sales slow.
/// </summary>
[Collection(LiveCollection.Name)]
public sealed class QueryLiveTests(LiveStack stack)
{
    [IntegrationLiveFact]
    public async Task Exit_the_mock_partner_reads_customer_statuses_through_the_Gateway_only()
    {
        await using var run = await QueryRun.StartAsync(stack);
        var verified = run.TaxNumber();
        var revoked = run.TaxNumber();
        var unknown = run.TaxNumber();
        var ids = new[]
        {
            await run.Sales.AddCustomerAsync(verified, run.Tag + "-a", revoke: false),
            await run.Sales.AddCustomerAsync(revoked, run.Tag + "-b", revoke: true),
        };
        try
        {
            // Lower case and spaces: the partner's number is normalised on the way.
            var a = await run.AskAsync(" " + verified.ToLowerInvariant() + " ");
            var b = await run.AskAsync(revoked);
            var c = await run.AskAsync(unknown);

            Assert.Equal((200, true, "verified"), (a.Status, a.Exists, a.StatusText));
            Assert.Equal((200, true, "revoked"), (b.Status, b.Exists, b.StatusText));
            Assert.Equal((200, false, (string?)null), (c.Status, c.Exists, c.StatusText));
            // Nothing else about the customers leaves: exactly two properties.
            Assert.Equal(["exists", "status"], a.Answer!.Value.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));

            // Every answer came from Sales' internal gRPC service, called by the Gateway's machine client.
            Assert.Equal(3, run.Sales.Calls.Count);
            Assert.All(run.Sales.Calls, call => Assert.Equal("integration-gateway", call.Caller));
            Assert.All(run.Sales.Calls, call => Assert.EndsWith("/GetCustomerStatusByTaxNumber", call.Method, StringComparison.Ordinal));

            // One INT_CALLS row per query (direction InboundQuery), found through the calls log API.
            var rows = await run.CallsAsync(3);
            Assert.All(rows, r => Assert.Equal(("InboundQuery", "customer-status", "mockpartner", "Success"),
                (r.GetProperty("direction").GetString(), r.GetProperty("operation").GetString(), r.GetProperty("caller").GetString(), r.GetProperty("outcome").GetString())));
            Console.WriteLine($"[I6] exit: customer-status {verified} → verified, {revoked} → revoked, {unknown} → not found; 3 gRPC calls by integration-gateway, "
                + $"3 InboundQuery rows ({string.Join(", ", rows.Select(r => r.GetProperty("durationMs").GetInt32() + " ms"))})");
        }
        finally
        {
            await run.Sales.RemoveCustomersAsync(ids);
        }
    }

    [IntegrationLiveFact]
    public async Task A_bad_signature_gets_401_a_query_not_allowed_403_and_bad_parameters_400_without_reaching_Sales()
    {
        await using var run = await QueryRun.StartAsync(stack);
        var cases = new (string Name, string Extra, int Expected)[]
        {
            ("wrong secret", "&secret=not-the-secret", 401),
            ("query changed after signing", "&tamper=true", 401),
            ("timestamp 6 min old", "&timestampOffsetSeconds=-360", 401),
            ("timestamp 6 min ahead", "&timestampOffsetSeconds=360", 401),
            ("unknown key", "&keyId=pk-unknown-" + run.Tag, 401),
            ("query the partner may not ask, signed", "&queryName=customer-orders", 403),
            ("query the partner may not ask, wrong secret", "&queryName=customer-orders&secret=not-the-secret", 401),
            ("tax number not valid", "&taxNumber=x", 400),
        };

        foreach (var (name, extra, expected) in cases)
        {
            var asked = await run.AskAsync(run.TaxNumber(), extra);
            Assert.True(asked.Status == expected, $"{name}: {asked.Status} {asked.Raw}");
            if (expected == 401)
            {
                Assert.DoesNotContain("detail", asked.Raw, StringComparison.Ordinal);
            }
        }

        // No partner headers at all, straight to the Gateway.
        using var bare = await run.Gateway.GetAsync(new Uri("/partners/v1/queries/customer-status?taxNumber=300123456700003", UriKind.Relative));
        Assert.Equal(HttpStatusCode.Unauthorized, bare.StatusCode);
        Assert.Empty(run.Sales.Calls);
        Console.WriteLine($"[I6] refusals: {cases.Length} signed cases (401 / 403 / 400) and a bare request (401); Sales called 0 times");
    }

    [IntegrationLiveFact]
    public async Task The_deadline_reaches_Sales_and_a_slow_Sales_gets_503_at_the_5_second_budget()
    {
        await using var run = await QueryRun.StartAsync(stack);

        var quick = await run.AskAsync(run.TaxNumber());
        Assert.Equal(200, quick.Status);
        var seen = Assert.Single(run.Sales.Calls);
        Assert.NotNull(seen.Deadline);
        var left = seen.Deadline!.Value - seen.ReceivedAt;
        // The Gateway's 5 s budget, minus the time to reach Sales (well under a second here).
        Assert.InRange(left.TotalSeconds, 3.5, 5.05);

        run.Sales.Delay = TimeSpan.FromSeconds(12);
        var watch = Stopwatch.StartNew();
        var slow = await run.AskAsync(run.TaxNumber());
        watch.Stop();
        Assert.Equal(503, slow.Status);
        Assert.InRange(watch.Elapsed.TotalSeconds, 4.5, 8);
        var errorId = slow.Answer!.Value.GetProperty("errorId").GetString();
        Assert.False(string.IsNullOrEmpty(errorId));

        // Sales stopped working on it when the deadline passed (the call was cancelled, not left running for 12 s).
        await run.WaitUntilAsync(() => run.Sales.Calls.Count(c => c.Cancelled) >= 1, TimeSpan.FromSeconds(5), "Sales' slow call was not cancelled");
        var slowCall = run.Sales.Calls.Where(c => c.Cancelled).First();
        Assert.InRange((slowCall.EndedAt!.Value - slowCall.ReceivedAt).TotalSeconds, 3.5, 6);

        var row = (await run.CallsAsync(2))[0];
        Assert.Equal(("Timeout", errorId), (row.GetProperty("outcome").GetString(), row.GetProperty("errorId").GetString()));
        Console.WriteLine($"[I6] deadline: Sales saw {left.TotalMilliseconds:0} ms left of the 5 s budget; slow Sales → 503 after {watch.Elapsed.TotalSeconds:0.0} s, "
            + $"Sales' call cancelled after {(slowCall.EndedAt!.Value - slowCall.ReceivedAt).TotalSeconds:0.0} s, row Timeout {errorId}");
    }

    [IntegrationLiveFact]
    public async Task Sales_down_gives_503_with_an_error_id_and_an_Unavailable_row()
    {
        await using var run = await QueryRun.StartAsync(stack);
        await run.Sales.StopAsync();

        var watch = Stopwatch.StartNew();
        var asked = await run.AskAsync(run.TaxNumber());
        watch.Stop();

        Assert.Equal(503, asked.Status);
        var errorId = asked.Answer!.Value.GetProperty("errorId").GetString();
        Assert.False(string.IsNullOrEmpty(errorId));
        Assert.DoesNotContain("Sales", asked.Raw, StringComparison.Ordinal);
        // At most the 5 s budget (plus the partner's own round trip). On Windows a refused localhost connection takes about
        // 2 s per attempt, so the client's retries may use the whole budget there (then the row says Timeout); in a
        // container the refusal is immediate.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(7), $"took {watch.Elapsed}");
        var row = Assert.Single(await run.CallsAsync(1));
        Assert.Contains(row.GetProperty("outcome").GetString(), new[] { "Unavailable", "Timeout" });
        Assert.Equal(errorId, row.GetProperty("errorId").GetString());
        Console.WriteLine($"[I6] Sales down → 503 with error id {errorId} after {watch.ElapsedMilliseconds} ms; row {row.GetProperty("outcome").GetString()} in {row.GetProperty("durationMs").GetInt32()} ms: {row.GetProperty("detail").GetString()}");
    }

    [IntegrationLiveFact]
    public async Task Without_the_sales_internal_scope_Sales_refuses_the_Gateway_and_the_partner_gets_503()
    {
        await using var run = await QueryRun.StartAsync(stack);
        run.TokenScope = "integration.invoke";

        var asked = await run.AskAsync(run.TaxNumber());

        Assert.Equal(503, asked.Status);
        Assert.Empty(run.Sales.Calls);
        var row = Assert.Single(await run.CallsAsync(1));
        Assert.Equal("Unavailable", row.GetProperty("outcome").GetString());
        Assert.Contains("PermissionDenied", row.GetProperty("detail").GetString(), StringComparison.Ordinal);

        run.TokenScope = null;
        Assert.Equal(200, (await run.AskAsync(run.TaxNumber())).Status);
        Console.WriteLine($"[I6] scope integration.invoke instead of sales.internal → Sales PERMISSION_DENIED → partner 503; row: {row.GetProperty("detail").GetString()}");
    }

    internal sealed record Asked(int Status, JsonElement? Answer, string Raw)
    {
        public bool Exists => Answer!.Value.GetProperty("exists").GetBoolean();

        public string? StatusText => Answer!.Value.GetProperty("status").GetString();
    }

    /// <summary>One test's Gateway (pointed at its Sales host), Sales gRPC host and MockPartner app.</summary>
    internal sealed class QueryRun : IAsyncDisposable
    {
        private readonly HashSet<string> _earlierRows = [];
        private WebApplication? _gateway;
        private WebApplicationFactory<MockPartnerEntryPoint>? _partner;

        private QueryRun(LiveStack stack)
        {
            Tag = Guid.NewGuid().ToString("N")[..10];
            Api = stack.A.CreateClient();
        }

        public string Tag { get; }

        public HttpClient Api { get; }

        public HttpClient Gateway { get; private set; } = null!;

        public SalesGrpcHost Sales { get; private set; } = null!;

        /// <summary>The scope the Gateway's test token claims; null: the scope it asks for (sales.internal).</summary>
        public string? TokenScope { get; set; }

        public static async Task<QueryRun> StartAsync(LiveStack stack)
        {
            var run = new QueryRun(stack);
            await run.EnablePartnerAsync();
            // Rows of earlier tests are not this run's: remember them (newest first, so the first page is enough).
            foreach (var row in await run.InboundQueryRowsAsync())
            {
                run._earlierRows.Add(row.GetProperty("callId").GetString()!);
            }

            run.Sales = await SalesGrpcHost.StartAsync(run.Tag);
            await run.StartGatewayAsync();
            run._partner = stack.Partner.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
                services.AddHttpClient("gateway").ConfigurePrimaryHttpMessageHandler(() => run._gateway!.GetTestServer().CreateHandler())));
            return run;
        }

        /// <summary>A tax number of this run (unique, valid for Sales).</summary>
        public string TaxNumber() => "QS" + Tag.ToUpperInvariant() + Random.Shared.Next(1000, 9999).ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>The mock partner's <c>/admin/query-customer</c>: it signs and sends the query to the Gateway.</summary>
        public async Task<Asked> AskAsync(string taxNumber, string extra = "")
        {
            var query = extra.Contains("taxNumber=", StringComparison.Ordinal) ? extra.TrimStart('&') : $"taxNumber={Uri.EscapeDataString(taxNumber)}{extra}";
            using var response = await _partner!.CreateClient().GetAsync(new Uri("/admin/query-customer?" + query, UriKind.Relative));
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<JsonElement>();
            var answer = result.GetProperty("answer");
            return new Asked(
                result.GetProperty("status").GetInt32(),
                answer.ValueKind == JsonValueKind.Object ? answer : null,
                answer.ValueKind == JsonValueKind.Object ? answer.GetRawText() : result.GetProperty("text").GetString() ?? string.Empty);
        }

        /// <summary>This run's InboundQuery rows of mockpartner (newest first); waits for <paramref name="count"/> of them.</summary>
        public async Task<IReadOnlyList<JsonElement>> CallsAsync(int count)
        {
            IReadOnlyList<JsonElement> rows = [];
            await WaitUntilAsync(
                async () =>
                {
                    rows = [.. (await InboundQueryRowsAsync()).Where(r => !_earlierRows.Contains(r.GetProperty("callId").GetString()!))];
                    return rows.Count >= count;
                },
                TimeSpan.FromSeconds(10),
                () => $"{rows.Count} of {count} InboundQuery rows");
            Assert.Equal(count, rows.Count);
            return rows;
        }

        private async Task<IReadOnlyList<JsonElement>> InboundQueryRowsAsync()
        {
            var page = await Api.GetFromJsonAsync<JsonElement>("/integration/calls?direction=InboundQuery&caller=mockpartner&operation=customer-status&pageSize=200");
            return [.. page.GetProperty("items").EnumerateArray()];
        }

        public async Task WaitUntilAsync(Func<Task<bool>> condition, TimeSpan timeout, Func<string> what)
        {
            var watch = Stopwatch.StartNew();
            while (!await condition())
            {
                Assert.True(watch.Elapsed < timeout, "Timed out waiting: " + what());
                await Task.Delay(100);
            }
        }

        public Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, string what) =>
            WaitUntilAsync(() => Task.FromResult(condition()), timeout, () => what);

        public async ValueTask DisposeAsync()
        {
            if (_gateway is not null)
            {
                await _gateway.StopAsync();
                await _gateway.DisposeAsync();
            }

            if (_partner is not null)
            {
                await _partner.DisposeAsync();
            }

            await Sales.DisposeAsync();
            Api.Dispose();
        }

        private async Task EnablePartnerAsync()
        {
            const string Partner = "/integration/partners/mockpartner";
            using var get = await Api.GetAsync(new Uri(Partner, UriKind.Relative));
            get.EnsureSuccessStatusCode();
            var partner = await get.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Contains("customer-status", partner.GetProperty("allowedQueries").EnumerateArray().Select(q => q.GetString()));
            if (partner.GetProperty("enabled").GetBoolean())
            {
                return;
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, Partner + "/enable");
            request.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(get.Headers.ETag!.Tag));
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            using var enable = await Api.SendAsync(request);
            Assert.Equal(HttpStatusCode.NoContent, enable.StatusCode);
        }

        private async Task StartGatewayAsync()
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development", ApplicationName = "Integration.Gateway" });
            builder.WebHost.UseTestServer();
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddJsonFile(InboundLiveTests.InboundRun.Settings("Integration.Gateway"), optional: false);
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Observability:Elasticsearch:Enabled"] = "false",
                ["Kafka:ClientId"] = $"it-integration-gateway-{Tag}",
                // This run's Sales host (Development allows a plain address; elsewhere it must be dns:///).
                ["Grpc:Clients:sales:Address"] = $"http://localhost:{Sales.GrpcPort}",
            });
            builder.Services.AddConnector<MockPartnerConnector>();
            builder.Services.AddIntegrationApplication(enforceAllowedHosts: false);
            builder.Services.AddIntegrationInfrastructure(builder.Configuration);
            builder.Services.AddIntegrationGateway(builder.Configuration);
            builder.Services.RemoveAll<IServiceTokenProvider>();
            builder.Services.AddSingleton<IServiceTokenProvider>(new TestTokens(this));
            _gateway = builder.Build();
            _gateway.MapPartnerWebhooks();
            _gateway.MapPartnerQueries();
            await _gateway.StartAsync();
            Gateway = _gateway.GetTestClient();
        }

        private sealed class TestTokens(QueryRun run) : IServiceTokenProvider
        {
            public ValueTask<string> GetTokenAsync(string audience, string scope, CancellationToken cancellationToken) =>
                ValueTask.FromResult(IntegrationApiFactory.ServiceToken("integration-gateway", run.TokenScope ?? scope));
        }
    }

    /// <summary>One call Sales' gRPC service received: who, which method, its deadline, and whether it was cancelled.</summary>
    internal sealed record SalesCall(string Caller, string Method, DateTime ReceivedAt, DateTime? Deadline)
    {
        public bool Cancelled { get; set; }

        public DateTime? EndedAt { get; set; }
    }

    /// <summary>
    /// Sales' internal gRPC API as Sales.Api serves it: <c>SalesInternalGrpcService</c> mapped by BB.Grpc on its own h2c
    /// port with <c>RequireServiceCaller("sales.internal")</c>, Sales.Application and Sales.Infrastructure's read store on
    /// the SALES schema. Sales' background services (Kafka consumers, outbox) are left out; the service-token scheme accepts
    /// the test tokens; an interceptor records every call and can delay it.
    /// </summary>
    internal sealed class SalesGrpcHost : IAsyncDisposable
    {
        private WebApplication _host = null!;
        private bool _stopped;

        public int GrpcPort { get; private set; }

        public ConcurrentBag<SalesCall> Calls { get; } = [];

        public TimeSpan Delay { get; set; }

        public static async Task<SalesGrpcHost> StartAsync(string tag)
        {
            var sales = new SalesGrpcHost { GrpcPort = FreePort() };
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development", ApplicationName = "Sales.Api" });
            builder.Host.UseDefaultServiceProvider(o => o.ValidateOnBuild = false);
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddJsonFile(InboundLiveTests.InboundRun.Settings("Sales.Api"), optional: false);
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Observability:Elasticsearch:Enabled"] = "false",
                ["Kafka:ConsumerGroupId"] = $"it-sales-{tag}",
                ["Kafka:ClientId"] = $"it-sales-{tag}",
                ["urls"] = $"http://localhost:{FreePort()}",
                ["Grpc:Port"] = sales.GrpcPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Authentication:ServiceAudience"] = "sales",
            });
            builder.Services.AddSalesApplication();
            builder.Services.AddSalesInfrastructure(builder.Configuration);
            foreach (var hosted in builder.Services.Where(d => d.ServiceType == typeof(IHostedService)).ToList())
            {
                builder.Services.Remove(hosted);
            }

            builder.Services.TryAddScoped<ICurrentUser, Nobody>();
            builder.AddPlatformGrpcServer();
            builder.Services.TryAddSingleton(TimeProvider.System);
            builder.Services.AddSingleton(sales);
            builder.Services.Configure<GrpcServiceOptions>(o => o.Interceptors.Add<Recorder>());
            builder.Services.PostConfigure<AuthenticationOptions>(options =>
            {
                foreach (var scheme in options.Schemes.Where(s => s.Name == ServiceCallerDefaults.AuthenticationScheme))
                {
                    scheme.HandlerType = typeof(IntegrationApiFactory.TestServiceHandler);
                }
            });

            sales._host = builder.Build();
            sales._host.MapPlatformGrpcService<SalesInternalGrpcService>().RequireServiceCaller(SalesInternalGrpcService.Scope);
            await sales._host.StartAsync();
            return sales;
        }

        public async Task<Guid> AddCustomerAsync(string taxNumber, string suffix, bool revoke)
        {
            await using var scope = _host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SalesDbContext>();
            var customer = Customer.Create($"ZZI6 {suffix}", $"i6-{suffix}@query.invalid", "+999 6000", null, DateTime.UtcNow).Value;
            customer.SetTaxNumber(taxNumber, verified: true, "Mock Trading Company", DateTime.UtcNow);
            if (revoke)
            {
                customer.RevokeTaxNumber();
            }

            db.Customers.Add(customer);
            await db.SaveChangesAsync();
            return customer.Id.Value;
        }

        public async Task RemoveCustomersAsync(IEnumerable<Guid> ids)
        {
            var host = _stopped ? null : _host;
            if (host is null)
            {
                return;
            }

            await using var scope = host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SalesDbContext>();
            var keys = ids.Select(i => new CustomerId(i)).ToList();
            db.Customers.RemoveRange(await db.Customers.Where(c => keys.Contains(c.Id)).ToListAsync());
            await db.SaveChangesAsync();
        }

        /// <summary>Sales goes down: its port closes.</summary>
        public async Task StopAsync()
        {
            if (!_stopped)
            {
                _stopped = true;
                await _host.StopAsync();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
            await _host.DisposeAsync();
        }

        private static int FreePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        private sealed class Recorder(SalesGrpcHost sales) : Interceptor
        {
            public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
                TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
            {
                var call = new SalesCall(
                    context.GetHttpContext().User.FindFirst(ServiceCallerDefaults.ClientIdClaim)?.Value ?? string.Empty,
                    context.Method,
                    DateTime.UtcNow,
                    context.Deadline == DateTime.MaxValue ? null : context.Deadline);
                sales.Calls.Add(call);
                try
                {
                    if (sales.Delay > TimeSpan.Zero)
                    {
                        await Task.Delay(sales.Delay, context.CancellationToken);
                    }

                    return await continuation(request, context);
                }
                catch (OperationCanceledException)
                {
                    call.Cancelled = true;
                    throw;
                }
                finally
                {
                    call.EndedAt = DateTime.UtcNow;
                }
            }
        }

        private sealed class Nobody : ICurrentUser
        {
            public bool IsAuthenticated => false;

            public Guid? UserId => null;

            public string? Name => null;

            public string? Email => null;

            public string? UserName => null;

            public string? SessionId => null;
        }
    }
}
