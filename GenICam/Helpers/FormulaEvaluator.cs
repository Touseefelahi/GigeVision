using System;
using System.Collections.Generic;
using System.Globalization;

namespace GenICam
{
    /// <summary>
    /// Evaluates GenICam SwissKnife / Converter formulas (GenICam standard, formula grammar).
    /// Replaces the mXparser dependency: small, no license strings attached, and follows the GenICam
    /// operator set and precedence instead of a general math syntax.
    /// </summary>
    /// <remarks>
    /// Precedence, lowest first: <c>?:</c>, <c>||</c>, <c>&amp;&amp;</c>, <c>|</c>, <c>^</c>, <c>&amp;</c>, <c>= &lt;&gt;</c>,
    /// <c>&lt; &gt; &lt;= &gt;=</c>, <c>&lt;&lt; &gt;&gt;</c>, <c>+ -</c>, <c>* / %</c>, <c>**</c> (right associative),
    /// unary <c>- + ~ !</c>. Bitwise, shift and <c>%</c> work on 64 bit integers. Comparisons and logic give 1 or 0.
    /// Numbers: decimal, <c>0x</c> hex, floating point with exponent. Constants PI and E. Functions: SIN COS TAN ASIN ACOS
    /// ATAN ABS EXP LN LG SQRT TRUNC FLOOR CEIL ROUND SGN NEG. Only the selected branch of <c>?:</c> is evaluated.
    /// Names that are not built in are looked up in the optional variables dictionary.
    /// </remarks>
    public static class FormulaEvaluator
    {
        /// <summary>Evaluates a formula.</summary>
        /// <param name="formula">The formula, for example <c>(FROM = 0x01080001) ? 1 : 0</c> with FROM already replaced.</param>
        /// <param name="variables">Optional values for names in the formula (case sensitive).</param>
        /// <returns>The result.</returns>
        public static double Evaluate(string formula, IReadOnlyDictionary<string, double> variables = null)
        {
            if (formula is null) throw new ArgumentNullException(nameof(formula));
            // Whitespace carries no meaning in GenICam formulas, and older code inserted spaces inside operators ("< <")
            var compact = new System.Text.StringBuilder(formula.Length);
            foreach (char c in formula)
            {
                if (!char.IsWhiteSpace(c)) compact.Append(c);
            }
            var parser = new Parser(compact.ToString(), variables);
            var node = parser.ParseTernary();
            parser.ExpectEnd();
            return node();
        }

        private sealed class Parser
        {
            private readonly string text;
            private readonly IReadOnlyDictionary<string, double> variables;
            private int position;

            public Parser(string text, IReadOnlyDictionary<string, double> variables)
            {
                this.text = text;
                this.variables = variables;
            }

            public void ExpectEnd()
            {
                SkipSpaces();
                if (position < text.Length) throw Error($"unexpected '{text[position]}'");
            }

            public Func<double> ParseTernary()
            {
                var condition = ParseBinary(0);
                if (!Take("?")) return condition;
                var whenTrue = ParseTernary();
                if (!Take(":")) throw Error("':' expected");
                var whenFalse = ParseTernary();
                return () => condition() != 0 ? whenTrue() : whenFalse();
            }

            // Binary levels, lowest precedence first. Longer operators come first inside a level so "<<" is not read as "<".
            private static readonly string[][] Levels =
            {
                new[] { "||" },
                new[] { "&&" },
                new[] { "|" },
                new[] { "^" },
                new[] { "&" },
                new[] { "<>", "=" },
                new[] { "<=", ">=", "<", ">" },
                new[] { "<<", ">>" },
                new[] { "+", "-" },
                new[] { "*", "/", "%" },
            };

            private Func<double> ParseBinary(int level)
            {
                if (level == Levels.Length) return ParsePower();
                var left = ParseBinary(level + 1);
                while (true)
                {
                    string op = TakeOperator(Levels[level]);
                    if (op is null) return left;
                    var right = ParseBinary(level + 1);
                    left = Combine(op, left, right);
                }
            }

            private Func<double> ParsePower()
            {
                var left = ParseUnary();
                if (Take("**"))
                {
                    var right = ParsePower();
                    var l = left;
                    return () => Math.Pow(l(), right());
                }
                return left;
            }

            private Func<double> ParseUnary()
            {
                SkipSpaces();
                if (Take("-")) { var operand = ParseUnary(); return () => -operand(); }
                if (Take("+")) return ParseUnary();
                if (Take("~")) { var operand = ParseUnary(); return () => ~ToLong(operand()); }
                if (Peek("!") && !Peek("!=")) { position++; var operand = ParseUnary(); return () => operand() == 0 ? 1 : 0; }
                return ParsePrimary();
            }

            private Func<double> ParsePrimary()
            {
                SkipSpaces();
                if (position >= text.Length) throw Error("value expected");
                char c = text[position];
                if (c == '(')
                {
                    position++;
                    var inner = ParseTernary();
                    if (!Take(")")) throw Error("')' expected");
                    return inner;
                }
                if (char.IsDigit(c) || (c == '.' && position + 1 < text.Length && char.IsDigit(text[position + 1])))
                {
                    double number = ReadNumber();
                    return () => number;
                }
                if (char.IsLetter(c) || c == '_')
                {
                    int start = position;
                    while (position < text.Length && (char.IsLetterOrDigit(text[position]) || text[position] == '_' || text[position] == '.'))
                    {
                        position++;
                    }
                    string name = text[start..position];
                    if (Take("("))
                    {
                        var argument = ParseTernary();
                        if (!Take(")")) throw Error("')' expected");
                        var function = Function(name);
                        return () => function(argument());
                    }
                    if (variables != null && variables.TryGetValue(name, out double value)) return () => value;
                    switch (name.ToUpperInvariant())
                    {
                        case "PI": return () => Math.PI;
                        case "E": return () => Math.E;
                    }
                    throw Error($"unknown name '{name}'");
                }
                throw Error($"unexpected '{c}'");
            }

