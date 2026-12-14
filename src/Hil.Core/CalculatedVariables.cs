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
    public string Path => Prefix + Name;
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
/// Non-finite results (for example a division by zero) read as 0; guard them with if(...).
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

    /// <summary>Compiles the expression against a resolver. The returned delegate reads the referenced variables directly.</summary>
    public static Func<double> Compile(string expression, Func<string, Variable?> resolve)
    {
        var node = new Parser(expression).ParseAll();
        var body = Build(node, resolve);
        return () => { double x = body(); return double.IsFinite(x) ? x : 0; };
    }

    static Func<double> Build(Node n, Func<string, Variable?> resolve)
    {
        switch (n)
        {
            case Num k: { double v = k.Value; return () => v; }
            case Ref r:
            {
                var variable = resolve(r.Path) ?? throw new ArgumentException($"Unknown variable [{r.Path}].");
                return variable.Read;
            }
            case Unary u:
            {
                var x = Build(u.Operand, resolve);
                return u.Op switch { '-' => () => -x(), '!' => () => x() != 0 ? 0 : 1, _ => x };
            }
            case Binary b:
            {
                var l = Build(b.Left, resolve); var r = Build(b.Right, resolve);
                return b.Op switch
                {
                    "+" => () => l() + r(), "-" => () => l() - r(), "*" => () => l() * r(), "/" => () => l() / r(),
                    "%" => () => l() % r(), "^" => () => Math.Pow(l(), r()),
                    "<" => () => l() < r() ? 1 : 0, "<=" => () => l() <= r() ? 1 : 0,
                    ">" => () => l() > r() ? 1 : 0, ">=" => () => l() >= r() ? 1 : 0,
                    "==" => () => l() == r() ? 1 : 0, "!=" => () => l() != r() ? 1 : 0,
                    "&&" => () => l() != 0 && r() != 0 ? 1 : 0, "||" => () => l() != 0 || r() != 0 ? 1 : 0,
                    _ => throw new ArgumentException($"Unsupported operator '{b.Op}'.")
                };
            }
            case Call c:
            {
                var a = c.Args.Select(x => Build(x, resolve)).ToArray();
                switch (c.Name.ToLowerInvariant())
                {
                    case "abs": return () => Math.Abs(a[0]());
                    case "sqrt": return () => Math.Sqrt(a[0]());
                    case "sign": return () => { double v = a[0](); return double.IsNaN(v) ? double.NaN : Math.Sign(v); };
                    case "round": return () => Math.Round(a[0](), MidpointRounding.AwayFromZero);
                    case "floor": return () => Math.Floor(a[0]());
                    case "ceil": return () => Math.Ceiling(a[0]());
                    case "clamp": return () => Math.Clamp(a[0](), Math.Min(a[1](), a[2]()), Math.Max(a[1](), a[2]()));
                    case "if": return () => a[0]() != 0 ? a[1]() : a[2]();
                    case "min": return () => { double m = a[0](); for (int i = 1; i < a.Length; i++) m = Math.Min(m, a[i]()); return m; };
                    case "max": return () => { double m = a[0](); for (int i = 1; i < a.Length; i++) m = Math.Max(m, a[i]()); return m; };
                }
                throw new ArgumentException($"Unknown function '{c.Name}'.");
            }
        }
        throw new ArgumentException("Unsupported expression.");
    }

    sealed class Parser(string text)
    {
        int pos;

        public Node ParseAll()
        {
            if (text is null) throw new ArgumentException("Expression is missing.");
            var node = Or();
            Skip();
            if (pos < text.Length) throw Error($"unexpected '{text[pos]}'");
            return node;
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
