# Company backend - scaffold review

## Solution Explorer (Company.sln)

```
Company.sln
├── 📁 BFF/
│   └── Web.Bff
├── 📁 BuildingBlocks/
│   ├── BB.Application
│   ├── BB.Caching
│   ├── BB.Domain
│   ├── BB.Infrastructure
│   ├── BB.Messaging
│   ├── BB.Observability
│   ├── BB.Redis
│   ├── BB.Security
│   └── BB.Web
├── 📁 Platform/
│   ├── 📁 Audit/
│   │   ├── 📁 deploy/
│   │   │   ├── 📁 helm/
│   │   │   │   └── .gitkeep
│   │   │   └── Dockerfile
│   │   ├── 📁 docs/
│   │   │   └── .gitkeep
│   │   ├── 📁 src/
│   │   │   ├── Audit.Api
│   │   │   ├── Audit.Application
│   │   │   ├── Audit.Contracts
│   │   │   ├── Audit.Domain
│   │   │   ├── Audit.Infrastructure
│   │   │   └── Platform.Audit.Client
│   │   └── 📁 tests/
│   │       ├── Audit.Application.Tests
│   │       ├── Audit.IntegrationTests
│   │       └── Platform.Audit.Client.Tests
│   ├── 📁 Authorization/
│   │   ├── 📁 deploy/
│   │   │   ├── 📁 helm/
│   │   │   │   └── .gitkeep
│   │   │   └── Dockerfile
│   │   ├── 📁 docs/
│   │   │   ├── UBIQUITOUS-LANGUAGE.md
│   │   │   └── CONTEXT-MAP.md
│   │   ├── 📁 src/
│   │   │   ├── AuthZ.Api
│   │   │   ├── AuthZ.Application
│   │   │   ├── AuthZ.Contracts
│   │   │   ├── AuthZ.Domain
│   │   │   ├── AuthZ.Infrastructure
│   │   │   └── Platform.Authorization.Client
│   │   └── 📁 tests/
│   │       ├── AuthZ.Application.Tests
│   │       ├── AuthZ.Domain.Tests
│   │       ├── AuthZ.IntegrationTests
│   │       └── Platform.Authorization.Client.Tests
│   ├── 📁 Files/
│   │   └── README.md
│   ├── 📁 Integration/
│   │   ├── 📁 deploy/
│   │   │   ├── 📁 helm/
│   │   │   │   ├── values.gateway.yaml
│   │   │   │   ├── values.worker.yaml
│   │   │   │   └── values.yaml
│   │   │   ├── Dockerfile
│   │   │   ├── Dockerfile.gateway
│   │   │   └── Dockerfile.worker
│   │   ├── 📁 src/
│   │   │   ├── Integration.Api
│   │   │   ├── Integration.Application
│   │   │   ├── Integration.Connectors.Abstractions
│   │   │   ├── Integration.Connectors.MockPartner
│   │   │   ├── Integration.Contracts
│   │   │   ├── Integration.Domain
│   │   │   ├── Integration.Gateway
│   │   │   ├── Integration.Infrastructure
│   │   │   ├── Integration.Worker
│   │   │   └── Platform.Integration.Client
│   │   └── 📁 tests/
│   │       ├── Integration.Application.Tests
│   │       ├── Integration.Connectors.MockPartner.Tests
│   │       ├── Integration.Domain.Tests
│   │       └── Integration.IntegrationTests
│   ├── 📁 MasterData/
│   │   └── README.md
│   ├── 📁 Notification/
│   │   ├── 📁 deploy/
│   │   │   ├── 📁 helm/
│   │   │   │   └── .gitkeep
│   │   │   └── Dockerfile
│   │   ├── 📁 docs/
│   │   │   └── .gitkeep
│   │   ├── 📁 src/
│   │   │   ├── Notification.Api
│   │   │   ├── Notification.Contracts
│   │   │   └── Platform.Notification.Client
│   │   ├── 📁 tests/
│   │   │   ├── Notification.IntegrationTests
│   │   │   └── Platform.Notification.Client.Tests
│   │   └── README.md
│   ├── 📁 Scheduler/
│   │   └── README.md
│   └── 📁 Workflow/
│       ├── 📁 deploy/
│       │   ├── 📁 helm/
│       │   │   └── values.yaml
│       │   └── Dockerfile
│       ├── 📁 src/
│       │   ├── Platform.Workflow.Client
│       │   ├── Workflow.Api
│       │   ├── Workflow.Application
│       │   ├── Workflow.Contracts
│       │   ├── Workflow.Domain
│       │   └── Workflow.Infrastructure
│       ├── 📁 tests/
│       │   ├── Platform.Workflow.Client.Tests
│       │   ├── Workflow.Application.Tests
│       │   ├── Workflow.ArchitectureTests
│       │   ├── Workflow.Conformance
│       │   ├── Workflow.Domain.Tests
│       │   └── Workflow.IntegrationTests
│       └── README.md
├── 📁 Services/
│   ├── 📁 Inventory/
│   │   ├── 📁 deploy/
│   │   │   ├── 📁 helm/
│   │   │   │   └── .gitkeep
│   │   │   └── Dockerfile
│   │   ├── 📁 docs/
│   │   │   ├── UBIQUITOUS-LANGUAGE.md
│   │   │   └── CONTEXT-MAP.md
│   │   ├── 📁 src/
│   │   │   ├── Inventory.Api
│   │   │   ├── Inventory.Application
│   │   │   ├── Inventory.Contracts
│   │   │   ├── Inventory.Domain
│   │   │   └── Inventory.Infrastructure
│   │   └── 📁 tests/
│   │       ├── Inventory.Application.Tests
│   │       ├── Inventory.ArchitectureTests
│   │       ├── Inventory.Domain.Tests
│   │       └── Inventory.IntegrationTests
│   ├── 📁 Payments/
│   │   ├── 📁 deploy/
│   │   │   ├── 📁 helm/
│   │   │   │   └── .gitkeep
│   │   │   └── Dockerfile
│   │   ├── 📁 docs/
│   │   │   ├── UBIQUITOUS-LANGUAGE.md
│   │   │   └── CONTEXT-MAP.md
│   │   ├── 📁 src/
│   │   │   ├── Payments.Api
│   │   │   ├── Payments.Application
│   │   │   ├── Payments.Contracts
│   │   │   ├── Payments.Domain
│   │   │   └── Payments.Infrastructure
│   │   └── 📁 tests/
│   │       ├── Payments.Application.Tests
│   │       ├── Payments.ArchitectureTests
│   │       ├── Payments.Domain.Tests
│   │       └── Payments.IntegrationTests
│   └── 📁 Sales/
│       ├── 📁 deploy/
│       │   ├── 📁 helm/
│       │   │   └── .gitkeep
│       │   └── Dockerfile
│       ├── 📁 docs/
│       │   ├── UBIQUITOUS-LANGUAGE.md
│       │   └── CONTEXT-MAP.md
│       ├── 📁 src/
│       │   ├── Sales.Api
│       │   ├── Sales.Application
│       │   ├── Sales.Contracts
│       │   ├── Sales.Domain
│       │   └── Sales.Infrastructure
│       └── 📁 tests/
│           ├── Sales.Application.Tests
│           ├── Sales.ArchitectureTests
│           ├── Sales.Domain.Tests
│           └── Sales.IntegrationTests
├── 📁 Solution Items/
│   ├── Directory.Build.props
│   ├── Directory.Packages.props
│   ├── .editorconfig
│   ├── README.md
│   └── global.json
├── 📁 Tests/
│   └── Solution.ArchitectureTests
└── 📁 Tools/
    └── MockPartner
```

