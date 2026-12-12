using BB.Application.Messaging;
using BB.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace BB.Messaging;

/// <summary>Registers Kafka messaging for a service.</summary>
public static class DependencyInjection
{
    /// <summary>Binds the "Kafka" section (BootstrapServers is required) and registers the shared producer.</summary>
    public static IServiceCollection AddKafkaMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(KafkaOptions.SectionName);
        if (string.IsNullOrWhiteSpace(section[nameof(KafkaOptions.BootstrapServers)]))
        {
            throw new InvalidOperationException($"'{KafkaOptions.SectionName}:{nameof(KafkaOptions.BootstrapServers)}' is not configured.");
        }

        services.AddOptions<KafkaOptions>().Bind(section).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<KafkaOptions>, KafkaOptionsValidator>());
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<KafkaProducer>();
        return services;
    }

    /// <summary>
    /// Transactional outbox on <typeparamref name="TDbContext"/>: <see cref="IOutbox"/> for the use cases, and the
    /// background publisher that sends the rows to Kafka. The DbContext must apply <see cref="OutboxMessageConfiguration"/>
    /// and add the <see cref="OutboxSaveChangesInterceptor"/> (registered here) so commits wake the publisher.
    /// </summary>
    public static IServiceCollection AddKafkaOutbox<TDbContext>(this IServiceCollection services)
        where TDbContext : DbContext
    {
        services.TryAddSingleton<OutboxSignal>();
        services.TryAddSingleton<OutboxSaveChangesInterceptor>();
        services.AddScoped<IOutbox, EfOutbox<TDbContext>>();
        services.AddHostedService<OutboxPublisher<TDbContext>>();
        return services;
    }

    /// <summary>
    /// <see cref="IMessagePurge"/> on <typeparamref name="TDbContext"/>: batched deletes of published OUTBOX_MESSAGES
    /// rows and old INBOX_MESSAGES rows, for the service's messaging purge job (docs/plans/BACKGROUND-JOBS-PLAN.md D17). Needs
    /// no Kafka connection.
    /// </summary>
    public static IServiceCollection AddMessagePurge<TDbContext>(this IServiceCollection services)
        where TDbContext : DbContext
    {
        services.TryAddScoped<IMessagePurge, Retention.EfMessagePurge<TDbContext>>();
        return services;
    }

    /// <summary>
    /// Reports the lag of consumer group <paramref name="groupId"/> as <c>company.kafka.consumer.lag</c> (round-3 A-08).
    /// <c>AddKafkaConsumer</c> already does it for the inbox group; this is for a consumer with a group of its own.
    /// </summary>
    public static IServiceCollection AddKafkaConsumerLag(this IServiceCollection services, Func<IServiceProvider, string?> groupId)
    {
        services.AddSingleton(new Inbox.KafkaLagGroup(groupId));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, Inbox.KafkaConsumerLagMonitor>());
        return services;
    }

    /// <summary>Runs <typeparamref name="TConsumer"/> (a <see cref="Inbox.KafkaInboxConsumer{TDbContext}"/>) for the life of the app.</summary>
    public static IServiceCollection AddKafkaConsumer<TConsumer>(this IServiceCollection services)
        where TConsumer : class, Microsoft.Extensions.Hosting.IHostedService
    {
        if (services.All(d => d.ImplementationType != typeof(TConsumer)))
        {
            services.AddHostedService<TConsumer>();
        }

        if (services.All(d => d.ServiceType != typeof(Inbox.KafkaLagGroup)))
        {
            services.AddKafkaConsumerLag(provider => provider.GetRequiredService<IOptions<KafkaOptions>>().Value.ConsumerGroupId);
        }

        return services;
    }
}
