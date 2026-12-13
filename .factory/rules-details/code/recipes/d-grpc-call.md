# Recipe D. A synchronous gRPC call between services

1. Write down why the caller cannot continue without the answer and why a copy is not enough.
2. Server: `.proto` in `<Svc>.Contracts/Protos/<svc>/internal/v1/`, read methods `NO_SIDE_EFFECTS`; add the module to
   `backend/buf.yaml`; `AddPlatformGrpcServer()`, service class in `Api/GrpcServices/`,
   `MapPlatformGrpcService<T>().RequireServiceCaller("<svc>.internal")`; Helm `grpc.enabled: true`; `EXPOSE 8080 8081` in the Dockerfile ([deploy-config.md «Images»](../deploy-config.md#1-images)).
3. Identity: the scope and the caller's machine client (`Identity:ServiceScopes`, `Identity:MachineClients`).
4. Caller: `AddPlatformGrpcClient<T>("<svc>", audience: "<svc>", scope: "<svc>.internal")`, address and timeout in
   configuration, an anti-corruption adapter that turns an `RpcException` into a `Result` with `BB.Grpc`'s
   `exception.ToResult()` / `ToError()`: the server's own codes come back, an outage is `INT-PLT-0001` with the logged
   error id ([messaging-integration.md «gRPC between our services»](../messaging-integration.md)). The server answers a failed `Result` with
   `throw result.ToRpcException()`.
5. Tests on both sides; the multipod spread check before production (`backend/README.md`).
