using BB.Application.Idempotency;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BB.Infrastructure.Idempotency;

public static class IdempotencyServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IIdempotencyStore"/> on <typeparamref name="TDbContext"/>, whose model must apply
    /// <see cref="IdempotencyRecordConfiguration"/>. Options from the optional "Idempotency" section.
    /// </summary>
    public static IServiceCollection AddIdempotencyStore<TDbContext>(this IServiceCollection services, IConfiguration configuration)
        where TDbContext : DbContext
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<IdempotencyOptions>().Bind(configuration.GetSection(IdempotencyOptions.SectionName));
        services.AddScoped<IAtomicIdempotency, EfAtomicIdempotency<TDbContext>>();
        services.AddSingleton<IIdempotencyStore, EfIdempotencyStore<TDbContext>>();
        return services;
    }
}