## Directory tree (bin/ and obj/ excluded)

```
backend/
├── BFF/
│   ├── deploy/
│   │   └── Dockerfile
│   └── Web.Bff/
│       ├── Auth/
│       │   ├── AuthContracts.cs
│       │   ├── AuthCookies.cs
│       │   ├── AuthEndpoints.cs
│       │   ├── BffAuthOptions.cs
│       │   ├── BffAuthServiceCollectionExtensions.cs
│       │   ├── IdentityTokenClient.cs
│       │   └── RefreshCoordinator.cs
│       ├── Caching/
│       │   └── .gitkeep
│       ├── Ingress/
│       │   └── IngressForwardedHeaders.cs
│       ├── Properties/
│       │   └── launchSettings.json
│       ├── RateLimiting/
│       │   └── AuthRateLimiting.cs
│       ├── Routes/
│       │   └── .gitkeep
│       ├── appsettings.Development.json
│       ├── appsettings.json
│       ├── Program.cs
│       └── Web.Bff.csproj
├── BuildingBlocks/
│   ├── BB.Application/
│   │   ├── Caching/
│   │   │   └── ICacheInvalidator.cs
│   │   ├── Realtime/
│   │   │   ├── IRealtimeNotifier.cs
│   │   │   └── RealtimeKind.cs
│   │   ├── Security/
│   │   │   └── ICurrentUser.cs
│   │   └── BB.Application.csproj
│   ├── BB.Caching/
│   │   ├── BB.Caching.csproj
│   │   ├── CacheKey.cs
│   │   ├── CachingOptions.cs
│   │   ├── DependencyInjection.cs
│   │   ├── HybridCacheInvalidator.cs
│   │   └── PlatformCacheStarter.cs
│   ├── BB.Domain/
│   │   ├── AggregateRoot.cs
│   │   ├── BB.Domain.csproj
│   │   ├── Entity.cs
│   │   ├── Enumeration.cs
│   │   ├── Error.cs
│   │   ├── IBusinessRule.cs
│   │   ├── IDomainEvent.cs
│   │   ├── IRepository.cs
│   │   ├── Result.cs
│   │   ├── Specification.cs
│   │   ├── StronglyTypedId.cs
│   │   └── ValueObject.cs
│   ├── BB.Infrastructure/
│   │   └── BB.Infrastructure.csproj
│   ├── BB.Messaging/
│   │   └── BB.Messaging.csproj
│   ├── BB.Observability/
│   │   └── BB.Observability.csproj
│   ├── BB.Redis/
│   │   └── BB.Redis.csproj
│   ├── BB.Security/
│   │   ├── BB.Security.csproj
│   │   ├── HttpCurrentUser.cs
│   │   ├── PlatformAuthenticationExtensions.cs
│   │   ├── PlatformAuthenticationOptions.cs
│   │   ├── TokenClaimTypes.cs
│   │   └── TrustedProxies.cs
│   └── BB.Web/
│       └── BB.Web.csproj
├── Platform/
│   ├── Audit/
│   │   ├── deploy/
│   │   │   ├── helm/
│   │   │   │   └── .gitkeep
│   │   │   └── Dockerfile
│   │   ├── docs/
│   │   │   └── .gitkeep
│   │   ├── src/
│   │   │   ├── Audit.Api/
│   │   │   │   ├── Endpoints/
│   │   │   │   │   └── .gitkeep
│   │   │   │   ├── Properties/
│   │   │   │   │   └── launchSettings.json
│   │   │   │   ├── appsettings.Development.json
│   │   │   │   ├── appsettings.json
│   │   │   │   ├── Audit.Api.csproj
│   │   │   │   └── Program.cs
│   │   │   ├── Audit.Application/
│   │   │   │   ├── Features/
│   │   │   │   │   └── AuditRecords/
│   │   │   │   │       └── Queries/
│   │   │   │   │           ├── GetEntityHistory/
│   │   │   │   │           │   ├── GetEntityHistoryQuery.cs
│   │   │   │   │           │   └── GetEntityHistoryQueryHandler.cs
│   │   │   │   │           └── SearchAuditTrail/
│   │   │   │   │               ├── AuditRecordDto.cs
│   │   │   │   │               ├── SearchAuditTrailQuery.cs
│   │   │   │   │               └── SearchAuditTrailQueryHandler.cs
│   │   │   │   ├── IntegrationEventHandlers/
│   │   │   │   │   └── AuditEntryReceivedHandler.cs
│   │   │   │   └── Audit.Application.csproj
│   │   │   ├── Audit.Contracts/
│   │   │   │   ├── Events/
│   │   │   │   │   └── AuditEntryRecorded.cs
│   │   │   │   ├── Audit.Contracts.csproj
│   │   │   │   └── Topics.cs
│   │   │   ├── Audit.Domain/
│   │   │   │   ├── AuditRecords/
│   │   │   │   │   ├── Enums/
│   │   │   │   │   │   └── AuditOperation.cs
│   │   │   │   │   ├── ValueObjects/
│   │   │   │   │   │   ├── Actor.cs
│   │   │   │   │   │   ├── EntityReference.cs
│   │   │   │   │   │   └── PropertyChange.cs
│   │   │   │   │   ├── AuditRecord.cs
│   │   │   │   │   ├── AuditRecordId.cs
│   │   │   │   │   └── IAuditRecordRepository.cs
│   │   │   │   ├── RetentionPolicies/
│   │   │   │   │   └── RetentionPolicy.cs
│   │   │   │   └── Audit.Domain.csproj
│   │   │   ├── Audit.Infrastructure/
│   │   │   │   ├── BackgroundJobs/
│   │   │   │   │   └── PartitionMaintenanceJob.cs
│   │   │   │   ├── Caching/
│   │   │   │   │   └── CachedAuditRecordReadStore.cs
│   │   │   │   ├── Inbox/
│   │   │   │   │   └── .gitkeep
│   │   │   │   ├── Messaging/
│   │   │   │   │   └── Consumers/
│   │   │   │   │       └── .gitkeep
│   │   │   │   ├── Persistence/
│   │   │   │   │   └── .gitkeep
│   │   │   │   └── Audit.Infrastructure.csproj
│   │   │   └── Platform.Audit.Client/
│   │   │       ├── Capture/
│   │   │       │   ├── AuditSaveChangesInterceptor.cs
│   │   │       │   └── ChangeExtractor.cs
│   │   │       ├── Configuration/
│   │   │       │   ├── AuditableAttribute.cs
│   │   │       │   └── NotAuditedAttribute.cs
│   │   │       ├── Outbox/
│   │   │       │   └── AuditOutboxWriter.cs
│   │   │       ├── DependencyInjection.cs
│   │   │       └── Platform.Audit.Client.csproj
│   │   └── tests/
│   │       ├── Audit.Application.Tests/
│   │       │   ├── Audit.Application.Tests.csproj
│   │       │   └── UnitTest1.cs
│   │       ├── Audit.IntegrationTests/
│   │       │   ├── Audit.IntegrationTests.csproj
│   │       │   └── UnitTest1.cs
│   │       └── Platform.Audit.Client.Tests/
│   │           ├── Platform.Audit.Client.Tests.csproj
│   │           └── UnitTest1.cs
│   ├── Authorization/
│   │   ├── deploy/
│   │   │   ├── helm/
│   │   │   │   └── .gitkeep
│   │   │   └── Dockerfile
│   │   ├── docs/
│   │   │   ├── CONTEXT-MAP.md
│   │   │   └── UBIQUITOUS-LANGUAGE.md
│   │   ├── src/
│   │   │   ├── AuthZ.Api/
│   │   │   │   ├── Endpoints/
│   │   │   │   │   ├── Catalog/
│   │   │   │   │   │   └── .gitkeep
│   │   │   │   │   ├── Roles/
│   │   │   │   │   │   └── .gitkeep
│   │   │   │   │   └── UserAccess/
│   │   │   │   │       └── .gitkeep
│   │   │   │   ├── Properties/
│   │   │   │   │   └── launchSettings.json
│   │   │   │   ├── appsettings.Development.json
│   │   │   │   ├── appsettings.json
│   │   │   │   ├── AuthZ.Api.csproj
│   │   │   │   └── Program.cs
│   │   │   ├── AuthZ.Application/
│   │   │   │   ├── DomainEventHandlers/
│   │   │   │   │   └── PublishEffectivePermissionsSnapshot.cs
│   │   │   │   ├── Features/
│   │   │   │   │   ├── PermissionCatalog/
│   │   │   │   │   │   └── Queries/
│   │   │   │   │   │       └── .gitkeep
│   │   │   │   │   ├── Roles/
│   │   │   │   │   │   ├── Commands/
│   │   │   │   │   │   │   └── .gitkeep
│   │   │   │   │   │   └── Queries/
│   │   │   │   │   │       └── .gitkeep
│   │   │   │   │   └── UserAccess/
│   │   │   │   │       ├── Commands/
│   │   │   │   │       │   └── .gitkeep
│   │   │   │   │       └── Queries/
│   │   │   │   │           └── .gitkeep
│   │   │   │   ├── IntegrationEventHandlers/
│   │   │   │   │   └── PermissionsManifestReceivedHandler.cs
│   │   │   │   └── AuthZ.Application.csproj
│   │   │   ├── AuthZ.Contracts/
│   │   │   │   ├── Events/
│   │   │   │   │   ├── EffectivePermissionsSnapshot.cs
│   │   │   │   │   └── PermissionsManifest.cs
│   │   │   │   ├── AuthZ.Contracts.csproj
│   │   │   │   └── Topics.cs
│   │   │   ├── AuthZ.Domain/
│   │   │   │   ├── PermissionCatalog/
│   │   │   │   │   ├── Events/
│   │   │   │   │   │   └── .gitkeep
│   │   │   │   │   ├── ValueObjects/
│   │   │   │   │   │   └── PermissionCode.cs
│   │   │   │   │   ├── IPermissionCatalogRepository.cs
│   │   │   │   │   └── PermissionCatalog.cs
│   │   │   │   ├── Roles/
│   │   │   │   │   ├── Events/
│   │   │   │   │   │   ├── PermissionGrantedToRole.cs
│   │   │   │   │   │   └── RoleCreated.cs
│   │   │   │   │   ├── Rules/
│   │   │   │   │   │   └── RoleNameMustBeUnique.cs
│   │   │   │   │   ├── ValueObjects/
│   │   │   │   │   │   └── RoleName.cs
│   │   │   │   │   ├── IRoleRepository.cs
│   │   │   │   │   ├── Role.cs
│   │   │   │   │   ├── RoleErrors.cs
│   │   │   │   │   └── RoleId.cs
│   │   │   │   ├── Services/
│   │   │   │   │   └── EffectivePermissionsCalculator.cs
│   │   │   │   ├── UserAccess/
│   │   │   │   │   ├── Events/
│   │   │   │   │   │   ├── RoleAssignedToUser.cs
│   │   │   │   │   │   └── UserPermissionsChanged.cs
│   │   │   │   │   ├── IUserAccessRepository.cs
│   │   │   │   │   ├── UserAccess.cs
│   │   │   │   │   ├── UserAccessErrors.cs
│   │   │   │   │   └── UserId.cs
│   │   │   │   └── AuthZ.Domain.csproj
│   │   │   ├── AuthZ.Infrastructure/
│   │   │   │   ├── Inbox/
│   │   │   │   │   └── .gitkeep
│   │   │   │   ├── Messaging/
│   │   │   │   │   ├── Consumers/
│   │   │   │   │   │   └── .gitkeep
│   │   │   │   │   └── Publishers/
│   │   │   │   │       └── .gitkeep
│   │   │   │   ├── Outbox/
│   │   │   │   │   └── .gitkeep
│   │   │   │   ├── Persistence/
│   │   │   │   │   └── .gitkeep
│   │   │   │   └── AuthZ.Infrastructure.csproj
│   │   │   └── Platform.Authorization.Client/
│   │   │       ├── Cache/
│   │   │       │   ├── PermissionCache.cs
│   │   │       │   └── SnapshotConsumer.cs
│   │   │       ├── Endpoints/
│   │   │       │   └── MePermissionsEndpoint.cs
│   │   │       ├── Enforcement/
│   │   │       │   ├── HasPermissionAttribute.cs
│   │   │       │   ├── IPermissionChecker.cs
│   │   │       │   └── PermissionAuthorizationHandler.cs
│   │   │       ├── Manifest/
│   │   │       │   ├── ManifestPublisher.cs
│   │   │       │   └── PermissionsRegistry.cs
│   │   │       ├── DependencyInjection.cs
│   │   │       └── Platform.Authorization.Client.csproj
│   │   └── tests/
│   │       ├── AuthZ.Application.Tests/
│   │       │   ├── AuthZ.Application.Tests.csproj
│   │       │   └── UnitTest1.cs
│   │       ├── AuthZ.Domain.Tests/
│   │       │   ├── AuthZ.Domain.Tests.csproj
│   │       │   └── UnitTest1.cs
│   │       ├── AuthZ.IntegrationTests/
│   │       │   ├── AuthZ.IntegrationTests.csproj
│   │       │   └── UnitTest1.cs
│   │       └── Platform.Authorization.Client.Tests/
│   │           ├── Platform.Authorization.Client.Tests.csproj
│   │           └── UnitTest1.cs
│   ├── Files/
│   │   └── README.md
│   ├── MasterData/
│   │   └── README.md
│   ├── Notification/
│   │   ├── deploy/
│   │   │   ├── helm/
│   │   │   │   └── .gitkeep
│   │   │   └── Dockerfile
│   │   ├── docs/
│   │   │   └── .gitkeep
│   │   ├── src/
│   │   │   ├── Notification.Api/
│   │   │   │   ├── Backplane/
│   │   │   │   │   ├── BackplaneResync.cs
│   │   │   │   │   └── SignalRBackplaneOptionsSetup.cs
│   │   │   │   ├── Hubs/
│   │   │   │   │   ├── HubAccessTokenFromQuery.cs
│   │   │   │   │   ├── LocalConnectionRegistry.cs
│   │   │   │   │   ├── NotificationHub.cs
│   │   │   │   │   ├── SubjectUserIdProvider.cs
│   │   │   │   │   └── TopicSubscriptionPolicy.cs
│   │   │   │   ├── Messaging/
│   │   │   │   │   ├── Consumers/
│   │   │   │   │   │   ├── RealtimeChangesConsumer.cs
│   │   │   │   │   │   └── RealtimeTopicManifestsConsumer.cs
│   │   │   │   │   └── RealtimeDispatcher.cs
│   │   │   │   ├── Properties/
│   │   │   │   │   └── launchSettings.json
│   │   │   │   ├── Topics/
│   │   │   │   │   ├── RealtimeTopicCatalog.cs
│   │   │   │   │   └── RealtimeTopicCatalogHealthCheck.cs
│   │   │   │   ├── appsettings.Development.json
│   │   │   │   ├── appsettings.json
│   │   │   │   ├── Notification.Api.csproj
│   │   │   │   ├── NotificationOptions.cs
│   │   │   │   ├── NotificationServiceExtensions.cs
│   │   │   │   └── Program.cs
│   │   │   ├── Notification.Contracts/
│   │   │   │   ├── Events/
│   │   │   │   │   ├── RealtimeChange.cs
│   │   │   │   │   └── RealtimeTopicManifest.cs
│   │   │   │   ├── Hub/
│   │   │   │   │   └── NotificationHubContract.cs
│   │   │   │   ├── Notification.Contracts.csproj
│   │   │   │   ├── RealtimeTopicName.cs
│   │   │   │   └── RealtimeTopics.cs
│   │   │   └── Platform.Notification.Client/
│   │   │       ├── Manifest/
│   │   │       │   └── RealtimeTopicManifestPublisher.cs
│   │   │       ├── Outbox/
│   │   │       │   └── RealtimeOutboxNotifier.cs
│   │   │       ├── Topics/
│   │   │       │   └── RealtimeTopicsRegistry.cs
│   │   │       ├── DependencyInjection.cs
│   │   │       └── Platform.Notification.Client.csproj
│   │   ├── tests/
│   │   │   ├── Notification.IntegrationTests/
│   │   │   │   ├── Support/
│   │   │   │   │   ├── HubClient.cs
│   │   │   │   │   ├── NotificationHost.cs
│   │   │   │   │   ├── RedisContainerFixture.cs
│   │   │   │   │   └── TestTokens.cs
│   │   │   │   ├── BackplaneRestoredTests.cs
│   │   │   │   ├── DispatcherTests.cs
│   │   │   │   ├── HubTests.cs
│   │   │   │   ├── Notification.IntegrationTests.csproj
│   │   │   │   ├── ReadinessTests.cs
│   │   │   │   ├── TopicCatalogAndPolicyTests.cs
│   │   │   │   └── TwoHostsTests.cs
│   │   │   └── Platform.Notification.Client.Tests/
│   │   │       ├── Platform.Notification.Client.Tests.csproj
│   │   │       ├── RealtimeOutboxNotifierTests.cs
│   │   │       └── RealtimeTopicsRegistryTests.cs
│   │   └── README.md
│   ├── Scheduler/
│   │   └── README.md
│   └── Workflow/
│       ├── deploy/
│       │   ├── helm/
│       │   │   └── values.yaml
│       │   └── Dockerfile
│       ├── src/
│       │   ├── Platform.Workflow.Client/
│       │   │   └── Platform.Workflow.Client.csproj
│       │   ├── Workflow.Api/
│       │   │   ├── Permissions/
│       │   │   │   ├── WorkflowPermissions.cs
│       │   │   │   └── WorkflowRealtimeTopics.cs
│       │   │   ├── Properties/
│       │   │   │   └── launchSettings.json
│       │   │   ├── appsettings.Development.json
│       │   │   ├── appsettings.json
│       │   │   ├── Program.cs
│       │   │   └── Workflow.Api.csproj
│       │   ├── Workflow.Application/
│       │   │   ├── Configuration/
│       │   │   │   ├── IsoDuration.cs
│       │   │   │   └── WorkflowOptions.cs
│       │   │   ├── Realtime/
│       │   │   │   └── WorkflowRealtime.cs
│       │   │   ├── DependencyInjection.cs
│       │   │   └── Workflow.Application.csproj
│       │   ├── Workflow.Contracts/
│       │   │   ├── Workflow.Contracts.csproj
│       │   │   └── WorkflowTopics.cs
│       │   ├── Workflow.Domain/
│       │   │   └── Workflow.Domain.csproj
│       │   └── Workflow.Infrastructure/
│       │       ├── Configuration/
│       │       │   └── WorkflowOptionsValidator.cs
│       │       ├── Persistence/
│       │       │   ├── MigrationExtensions.cs
│       │       │   ├── SchemaReadinessCheck.cs
│       │       │   └── WorkflowDbContext.cs
│       │       ├── DependencyInjection.cs
│       │       ├── Workflow.Infrastructure.csproj
│       │       └── WorkflowJobs.cs
│       ├── tests/
│       │   ├── Platform.Workflow.Client.Tests/
│       │   │   ├── ClientPackageTests.cs
│       │   │   └── Platform.Workflow.Client.Tests.csproj
│       │   ├── Workflow.Application.Tests/
│       │   │   ├── Workflow.Application.Tests.csproj
│       │   │   └── WorkflowOptionsTests.cs
│       │   ├── Workflow.ArchitectureTests/
│       │   │   ├── EngineBoundaryTests.cs
│       │   │   ├── HostWords.cs
│       │   │   ├── HostWordsTests.cs
│       │   │   ├── LayerDependencyTests.cs
│       │   │   ├── Workflow.ArchitectureTests.csproj
│       │   │   └── WorkflowProjects.cs
│       │   ├── Workflow.Conformance/
│       │   │   ├── ConformanceFactAttribute.cs
│       │   │   ├── ConformanceTarget.cs
│       │   │   ├── ConformanceTargetTests.cs
│       │   │   ├── HealthSuite.cs
│       │   │   └── Workflow.Conformance.csproj
│       │   ├── Workflow.Domain.Tests/
│       │   │   ├── PlaceholderForStage2Tests.cs
│       │   │   └── Workflow.Domain.Tests.csproj
│       │   └── Workflow.IntegrationTests/
│       │       ├── HostManifestTests.cs
│       │       ├── InfrastructureRegistrationTests.cs
│       │       ├── PlatformTablesTests.cs
│       │       ├── SchemaReadinessTests.cs
│       │       ├── ShippedSettingsTests.cs
│       │       ├── SqliteWorkflowDatabase.cs
│       │       └── Workflow.IntegrationTests.csproj
│       └── README.md
├── Services/
│   ├── Inventory/
│   │   ├── deploy/
│   │   │   ├── helm/
│   │   │   │   └── .gitkeep
│   │   │   └── Dockerfile
│   │   ├── docs/
│   │   │   ├── CONTEXT-MAP.md
│   │   │   └── UBIQUITOUS-LANGUAGE.md
│   │   ├── src/
│   │   │   ├── Inventory.Api/
│   │   │   │   ├── Properties/
│   │   │   │   │   └── launchSettings.json
│   │   │   │   ├── appsettings.Development.json
│   │   │   │   ├── appsettings.json
│   │   │   │   ├── Inventory.Api.csproj
│   │   │   │   └── Program.cs
│   │   │   ├── Inventory.Application/
│   │   │   │   └── Inventory.Application.csproj
│   │   │   ├── Inventory.Contracts/
│   │   │   │   └── Inventory.Contracts.csproj
│   │   │   ├── Inventory.Domain/
│   │   │   │   └── Inventory.Domain.csproj
│   │   │   └── Inventory.Infrastructure/
│   │   │       ├── Caching/
│   │   │       │   └── CachedWarehouseReadStore.cs
│   │   │       └── Inventory.Infrastructure.csproj
│   │   └── tests/
│   │       ├── Inventory.Application.Tests/
│   │       │   ├── Inventory.Application.Tests.csproj
│   │       │   └── UnitTest1.cs
│   │       ├── Inventory.ArchitectureTests/
│   │       │   ├── Inventory.ArchitectureTests.csproj
│   │       │   └── UnitTest1.cs
│   │       ├── Inventory.Domain.Tests/
│   │       │   ├── Inventory.Domain.Tests.csproj
│   │       │   └── UnitTest1.cs
│   │       └── Inventory.IntegrationTests/
│   │           ├── Inventory.IntegrationTests.csproj
│   │           └── UnitTest1.cs
│   ├── Payments/
│   │   ├── deploy/
│   │   │   ├── helm/
│   │   │   │   └── .gitkeep
│   │   │   └── Dockerfile
│   │   ├── docs/
│   │   │   ├── CONTEXT-MAP.md
│   │   │   └── UBIQUITOUS-LANGUAGE.md
│   │   ├── src/
│   │   │   ├── Payments.Api/
│   │   │   │   ├── Properties/
│   │   │   │   │   └── launchSettings.json
│   │   │   │   ├── appsettings.Development.json
│   │   │   │   ├── appsettings.json
│   │   │   │   ├── Payments.Api.csproj
│   │   │   │   └── Program.cs
│   │   │   ├── Payments.Application/
│   │   │   │   └── Payments.Application.csproj
│   │   │   ├── Payments.Contracts/
│   │   │   │   └── Payments.Contracts.csproj
│   │   │   ├── Payments.Domain/
│   │   │   │   └── Payments.Domain.csproj
│   │   │   └── Payments.Infrastructure/
│   │   │       └── Payments.Infrastructure.csproj
│   │   └── tests/
│   │       ├── Payments.Application.Tests/
│   │       │   ├── Payments.Application.Tests.csproj
│   │       │   └── UnitTest1.cs
│   │       ├── Payments.ArchitectureTests/
│   │       │   ├── Payments.ArchitectureTests.csproj
│   │       │   └── UnitTest1.cs
│   │       ├── Payments.Domain.Tests/
│   │       │   ├── Payments.Domain.Tests.csproj
│   │       │   └── UnitTest1.cs
│   │       └── Payments.IntegrationTests/
│   │           ├── Payments.IntegrationTests.csproj
│   │           └── UnitTest1.cs
│   └── Sales/
│       ├── deploy/
│       │   ├── helm/
│       │   │   └── .gitkeep
│       │   └── Dockerfile
│       ├── docs/
│       │   ├── CONTEXT-MAP.md
│       │   └── UBIQUITOUS-LANGUAGE.md
│       ├── src/
│       │   ├── Sales.Api/
│       │   │   ├── Endpoints/
│       │   │   │   ├── Customers/
│       │   │   │   │   └── .gitkeep
│       │   │   │   └── Orders/
│       │   │   │       └── .gitkeep
│       │   │   ├── Middleware/
│       │   │   │   └── .gitkeep
│       │   │   ├── Permissions/
│       │   │   │   └── SalesPermissions.cs
│       │   │   ├── Properties/
│       │   │   │   └── launchSettings.json
│       │   │   ├── Requests/
│       │   │   │   └── .gitkeep
│       │   │   ├── Responses/
│       │   │   │   └── .gitkeep
│       │   │   ├── appsettings.Development.json
│       │   │   ├── appsettings.json
│       │   │   ├── Program.cs
│       │   │   └── Sales.Api.csproj
│       │   ├── Sales.Application/
│       │   │   ├── Abstractions/
│       │   │   │   ├── IClock.cs
│       │   │   │   └── IUnitOfWork.cs
│       │   │   ├── Features/
│       │   │   │   ├── Customers/
│       │   │   │   │   ├── Commands/
│       │   │   │   │   │   └── .gitkeep
│       │   │   │   │   ├── DomainEventHandlers/
│       │   │   │   │   │   └── .gitkeep
│       │   │   │   │   └── Queries/
│       │   │   │   │       └── .gitkeep
│       │   │   │   └── Orders/
│       │   │   │       ├── Commands/
│       │   │   │       │   ├── CancelOrder/
│       │   │   │       │   │   ├── CancelOrderCommand.cs
│       │   │   │       │   │   ├── CancelOrderCommandHandler.cs
│       │   │   │       │   │   └── CancelOrderCommandValidator.cs
│       │   │   │       │   └── PlaceOrder/
│       │   │   │       │       ├── PlaceOrderCommand.cs
│       │   │   │       │       ├── PlaceOrderCommandHandler.cs
│       │   │   │       │       └── PlaceOrderCommandValidator.cs
│       │   │   │       ├── DomainEventHandlers/
│       │   │   │       │   └── .gitkeep
│       │   │   │       └── Queries/
│       │   │   │           ├── GetOrderById/
│       │   │   │           │   ├── GetOrderByIdQuery.cs
│       │   │   │           │   ├── GetOrderByIdQueryHandler.cs
│       │   │   │           │   └── OrderDto.cs
│       │   │   │           └── SearchOrders/
│       │   │   │               ├── SearchOrdersQuery.cs
│       │   │   │               └── SearchOrdersQueryHandler.cs
│       │   │   ├── IntegrationEventHandlers/
│       │   │   │   └── .gitkeep
│       │   │   ├── ProcessManagers/
│       │   │   │   └── OrderFulfillmentProcess.cs
│       │   │   └── Sales.Application.csproj
│       │   ├── Sales.Contracts/
│       │   │   ├── Dtos/
│       │   │   │   └── .gitkeep
│       │   │   ├── IntegrationEvents/
│       │   │   │   └── .gitkeep
│       │   │   ├── Sales.Contracts.csproj
│       │   │   └── Topics.cs
│       │   ├── Sales.Domain/
│       │   │   ├── Customers/
│       │   │   │   ├── Events/
│       │   │   │   │   └── .gitkeep
│       │   │   │   ├── Rules/
│       │   │   │   │   └── .gitkeep
│       │   │   │   ├── ValueObjects/
│       │   │   │   │   └── .gitkeep
│       │   │   │   ├── Customer.cs
│       │   │   │   ├── CustomerErrors.cs
│       │   │   │   ├── CustomerId.cs
│       │   │   │   └── ICustomerRepository.cs
│       │   │   ├── Orders/
│       │   │   │   ├── Enums/
│       │   │   │   │   └── OrderStatus.cs
│       │   │   │   ├── Events/
│       │   │   │   │   ├── OrderCancelled.cs
│       │   │   │   │   └── OrderPlaced.cs
│       │   │   │   ├── Factories/
│       │   │   │   │   └── OrderFactory.cs
│       │   │   │   ├── Policies/
│       │   │   │   │   └── DiscountPolicy.cs
│       │   │   │   ├── Rules/
│       │   │   │   │   ├── OrderMustHaveAtLeastOneLine.cs
│       │   │   │   │   └── ShippedOrderCannotBeCancelled.cs
│       │   │   │   ├── Specifications/
│       │   │   │   │   └── OverdueOrderSpecification.cs
│       │   │   │   ├── ValueObjects/
│       │   │   │   │   ├── Quantity.cs
│       │   │   │   │   └── ShippingAddress.cs
│       │   │   │   ├── IOrderRepository.cs
│       │   │   │   ├── Order.cs
│       │   │   │   ├── OrderErrors.cs
│       │   │   │   ├── OrderId.cs
│       │   │   │   └── OrderLine.cs
│       │   │   ├── Ports/
│       │   │   │   └── IExchangeRateProvider.cs
│       │   │   ├── Services/
│       │   │   │   └── PricingService.cs
│       │   │   ├── Shared/
│       │   │   │   └── ValueObjects/
│       │   │   │       ├── Email.cs
│       │   │   │       └── Money.cs
│       │   │   └── Sales.Domain.csproj
│       │   └── Sales.Infrastructure/
│       │       ├── AntiCorruptionLayer/
│       │       │   └── MasterData/
│       │       │       ├── ExchangeRateProvider.cs
│       │       │       └── MasterDataTranslator.cs
│       │       ├── BackgroundJobs/
│       │       │   └── .gitkeep
│       │       ├── Caching/
│       │       │   └── CachedWarehouseReadStore.cs
│       │       ├── Inbox/
│       │       │   └── .gitkeep
│       │       ├── Messaging/
│       │       │   ├── Consumers/
│       │       │   │   └── .gitkeep
│       │       │   └── Publishers/
│       │       │       └── .gitkeep
│       │       ├── Outbox/
│       │       │   └── .gitkeep
│       │       ├── Persistence/
│       │       │   ├── Configurations/
│       │       │   │   └── .gitkeep
│       │       │   ├── Migrations/
│       │       │   │   └── .gitkeep
│       │       │   ├── ReadModels/
│       │       │   │   └── .gitkeep
│       │       │   ├── Repositories/
│       │       │   │   └── .gitkeep
│       │       │   ├── SalesDbContext.cs
│       │       │   ├── SpecificationEvaluator.cs
│       │       │   └── UnitOfWork.cs
│       │       ├── Projections/
│       │       │   └── .gitkeep
│       │       ├── DependencyInjection.cs
│       │       └── Sales.Infrastructure.csproj
│       └── tests/
│           ├── Sales.Application.Tests/
│           │   ├── Sales.Application.Tests.csproj
│           │   └── UnitTest1.cs
│           ├── Sales.ArchitectureTests/
│           │   ├── Sales.ArchitectureTests.csproj
│           │   └── UnitTest1.cs
│           ├── Sales.Domain.Tests/
│           │   ├── Sales.Domain.Tests.csproj
│           │   └── UnitTest1.cs
│           └── Sales.IntegrationTests/
│               ├── Sales.IntegrationTests.csproj
│               └── UnitTest1.cs
├── Tests/
│   └── Solution.ArchitectureTests/
│       ├── Solution.ArchitectureTests.csproj
│       └── UnitTest1.cs
├── .editorconfig
├── .gitignore
├── Audit.slnf
├── Authorization.slnf
├── Company.sln
├── Directory.Build.props
├── Directory.Packages.props
├── global.json
├── Inventory.slnf
├── Notification.slnf
├── Payments.slnf
├── README.md
├── Sales.slnf
└── Workflow.slnf
```

