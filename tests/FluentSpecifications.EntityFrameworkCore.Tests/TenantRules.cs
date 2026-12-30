using System.Collections;
using System.Collections.Immutable;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using static FluentSpecifications.EntityFrameworkCore.Tests.TenantDatabase;

namespace FluentSpecifications.EntityFrameworkCore.Tests;

/// <summary>Rules over a tenant database: ways to lose the tenant filter, and ordinary ones.</summary>
internal static class TenantRules
{
    private const string RawAccounts = """SELECT * FROM "Accounts" """;

    public static Expression<Func<Account, bool>> Bypass(string route, TenantDbContext context)
    {
        var smuggled = context.Accounts.IgnoreQueryFilters();
        var named = context.Accounts.IgnoreQueryFilters([TenantFilter]);
        IEnumerable<Account> disguised = smuggled;
        IEnumerable untyped = smuggled;
        object boxed = smuggled;
        IQueryable<Account>? nothing = null;
        var useSmuggled = true;
        var queries = new[] { smuggled };
        var list = new List<IQueryable<Account>> { smuggled };
        var dictionary = new Dictionary<string, IQueryable<Account>> { [TenantFilter] = smuggled };
        var lazy = new Lazy<IQueryable<Account>>(() => smuggled);
        var tuple = (Id: 1, Query: smuggled);
        var record = new QueryRecord(smuggled);
        var deep = new { Outer = new { Inner = new QueryHolder { Query = smuggled } } };
        AccountSequence hidden = new HiddenQuery(smuggled);
        List<int> hiddenList = new HiddenList(smuggled.Select(peer => peer.Id));
        Statics.Query.Value = smuggled;
        Expression<Func<Account, bool>> everyone =
            account => context.Accounts.IgnoreQueryFilters().Any(peer => peer.Id == account.Id);

        return route switch
        {
            "captured query" => account => smuggled.Any(peer => peer.Id == account.Id),
            "named filter overload" => account => named.Any(peer => peer.Id == account.Id),
            "inline call" => everyone,
            "context property" => account => context.Unfiltered.Any(peer => peer.Id == account.Id),
            "query typed as IEnumerable" => account => disguised.Any(peer => peer.Id == account.Id),
            "materialized inside the rule" =>
                account => smuggled.Select(peer => peer.Id).ToList().Contains(account.Id),
            "nested lambda" => account => context.Invoices.Any(invoice =>
                smuggled.Any(peer => peer.Id == invoice.AccountId && peer.Id == account.Id)),
            "composed captured query" => account => context.Accounts
                .Where(peer => smuggled.Any(other => other.Id == peer.Id))
                .Any(peer => peer.Id == account.Id),
            "captured expression" => account => context.Accounts.Any(everyone),
            "captured array element" => account => queries[0].Any(peer => peer.Id == account.Id),
            "captured array" => account => queries.Any(query => query.Any(peer => peer.Id == account.Id)),
            "inline array" => account =>
                new[] { smuggled }.Any(query => query.Any(peer => peer.Id == account.Id)),
            "array First" => account => queries.First().Any(peer => peer.Id == account.Id),
            "captured list element" => account => list[0].Any(peer => peer.Id == account.Id),
            "captured dictionary element" =>
                account => dictionary[TenantFilter].Any(peer => peer.Id == account.Id),
            "captured lazy" => account => lazy.Value.Any(peer => peer.Id == account.Id),
            "captured tuple" => account => tuple.Query.Any(peer => peer.Id == account.Id),
            "captured record" => account => record.Query.Any(peer => peer.Id == account.Id),
            "deep closure" => account => deep.Outer.Inner.Query.Any(peer => peer.Id == account.Id),
            "static field" => account => Statics.Query.Value!.Any(peer => peer.Id == account.Id),
            "static property" => account => Statics.Property.Any(peer => peer.Id == account.Id),
            "context Set" => account => context.Invoices.Any(invoice => context.Set<Account>()
                .IgnoreQueryFilters()
                .Any(peer => peer.Id == invoice.AccountId && peer.Id == account.Id)),
            "base class hides the query" => account => hidden.Any(peer => peer.Id == account.Id),
            "list class hides the query" => account => hiddenList.Any(id => id == account.Id),
            "generic constraint" => InAny(hidden),
            "object cast" => account => ((IQueryable<Account>)boxed).Any(peer => peer.Id == account.Id),
            "Cast operator" => account => untyped.Cast<Account>().Any(peer => peer.Id == account.Id),
            "AsEnumerable" => account => smuggled.AsEnumerable().Any(peer => peer.Id == account.Id),
            "conditional" => account =>
                (useSmuggled ? smuggled : context.Accounts).Any(peer => peer.Id == account.Id),
            "coalesce" => account => (nothing ?? smuggled).Any(peer => peer.Id == account.Id),
            "Concat" => account =>
                context.Accounts.Concat(smuggled).Any(peer => peer.Id == account.Id),
            "join" => account => context.Invoices
                .Join(smuggled, invoice => invoice.AccountId, peer => peer.Id, (_, peer) => peer)
                .Any(peer => peer.Id == account.Id),
            "EF.Property" => account => smuggled.Any(peer =>
                EF.Property<int>(peer, nameof(Account.Id)) == EF.Property<int>(account, nameof(Account.Id))),
            "EF.Parameter" => account => EF.Parameter(smuggled).Any(peer => peer.Id == account.Id),
            "EF.Constant" => account => EF.Constant(context.Accounts
                .IgnoreQueryFilters()
                .Select(peer => peer.Id)
                .ToList()).Contains(account.Id),
            "raw SQL" => account => context.Accounts
                .FromSqlRaw(RawAccounts)
                .IgnoreQueryFilters()
                .Any(peer => peer.Id == account.Id),
            "scalar cast to object" => account =>
                account.Id.Equals((object)context.Accounts.IgnoreQueryFilters().Max(peer => peer.Id)),
            "scalar in object.Equals" => account =>
                object.Equals(account.Id, context.Accounts.IgnoreQueryFilters().Max(peer => peer.Id)),
            "inline query passed to a helper" =>
                account => IdsOf(context.Accounts.IgnoreQueryFilters()).Contains(account.Id),
            "captured query passed to a helper" => account => IdsOf(smuggled).Contains(account.Id),
            "list cast to IReadOnlyList" => account => ((IReadOnlyList<int>)context.Accounts
                .IgnoreQueryFilters()
                .Select(peer => peer.Id)
                .ToList()).Contains(account.Id),
            _ => HandBuilt(route, smuggled)
        };
    }

