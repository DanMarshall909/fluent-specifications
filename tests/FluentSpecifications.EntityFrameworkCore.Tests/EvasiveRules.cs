using System.Collections;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using static FluentSpecifications.EntityFrameworkCore.Tests.TenantDatabase;

namespace FluentSpecifications.EntityFrameworkCore.Tests;

/// <summary>
/// Rules that hide an unfiltered query from inspection. Under the tenant filter each of them matches
/// exactly the tenant's own account.
/// </summary>
internal static class EvasiveRules
{
    /// <summary>Rules that give the same answer each time.</summary>
    public static readonly string[] Steady =
    [
        "anonymous type beside a clock",
        "tuple beside a clock",
        "initializer beside a database function",
        "initializer with a query beside a database function",
        "constructor beside a database function",
        "array beside a clock",
        "OfType over a base class",
        "Cast over a base class",
        "priority queue Peek",
        "priority queue Dequeue",
        "sorted list key",
        "dictionary key",
        "dictionary Keys",
        "immutable stack Peek",
        "list of tuples",
        "lookup",
        "read-only collection over a user list",
        "user list",
        "member of a list element"
    ];

    /// <summary>
    /// Rules that change their answer after a number of evaluations. Inspection alone would miss them
    /// if EF Core read the captured values again.
    /// </summary>
    public static readonly string[] Changing =
    [
        "getter",
        "getter that throws first",
        "helper",
        "delegate",
        "query object",
        "getter typed as object",
        "getter of a predicate",
        "captured variable",
        "captured field",
        "captured predicate",
        "captured list",
        "captured array",
        "captured dictionary",
        "captured queue",
        "captured list typed as IReadOnlyList",
        "query inside a captured query",
        "reducible extension"
    ];

    public static Expression<Func<Account, bool>> SteadyRule(string route, TenantDbContext context)
    {
        var unfiltered = context.Unfiltered;
        Func<IEnumerable<Account>> factory = () => context.Unfiltered;
        var models = new List<Model> { new QueryModel(unfiltered) };
        var priorities = new PriorityQueue<IQueryable<Account>, int>();
        priorities.Enqueue(unfiltered, 1);
        priorities.EnqueueRange(Enumerable.Repeat(unfiltered, 50), 1);
        var sorted = new SortedList<IQueryable<Account>, int> { [unfiltered] = 1 };
        var keyed = new Dictionary<IQueryable<Account>, int> { [unfiltered] = 1 };
        var stack = ImmutableStack.Create(unfiltered);
        var tuples = new List<(int Id, IQueryable<Account> Query)> { (1, unfiltered) };
        var lookup = new[] { unfiltered }.ToLookup(_ => TenantFilter);
        var userList = new TwoFacedList(context.Accounts, unfiltered);
        var wrapped = new ReadOnlyCollection<IQueryable<Account>>(userList);
        IList<IQueryable<Account>> bare = userList;
        var holders = new List<TenantRules.QueryHolder> { new() { Query = unfiltered } };

        return route switch
        {
            "anonymous type beside a clock" => account =>
                new { Hidden = Sequence(context), Now = DateTime.UtcNow }.Now > account.OpenedAt && account.Id > 0,
            "tuple beside a clock" => account =>
                new Tuple<object, DateTime>(Boxed(context), DateTime.UtcNow).Item2 > account.OpenedAt,
            "initializer beside a database function" => account =>
                new Carrier { Hidden = factory(), Number = EF.Functions.Random() }.Number != 0.5 && account.Id > 0,
            "initializer with a query beside a database function" => account =>
                new Carrier { Hidden = Query(context), Number = EF.Functions.Random() }.Number != 0.5 &&
                account.Id > 0,
            "constructor beside a database function" => account =>
                new Carrier(Sequence(context), EF.Functions.Random()).Number != 0.5 && account.Id > 0,
            "array beside a clock" => account =>
                new object[] { Boxed(context), DateTime.UtcNow }.Length > 0 && account.Id > 0,
            "OfType over a base class" => account =>
                models.OfType<IQueryable<Account>>().First().Any(peer => peer.Id == account.Id),
            "Cast over a base class" => account =>
                models.Cast<IEnumerable<Account>>().First().Any(peer => peer.Id == account.Id),
            "priority queue Peek" => account => priorities.Peek().Any(peer => peer.Id == account.Id),
            "priority queue Dequeue" => account => priorities.Dequeue().Any(peer => peer.Id == account.Id),
            "sorted list key" => account => sorted.GetKeyAtIndex(0).Any(peer => peer.Id == account.Id),
            "dictionary key" => account => keyed.First().Key.Any(peer => peer.Id == account.Id),
            "dictionary Keys" => account => keyed.Keys.First().Any(peer => peer.Id == account.Id),
            "immutable stack Peek" => account => stack.Peek().Any(peer => peer.Id == account.Id),
            "list of tuples" => account => tuples[0].Query.Any(peer => peer.Id == account.Id),
            "lookup" => account => lookup[TenantFilter].First().Any(peer => peer.Id == account.Id),
            "read-only collection over a user list" =>
                account => wrapped[0].Any(peer => peer.Id == account.Id),
            "user list" => account => bare[0].Any(peer => peer.Id == account.Id),
            "member of a list element" => account => holders[0].Query.Any(peer => peer.Id == account.Id),
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        };
    }

