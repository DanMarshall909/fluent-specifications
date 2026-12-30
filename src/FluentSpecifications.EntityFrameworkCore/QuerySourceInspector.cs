using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;

namespace FluentSpecifications.EntityFrameworkCore;

/// <summary>
/// Finds <c>IgnoreQueryFilters</c> where an expression can bring it into a query, and query
/// sources that cannot be checked for it. One such call removes global query filters from the
/// whole query, including the outer one.
/// </summary>
/// <remarks>
/// This predicts what EF Core will do, so it is best effort. <see cref="QueryFilterInterceptor"/>
/// checks what EF Core did and is what the guarantee rests on.
///
/// EF Core replaces a captured query with its expression, so captured values are read and
/// searched as well. Methods and delegates in the expression are never run: running them could
/// execute commands, and they could answer differently when EF Core runs them again. Their
/// results are therefore refused wherever EF Core could use them as a query.
///
/// EF Core would also read captured values again. <see cref="CapturedValuePinner"/> prevents that by
/// putting the inspected values into the expression.
/// </remarks>
internal sealed class QuerySourceInspector : ExpressionVisitor
{
    // Captured data is normally flat. Beyond these limits its contents count as unknown.
    private const int DeepestValue = 64;
    private const int MostValues = 10_000;

    /// <summary>What is known about a value, from best to worst.</summary>
    private enum Knowledge
    {
        /// <summary>Neither the value nor its elements hide an unchecked query.</summary>
        Checked,

        /// <summary>The value is not a query, but its elements or members could be.</summary>
        ContentsUnknown,

        /// <summary>The value could be an unchecked query.</summary>
        Unknown
    }

    private readonly DbContext _context;
    private readonly CapturedValueReader _reader = new();
    private readonly ValueSnapshots _snapshots = new();
    private readonly CapturedValuePinner _pinner;
    private readonly Dictionary<object, Knowledge> _values = new(ReferenceEqualityComparer.Instance);

    // Parameters that stand for rows. An expression without them is evaluated by EF Core
    // before translation, and the value it finds becomes part of the query.
    private readonly HashSet<ParameterExpression> _rows = [];
    private bool _isEvaluated;
    private int _depth;

    /// <param name="context">The context that will run the query.</param>
    public QuerySourceInspector(DbContext context)
    {
        _context = context;
        _pinner = new CapturedValuePinner(this, _reader, _snapshots);
    }

    /// <summary>A call to <c>IgnoreQueryFilters</c> was found.</summary>
    public bool IgnoresQueryFilters { get; private set; }

    /// <summary>Describes the first source that cannot be checked, if there is one.</summary>
    public string? UninspectableSource { get; private set; }

    /// <summary>
    /// Inspects a rule or sort and gives the expression to use in its place, which holds the captured
    /// values that were inspected.
    /// </summary>
    public TLambda InspectAndPin<TLambda>(TLambda expression)
        where TLambda : LambdaExpression
    {
        var reduced = _snapshots.Reduce(expression);
        Inspect(reduced);
        return IgnoresQueryFilters ? expression : (TLambda)_pinner.Visit(reduced)!;
    }

    /// <summary>Whether nothing hides in the value or its elements. Checks it if that is still to do.</summary>
    public bool IsChecked(object value) =>
        CheckValue(value) == Knowledge.Checked && !IgnoresQueryFilters;

    /// <summary>The inspected elements of a collection, or null when they are not known.</summary>
    public IReadOnlyList<object?>? Elements(IEnumerable sequence) => _snapshots.Elements(sequence, MostValues);

    /// <summary>Refuses a source that could change after it was inspected.</summary>
    public void Reject(Expression source) => UninspectableSource ??= Describe(source);

    private void Inspect(Expression expression)
    {
        // Look for a visible call first, before any property is read.
        var finder = new IgnoreQueryFiltersFinder();
        finder.Visit(expression);
        IgnoresQueryFilters |= finder.IgnoresQueryFilters;

        // The expression is a separate tree: whether its surroundings are evaluated is irrelevant.
        var wasEvaluated = _isEvaluated;
        _isEvaluated = false;
        Visit(expression);
        _isEvaluated = wasEvaluated;
    }

