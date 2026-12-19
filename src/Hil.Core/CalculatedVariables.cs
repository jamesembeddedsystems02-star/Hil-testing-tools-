using System.Globalization;
using System.Text.RegularExpressions;

namespace Hil.Core;

/// <summary>
/// A user-defined derived signal, like a ControlDesk calculated variable. It is evaluated on read from
/// other model variables, appears under <c>Calculated/&lt;Name&gt;</c> and can be used by instruments,
/// the Recorder, triggers and Automation like any measurement. Variable references are written in
/// square brackets: <c>[Plant/EgoSpeed] - [Environment/LeadSpeed]</c>.
/// </summary>
public sealed record CalculatedVariableDefinition(string Name, string Expression, string Unit = "",
    double Min = -1000, double Max = 1000, string Description = "")
{
    public const string Prefix = "Calculated/";
    public const string ValidityPrefix = "CalculatedValidity/";
    public string Path => Prefix + Name;
    public string ValidityPath => ValidityPrefix + Name;
    public static bool IsManagedPath(string path) => path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) || path.StartsWith(ValidityPrefix, StringComparison.OrdinalIgnoreCase);
    static readonly Regex NamePattern = new("^[A-Za-z_][A-Za-z0-9_]{0,63}$", RegexOptions.CultureInvariant);

    /// <summary>Structural validation without a variable registry (used when a project file is read).</summary>
    public void ValidateShape()
    {
        if (Name is null || !NamePattern.IsMatch(Name))
            throw new ArgumentException($"Calculated variable name '{Name}' must start with a letter or underscore and use only letters, digits and underscores (max 64).");
        if (Expression is null || Expression.Trim().Length == 0 || Expression.Length > 1000)
            throw new ArgumentException($"Calculated variable '{Name}' needs an expression of 1..1000 characters.");
        if (Unit is null || Description is null || Unit.Length > 32)
            throw new ArgumentException($"Calculated variable '{Name}' has an invalid unit or description.");
        if (!double.IsFinite(Min) || !double.IsFinite(Max) || Min >= Max)
            throw new ArgumentException($"Calculated variable '{Name}' needs a finite display range with Min < Max.");
        _ = CalculatedExpression.Parse(Expression);
    }

    public static void ValidateList(IReadOnlyList<CalculatedVariableDefinition?> definitions)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < definitions.Count; i++)
        {
            var d = definitions[i] ?? throw new ArgumentException($"Calculated variable #{i + 1} is missing.");
            d.ValidateShape();
            if (!names.Add(d.Name)) throw new ArgumentException($"Duplicate calculated variable '{d.Name}'.");
        }
        if (definitions.Count > 64) throw new ArgumentException("At most 64 calculated variables are supported.");
    }
}

/// <summary>
/// Small, allocation-free expression language for calculated variables. Supports numbers, <c>[path]</c>
/// references, + - * / % ^, comparisons (&lt; &lt;= &gt; &gt;= == !=, result 1 or 0), &amp;&amp; || !, parentheses,
/// <c>pi</c> and the functions abs, sqrt, sign, round, floor, ceil, min, max, clamp(x, lo, hi) and if(c, a, b).
/// Non-finite intermediate values propagate as invalid evidence. Legacy numeric display reads zero;
/// the associated validity signal is zero and Automation comparisons reject invalid values.
/// </summary>
public static class CalculatedExpression
{
    abstract record Node;
    sealed record Num(double Value) : Node;
    sealed record Ref(string Path) : Node;
    sealed record Unary(char Op, Node Operand) : Node;
    sealed record Binary(string Op, Node Left, Node Right) : Node;
    sealed record Call(string Name, IReadOnlyList<Node> Args) : Node;

