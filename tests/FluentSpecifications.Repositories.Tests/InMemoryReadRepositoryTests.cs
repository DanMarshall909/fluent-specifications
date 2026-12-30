using Xunit;

namespace FluentSpecifications.Repositories.Tests;

public sealed class InMemoryReadRepositoryTests
{
    private static readonly Spec<Item> All = Spec.Always<Item>();

    private static readonly Item[] Items =
    [
        new(1, "banana", 2),
        new(2, "Apple", null),
        new(3, "cherry", 2),
        new(4, "apple", 1)
    ];

    [Fact]
    public async Task Sorting_applies_every_ordering_with_nulls_first_and_culture_aware_text()
    {
        var repository = new InMemoryReadRepository<Item>(Items);
        var byRankThenName = Search.Matching(All)
            .Sorted.By[Field("Rank", item => item.Rank)].Asc
            .Then.By[Field("Name", item => item.Name)].Desc;

        var results = await repository.ListAsync(byRankThenName);

        Assert.Equal([2, 4, 3, 1], results.Select(item => item.Id));
    }

    [Fact]
    public async Task A_page_keeps_total_metadata_and_counts_ignore_paging()
    {
        var repository = new InMemoryReadRepository<Item>(Items);
        var search = Search.Matching(All)
            .Sorted.By[Field("Id", item => item.Id)].Asc
            .Page(2).OfSize(3);

        var page = await repository.PageAsync(search);

        Assert.Equal([4], page.Results.Select(item => item.Id));
        Assert.Equal(4, page.TotalResults);
        Assert.Equal(2, page.TotalPages);
        Assert.Equal(4, await repository.CountAsync(search));
        Assert.True(await repository.AnyAsync(search));
    }

    [Fact]
    public async Task A_source_delegate_is_read_once_by_each_operation()
    {
        var reads = 0;
        var items = new List<Item> { Items[0] };
        var repository = new InMemoryReadRepository<Item>(() =>
        {
            reads++;
            return items;
        });
        var search = Search.Matching(All)
            .Sorted.By[Field("Id", item => item.Id)].Asc
            .Page(1).OfSize(10);
        Assert.Equal(1, await repository.CountAsync(All));
        items.Add(Items[1]);

        var page = await repository.PageAsync(search);

        Assert.Equal(2, page.TotalResults);
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task A_sequence_source_is_copied_when_the_repository_is_created()
    {
        var items = new List<Item> { Items[0] };
        var repository = new InMemoryReadRepository<Item>(items);

        items.Add(Items[1]);

        Assert.Equal(1, await repository.CountAsync(All));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public async Task A_field_type_that_cannot_be_compared_is_refused_whatever_the_data(int count)
    {
        var repository = new InMemoryReadRepository<Item>(Items.Take(count));
        var search = Search.Matching(All)
            .Sorted.By[Field("Id", item => item.Id)].Asc
            .Then.By[Field("Tags", item => item.Tags)].Asc
            .Page(1).OfSize(10);

        foreach (var operation in new Func<Task>[]
        {
            () => repository.ListAsync(search),
            () => repository.PageAsync(search)
        })
        {
            var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(operation);
            var error = Assert.Single(exception.Errors);
            Assert.Equal(InMemoryRepositoryErrorCodes.SortFieldNotComparable, error.Code);
            Assert.Equal("$.sort[1]", error.NodePath);
            Assert.Contains("'Tags'", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Values_that_cannot_be_compared_at_run_time_are_reported_the_same_way()
    {
        var repository = new InMemoryReadRepository<Item>(Items);
        var search = Search.Matching(All)
            .Sorted.By[Field<object>("Mixed", item => item.Id > 2 ? item.Name : item.Id)].Asc;

        var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
            repository.ListAsync(search));

        var error = Assert.Single(exception.Errors);
        Assert.Equal(InMemoryRepositoryErrorCodes.SortFieldNotComparable, error.Code);
        Assert.Equal("$.sort[0]", error.NodePath);
        Assert.NotNull(exception.InnerException);
    }

    [Fact]
    public async Task A_type_that_only_implements_the_generic_comparison_can_be_sorted()
    {
        var repository = new InMemoryReadRepository<Item>(Items);
        var search = Search.Matching(All)
            .Sorted.By[Field("Key", item => new Key(-item.Id))].Asc;

        var results = await repository.ListAsync(search);

        Assert.Equal([4, 3, 2, 1], results.Select(item => item.Id));
    }

    [Fact]
    public async Task Cancellation_is_observed_before_the_source_is_read()
    {
        var repository = new InMemoryReadRepository<Item>(
            () => throw new InvalidOperationException("The source must not be read."));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            repository.ListAsync(All, cancellation.Token));
    }

    [Fact]
    public async Task A_rule_that_throws_fails_the_operation_with_rule_identity()
    {
        var repository = new InMemoryReadRepository<Item>(Items);
        var broken = Spec.Define<Item>("item.broken", "Broken", item => item.Tags[5].Length > 0);

        var exception = await Assert.ThrowsAsync<SpecificationEvaluationException>(() =>
            repository.ListAsync(broken));

        Assert.Equal("item.broken", exception.RuleId);
    }

    [Fact]
    public void Missing_arguments_are_rejected()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new InMemoryReadRepository<Item>((IEnumerable<Item>)null!));
        Assert.Throws<ArgumentNullException>(() =>
            new InMemoryReadRepository<Item>((Func<IEnumerable<Item>>)null!));
    }

    private static SearchField<Item> Field<TValue>(
        string name,
        System.Linq.Expressions.Expression<Func<Item, TValue>> selector) =>
        SearchField.Define(name, selector);

    private sealed record Item(int Id, string Name, int? Rank)
    {
        public List<string> Tags { get; } = [];
    }

    private readonly record struct Key(int Value) : IComparable<Key>
    {
        public int CompareTo(Key other) => Value.CompareTo(other.Value);
    }
}