    public override Expression? Visit(Expression? node)
    {
        if (node is null || IgnoresQueryFilters)
        {
            return node;
        }

        if (_isEvaluated || node is LambdaExpression || node.NodeType == ExpressionType.Quote || UsesRows(node))
        {
            return base.Visit(node);
        }

        if (QueryCarrier.CanBeQuery(node.Type))
        {
            Require(node);
        }

        _isEvaluated = true;
        base.Visit(node);
        _isEvaluated = false;
        return node;
    }

    protected override Expression VisitConstant(ConstantExpression node)
    {
        CheckValue(node.Value);
        return node;
    }

    protected override Expression VisitMember(MemberExpression node)
    {
        if (!CapturedValueReader.IsCaptured(node))
        {
            return base.VisitMember(node);
        }

        if (QueryCarrier.CanCarryQuery(node.Type))
        {
            Check(node);
        }

        return node;
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (IsOperator(node.Method))
        {
            // EF Core can translate an operator even where it could evaluate it, and then it
            // uses the operator's source as a query.
            RequireQueries(Sources(node));
        }
        else if (QueryCarrier.IsQuery(node.Type))
        {
            Require(node);
        }

        return base.VisitMethodCall(node);
    }

    protected override Expression VisitInvocation(InvocationExpression node)
    {
        if (QueryCarrier.IsQuery(node.Type))
        {
            Require(node);
        }

        return base.VisitInvocation(node);
    }

    // EF Core evaluates the arguments one by one when another argument must run in the database.
    protected override Expression VisitNew(NewExpression node)
    {
        RequireQueries(node.Arguments);
        return base.VisitNew(node);
    }

    protected override Expression VisitNewArray(NewArrayExpression node)
    {
        RequireQueries(node.Expressions);
        return base.VisitNewArray(node);
    }

    protected override MemberAssignment VisitMemberAssignment(MemberAssignment node)
    {
        RequireQueries([node.Expression]);
        return base.VisitMemberAssignment(node);
    }

    protected override Expression VisitLambda<TDelegate>(Expression<TDelegate> node)
    {
        // The parameters of a function that is evaluated in memory are elements, not rows.
        var added = _isEvaluated ? [] : node.Parameters.Where(_rows.Add).ToArray();
        var removed = _isEvaluated ? node.Parameters.Where(_rows.Remove).ToArray() : [];
        base.VisitLambda(node);
        _rows.ExceptWith(added);
        _rows.UnionWith(removed);
        return node;
    }

    protected override Expression VisitUnary(UnaryExpression node)
    {
        if (node.NodeType != ExpressionType.Quote)
        {
            return base.VisitUnary(node);
        }

        // A quoted lambda stays an expression, so EF Core processes its body in its own right.
        var wasEvaluated = _isEvaluated;
        _isEvaluated = false;
        base.VisitUnary(node);
        _isEvaluated = wasEvaluated;
        return node;
    }

    protected override Expression VisitExtension(Expression node)
    {
        if (node.CanReduce)
        {
            Visit(node.ReduceAndCheck());
            return node;
        }

        return base.VisitExtension(node);
    }

    private void RequireQueries(IEnumerable<Expression> sources)
    {
        foreach (var source in sources.Where(source => QueryCarrier.CanBeQuery(source.Type)))
        {
            Require(source);
        }
    }

    private void Require(Expression source)
    {
        if (Check(source) == Knowledge.Unknown)
        {
            Reject(source);
        }
    }

