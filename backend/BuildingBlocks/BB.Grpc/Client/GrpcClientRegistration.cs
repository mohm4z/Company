using Google.Protobuf.Reflection;

namespace BB.Grpc.Client;

/// <summary>What <c>AddPlatformGrpcClient</c> recorded for one target: the token it needs and its idempotent methods.</summary>
internal sealed class GrpcClientRegistration(string target, string audience, string scope)
{
    public string Target { get; } = target;

    public string Audience { get; } = audience;

    public string Scope { get; } = scope;

    /// <summary>Methods marked <c>option idempotency_level = NO_SIDE_EFFECTS</c> or <c>IDEMPOTENT</c> in their proto.</summary>
    public HashSet<(string Service, string Method)> IdempotentMethods { get; } = [];

    /// <summary>
    /// Reads the idempotency level of every method of <paramref name="clientType"/>'s service from the generated
    /// descriptor (the static <c>Descriptor</c> of the class that holds the generated client).
    /// </summary>
    public void AddIdempotentMethodsOf(Type clientType)
    {
        if (clientType.DeclaringType?.GetProperty("Descriptor")?.GetValue(null) is not ServiceDescriptor service)
        {
            return;
        }

        foreach (var method in service.Methods)
        {
            if (method.GetOptions()?.IdempotencyLevel is MethodOptions.Types.IdempotencyLevel.NoSideEffects
                or MethodOptions.Types.IdempotencyLevel.Idempotent)
            {
                IdempotentMethods.Add((service.FullName, method.Name));
            }
        }
    }
}

/// <summary>Every registered target, by name.</summary>
internal sealed class GrpcClientRegistry
{
    public Dictionary<string, GrpcClientRegistration> Targets { get; } = new(StringComparer.Ordinal);
}