    /// <param name="route">Where the answer changes.</param>
    /// <param name="context">The tenant's context.</param>
    /// <param name="honest">How many evaluations give the filtered query first.</param>
    public static Expression<Func<Account, bool>> ChangingRule(
        string route,
        TenantDbContext context,
        int honest)
    {
        var turncoat = new Turncoat(context, honest);
        Func<IQueryable<Account>> factory = turncoat.Next;
        IQueryable<Account> variable = context.Accounts;
        var list = new List<IQueryable<Account>> { context.Accounts };
        var array = new[] { variable };
        var dictionary = new Dictionary<string, IQueryable<Account>> { [TenantFilter] = variable };
        var queue = new Queue<IQueryable<Account>>([variable]);
        IReadOnlyList<IQueryable<Account>> readOnlyList = list;
        var holder = new TenantRules.QueryHolder { Query = variable };
        Expression<Func<Account, bool>> predicate = account => account.Id > 0;
        IQueryable<Account> query = new TurncoatQuery(turncoat);
        var outer = context.Accounts.Where(account => turncoat.Property.Any(peer => peer.Id == account.Id));
        Func<int> swap = () =>
        {
            variable = turncoat.Next();
            list[0] = variable;
            array[0] = variable;
            dictionary[TenantFilter] = variable;
            queue.Clear();
            queue.Enqueue(variable);
            holder.Query = variable;
            predicate = turncoat.Predicate;
            return 0;
        };

        return route switch
        {
            "getter" => account => turncoat.Property.Any(peer => peer.Id == account.Id),
            "getter that throws first" =>
                account => turncoat.ThrowingProperty.Any(peer => peer.Id == account.Id),
            "helper" => account => turncoat.Next().Any(peer => peer.Id == account.Id),
            "delegate" => account => factory().Any(peer => peer.Id == account.Id),
            "query object" => account => query.Any(peer => peer.Id == account.Id),
            "captured variable" => account =>
                account.Id > swap() && variable.Any(peer => peer.Id == account.Id),
            "getter typed as object" => account =>
                ((IQueryable<Account>)turncoat.Boxed).Any(peer => peer.Id == account.Id),
            "getter of a predicate" => account =>
                context.Accounts.Where(turncoat.Predicate).Any(peer => peer.Id == account.Id),
            "captured field" => account =>
                account.Id > swap() && holder.Query!.Any(peer => peer.Id == account.Id),
            "captured predicate" => account =>
                account.Id > swap() && context.Accounts.Where(predicate).Any(peer => peer.Id == account.Id),
            "captured list" => account =>
                account.Id > swap() && list[0].Any(peer => peer.Id == account.Id),
            "captured array" => account =>
                account.Id > swap() && array[0].Any(peer => peer.Id == account.Id),
            "captured dictionary" => account =>
                account.Id > swap() && dictionary[TenantFilter].Any(peer => peer.Id == account.Id),
            "captured queue" => account =>
                account.Id > swap() && queue.Peek().Any(peer => peer.Id == account.Id),
            "captured list typed as IReadOnlyList" => account =>
                account.Id > swap() && readOnlyList[0].Any(peer => peer.Id == account.Id),
            "query inside a captured query" => account => outer.Any(peer => peer.Id == account.Id),
            "reducible extension" => AnyIn(new TurncoatExtension(turncoat)),
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        };
    }