    private Knowledge Check(Expression node)
    {
        if (!QueryCarrier.CanCarryQuery(node.Type))
        {
            return Knowledge.Checked;
        }

        if (_reader.TryRead(node, out var value, out var failure))
        {
            return CheckValue(value);
        }

        if (failure is not null)
        {
            // EF Core will get the exception and not a query.
            return Knowledge.Checked;
        }

        return node switch
        {
            // The sources of the enclosing operator say what an element can be.
            ParameterExpression or DefaultExpression or LambdaExpression => Knowledge.Checked,
            QueryRootExpression => Knowledge.Checked,
            MethodCallExpression call => CheckCall(call),
            InvocationExpression { Expression: LambdaExpression lambda } invocation =>
                Worst(invocation.Arguments.Append(lambda.Body)),
            UnaryExpression { NodeType: ExpressionType.Quote } => Knowledge.Checked,
            UnaryExpression { Method: null } cast => CheckCast(cast),
            BinaryExpression { NodeType: ExpressionType.Coalesce } coalesce =>
                Worst([coalesce.Left, coalesce.Right]),
            BinaryExpression { NodeType: ExpressionType.ArrayIndex } element =>
                Element(element, Check(element.Left)),
            ConditionalExpression conditional => Worst([conditional.IfTrue, conditional.IfFalse]),
            NewArrayExpression { NodeType: ExpressionType.NewArrayInit } array =>
                Contents(Worst(array.Expressions)),
            NewArrayExpression => Knowledge.Checked,
            ListInitExpression list => CheckNew(
                list.NewExpression,
                list.Initializers.SelectMany(initializer => initializer.Arguments)),
            NewExpression created => CheckNew(created, []),
            MemberInitExpression created => CheckNew(created.NewExpression, [], isPlain: false),
            { CanReduce: true, NodeType: ExpressionType.Extension } => Check(node.ReduceAndCheck()),
            _ when UsesRows(node) && node is MemberExpression => Knowledge.Checked,
            _ => Unchecked(node.Type)
        };
    }

    private Knowledge CheckCall(MethodCallExpression call)
    {
        if (!IsOperator(call.Method))
        {
            // EF Core translates a mapped function by name and never calls the method.
            return _context.Model.FindDbFunction(call.Method) is null
                ? Unchecked(call.Type)
                : Knowledge.Checked;
        }

        if (call.Method.Name is nameof(Enumerable.Cast) or nameof(Enumerable.OfType) &&
            !QueryCarrier.ElementsCanCarryQuery(call.Arguments[0].Type) &&
            QueryCarrier.ElementsCanCarryQuery(call.Type))
        {
            // The elements were not searched, because their declared type did not call for it.
            return Knowledge.ContentsUnknown;
        }

        var sources = Worst(Sources(call));
        var functions = Contents(Worst(Operands(call).Where(IsFunction).Select(FunctionResult)));
        var worst = Max(sources, functions);
        if (worst == Knowledge.Checked)
        {
            return Knowledge.Checked;
        }

        if (call.Method.DeclaringType == typeof(Enumerable) && !ReturnsSourceOrElement(call.Method))
        {
            // The operator builds a new sequence, so only its elements can be unknown.
            return QueryCarrier.ElementsCanCarryQuery(call.Type) ? Knowledge.ContentsUnknown : Knowledge.Checked;
        }

        return sources == Knowledge.Unknown ? Knowledge.Unknown : Element(call, worst);
    }

    // A function that is not written in the rule cannot be read, so only its type says what it returns.
    private Knowledge FunctionResult(Expression function) =>
        (function is UnaryExpression { NodeType: ExpressionType.Quote } quote ? quote.Operand : function) switch
        {
            LambdaExpression lambda => Check(lambda.Body),
            _ when typeof(Expression).IsAssignableFrom(function.Type) => Check(function),
            _ => QueryCarrier.CanCarryQuery(function.Type) ? Knowledge.ContentsUnknown : Knowledge.Checked
        };

    private Knowledge CheckCast(UnaryExpression cast)
    {
        // A cast to a more specific type gives up what the declared type said.
        return cast.Type.IsAssignableFrom(cast.Operand.Type) ? Check(cast.Operand) : Unchecked(cast.Type);
    }

    private Knowledge CheckNew(NewExpression created, IEnumerable<Expression> items, bool isPlain = true)
    {
        // The runtime type is known exactly here, so only the contents can be in doubt.
        if (QueryCarrier.IsQuery(created.Type))
        {
            return Knowledge.Unknown;
        }

        return isPlain && IsFrameworkCollection(created.Type)
            ? Contents(Worst(created.Arguments.Concat(items)))
            : Knowledge.ContentsUnknown;
    }

    private Knowledge CheckValue(object? value)
    {
        if (value is null or string || IgnoresQueryFilters)
        {
            return Knowledge.Checked;
        }

        // The entry is there before the contents are visited, so that cycles end.
        if (!_values.TryAdd(value, Knowledge.Checked))
        {
            return _values[value];
        }

        if (_depth == DeepestValue || _values.Count > MostValues)
        {
            return _values[value] = Unchecked(value.GetType(), value is IQueryable or Expression);
        }

        _depth++;
        var knowledge = value switch
        {
            IQueryable query => CheckQuery(query),
            Expression expression => CheckExpression(expression),
            Delegate function => Unchecked(function.GetType()),
            IEnumerable sequence when QueryCarrier.ElementsCanCarryQuery(value.GetType()) =>
                CheckElements(sequence),
            IEnumerable => Knowledge.Checked,

            // Its operators, such as PriorityQueue.Peek, can hand out what it holds.
            _ => Contents(Unchecked(value.GetType()))
        };
        _depth--;
        return _values[value] = knowledge;
    }

