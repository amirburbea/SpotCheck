using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SpotCheck.Core.Abstractions;

namespace SpotCheck.Data;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddSpotCheckData(this IServiceCollection services, string connectionString)
    {
        services.AddSingleton(_ => new NpgsqlDataSourceBuilder(connectionString).Build());
        services.AddSingleton<IAccountRepository, PostgresAccountRepository>();
        services.AddSingleton<IGymRepository, PostgresGymRepository>();
        services.AddSingleton<IWorkoutRepository, PostgresWorkoutRepository>();
        return services;
    }
}
