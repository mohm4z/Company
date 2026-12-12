using Integration.Connectors.Abstractions;
using Integration.Connectors.Abstractions.Registration;
using Integration.Contracts.Operations;
using Integration.Contracts.V1;

namespace Integration.Connectors.MockPartner;

/// <summary>
/// The connector of the development mock partner (backend/Tools/MockPartner, docs/plans/INTEGRATION-PLAN.md §16). Phase I2
/// registers its connection tester, I3 the sync handler of <c>party-verification.verify</c>, I4 the async handler of
/// <c>crm.upsert-customer</c>, I5 the inbound event <c>party-verification.revoked</c>, I6 the inbound query <c>customer-status</c>.
/// </summary>
public sealed class MockPartnerConnector : IConnector
{
    public const string Id = "mockpartner";
    public const string ApiKeySecret = "ApiKey";
    public const string RevokedEvent = "party-verification.revoked";
    public const string CustomerStatusQuery = "customer-status";

    public ConnectorDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        NameEn = "Mock partner",
        NameAr = "الشريك التجريبي",
        Vendor = "Company (development only)",
        Version = "1.0.0",
        Operations = [IntegrationOperations.PartyVerificationVerify, IntegrationOperations.CrmUpsertCustomer],
        SettingsType = typeof(MockPartnerSettings),
        SecretNames = [ApiKeySecret],
        InboundEvents = [RevokedEvent],
        InboundQueries = [CustomerStatusQuery],
        SensitiveFields = ["X-Api-Key", "taxNumber"],
        // The mock partner runs on the developer's machine (localhost) or as the compose service "mockpartner".
        AllowedHosts = ["localhost", "mockpartner"],
    };

    public void ConfigureServices(ConnectorServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddConnectionTester<MockPartnerConnectionTester>();
        services.AddSyncHandler<VerifyRequest, VerifyPartyResult, MockPartnerVerifyHandler>(IntegrationOperations.PartyVerificationVerify);
        services.AddAsyncHandler<UpsertCustomerRequest, UpsertCustomerResult, MockPartnerUpsertCustomerHandler>(IntegrationOperations.CrmUpsertCustomer);
        services.AddInboundEventHandler<MockPartnerRevokedHandler>(RevokedEvent);
        services.AddInboundQueryHandler<MockPartnerCustomerStatusHandler>(CustomerStatusQuery);
    }
}