    private Knowledge CheckQuery(IQueryable query)
    {
        if (_snapshots.Read(query) is not { } snapshot)
        {
            return Knowledge.Unknown;
        }

        Inspect(snapshot.Expression);
        var isDatabaseQuery = snapshot.Provider is IAsyncQueryProvider;
        return !isDatabaseQuery && QueryCarrier.ElementsCanCarryQuery(query.GetType())
            ? Knowledge.ContentsUnknown
            : Knowledge.Checked;
    }

    private Knowledge CheckExpression(Expression expression)
    {
        Inspect(_snapshots.Reduce(expression));
        return Knowledge.Checked;
    }

    private Knowledge CheckElements(IEnumerable sequence)
    {
        // Enumerating anything but a collection that owns its elements could run user code or a query.
        if (sequence is not Array && !OwnsItsElements(sequence))
        {
            return Knowledge.ContentsUnknown;
        }

        if (Elements(sequence) is not { } elements)
        {
            return Knowledge.ContentsUnknown;
        }

        var worst = Knowledge.Checked;
        foreach (var element in elements)
        {
            worst = Max(worst, CheckValue(element));
            if (_values.Count > MostValues)
            {
                return Knowledge.ContentsUnknown;
            }
        }

        // The elements of a collection that cannot be copied could change before EF Core reads them.
        return CollectionCopy.IsPossible(sequence.GetType()) ? Contents(worst) : Knowledge.ContentsUnknown;
    }

    private bool UsesRows(Expression node)
    {
        var finder = new RowFinder(_rows);
        finder.Visit(node);
        return finder.Found;
    }

    private Knowledge Worst(IEnumerable<Expression> nodes) => Worst(nodes.Select(Check));

    private static Knowledge Worst(IEnumerable<Knowledge> all) => all.Aggregate(Knowledge.Checked, Max);

    private static Knowledge Max(Knowledge left, Knowledge right) => left > right ? left : right;

    private static Knowledge Contents(Knowledge elements) =>
        elements == Knowledge.Checked ? Knowledge.Checked : Knowledge.ContentsUnknown;

    private static Knowledge Element(Expression element, Knowledge source) =>
        source == Knowledge.Checked ? Knowledge.Checked : Unchecked(element.Type);

    private static Knowledge Unchecked(Type type) => Unchecked(type, QueryCarrier.CanBeQuery(type));

    private static Knowledge Unchecked(Type type, bool canBeQuery) =>
        canBeQuery ? Knowledge.Unknown
        : QueryCarrier.CanCarryQuery(type) ? Knowledge.ContentsUnknown
        : Knowledge.Checked;

    private static IEnumerable<Expression> Operands(MethodCallExpression call) =>
        call.Object is null ? call.Arguments : call.Arguments.Prepend(call.Object);

    // The operands whose value or elements the result can contain. The other operands of an
    // EF Core extension, such as SQL and its parameters, are never used as a query.
    private static IEnumerable<Expression> Sources(MethodCallExpression call) =>
        IsEntityFrameworkExtension(call.Method.DeclaringType!)
            ? call.Arguments.Take(1)
            : Operands(call).Where(operand => !IsFunction(operand));

    private static bool IsFunction(Expression operand) =>
        operand is LambdaExpression ||
        typeof(LambdaExpression).IsAssignableFrom(operand.Type) ||
        typeof(Delegate).IsAssignableFrom(operand.Type);

    // Operators only pass on, reorder, or compose what they are given.
    private static bool IsOperator(MethodInfo method) =>
        method.DeclaringType is { } type &&
        (type == typeof(Enumerable) ||
            type == typeof(Queryable) ||
            IsEntityFrameworkExtension(type) ||
            IsFrameworkCollection(type) ||
            (type.IsGenericType &&
                type.GetGenericTypeDefinition() == typeof(DbSet<>) &&
                method.Name == nameof(DbSet<>.AsQueryable)));