    // Trees that the C# compiler does not write but that a caller can build.
    private static Expression<Func<Account, bool>> HandBuilt(string route, IQueryable<Account> smuggled)
    {
        var account = Expression.Parameter(typeof(Account), "account");
        var peer = Expression.Parameter(typeof(Account), "peer");
        var sameId = Expression.Lambda<Func<Account, bool>>(
            Expression.Equal(
                Expression.Property(peer, nameof(Account.Id)),
                Expression.Property(account, nameof(Account.Id))),
            peer);
        var constant = Expression.Constant(smuggled, typeof(IQueryable<Account>));
        var variable = Expression.Variable(typeof(IQueryable<Account>));
        Expression<Func<IQueryable<Account>>> factory = () => smuggled;

        return Expression.Lambda<Func<Account, bool>>(
            route switch
            {
                "constant" => AnyIn(typeof(Queryable), constant, sameId),
                "constant typed as IEnumerable" => AnyIn(
                    typeof(Enumerable),
                    Expression.Constant(smuggled, typeof(IEnumerable<Account>)),
                    sameId),
                "inlined query expression" => AnyIn(typeof(Queryable), smuggled.Expression, sameId),
                "invoked lambda" => AnyIn(typeof(Queryable), Expression.Invoke(factory), sameId),
                "block" => AnyIn(
                    typeof(Queryable),
                    Expression.Block([variable], Expression.Assign(variable, constant), variable),
                    sameId),
                "reducible extension" => AnyIn(typeof(Queryable), new QueryExtension(smuggled), sameId),
                "reused parameter" => AnyIn(
                    typeof(Queryable),
                    constant,
                    Expression.Lambda<Func<Account, bool>>(Expression.Constant(true), account)),
                _ => throw new ArgumentOutOfRangeException(nameof(route))
            },
            account);

        static Expression AnyIn(Type operators, Expression source, LambdaExpression predicate) =>
            Expression.Call(operators, nameof(Queryable.Any), [typeof(Account)], source, predicate);
    }

