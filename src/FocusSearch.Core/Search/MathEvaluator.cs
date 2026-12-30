using System.Globalization;

namespace FocusSearch.Core.Search;

/// <summary>
/// 算式求值器（FR-14）。递归下降解析，支持：
/// 加减乘除、括号、百分比、次方（^）、开方（sqrt 与 √）、常用函数、常量 pi/e。
/// 不使用任何动态编译，避免输入注入。
/// </summary>
public static class MathEvaluator
{
    public static readonly string[] KnownFunctions =
    {
        "sqrt", "sin", "cos", "tan", "log", "ln", "abs", "exp", "floor", "ceil", "round"
    };

    /// <summary>求值，失败返回 null。</summary>
    public static double? TryEvaluate(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression)) return null;

        var normalized = Normalize(expression);
        if (string.IsNullOrEmpty(normalized)) return null;

        try
        {
            var parser = new Parser(normalized);
            var value = parser.ParseExpression();
            parser.SkipWhitespace();
            if (!parser.AtEnd) return null; // 有未消费字符
            if (double.IsNaN(value) || double.IsInfinity(value)) return null;
            return value;
        }
        catch (FormatException)
        {
            return null;
        }
        catch (DivideByZeroException)
        {
            return null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>把结果格式化为可读字符串，回车复制用。</summary>
    public static string Format(double value)
    {
        if (Math.Abs(value) >= 1e15 || (Math.Abs(value) < 1e-6 && value != 0))
        {
            return value.ToString("0.######E+00", CultureInfo.InvariantCulture);
        }

        var rounded = Math.Round(value, 10, MidpointRounding.AwayFromZero);
        return rounded.ToString("0.##########", CultureInfo.InvariantCulture);
    }

    private static string Normalize(string input)
    {
        var sb = new System.Text.StringBuilder(input.Length);
        foreach (var c in input.Trim())
        {
            switch (c)
            {
                case '×': sb.Append('*'); break;
                case '÷': sb.Append('/'); break;
                case '（': sb.Append('('); break;
                case '）': sb.Append(')'); break;
                case '，': sb.Append(','); break;
                case 'π': sb.Append("pi"); break;
                case '√': sb.Append("sqrt"); break;
                case '−': sb.Append('-'); break;
                default: sb.Append(char.ToLowerInvariant(c)); break;
            }
        }

        var s = sb.ToString().Replace(",", string.Empty);

        // 百分号：把 "50%" 变成 "50/100"
        s = s.Replace("%", "/100");

        // 隐式乘法：2(3+4) -> 2*(3+4)，)( -> )*(
        s = System.Text.RegularExpressions.Regex.Replace(s, @"(\d|\))\s*\(", "$1*(");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\)\s*(\d)", ")*$1");
        // 数字紧跟常量或函数名也要补乘号：2pi、3sqrt(2)。只匹配已知标识符，
        // 免得把科学计数法 1e5 拆成 1*e5。
        s = System.Text.RegularExpressions.Regex.Replace(
            s, @"(\d|\))\s*(sqrt|sin|cos|tan|log|ln|abs|exp|floor|ceil|round|pi)\b", "$1*$2");
        return s.Trim();
    }

    /// <summary>递归下降解析器。</summary>
    private sealed class Parser
    {
        private readonly string _text;
        private int _pos;

        public Parser(string text) => _text = text;

        public bool AtEnd => _pos >= _text.Length;

        // expression := term (('+'|'-') term)*
        public double ParseExpression()
        {
            var value = ParseTerm();
            while (true)
            {
                SkipWhitespace();
                if (Match('+')) value += ParseTerm();
                else if (Match('-')) value -= ParseTerm();
                else return value;
            }
        }

        // term := unary (('*'|'/') unary)*
        private double ParseTerm()
        {
            var value = ParseUnary();
            while (true)
            {
                SkipWhitespace();
                if (Match('*'))
                {
                    value *= ParseUnary();
                }
                else if (Match('/'))
                {
                    var divisor = ParseUnary();
                    if (divisor == 0) throw new DivideByZeroException();
                    value /= divisor;
                }
                else
                {
                    return value;
                }
            }
        }

        // unary := ('+'|'-') unary | power
        // 负号优先级低于乘方：-2^2 必须算成 -(2^2) = -4，而不是 (-2)^2 = 4
        private double ParseUnary()
        {
            SkipWhitespace();
            if (Match('+')) return ParseUnary();
            if (Match('-')) return -ParseUnary();
            return ParsePower();
        }

        // power := primary ('^' unary)?   右结合
        private double ParsePower()
        {
            var baseValue = ParsePrimary();
            SkipWhitespace();
            if (Match('^'))
            {
                return Math.Pow(baseValue, ParseUnary());
            }
            return baseValue;
        }

        // primary := number | '(' expression ')' | func '(' expression ')' | const
        private double ParsePrimary()
        {
            SkipWhitespace();
            if (_pos >= _text.Length) throw new FormatException("unexpected end");

            var c = _text[_pos];

            if (c == '(')
            {
                _pos++;
                var value = ParseExpression();
                SkipWhitespace();
                if (!Match(')')) throw new FormatException("missing )");
                return value;
            }

            if (char.IsDigit(c) || c == '.') return ParseNumber();

            if (char.IsLetter(c))
            {
                var start = _pos;
                while (_pos < _text.Length && (char.IsLetter(_text[_pos]) || _text[_pos] == '_'))
                {
                    _pos++;
                }
                var name = _text[start.._pos];

                if (name == "pi") return Math.PI;
                if (name == "e") return Math.E;

                SkipWhitespace();
                if (!Match('(')) throw new FormatException("unknown identifier");
                var arg = ParseExpression();
                SkipWhitespace();
                if (!Match(')')) throw new FormatException("missing )");

                return name switch
                {
                    "sqrt" => arg < 0 ? throw new FormatException("negative sqrt") : Math.Sqrt(arg),
                    "sin" => Math.Sin(arg),
                    "cos" => Math.Cos(arg),
                    "tan" => Math.Tan(arg),
                    "log" => arg <= 0 ? throw new FormatException("log domain") : Math.Log10(arg),
                    "ln" => arg <= 0 ? throw new FormatException("ln domain") : Math.Log(arg),
                    "abs" => Math.Abs(arg),
                    "exp" => Math.Exp(arg),
                    "floor" => Math.Floor(arg),
                    "ceil" => Math.Ceiling(arg),
                    "round" => Math.Round(arg, MidpointRounding.AwayFromZero),
                    _ => throw new FormatException("unknown function")
                };
            }

            throw new FormatException("unexpected token");
        }

        private double ParseNumber()
        {
            var start = _pos;
            while (_pos < _text.Length && (char.IsDigit(_text[_pos]) || _text[_pos] == '.'))
            {
                _pos++;
            }

            // 科学计数法 1e5 / 1e-5
            if (_pos < _text.Length && _text[_pos] == 'e')
            {
                var save = _pos;
                _pos++;
                if (_pos < _text.Length && (_text[_pos] == '+' || _text[_pos] == '-')) _pos++;
                if (_pos < _text.Length && char.IsDigit(_text[_pos]))
                {
                    while (_pos < _text.Length && char.IsDigit(_text[_pos])) _pos++;
                }
                else
                {
                    _pos = save;
                }
            }

            var slice = _text[start.._pos];
            if (!double.TryParse(slice, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                throw new FormatException("bad number");
            }
            return value;
        }

        public void SkipWhitespace()
        {
            while (_pos < _text.Length && _text[_pos] == ' ') _pos++;
        }

        private bool Match(char c)
        {
            SkipWhitespace();
            if (_pos < _text.Length && _text[_pos] == c)
            {
                _pos++;
                return true;
            }
            return false;
        }
    }
}
