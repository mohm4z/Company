using Integration.Domain.Connections;

namespace Integration.Application.Features.Connections.Commands.SetConnectionPolicy;

public sealed record SetConnectionPolicyCommand(string Id, string OperationId, PolicyValues Values, long? Version);