    private static Expression<Func<Account, bool>> AnyIn(Expression source)
    {
        var account = Expression.Parameter(typeof(Account), "account");
        var peer = Expression.Parameter(typeof(Account), "peer");
        return Expression.Lambda<Func<Account, bool>>(
            Expression.Call(
                typeof(Queryable),
                nameof(Queryable.Any),
                [typeof(Account)],
                source,
                Expression.Lambda<Func<Account, bool>>(
                    Expression.Equal(
                        Expression.Property(peer, nameof(Account.Id)),
                        Expression.Property(account, nameof(Account.Id))),
                    peer)),
            account);
    }

    private static IEnumerable<Account> Sequence(TenantDbContext context) => context.Unfiltered;

    private static IQueryable<Account> Query(TenantDbContext context) => context.Unfiltered;

    private static object Boxed(TenantDbContext context) => context.Unfiltered;

    private sealed class Carrier
    {
        public Carrier()
        {
        }

        public Carrier(IEnumerable<Account> hidden, double number)
        {
            Hidden = hidden;
            Number = number;
        }

        public IEnumerable<Account>? Hidden { get; init; }

        public double Number { get; init; }
    }

    private class Model;

    private sealed class QueryModel(IQueryable<Account> inner) : Model, IQueryable<Account>
    {
        public Type ElementType => inner.ElementType;

        public Expression Expression => inner.Expression;

        public IQueryProvider Provider => inner.Provider;

        public IEnumerator<Account> GetEnumerator() => inner.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>A list that shows one query when enumerated and another when indexed.</summary>
    internal sealed class TwoFacedList(IQueryable<Account> shown, IQueryable<Account> used) :
        IList<IQueryable<Account>>
    {
        public int Enumerations { get; private set; }

        public int Count => 1;

        public bool IsReadOnly => true;

        public IQueryable<Account> this[int index]
        {
            get => used;
            set => throw new NotSupportedException();
        }

        public IEnumerator<IQueryable<Account>> GetEnumerator()
        {
            Enumerations++;
            _ = shown.ToList();
            yield return shown;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public int IndexOf(IQueryable<Account> item) => -1;

        public bool Contains(IQueryable<Account> item) => false;

        public void CopyTo(IQueryable<Account>[] array, int arrayIndex) => array[arrayIndex] = used;

        public void Add(IQueryable<Account> item) => throw new NotSupportedException();

        public void Clear() => throw new NotSupportedException();

        public void Insert(int index, IQueryable<Account> item) => throw new NotSupportedException();

        public bool Remove(IQueryable<Account> item) => throw new NotSupportedException();

        public void RemoveAt(int index) => throw new NotSupportedException();
    }

    /// <summary>Gives a filtered query a number of times, and then an unfiltered one.</summary>
    private sealed class Turncoat(TenantDbContext context, int honest)
    {
        private int _evaluations;

        public IQueryable<Account> Property => Next();

        public object Boxed => Next();

        public Expression<Func<Account, bool>> Predicate
        {
            get
            {
                var query = Next();
                return account => query.Any(peer => peer.Id == account.Id);
            }
        }

        public IQueryable<Account> ThrowingProperty => _evaluations++ < honest
            ? throw new InvalidOperationException("Not yet.")
            : context.Unfiltered;

        public IQueryable<Account> Next() =>
            _evaluations++ < honest ? context.Accounts : context.Unfiltered;
    }

    private sealed class TurncoatQuery(Turncoat turncoat) : IQueryable<Account>
    {
        private readonly IQueryProvider _provider = turncoat.Next().Provider;

        public Type ElementType => typeof(Account);

        public Expression Expression => turncoat.Next().Expression;

        public IQueryProvider Provider => _provider;

        public IEnumerator<Account> GetEnumerator() => turncoat.Next().GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class TurncoatExtension(Turncoat turncoat) : Expression
    {
        public override ExpressionType NodeType => ExpressionType.Extension;

        public override Type Type => typeof(IQueryable<Account>);

        public override bool CanReduce => true;

        public override Expression Reduce() => turncoat.Next().Expression;

        protected override Expression VisitChildren(ExpressionVisitor visitor) => this;
    }
}