    static readonly Dictionary<string, (int Min, int Max)> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["abs"] = (1, 1), ["sqrt"] = (1, 1), ["sign"] = (1, 1), ["round"] = (1, 1), ["floor"] = (1, 1), ["ceil"] = (1, 1),
        ["min"] = (2, 8), ["max"] = (2, 8), ["clamp"] = (3, 3), ["if"] = (3, 3)
    };

    /// <summary>Returns the referenced variable paths in order of first use; throws <see cref="ArgumentException"/> on syntax errors.</summary>
    public static IReadOnlyList<string> Parse(string expression)
    {
        var node = new Parser(expression).ParseAll();
        var refs = new List<string>();
        void Walk(Node n)
        {
            switch (n)
            {
                case Ref r: if (!refs.Contains(r.Path, StringComparer.OrdinalIgnoreCase)) refs.Add(r.Path); break;
                case Unary u: Walk(u.Operand); break;
                case Binary b: Walk(b.Left); Walk(b.Right); break;
                case Call c: foreach (var a in c.Args) Walk(a); break;
            }
        }
        Walk(node);
        return refs;
    }

    /// <summary>Legacy numeric presentation; zero fallback is not valid evidence.</summary>
    public static Func<double> Compile(string expression, Func<string, Variable?> resolve)
    {
        var raw = CompileEvidence(expression, resolve);
        return () => { double value = raw(); return double.IsFinite(value) ? value : 0; };
    }

    public static Func<double> CompileEvidence(string expression, Func<string, Variable?> resolve) =>
        Build(new Parser(expression).ParseAll(), resolve);

    static double Finite(double value) => double.IsFinite(value) ? value : double.NaN;

    static Func<double> UnaryValue(Func<double> operand, Func<double, double> operation) => () =>
    {
        double v = operand();
        return double.IsFinite(v) ? Finite(operation(v)) : double.NaN;
    };

    static Func<double> BinaryValue(Func<double> left, Func<double> right, Func<double, double, double> operation) => () =>
    {
        double a = left();
        if (!double.IsFinite(a)) return double.NaN;
        double b = right();
        return double.IsFinite(b) ? Finite(operation(a, b)) : double.NaN;
    };

    static Func<double> Build(Node n, Func<string, Variable?> resolve)
    {
        switch (n)
        {
            case Num k: { double v = k.Value; return () => v; }
            case Ref r:
            {
                var variable = resolve(r.Path) ?? throw new ArgumentException($"Unknown variable [{r.Path}].");
                return () => Finite(variable.ReadForEvidence());
            }
            case Unary u:
            {
                var x = Build(u.Operand, resolve);
                return u.Op switch { '-' => UnaryValue(x, v => -v), '!' => UnaryValue(x, v => v != 0 ? 0 : 1), _ => x };
            }
            case Binary b:
            {
                var l = Build(b.Left, resolve); var r = Build(b.Right, resolve);
                return b.Op switch
                {
                    "+" => BinaryValue(l,r,(a,v)=>a+v), "-" => BinaryValue(l,r,(a,v)=>a-v), "*" => BinaryValue(l,r,(a,v)=>a*v),
                    "/" => BinaryValue(l,r,(a,v)=>a/v), "%" => BinaryValue(l,r,(a,v)=>a%v), "^" => BinaryValue(l,r,Math.Pow),
                    "<" => BinaryValue(l,r,(a,v)=>a<v?1:0), "<=" => BinaryValue(l,r,(a,v)=>a<=v?1:0),
                    ">" => BinaryValue(l,r,(a,v)=>a>v?1:0), ">=" => BinaryValue(l,r,(a,v)=>a>=v?1:0),
                    "==" => BinaryValue(l,r,(a,v)=>a==v?1:0), "!=" => BinaryValue(l,r,(a,v)=>a!=v?1:0),
                    "&&" => () => { double a=l(); if(!double.IsFinite(a)) return double.NaN; if(a==0) return 0; double v=r(); return double.IsFinite(v)?(v!=0?1:0):double.NaN; },
                    "||" => () => { double a=l(); if(!double.IsFinite(a)) return double.NaN; if(a!=0) return 1; double v=r(); return double.IsFinite(v)?(v!=0?1:0):double.NaN; },
                    _ => throw new ArgumentException($"Unsupported operator '{b.Op}'.")
                };
            }
            case Call c:
            {
                var a = c.Args.Select(x => Build(x, resolve)).ToArray();
                switch (c.Name.ToLowerInvariant())
                {
                    case "abs": return UnaryValue(a[0],Math.Abs);
                    case "sqrt": return UnaryValue(a[0],Math.Sqrt);
                    case "sign": return UnaryValue(a[0],v=>Math.Sign(v));
                    case "round": return UnaryValue(a[0],v=>Math.Round(v,MidpointRounding.AwayFromZero));
                    case "floor": return UnaryValue(a[0],Math.Floor);
                    case "ceil": return UnaryValue(a[0],Math.Ceiling);
                    case "clamp": return () => { double v=a[0](),lo=a[1](),hi=a[2](); return double.IsFinite(v)&&double.IsFinite(lo)&&double.IsFinite(hi)?Math.Clamp(v,Math.Min(lo,hi),Math.Max(lo,hi)):double.NaN; };
                    case "if": return () => { double condition=a[0](); return double.IsFinite(condition)?(condition!=0?a[1]():a[2]()):double.NaN; };
                    case "min": return () => { double m=a[0](); for(int i=1;i<a.Length;i++)m=Math.Min(m,a[i]()); return Finite(m); };
                    case "max": return () => { double m=a[0](); for(int i=1;i<a.Length;i++)m=Math.Max(m,a[i]()); return Finite(m); };
                }
                throw new ArgumentException($"Unknown function '{c.Name}'.");
            }
        }
        throw new ArgumentException("Unsupported expression.");
    }

    /// <summary>Deepest accepted expression tree. Far above any hand-written formula, and low enough that
    /// compiling and reading it cannot exhaust the 1 MB stack of the Windows UI thread.</summary>
    public const int MaxNesting = 100;

    sealed class Parser(string text)
    {
        int pos, nesting;

        public Node ParseAll()
        {
            if (text is null) throw new ArgumentException("Expression is missing.");
            var node = Or();
            Skip();
            if (pos < text.Length) throw Error($"unexpected '{text[pos]}'");
            // Compilation and every read recurse once per tree level. A left-associative chain
            // (1+1+1...) is deep without nesting the parser, so measure the tree itself.
            if (TreeDepth(node) > MaxNesting) throw TooDeep();
            return node;
        }

        ArgumentException TooDeep() => Error($"expression is nested more than {MaxNesting} levels deep");

        static int TreeDepth(Node root)
        {
            int deepest = 0;
            var pending = new Stack<(Node Node, int Depth)>();
            pending.Push((root, 1));
            while (pending.Count > 0)
            {
                var (node, depth) = pending.Pop();
                deepest = Math.Max(deepest, depth);
                switch (node)
                {
                    case Unary u: pending.Push((u.Operand, depth + 1)); break;
                    case Binary b: pending.Push((b.Left, depth + 1)); pending.Push((b.Right, depth + 1)); break;
                    case Call c: foreach (var argument in c.Args) pending.Push((argument, depth + 1)); break;
                }
            }
            return deepest;
        }

        ArgumentException Error(string message) => new($"Expression error at position {pos + 1}: {message}.");
        void Skip() { while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++; }
        bool Accept(string token)
        {
            Skip();
            if (string.CompareOrdinal(text, pos, token, 0, token.Length) != 0) return false;
            pos += token.Length;
            return true;
        }

        Node Or() { var n = And(); while (Accept("||")) n = new Binary("||", n, And()); return n; }
        Node And() { var n = Compare(); while (Accept("&&")) n = new Binary("&&", n, Compare()); return n; }

        Node Compare()
        {
            var n = Add();
            foreach (var op in new[] { "<=", ">=", "==", "!=", "<", ">" })
                if (Accept(op)) return new Binary(op, n, Add());
            return n;
        }

        Node Add()
        {
            var n = Mul();
            while (true)
            {
                if (Accept("+")) n = new Binary("+", n, Mul());
                else if (Accept("-")) n = new Binary("-", n, Mul());
                else return n;
            }
        }

        Node Mul()
        {
            var n = UnaryOp();
            while (true)
            {
                if (Accept("*")) n = new Binary("*", n, UnaryOp());
                else if (Accept("/")) n = new Binary("/", n, UnaryOp());
                else if (Accept("%")) n = new Binary("%", n, UnaryOp());
                else return n;
            }
        }

        // Unary operators bind looser than '^' (as in Python): -2 ^ 2 = -4, 2 ^ -1 = 0.5.
        Node UnaryOp()
        {
            // Every nested operand, parenthesis, argument and exponent passes through here.
            if (++nesting > MaxNesting) throw TooDeep();
            try { return UnaryOpCore(); }
            finally { nesting--; }
        }

        Node UnaryOpCore()
        {
            Skip();
            if (pos < text.Length && text[pos] == '!' && !(pos + 1 < text.Length && text[pos + 1] == '='))
            { pos++; return new Unary('!', UnaryOp()); }
            if (Accept("-")) return new Unary('-', UnaryOp());
            if (Accept("+")) return UnaryOp();
            return Power();
        }

        Node Power()
        {
            var n = Primary();
            return Accept("^") ? new Binary("^", n, UnaryOp()) : n;
        }

        Node Primary()
        {
            Skip();
            if (pos >= text.Length) throw Error("expression ends too early");
            char c = text[pos];
            if (c == '(')
            {
                pos++;
                var inner = Or();
                if (!Accept(")")) throw Error("missing ')'");
                return inner;
            }
            if (c == '[')
            {
                int end = text.IndexOf(']', pos + 1);
                if (end < 0) throw Error("missing ']' after variable path");
                string path = text[(pos + 1)..end].Trim();
                if (path.Length == 0) throw Error("empty variable reference");
                pos = end + 1;
                return new Ref(path);
            }
            if (char.IsDigit(c) || c == '.')
            {
                int start = pos;
                while (pos < text.Length && (char.IsDigit(text[pos]) || text[pos] == '.')) pos++;
                if (pos < text.Length && (text[pos] == 'e' || text[pos] == 'E'))
                {
                    pos++;
                    if (pos < text.Length && (text[pos] == '+' || text[pos] == '-')) pos++;
                    while (pos < text.Length && char.IsDigit(text[pos])) pos++;
                }
                if (!double.TryParse(text.AsSpan(start, pos - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
                    throw Error($"invalid number '{text[start..pos]}'");
                return new Num(value);
            }
            if (char.IsLetter(c) || c == '_')
            {
                int start = pos;
                while (pos < text.Length && (char.IsLetterOrDigit(text[pos]) || text[pos] == '_')) pos++;
                string name = text[start..pos];
                if (name.Equals("pi", StringComparison.OrdinalIgnoreCase)) return new Num(Math.PI);
                if (!Functions.TryGetValue(name, out var arity))
                    throw Error($"unknown name '{name}' (write variables as [Group/Name])");
                if (!Accept("(")) throw Error($"'{name}' needs '('");
                var args = new List<Node>();
                if (!Accept(")"))
                {
                    do args.Add(Or()); while (Accept(","));
                    if (!Accept(")")) throw Error($"missing ')' after arguments of {name}");
                }
                if (args.Count < arity.Min || args.Count > arity.Max)
                    throw Error($"{name} takes {(arity.Min == arity.Max ? arity.Min.ToString(CultureInfo.InvariantCulture) : $"{arity.Min}..{arity.Max}")} argument(s)");
                return new Call(name, args);
            }
            throw Error($"unexpected '{c}'");
        }
    }
}

/// <summary>Descriptor of one calibration CURVE (no Y axis) or MAP, with the variable paths of its points.</summary>
public sealed record CalibrationTableInfo(string Name, string Description, string ValueUnit,
    string XLabel, string XUnit, IReadOnlyList<string> XPaths, string XInputPath,
    string? YLabel, string? YUnit, IReadOnlyList<string> YPaths, string? YInputPath,
    IReadOnlyList<IReadOnlyList<string>> ValuePaths)
{
    public bool IsMap => YPaths.Count > 0;
    public IEnumerable<string> ValuePathsFlat => ValuePaths.SelectMany(r => r);
    public IEnumerable<string> AllPaths => XPaths.Concat(YPaths).Concat(ValuePathsFlat);

    /// <summary>CSV export of the current table, as shown in the Table Editor.</summary>
    public string ToCsv(VariableRegistry variables)
    {
        static string N(double x) => x.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        var b = new System.Text.StringBuilder();
        if (!IsMap)
        {
            b.Append(XLabel).Append(" [").Append(XUnit).Append("],").AppendJoin(',', XPaths.Select(p => N(variables.Read(p)))).Append('\n');
            b.Append(Name).Append(" [").Append(ValueUnit).Append("],").AppendJoin(',', ValuePaths.Select(r => N(variables.Read(r[0])))).Append('\n');
            return b.ToString();
        }
        b.Append(XLabel).Append(" [").Append(XUnit).Append("] \\ ").Append(YLabel).Append(" [").Append(YUnit).Append("],")
            .AppendJoin(',', YPaths.Select(p => N(variables.Read(p)))).Append('\n');
        for (int i = 0; i < XPaths.Count; i++)
            b.Append(N(variables.Read(XPaths[i]))).Append(',').AppendJoin(',', ValuePaths[i].Select(p => N(variables.Read(p)))).Append('\n');
        return b.ToString();
    }
}