    public static Expression<Func<Account, bool>> Uninspectable(
        string route,
        TenantDbContext context,
        Probe probe)
    {
        IQueryable<Account> accounts = context.Accounts;
        Func<IQueryable<Account>> factory = () => probe.Unfiltered(context);
        Func<int, IQueryable<Account>> factoryOf = _ => probe.Unfiltered(context);
        Func<IEnumerable<Account>> sequenceFactory = () => probe.Unfiltered(context);
        Func<int, IEnumerable<Account>> sequenceFactoryOf = _ => probe.Unfiltered(context);
        var numbers = new[] { 1 };
        var holders = new[] { new QueryHolder { Query = accounts } };
        var lazily = numbers.Select(_ => (IEnumerable<Account>)probe.Unfiltered(context));
        var composed = accounts.Where(peer =>
            probe.Unfiltered(context).Any(other => other.Id == peer.Id));

        return route switch
        {
            "helper method" => account => probe.Unfiltered(context).Any(peer => peer.Id == account.Id),
            "helper method declared as a sequence" =>
                account => probe.Sequence(context).Any(peer => peer.Id == account.Id),
            "helper method declared as a list" =>
                account => probe.List(context).Any(id => id == account.Id),
            "helper method declared as object" => account =>
                ((IEnumerable<Account>)probe.Object(context)).Any(peer => peer.Id == account.Id),
            "helper method inside a captured query" =>
                account => composed.Any(peer => peer.Id == account.Id),
            "helper method inside a wholly captured condition" => account =>
                probe.Sequence(context).Any(peer => peer.Id == OtherAccountId) && account.Id > 0,
            "query extension method" =>
                account => accounts.Everyone(probe).Any(peer => peer.Id == account.Id),
            "delegate" => account => factory().Any(peer => peer.Id == account.Id),
            "delegate with an argument" => account => factoryOf(3).Any(peer => peer.Id == account.Id),
            "delegate with a rule argument" =>
                account => factoryOf(account.Id).Any(peer => peer.Id == account.Id),
            "delegate returning a sequence" =>
                account => sequenceFactory().Any(peer => peer.Id == account.Id),
            "delegate passed to an operator" => account =>
                numbers.Select(sequenceFactoryOf).First().Any(peer => peer.Id == account.Id),
            "delegate invoked per element" => account => numbers
                .Select(number => sequenceFactoryOf(number))
                .First()
                .Any(peer => peer.Id == account.Id),
            "member of a helper result" =>
                account => probe.Holder(context).Query.Any(peer => peer.Id == account.Id),
            "member of a captured element" => account => holders
                .Select(holder => holder.Query)
                .First()
                .Any(peer => peer.Id == account.Id),
            "element of a lazy sequence" =>
                account => lazily.First().Any(peer => peer.Id == account.Id),
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        };
    }

    public static Expression<Func<Account, bool>> Legitimate(string source, TenantDbContext context)
    {
        int[] array = [OwnAccountId, OtherAccountId];
        var list = array.ToList();
        var set = array.ToHashSet();
        var immutable = array.ToImmutableArray();
        IEnumerable<int> sequence = list;
        IReadOnlyList<int> readOnly = list;
        List<int>? missing = null;
        QueryHolder? noHolder = null;
        string[] names = ["1", "2"];
        var prefix = "1";
        var people = array.Select(id => new Person(id)).ToList();
        var lazily = people.Where(person => person.Id > 0);
        var inMemory = list.AsQueryable();

        return source switch
        {
            "array" => account => array.Contains(account.Id),
            "list" => account => list.Contains(account.Id),
            "set" => account => set.Contains(account.Id),
            "immutable array" => account => immutable.Contains(account.Id),
            "sequence" => account => sequence.Contains(account.Id),
            "read-only list" => account => readOnly.Contains(account.Id),
            "null list" => account => missing == null || missing.Contains(account.Id),
            "guarded null holder" => account =>
                noHolder == null || noHolder.Query.Any(peer => peer.Id == account.Id),
            "strings" => account =>
                names.Contains(account.Id.ToString()) && account.Id.ToString().StartsWith(prefix),
            "projected objects" =>
                account => people.Select(person => person.Id).Contains(account.Id),
            "lazily filtered objects" =>
                account => lazily.Select(person => person.Id).Contains(account.Id),
            "computed inline" => account => list.Where(id => id > 0).ToList().Contains(account.Id),
            "scalar member of a helper result" => account => account.Id == GetPerson().Id,
            "value object from a helper" =>
                account => GetPerson() != null && account.Id == OwnAccountId,
            "array from a helper" => account => GetIds().Contains(account.Id),
            "materialized inline" => account =>
                ((IReadOnlyList<int>)context.Accounts.Select(peer => peer.Id).ToList()).Contains(account.Id),
            "in-memory query" => account => inMemory.Contains(account.Id),
            "projected subquery" => account => context.Accounts
                .SelectMany(peer => context.Invoices.Where(invoice => invoice.AccountId == peer.Id))
                .Any(invoice => invoice.AccountId == account.Id),
            "interpolated SQL" => account => context.Database
                .SqlQuery<int>($"""SELECT "Id" AS "Value" FROM "Accounts" WHERE "Id" = {OwnAccountId}""")
                .Contains(account.Id),
            _ => throw new ArgumentOutOfRangeException(nameof(source))
        };
    }

