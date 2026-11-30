using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using GesDelta.Core.Interfaces;

namespace GesDelta.Storage;

public static class StorageExtensions
{
    public static IServiceCollection AddStorage(
        this IServiceCollection services, string connectionString)
    {
        services.AddDbContext<GesDeltaDbContext>(
            options => options.UseNpgsql(connectionString).UseSnakeCaseNamingConvention());
        services.AddScoped<IClaimIdAllocator, PostgresClaimIdAllocator>();
        return services;
    }
}