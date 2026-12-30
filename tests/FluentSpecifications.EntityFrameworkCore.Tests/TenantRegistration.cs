using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FluentSpecifications.EntityFrameworkCore.Tests;

internal static class TenantRegistration
{
    public static IServiceCollection AddTenantData(
        this IServiceCollection services,
        string connectionString) =>
        services
            .AddDbContext<TenantDbContext>(options => options
                .UseSqlite(connectionString)
                .UseSpecificationQueryFilterGuard())
            .AddScoped<DbContext>(provider => provider.GetRequiredService<TenantDbContext>())
            .AddScoped(typeof(IReadRepository<>), typeof(EntityFrameworkRepository<>));
}
