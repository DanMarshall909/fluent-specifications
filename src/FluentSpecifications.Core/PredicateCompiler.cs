using System.Collections.Concurrent;
using System.Linq.Expressions;

namespace FluentSpecifications;

/// <summary>
/// Compiles a rule's predicate, reusing the compiled form of any predicate with the same
/// shape. A rule property builds a new expression tree every time it is read, and
/// compiling one costs tens of microseconds, so without this a rule read directly from
/// its catalog would be compiled on every access.
/// </summary>
/// <remarks>
/// Two predicates have the same shape when they differ only in the objects they hold:
/// the values a lambda captured, and constants that are not simple literals. Those are
/// handed to the compiled form each time, so a rule still reads its own captured values
/// when it is evaluated. A predicate with a node this does not recognise is compiled on
/// its own.
/// </remarks>
internal static class PredicateCompiler
{
    public static Func<T, bool> Compile<T>(Expression<Func<T, bool>> predicate)
    {
        var reader = ShapeReader.ForThisThread;
        if (!reader.TryRead(predicate))
        {
            return predicate.Compile();
        }

        return Compiled<T>.For(predicate, reader).Bind(reader.HeldValues());
    }

    /// <summary>The compiled form of every predicate with one shape.</summary>
    private sealed class Compiled<T>
    {
        // A program has as many shapes as it has rule definitions. The limit only
        // matters to one that builds predicates with ever-changing literals.
        private const int MostShapesKept = 4096;

        private static readonly ConcurrentDictionary<Shape, Compiled<T>> Known = new();

        private readonly Func<T, bool>? _withoutHeldValues;
        private readonly Func<object?[], T, bool>? _withHeldValues;

        private Compiled(Expression<Func<T, bool>> predicate, IReadOnlyList<ConstantExpression> held)
        {
            if (held.Count == 0)
            {
                _withoutHeldValues = predicate.Compile();
                return;
            }

            var values = Expression.Parameter(typeof(object?[]));
            var body = new HeldValueReplacer(held, values).Visit(predicate.Body);
            _withHeldValues = Expression
                .Lambda<Func<object?[], T, bool>>(body, values, predicate.Parameters[0])
                .Compile();
        }

        public static Compiled<T> For(Expression<Func<T, bool>> predicate, ShapeReader reader)
        {
            if (Known.TryGetValue(reader.Shape, out var known))
            {
                return known;
            }

            var compiled = new Compiled<T>(predicate, reader.HeldConstants);

            return Known.Count < MostShapesKept
                ? Known.GetOrAdd(reader.Shape.Copy(), compiled)
                : compiled;
        }

        public Func<T, bool> Bind(object?[] heldValues) =>
            _withoutHeldValues ?? new Bound(_withHeldValues!, heldValues).Matches;

        private sealed class Bound(Func<object?[], T, bool> predicate, object?[] heldValues)
        {
            public bool Matches(T candidate) => predicate(heldValues, candidate);
        }
    }

    /// <summary>Rewrites each held constant to read its value from the array passed in.</summary>
    private sealed class HeldValueReplacer(
        IReadOnlyList<ConstantExpression> held,
        ParameterExpression values) : ExpressionVisitor
    {
        private readonly Dictionary<ConstantExpression, int> _positions = Positions(held);

        protected override Expression VisitConstant(ConstantExpression node) =>
            _positions.TryGetValue(node, out var position)
                ? Expression.Convert(
                    Expression.ArrayIndex(values, Expression.Constant(position)),
                    node.Type)
                : node;

        // The reader holds each constant node once, however often it appears.
        private static Dictionary<ConstantExpression, int> Positions(IReadOnlyList<ConstantExpression> held)
        {
            var positions = new Dictionary<ConstantExpression, int>(ReferenceEqualityComparer.Instance);
            for (var position = 0; position < held.Count; position++)
            {
                positions.Add(held[position], position);
            }

            return positions;
        }
    }