    private static bool IsEntityFrameworkExtension(Type type) =>
        type is { IsAbstract: true, IsSealed: true } &&
        type.Assembly.GetName() is { Name: { } name } assembly &&
        (name == EntityFramework.Name ||
            name.StartsWith($"{EntityFramework.Name}.", StringComparison.Ordinal)) &&
        PublicKey(assembly) == PublicKey(EntityFramework);

    /// <summary>The type belongs to EF Core or to the framework, and not to the application.</summary>
    public static bool IsPlatformType(Type type) =>
        type.Assembly == typeof(DbContext).Assembly || IsFrameworkType(type);

    private static bool IsFrameworkCollection(Type type) =>
        type.Namespace?.StartsWith(typeof(IEnumerable).Namespace!, StringComparison.Ordinal) == true &&
        IsFrameworkType(type);

    private static bool IsFrameworkType(Type type) =>
        type.Assembly.GetName() is { Name: { } name } assembly &&
        name.StartsWith($"{nameof(System)}.", StringComparison.Ordinal) &&
        FrameworkKeys.Contains(PublicKey(assembly));

    // The wrappers in ObjectModel, BlockingCollection, and the non-generic collections can all
    // enumerate a collection that someone else wrote.
    private static bool OwnsItsElements(IEnumerable sequence)
    {
        var type = sequence.GetType();
        return type.IsGenericType &&
            IsFrameworkCollection(type) &&
            type.Namespace != typeof(Collection<>).Namespace &&
            type.GetGenericTypeDefinition() != typeof(BlockingCollection<>) &&
            type.GetInterfaces().Any(candidate =>
                candidate == typeof(ICollection) ||
                (candidate.IsGenericType &&
                    candidate.GetGenericTypeDefinition() == typeof(IReadOnlyCollection<>)));
    }

    private static string PublicKey(AssemblyName assembly) =>
        Convert.ToHexString(assembly.GetPublicKeyToken() ?? []);

    private static bool ReturnsSourceOrElement(MethodInfo method) =>
        method.Name is nameof(Enumerable.AsEnumerable) or nameof(Enumerable.Cast) or nameof(Enumerable.OfType) ||
        (method.IsGenericMethod && method.GetGenericMethodDefinition().ReturnType.IsGenericParameter);

    private static string Describe(Expression source) => source switch
    {
        MethodCallExpression call when IsOperator(call.Method) && Operands(call).FirstOrDefault() is { } first =>
            Describe(first),
        MethodCallExpression call => $"'{call.Method.DeclaringType?.Name}.{call.Method.Name}'",
        InvocationExpression => "a delegate",
        UnaryExpression cast => Describe(cast.Operand),
        MemberExpression member => $"'{member.Member.DeclaringType?.Name}.{member.Member.Name}'",
        _ => $"a value of type '{source.Type.Name}'"
    };

    private static readonly AssemblyName EntityFramework = typeof(DbContext).Assembly.GetName();

    // The framework signs its assemblies with several keys. These types cover the ones that hold
    // collections.
    private static readonly HashSet<string> FrameworkKeys =
    [
        .. new[]
        {
            typeof(List<>),
            typeof(PriorityQueue<,>),
            typeof(ConcurrentDictionary<,>),
            typeof(BlockingCollection<>),
            typeof(ImmutableArray<>)
        }.Select(type => PublicKey(type.Assembly.GetName()))
    ];

    private sealed class RowFinder(IReadOnlySet<ParameterExpression> rows) : ExpressionVisitor
    {
        private readonly List<ParameterExpression> _declared = [];

        public bool Found { get; private set; }

        public override Expression? Visit(Expression? node) => Found ? node : base.Visit(node);

        protected override Expression VisitLambda<TDelegate>(Expression<TDelegate> node)
        {
            _declared.AddRange(node.Parameters);
            Visit(node.Body);
            _declared.RemoveRange(_declared.Count - node.Parameters.Count, node.Parameters.Count);
            return node;
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            Found |= rows.Contains(node) && !_declared.Contains(node);
            return node;
        }

        protected override Expression VisitExtension(Expression node)
        {
            if (node.CanReduce)
            {
                Visit(node.ReduceAndCheck());
                return node;
            }

            return base.VisitExtension(node);
        }
    }
}
