using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FluentSpecifications.EntityFrameworkCore.Tests;

public sealed class TranslationCauseTests
{
    private const string UntranslatableMethod = nameof(IsVisible);

    [Fact]
    public async Task An_unmapped_entity_is_reported_as_an_unqueryable_set_with_the_EF_reason()
    {
        await using var connection = await OpenAsync();
        await using var context = new FilteredDbContext(Options<FilteredDbContext>(connection));
        var repository = new EntityFrameworkRepository<Unmapped>(context);

        var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
            repository.ListAsync(Spec.Define<Unmapped>("unmapped.any", "Any", item => item.Id > 0)));

        var error = Assert.Single(exception.Errors);
        Assert.Equal(EntityFrameworkTranslationErrorCodes.EntitySetUnqueryable, error.Code);
        Assert.Null(error.RuleId);
        Assert.Equal("$", error.NodePath);
        Assert.Contains("not included in the model", error.Exception!.Message, StringComparison.Ordinal);
        Assert.Same(error.Exception, exception.InnerException);
    }

    [Fact]
    public async Task An_untranslatable_global_filter_is_not_blamed_on_the_rule()
    {
        await using var connection = await OpenAsync();
        await using var context = new FilteredDbContext(Options<FilteredDbContext>(connection));
        var repository = new EntityFrameworkRepository<Item>(context);

        var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
            repository.CountAsync(Spec.Define<Item>("item.positive", "Positive", item => item.Id > 0)));

        var error = Assert.Single(exception.Errors);
        Assert.Equal(EntityFrameworkTranslationErrorCodes.EntitySetUnqueryable, error.Code);
        Assert.Null(error.RuleId);
        Assert.Contains(UntranslatableMethod, exception.InnerException!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_untranslatable_rule_keeps_the_EF_reason_without_serializing_it()
    {
        await using var connection = await OpenAsync();
        await using var context = new PlainDbContext(Options<PlainDbContext>(connection));
        var repository = new EntityFrameworkRepository<Item>(context);
        var rule = Spec.Define<Item>("item.visible", "Visible", item => IsVisible(item.Id));

        var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
            repository.ListAsync(rule));

        var error = Assert.Single(exception.Errors);
        Assert.Equal(EntityFrameworkTranslationErrorCodes.RuleTranslationFailed, error.Code);
        Assert.Contains(UntranslatableMethod, error.Exception!.Message, StringComparison.Ordinal);
        Assert.Same(error.Exception, exception.InnerException);
        var json = JsonSerializer.Serialize(error);
        Assert.DoesNotContain(UntranslatableMethod, json, StringComparison.Ordinal);
        Assert.DoesNotContain(UntranslatableMethod, error.ToString(), StringComparison.Ordinal);
        Assert.Equal(error, JsonSerializer.Deserialize<TranslationError>(json));
    }

    [Fact]
    public async Task Several_untranslatable_rules_keep_every_EF_reason()
    {
        await using var connection = await OpenAsync();
        await using var context = new PlainDbContext(Options<PlainDbContext>(connection));
        var repository = new EntityFrameworkRepository<Item>(context);
        var rule = Spec.Define<Item>("item.visible", "Visible", item => IsVisible(item.Id));

        var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
            repository.ListAsync(rule.Or(rule)));

        var inner = Assert.IsType<AggregateException>(exception.InnerException);
        Assert.Equal(exception.Errors.Select(error => error.Exception), inner.InnerExceptions);
    }

    [Fact]
    public async Task An_untranslatable_sort_keeps_the_EF_reason()
    {
        await using var connection = await OpenAsync();
        await using var context = new PlainDbContext(Options<PlainDbContext>(connection));
        var repository = new EntityFrameworkRepository<Item>(context);
        var search = Search.All<Item>()
            .Sorted.By[SearchField.Define<Item, bool>("Visible", item => IsVisible(item.Id))].Asc;

        var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
            repository.ListAsync(search));

        var error = Assert.Single(exception.Errors);
        Assert.Equal(EntityFrameworkTranslationErrorCodes.SortTranslationFailed, error.Code);
        Assert.Contains(UntranslatableMethod, error.Exception!.Message, StringComparison.Ordinal);
    }

    private static bool IsVisible(int id) => id > 0;

    private static async Task<SqliteConnection> OpenAsync()
    {
        var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        return connection;
    }

    private static DbContextOptions<TContext> Options<TContext>(SqliteConnection connection)
        where TContext : DbContext =>
        new DbContextOptionsBuilder<TContext>()
            .UseSqlite(connection)
            .UseSpecificationQueryFilterGuard()
            .Options;

    public sealed class Item
    {
        public int Id { get; set; }
    }

    public sealed class Unmapped
    {
        public int Id { get; set; }
    }

    private sealed class FilteredDbContext(DbContextOptions<FilteredDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Item>().HasQueryFilter(item => IsVisible(item.Id));
    }

    private sealed class PlainDbContext(DbContextOptions<PlainDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Item>();
    }
}