            private double ReadNumber()
            {
                if (text[position] == '0' && position + 1 < text.Length && (text[position + 1] == 'x' || text[position + 1] == 'X'))
                {
                    int start = position += 2;
                    while (position < text.Length && Uri.IsHexDigit(text[position])) position++;
                    if (start == position) throw Error("hex digits expected");
                    return ulong.Parse(text[start..position], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                }
                int begin = position;
                while (position < text.Length && (char.IsDigit(text[position]) || text[position] == '.')) position++;
                if (position < text.Length && (text[position] == 'e' || text[position] == 'E'))
                {
                    int save = position++;
                    if (position < text.Length && (text[position] == '+' || text[position] == '-')) position++;
                    if (position < text.Length && char.IsDigit(text[position]))
                    {
                        while (position < text.Length && char.IsDigit(text[position])) position++;
                    }
                    else
                    {
                        position = save;
                    }
                }
                return double.Parse(text[begin..position], NumberStyles.Float, CultureInfo.InvariantCulture);
            }

            private static Func<double, double> Function(string name)
            {
                return name.ToUpperInvariant() switch
                {
                    "SIN" => Math.Sin,
                    "COS" => Math.Cos,
                    "TAN" => Math.Tan,
                    "ASIN" => Math.Asin,
                    "ACOS" => Math.Acos,
                    "ATAN" => Math.Atan,
                    "ABS" => Math.Abs,
                    "EXP" => Math.Exp,
                    "LN" => Math.Log,
                    "LG" => Math.Log10,
                    "SQRT" => Math.Sqrt,
                    "TRUNC" => Math.Truncate,
                    "FLOOR" => Math.Floor,
                    "CEIL" => Math.Ceiling,
                    "ROUND" => x => Math.Round(x, MidpointRounding.AwayFromZero),
                    "SGN" => x => Math.Sign(x),
                    "NEG" => x => -x,
                    _ => throw new GenICamException($"Unknown function '{name}' in formula", new FormatException()),
                };
            }

            private static Func<double> Combine(string op, Func<double> l, Func<double> r)
            {
                return op switch
                {
                    "||" => () => l() != 0 || r() != 0 ? 1 : 0,
                    "&&" => () => l() != 0 && r() != 0 ? 1 : 0,
                    "|" => () => ToLong(l()) | ToLong(r()),
                    "^" => () => ToLong(l()) ^ ToLong(r()),
                    "&" => () => ToLong(l()) & ToLong(r()),
                    "=" => () => l() == r() ? 1 : 0,
                    "<>" => () => l() != r() ? 1 : 0,
                    "<" => () => l() < r() ? 1 : 0,
                    ">" => () => l() > r() ? 1 : 0,
                    "<=" => () => l() <= r() ? 1 : 0,
                    ">=" => () => l() >= r() ? 1 : 0,
                    "<<" => () => ToLong(l()) << (int)ToLong(r()),
                    ">>" => () => ToLong(l()) >> (int)ToLong(r()),
                    "+" => () => l() + r(),
                    "-" => () => l() - r(),
                    "*" => () => l() * r(),
                    "/" => () => l() / r(),
                    "%" => () => ToLong(l()) % ToLong(r()),
                    _ => throw new InvalidOperationException(op),
                };
            }

            private static long ToLong(double value)
            {
                // Values above long.MaxValue (unsigned 64 bit registers) keep their bit pattern.
                // Out of range values are clamped here, because .NET 8 and older do not saturate
                // double to integer casts (.NET 9 and newer do), so the result would differ per runtime.
                if (double.IsNaN(value)) return 0;
                if (value >= 18446744073709551615.0) return -1; // 2^64 and up: all bits set
                if (value >= 9.2233720368547758E18) return unchecked((long)(ulong)value);
                if (value <= -9.2233720368547758E18) return long.MinValue;
                return (long)value;
            }

            private string TakeOperator(string[] candidates)
            {
                SkipSpaces();
                foreach (var op in candidates)
                {
                    if (!Peek(op)) continue;
                    // Do not split longer operators: "|" must not take "||", "&" not "&&", "<" not "<<" or "<>", "*" not "**"
                    int after = position + op.Length;
                    char next = after < text.Length ? text[after] : '\0';
                    if ((op == "|" && next == '|') || (op == "&" && next == '&') || (op == "*" && next == '*')
                        || (op == "<" && (next == '<' || next == '>' || next == '=')) || (op == ">" && (next == '>' || next == '=')))
                    {
                        continue;
                    }
                    position = after;
                    return op;
                }
                return null;
            }

            private bool Peek(string token) => string.CompareOrdinal(text, position, token, 0, token.Length) == 0;

            private bool Take(string token)
            {
                SkipSpaces();
                if (!Peek(token)) return false;
                position += token.Length;
                return true;
            }

            private void SkipSpaces()
            {
                while (position < text.Length && char.IsWhiteSpace(text[position])) position++;
            }

            private Exception Error(string message) => new GenICamException($"Formula '{text}': {message} at {position}", new FormatException());
        }
    }
}
