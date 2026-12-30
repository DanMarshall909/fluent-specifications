using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static FluentSpecifications.EntityFrameworkCore.Tests.TenantDatabase;

namespace FluentSpecifications.EntityFrameworkCore.Tests;

public sealed class QueryFilterGuardRegistrationTests
{
    [Fact]
    public async Task A_model_with_a_query_filter_is_refused_until_the_guard_is_registered()
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded: false);
        var repository = new EntityFrameworkRepository<Account>(database.Context);

        var results = await RepositoryOperations.RunAsync(
            database,
            repository,
            () => account => account.Id > 0);
        var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
            repository.ListAsync(Spec.Always<Account>()));

        Assert.All(results, result => Assert.Equal(
            (EntityFrameworkTranslationErrorCodes.QueryFilterGuardMissing, 0),
            (result.Code, result.Commands)));
        Assert.Contains(
            $"options.{nameof(SpecificationQueryFilterGuardExtensions.UseSpecificationQueryFilterGuard)}()",
            Assert.Single(exception.Errors).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_filter_on_another_entity_also_needs_the_guard()
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded: false);
        var repository = new EntityFrameworkRepository<Invoice>(database.Context);

        var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
            repository.ListAsync(Spec.Always<Invoice>()));

        Assert.Equal(
            EntityFrameworkTranslationErrorCodes.QueryFilterGuardMissing,
            Assert.Single(exception.Errors).Code);
    }

    [Fact]
    public async Task A_model_without_query_filters_needs_no_guard()
    {
        await using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        await using var context = new UnfilteredContext(
            new DbContextOptionsBuilder<UnfilteredContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        context.Add(new Item { Id = 1 });
        await context.SaveChangesAsync();
        var repository = new EntityFrameworkRepository<Item>(context);

        // There is no filter to remove, so a call that inspection cannot see into is harmless.
        var items = await repository.ListAsync(
            Spec.Define<Item>("item.known", "Known", item => Ids().Contains(item.Id)));

        Assert.Single(items);
    }

    private static List<int> Ids() => [1];

    [Fact]
    public async Task The_opt_out_runs_with_inspection_only()
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded: false);
        var repository = new EntityFrameworkRepository<Account>(
            database.Context,
            MissingQueryFilterGuard.InspectRulesOnly);

        var accounts = await repository.ListAsync(Spec.Always<Account>());

        Assert.Equal([OwnAccountId], accounts.Select(account => account.Id));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new EntityFrameworkRepository<Account>(database.Context, (MissingQueryFilterGuard)99));
    }

    [Fact]
    public void Registering_the_guard_twice_adds_it_once()
    {
        var options = new DbContextOptionsBuilder<TenantDbContext>()
            .UseSpecificationQueryFilterGuard()
            .UseSpecificationQueryFilterGuard()
            .Options;

        Assert.Single(options.FindExtension<CoreOptionsExtension>()!.Interceptors!);
    }

    [Theory]
    [InlineData("scoped")]
    [InlineData("pooled")]
    [InlineData("factory")]
    [InlineData("pooled factory")]
    [InlineData("configured separately")]
    public async Task The_guard_works_however_the_context_is_registered(string registration)
    {
        await using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        void Configure(DbContextOptionsBuilder options) =>
            options.UseSqlite(connection).UseSpecificationQueryFilterGuard();
        var services = new ServiceCollection();
        _ = registration switch
        {
            "scoped" => services.AddDbContext<TenantDbContext>(Configure),
            "pooled" => services.AddDbContextPool<TenantDbContext>(Configure),
            "factory" => services.AddDbContextFactory<TenantDbContext>(Configure),
            "pooled factory" => services.AddPooledDbContextFactory<TenantDbContext>(Configure),
            _ => services
                .AddDbContext<TenantDbContext>(options => options.UseSqlite(connection))
                .ConfigureDbContext<TenantDbContext>(options => options.UseSpecificationQueryFilterGuard())
        };
        await using var provider = services.BuildServiceProvider();

        // The second round reuses a pooled context and cached plans.
        for (var round = 0; round < 2; round++)
        {
            await using var scope = provider.CreateAsyncScope();
            var isFactory = registration.EndsWith("factory", StringComparison.Ordinal);
            await using var created = isFactory
                ? await scope.ServiceProvider.GetRequiredService<IDbContextFactory<TenantDbContext>>()
                    .CreateDbContextAsync()
                : null;
            var context = created ?? scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            if (round == 0)
            {
                await context.Database.EnsureCreatedAsync();
                context.Add(new Account { Id = OwnAccountId, TenantId = OwnTenant });
                context.Add(new Account { Id = OtherAccountId, TenantId = OtherTenant });
                await context.SaveChangesAsync();
                context.ChangeTracker.Clear();
            }

            var repository = new EntityFrameworkRepository<Account>(context);
            var bypass = Spec.Define<Account>(
                "account.bypass",
                "Bypass",
                account => context.Unfiltered.Any(peer => peer.Id == account.Id));

            Assert.Single(await repository.ListAsync(Spec.Always<Account>()));
            var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
                repository.ListAsync(bypass));
            Assert.Equal(
                EntityFrameworkTranslationErrorCodes.QueryFilterBypass,
                Assert.Single(exception.Errors).Code);
        }
    }

    [Fact]
    public async Task The_documented_registration_resolves_a_guarded_repository()
    {
        const string connectionString = "Data Source=registration;Mode=Memory;Cache=Shared";
        await using var keepAlive = new SqliteConnection(connectionString);
        await keepAlive.OpenAsync();
        await using var provider = new ServiceCollection()
            .AddTenantData(connectionString)
            .BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TenantDbContext>().Database.EnsureCreatedAsync();

        var repository = scope.ServiceProvider.GetRequiredService<IReadRepository<Account>>();

        Assert.Empty(await repository.ListAsync(Spec.Always<Account>()));
    }

    private sealed class Item
    {
        public int Id { get; set; }
    }

    private sealed class UnfilteredContext(DbContextOptions<UnfilteredContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Item>();
    }
}
