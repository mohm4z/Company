using Google.Protobuf;
using Integration.Contracts.Operations;
using Integration.Contracts.V1;

namespace Platform.Integration.Client;

internal sealed class IntegrationClient(IPartyVerificationClient partyVerification, AsyncEnqueuer enqueuer) : IIntegrationClient
{
    public IPartyVerificationClient PartyVerification { get; } = partyVerification;

    public Task<Guid> EnqueueAsync<TRequest>(string operationId, TRequest request, EnqueueOptions? options = null, CancellationToken cancellationToken = default)
        where TRequest : class, IMessage<TRequest> =>
        Task.FromResult(enqueuer.Enqueue(operationId, request, options ?? new EnqueueOptions()));
}

internal sealed class PartyVerificationFacade(PartyVerification.PartyVerificationClient client, SyncInvocation invocation) : IPartyVerificationClient
{
    private static readonly OperationInfo Operation = IntegrationOperations.Get(IntegrationOperations.PartyVerificationVerify);

    public Task<IntegrationResult<VerifyPartyResult>> VerifyAsync(VerifyRequest request, CancellationToken cancellationToken) =>
        VerifyAsync(request, new InvokeOptions(), cancellationToken);

    public Task<IntegrationResult<VerifyPartyResult>> VerifyAsync(VerifyRequest request, InvokeOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return invocation.InvokeAsync(
            Operation, request, options,
            (r, call) => client.VerifyAsync(r, call),
            response => (response.Info, response.Result),
            cancellationToken);
    }
}