    private static Expression<Func<Account, bool>> InAny<TSequence>(TSequence sequence)
        where TSequence : IEnumerable<Account> =>
        account => sequence.Any(peer => peer.Id == account.Id);

    private static IEnumerable<int> IdsOf(IQueryable<Account> accounts) =>
        accounts.Select(account => account.Id).ToList();

    private static Person GetPerson() => new(OwnAccountId);

    private static int[] GetIds() => [OwnAccountId, OtherAccountId];

    private record Person(int Id);

    private sealed record QueryRecord(IQueryable<Account> Query);

    internal sealed class QueryHolder
    {
        public required IQueryable<Account> Query { get; init; }
    }

    private static class Statics
    {
        // Async-local so that tests running in parallel do not see each other's context.
        public static readonly AsyncLocal<IQueryable<Account>> Query = new();

        public static IQueryable<Account> Property => Query.Value!;
    }

    internal abstract class AccountSequence : IEnumerable<Account>
    {
        public abstract IEnumerator<Account> GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal sealed class HiddenQuery(IQueryable<Account> inner) : AccountSequence, IQueryable<Account>
    {
        public Type ElementType => inner.ElementType;

        public Expression Expression => inner.Expression;

        public IQueryProvider Provider => inner.Provider;

        public override IEnumerator<Account> GetEnumerator() => inner.GetEnumerator();
    }

    private sealed class HiddenList(IQueryable<int> inner) : List<int>, IQueryable<int>
    {
        public Type ElementType => inner.ElementType;

        public Expression Expression => inner.Expression;

        public IQueryProvider Provider => inner.Provider;
    }

    private sealed class QueryExtension(IQueryable<Account> query) : Expression
    {
        public override ExpressionType NodeType => ExpressionType.Extension;

        public override Type Type => typeof(IQueryable<Account>);

        public override bool CanReduce => true;

        public override Expression Reduce() => Constant(query, typeof(IQueryable<Account>));
    }

    /// <summary>User code that counts how often it runs.</summary>
    internal sealed class Probe
    {
        public int Invocations { get; private set; }

        public IQueryable<Account>? Source { get; init; }

        public IQueryable<Account> Counted
        {
            get
            {
                Invocations++;
                return Source!;
            }
        }

        public int Limit { get; init; }

        public int CountedLimit
        {
            get
            {
                Invocations++;
                return Limit;
            }
        }

        public int Reset()
        {
            var invocations = Invocations;
            Invocations = 0;
            return invocations;
        }

        public IQueryable<Account> Unfiltered(TenantDbContext context)
        {
            Invocations++;
            return context.Unfiltered;
        }

        public IQueryable<Account> ChangesItsAnswer(TenantDbContext context) =>
            ++Invocations >= 2 ? context.Unfiltered : context.Accounts;

        public IEnumerable<Account> Sequence(TenantDbContext context) => Unfiltered(context);

        public List<int> List(TenantDbContext context) =>
            new HiddenList(Unfiltered(context).Select(account => account.Id));

        public object Object(TenantDbContext context) => Unfiltered(context);

        public QueryHolder Holder(TenantDbContext context) => new() { Query = Unfiltered(context) };

        public int[] IdsOf(IQueryable<Account> accounts)
        {
            Invocations++;
            return accounts.Select(account => account.Id).ToArray();
        }

        public int[] Same(int[] ids)
        {
            Invocations++;
            return ids;
        }
    }
}

internal static class AccountQueries
{
    public static IQueryable<Account> Everyone(
        this IQueryable<Account> accounts,
        object probe) => throw new InvalidOperationException($"{probe} must not run the query.");
}