## Projects and references

| Project | Template | References |
|---|---|---|
| BB.Domain | classlib | — |
| BB.Application | classlib | BB.Domain |
| BB.Infrastructure | classlib | BB.Domain, BB.Application |
| BB.Messaging | classlib | BB.Infrastructure |
| BB.Security | classlib | BB.Application, pkg: Microsoft.AspNetCore.Authentication.JwtBearer |
| BB.Observability | classlib | — |
| BB.Redis | classlib | pkg: StackExchange.Redis (only BB.Caching, Notification, Web.Bff and Identity may reference it) |
| BB.Caching | classlib | BB.Application, BB.Redis, pkg: ZiggyCreatures.FusionCache (+ Redis backplane, System.Text.Json serializer), Microsoft.Extensions.Caching.StackExchangeRedis |
| BB.Web | classlib | BB.Application, BB.Security (trusted proxies for the forwarded headers) |
| Sales.Domain | classlib | BB.Domain |
| Sales.Application | classlib | Sales.Domain, Sales.Contracts, BB.Application |
| Sales.Contracts | classlib | — |
| Sales.Infrastructure | classlib | Sales.Application, BB.Caching, BB.Infrastructure, BB.Messaging, Platform.Audit.Client |
| Sales.Api | web | Sales.Application, Sales.Infrastructure, BB.Web, BB.Security, BB.Observability, Platform.Authorization.Client, Platform.Notification.Client |
| Sales.Domain.Tests | xunit | Sales.Domain |
| Sales.Application.Tests | xunit | Sales.Application |
| Sales.IntegrationTests | xunit | Sales.Api |
| Sales.ArchitectureTests | xunit | Sales.Domain, Sales.Application, Sales.Infrastructure, Sales.Api |
| Inventory.Domain | classlib | BB.Domain |
| Inventory.Application | classlib | Inventory.Domain, Inventory.Contracts, BB.Application |
| Inventory.Contracts | classlib | — |
| Inventory.Infrastructure | classlib | Inventory.Application, BB.Caching, BB.Infrastructure, BB.Messaging, Platform.Audit.Client |
| Inventory.Api | web | Inventory.Application, Inventory.Infrastructure, BB.Web, BB.Security, BB.Observability, Platform.Authorization.Client, Platform.Notification.Client |
| Inventory.Domain.Tests | xunit | Inventory.Domain |
| Inventory.Application.Tests | xunit | Inventory.Application |
| Inventory.IntegrationTests | xunit | Inventory.Api |
| Inventory.ArchitectureTests | xunit | Inventory.Domain, Inventory.Application, Inventory.Infrastructure, Inventory.Api |
| Payments.Domain | classlib | BB.Domain |
| Payments.Application | classlib | Payments.Domain, Payments.Contracts, BB.Application |
| Payments.Contracts | classlib | — |
| Payments.Infrastructure | classlib | Payments.Application, BB.Infrastructure, BB.Messaging, Platform.Audit.Client |
| Payments.Api | web | Payments.Application, Payments.Infrastructure, BB.Web, BB.Security, BB.Observability, Platform.Authorization.Client |
| Payments.Domain.Tests | xunit | Payments.Domain |
| Payments.Application.Tests | xunit | Payments.Application |
| Payments.IntegrationTests | xunit | Payments.Api |
| Payments.ArchitectureTests | xunit | Payments.Domain, Payments.Application, Payments.Infrastructure, Payments.Api |
| AuthZ.Domain | classlib | BB.Domain |
| AuthZ.Application | classlib | AuthZ.Domain, AuthZ.Contracts, BB.Application |
| AuthZ.Infrastructure | classlib | AuthZ.Application, BB.Infrastructure, BB.Messaging |
| AuthZ.Api | web | AuthZ.Application, AuthZ.Infrastructure, BB.Web, BB.Security, BB.Observability |
| AuthZ.Domain.Tests | xunit | AuthZ.Domain |
| AuthZ.Application.Tests | xunit | AuthZ.Application |
| AuthZ.IntegrationTests | xunit | AuthZ.Api |
| Platform.Authorization.Client.Tests | xunit | Platform.Authorization.Client |
| Audit.Domain | classlib | BB.Domain |
| Audit.Application | classlib | Audit.Domain, Audit.Contracts, BB.Application |
| Audit.Infrastructure | classlib | Audit.Application, BB.Caching, BB.Infrastructure, BB.Messaging |
| Audit.Api | web | Audit.Application, Audit.Infrastructure, BB.Web, BB.Security, BB.Observability |
| Audit.Application.Tests | xunit | Audit.Application |
| Audit.IntegrationTests | xunit | Audit.Api |
| Platform.Audit.Client.Tests | xunit | Platform.Audit.Client |
| Notification.Api | web | Notification.Contracts, Platform.Authorization.Client, BB.Security, BB.Observability, BB.Redis, pkg: Microsoft.AspNetCore.SignalR.StackExchangeRedis |
| Notification.IntegrationTests | xunit | Notification.Api, pkg: Microsoft.AspNetCore.SignalR.Client, Testcontainers.Redis (Docker) |
| Platform.Notification.Client.Tests | xunit | Platform.Notification.Client |
| Web.Bff | web | BB.Security, BB.Observability, pkg: Yarp.ReverseProxy |
| BB.Caching.Tests | xunit | BB.Caching, pkg: Testcontainers.Redis (Docker) |
| Solution.ArchitectureTests | xunit | BB.Domain, BB.Application, BB.Infrastructure, BB.Messaging, BB.Security, BB.Observability, BB.Web, Sales.Domain, Sales.Application, Sales.Infrastructure, Sales.Api, Sales.Contracts, Inventory.Domain, Inventory.Application, Inventory.Infrastructure, Inventory.Api, Inventory.Contracts, Payments.Domain, Payments.Application, Payments.Infrastructure, Payments.Api, Payments.Contracts, AuthZ.Domain, AuthZ.Application, AuthZ.Infrastructure, AuthZ.Api, AuthZ.Contracts, Audit.Domain, Audit.Application, Audit.Infrastructure, Audit.Api, Audit.Contracts, Platform.Authorization.Client, Platform.Audit.Client, Notification.Api, Notification.Contracts, Platform.Notification.Client, Web.Bff |
| AuthZ.Contracts | classlib | — |
| Platform.Authorization.Client | classlib | AuthZ.Contracts, BB.Messaging, BB.Security |
| Audit.Contracts | classlib | — |
| Platform.Audit.Client | classlib | Audit.Contracts, BB.Infrastructure |
| Notification.Contracts | classlib | — |
| Platform.Notification.Client | classlib | Notification.Contracts, BB.Messaging |
| Workflow.Domain | classlib | BB.Domain |
| Workflow.Application | classlib | Workflow.Domain, Workflow.Contracts, BB.Application |
| Workflow.Contracts | classlib | — |
| Workflow.Infrastructure | classlib | Workflow.Application, BB.Infrastructure, BB.Messaging, Platform.Audit.Client |
| Workflow.Api | web | Workflow.Application, Workflow.Infrastructure, BB.Web, BB.Security, BB.Observability, Platform.Authorization.Client, Platform.Notification.Client |
| Platform.Workflow.Client | classlib | Workflow.Contracts, BB.Application |
| Workflow.Domain.Tests | xunit | Workflow.Domain |
| Workflow.Application.Tests | xunit | Workflow.Application |
| Workflow.IntegrationTests | xunit | Workflow.Api, pkg: Microsoft.EntityFrameworkCore.Sqlite |
| Workflow.ArchitectureTests | xunit | Workflow.Domain, Workflow.Contracts, Workflow.Application, Workflow.Infrastructure, Workflow.Api, Platform.Workflow.Client |
| Platform.Workflow.Client.Tests | xunit | Platform.Workflow.Client |
| Workflow.Conformance | xunit | — (reaches a deployment over HTTP only) |

Cached reads (docs/plans/CACHING-REALTIME-PLAN.md §5): a cache decorator of a read store lives in
`<Service>.Infrastructure/Caching/` (e.g. `CachedWarehouseReadStore`), with the Oracle read store registered as its keyed
"source". The tag a command handler invalidates sits next to the feature in Application (`Features/<Feature>/<Entity>Cache.cs`).

Realtime (docs/plans/CACHING-REALTIME-PLAN.md §6): a service declares its realtime topics and the permissions that may
subscribe in `<Service>.Api/Permissions/<Service>RealtimeTopics.cs` and calls `AddPlatformRealtime` in `Program.cs`. The
topic name and entity type sit next to the feature in Application (`Features/<Feature>/<Entity>Realtime.cs`); handlers
call the `IRealtimeNotifier` port (BB.Application) before `SaveChanges`, so the change rides the service's outbox. Only
Notification projects may reference SignalR (Solution.ArchitectureTests).