    /// <summary>
    /// What two predicates must have in common to share a compiled form: every node,
    /// type, member and literal, in the order a walk of the tree meets them.
    /// </summary>
    private sealed class Shape : IEquatable<Shape>
    {
        private object?[] _parts;
        private int _count;
        private int _hash;

        public Shape(int capacity)
        {
            _parts = new object?[capacity];
        }

        public void Clear()
        {
            // Cleared so that this thread's reader does not keep a rule's types alive.
            Array.Clear(_parts, 0, _count);
            _count = 0;
            _hash = 0;
        }

        public void Add(object? part)
        {
            if (_count == _parts.Length)
            {
                Array.Resize(ref _parts, _parts.Length * 2);
            }

            _parts[_count++] = part;
            _hash = HashCode.Combine(_hash, part);
        }

        public Shape Copy()
        {
            var copy = new Shape(_count);
            Array.Copy(_parts, copy._parts, _count);
            copy._count = _count;
            copy._hash = _hash;
            return copy;
        }

        public bool Equals(Shape? other)
        {
            if (other is null || other._count != _count || other._hash != _hash)
            {
                return false;
            }

            for (var index = 0; index < _count; index++)
            {
                if (!Equals(_parts[index], other._parts[index]))
                {
                    return false;
                }
            }

            return true;
        }

        public override bool Equals(object? obj) => Equals(obj as Shape);

        public override int GetHashCode() => _hash;
    }

    /// <summary>
    /// Walks a predicate once, recording its shape and the constants it holds. Each
    /// thread reuses one reader, so reading a predicate that is already compiled
    /// allocates nothing but the values it hands over.
    /// </summary>
    private sealed class ShapeReader
    {
        private const int InitialShapeCapacity = 64;
        private const int SmallNumbers = 256;

        // Marks an optional part that is absent, so that it cannot be mistaken for
        // a literal null, which is a part of the shape in its own right.
        private static readonly object Absent = new();

        private static readonly object[] BoxedSmallNumbers = BoxSmallNumbers();

        [ThreadStatic]
        private static ShapeReader? t_reader;

        private readonly List<ConstantExpression> _held = [];
        private readonly List<ParameterExpression> _parametersInScope = [];
        private bool _recognised;

        public static ShapeReader ForThisThread => t_reader ??= new ShapeReader();

        public Shape Shape { get; } = new(InitialShapeCapacity);

        public IReadOnlyList<ConstantExpression> HeldConstants => _held;

        public bool TryRead(LambdaExpression predicate)
        {
            Shape.Clear();
            _held.Clear();
            _parametersInScope.Clear();
            _recognised = true;

            Read(predicate);

            return _recognised;
        }

        public object?[] HeldValues()
        {
            if (_held.Count == 0)
            {
                return [];
            }

            var values = new object?[_held.Count];
            for (var index = 0; index < values.Length; index++)
            {
                values[index] = _held[index].Value;
            }

            return values;
        }

        private static object[] BoxSmallNumbers()
        {
            var boxed = new object[SmallNumbers];
            for (var number = 0; number < boxed.Length; number++)
            {
                boxed[number] = number;
            }

            return boxed;
        }

        private void Add(object? part) => Shape.Add(part);

        private void AddOptional(object? part) => Shape.Add(part ?? Absent);

        private void AddNumber(int number) =>
            Shape.Add((uint)number < SmallNumbers ? BoxedSmallNumbers[number] : number);

        private void AddFlag(bool flag) => AddNumber(flag ? 1 : 0);

        private void ReadOptional(Expression? expression)
        {
            if (expression is null)
            {
                Add(Absent);
                return;
            }

            Read(expression);
        }

        private void ReadAll(IReadOnlyList<Expression> expressions)
        {
            AddNumber(expressions.Count);
            for (var index = 0; index < expressions.Count; index++)
            {
                Read(expressions[index]);
            }
        }

