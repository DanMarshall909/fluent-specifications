using System.Reflection;
using Xunit;

namespace FluentSpecifications.Repositories.Tests;

public sealed class RepositoryContractTests
{
    [Fact]
    public void Repository_contract_is_provider_neutral_and_does_not_expose_iqueryable()
    {
        var assembly = typeof(IReadRepository<>).Assembly;
        var providerReferences = assembly.GetReferencedAssemblies()
            .Where(reference => reference.Name?.Contains(
                "EntityFrameworkCore",
                StringComparison.Ordinal) is true)
            .ToArray();
        var queryableSignatures = typeof(IReadRepository<>).GetMethods()
            .SelectMany(method =>
                method.GetParameters().Select(parameter => parameter.ParameterType)
                    .Append(method.ReturnType))
            .Where(ContainsQueryable)
            .ToArray();

        Assert.Empty(providerReferences);
        Assert.Empty(queryableSignatures);
    }

    [Fact]
    public async Task A_non_ef_provider_can_implement_the_contract_for_value_types()
    {
        IReadRepository<int> repository =
            new InMemoryReadRepository<int>([1, 2, 3, 4]);
        var even = Spec.Define<int>("number.even", "Even", number => number % 2 == 0);
        var search = Search.Matching(even)
            .Sorted.By[SearchField.Define<int, int>("Value", number => number)].Desc
            .Page(1).OfSize(1);

        Assert.Equal([2, 4], await repository.ListAsync(even));
        Assert.Equal([4], (await repository.PageAsync(search)).Results);
        Assert.True(await repository.AnyAsync(even));
        Assert.Equal(2, await repository.CountAsync(even));
    }

    private static bool ContainsQueryable(Type type)
    {
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IQueryable<>))
        {
            return true;
        }

        return type.HasElementType
            ? ContainsQueryable(type.GetElementType()!)
            : type.IsGenericType && type.GetGenericArguments().Any(ContainsQueryable);
    }
}