        // Every node writes its kind and type first and then a fixed sequence of parts,
        // with a count before anything that varies in number. Two trees therefore
        // produce the same sequence only when they are the same tree.
        private void Read(Expression expression)
        {
            if (!_recognised)
            {
                return;
            }

            AddNumber((int)expression.NodeType);
            Add(expression.Type);

            switch (expression)
            {
                case LambdaExpression lambda:
                    ReadLambda(lambda);
                    break;
                case ParameterExpression parameter:
                    ReadParameter(parameter);
                    break;
                case ConstantExpression constant:
                    ReadConstant(constant);
                    break;
                case MemberExpression member:
                    Add(member.Member);
                    ReadOptional(member.Expression);
                    break;
                case MethodCallExpression call:
                    Add(call.Method);
                    ReadOptional(call.Object);
                    ReadAll(call.Arguments);
                    break;
                case UnaryExpression unary:
                    AddOptional(unary.Method);
                    Read(unary.Operand);
                    break;
                case BinaryExpression binary:
                    AddOptional(binary.Method);
                    AddFlag(binary.IsLiftedToNull);
                    Read(binary.Left);
                    Read(binary.Right);
                    ReadOptional(binary.Conversion);
                    break;
                case ConditionalExpression conditional:
                    Read(conditional.Test);
                    Read(conditional.IfTrue);
                    Read(conditional.IfFalse);
                    break;
                case TypeBinaryExpression typeTest:
                    Add(typeTest.TypeOperand);
                    Read(typeTest.Expression);
                    break;
                case NewExpression creation:
                    AddOptional(creation.Constructor);
                    ReadAll(creation.Arguments);
                    break;
                case NewArrayExpression array:
                    ReadAll(array.Expressions);
                    break;
                case InvocationExpression invocation:
                    Read(invocation.Expression);
                    ReadAll(invocation.Arguments);
                    break;
                case IndexExpression index:
                    AddOptional(index.Indexer);
                    ReadOptional(index.Object);
                    ReadAll(index.Arguments);
                    break;
                case DefaultExpression:
                    break;
                default:
                    _recognised = false;
                    break;
            }
        }

        private void ReadLambda(LambdaExpression lambda)
        {
            var outerParameters = _parametersInScope.Count;

            AddNumber(lambda.Parameters.Count);
            foreach (var parameter in lambda.Parameters)
            {
                Add(parameter.Type);
                AddFlag(parameter.IsByRef);
                _parametersInScope.Add(parameter);
            }

            Read(lambda.Body);

            _parametersInScope.RemoveRange(outerParameters, _parametersInScope.Count - outerParameters);
        }

        // A parameter is identified by where it was declared, not by its name, so
        // that two lambdas written with different parameter names share a shape.
        private void ReadParameter(ParameterExpression parameter)
        {
            var declared = _parametersInScope.LastIndexOf(parameter);
            if (declared < 0)
            {
                _recognised = false;
                return;
            }

            AddNumber(declared);
        }

        private void ReadConstant(ConstantExpression constant)
        {
            if (IsLiteral(constant))
            {
                Add(constant.Value);
                return;
            }

            // One constant node can appear in a tree more than once. Its appearances
            // share a value, which two separate constants need not, so a tree that
            // repeats a node has a different shape from one that does not.
            var held = _held.IndexOf(constant);
            if (held >= 0)
            {
                AddNumber(held);
                return;
            }

            Add(Absent);
            _held.Add(constant);
        }

        // A literal is part of the shape only when equal values always behave alike.
        // That rules out floating point, where 0 equals -0, and decimal, where 1.0
        // equals 1.00. It also rules out anything a predicate can tell apart by
        // reference: text, and a number boxed as an object. Like captured objects,
        // those are held and handed over instead.
        private static bool IsLiteral(ConstantExpression constant) => constant.Value switch
        {
            null => true,
            bool or char or Enum => constant.Type.IsValueType,
            sbyte or byte or short or ushort or int or uint or long or ulong => constant.Type.IsValueType,
            _ => false
        };
    }
}
