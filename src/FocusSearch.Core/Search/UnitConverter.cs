using System.Globalization;
using System.Text.RegularExpressions;

namespace FocusSearch.Core.Search;

/// <summary>
/// 单位换算（FR-15）。支持长度、重量、体积、面积、温度、速度、数据量。
/// 支持自然语言写法：「10 英寸等于多少厘米」「5kg to lb」「100 华氏度 转 摄氏度」。
/// </summary>
public static class UnitConverter
{
    private sealed class UnitDef
    {
        public required string Category { get; init; }
        public required string Canonical { get; init; }
        /// <summary>相对基准单位的倍率；温度用 offset 单独处理。</summary>
        public required double Factor { get; init; }
        public double Offset { get; init; }
        public required string[] Aliases { get; init; }
    }

    private static readonly List<UnitDef> Units = new();
    private static readonly Dictionary<string, UnitDef> AliasMap = new(StringComparer.OrdinalIgnoreCase);

    private static void Add(string category, string canonical, double factor, string[] aliases, double offset = 0)
    {
        var def = new UnitDef
        {
            Category = category,
            Canonical = canonical,
            Factor = factor,
            Offset = offset,
            Aliases = aliases
        };
        Units.Add(def);
        foreach (var a in aliases)
        {
            AliasMap[a] = def;
        }
    }

    static UnitConverter()
    {
        // 长度（基准：米）
        Add("长度", "米", 1, new[] { "m", "米", "meter", "meters", "metre", "公尺" });
        Add("长度", "千米", 1000, new[] { "km", "千米", "公里", "kilometer", "kilometers" });
        Add("长度", "厘米", 0.01, new[] { "cm", "厘米", "公分", "centimeter", "centimeters" });
        Add("长度", "毫米", 0.001, new[] { "mm", "毫米", "millimeter", "millimeters" });
        Add("长度", "英寸", 0.0254, new[] { "in", "inch", "inches", "英寸", "吋" });
        Add("长度", "英尺", 0.3048, new[] { "ft", "foot", "feet", "英尺", "呎" });
        Add("长度", "码", 0.9144, new[] { "yd", "yard", "yards", "码" });
        Add("长度", "英里", 1609.344, new[] { "mi", "mile", "miles", "英里", "哩" });
        Add("长度", "海里", 1852, new[] { "nmi", "海里" });

        // 重量（基准：千克）
        Add("重量", "千克", 1, new[] { "kg", "千克", "公斤", "kilogram", "kilograms" });
        Add("重量", "克", 0.001, new[] { "g", "克", "gram", "grams" });
        Add("重量", "毫克", 0.000001, new[] { "mg", "毫克", "milligram" });
        Add("重量", "吨", 1000, new[] { "t", "吨", "ton", "tons", "tonne" });
        Add("重量", "磅", 0.45359237, new[] { "lb", "lbs", "pound", "pounds", "磅" });
        Add("重量", "盎司", 0.028349523125, new[] { "oz", "ounce", "ounces", "盎司" });
        Add("重量", "斤", 0.5, new[] { "斤" });
        Add("重量", "两", 0.05, new[] { "两" });

        // 体积（基准：升）
        Add("体积", "升", 1, new[] { "l", "升", "liter", "liters", "litre" });
        Add("体积", "毫升", 0.001, new[] { "ml", "毫升", "milliliter" });
        Add("体积", "立方米", 1000, new[] { "m3", "立方米", "cubic meter" });
        Add("体积", "加仑", 3.785411784, new[] { "gal", "gallon", "gallons", "加仑" });
        Add("体积", "品脱", 0.473176473, new[] { "pt", "pint", "pints", "品脱" });
        Add("体积", "液量盎司", 0.0295735295625, new[] { "floz", "fl oz", "液量盎司" });

        // 面积（基准：平方米）
        Add("面积", "平方米", 1, new[] { "m2", "平方米", "sqm" });
        Add("面积", "平方厘米", 0.0001, new[] { "cm2", "平方厘米" });
        Add("面积", "平方千米", 1_000_000, new[] { "km2", "平方千米", "平方公里" });
        Add("面积", "公顷", 10000, new[] { "ha", "公顷", "hectare" });
        Add("面积", "亩", 666.6666667, new[] { "亩" });
        Add("面积", "平方英尺", 0.09290304, new[] { "ft2", "sqft", "平方英尺" });
        Add("面积", "平方英寸", 0.00064516, new[] { "in2", "平方英寸" });

        // 速度（基准：米每秒）
        Add("速度", "米每秒", 1, new[] { "m/s", "米每秒", "mps" });
        Add("速度", "千米每小时", 0.2777777778, new[] { "km/h", "kmh", "千米每小时", "公里每小时", "kph" });
        Add("速度", "英里每小时", 0.44704, new[] { "mph", "英里每小时" });
        Add("速度", "节", 0.5144444444, new[] { "kn", "knot", "knots", "节" });

        // 数据量（基准：字节）
        Add("数据量", "字节", 1, new[] { "b", "byte", "bytes", "字节" });
        Add("数据量", "KB", 1024, new[] { "kb", "KB", "千字节" });
        Add("数据量", "MB", 1024d * 1024, new[] { "mb", "MB", "兆字节", "兆" });
        Add("数据量", "GB", 1024d * 1024 * 1024, new[] { "gb", "GB", "吉字节" });
        Add("数据量", "TB", 1024d * 1024 * 1024 * 1024, new[] { "tb", "TB", "太字节" });

        // 温度（基准：摄氏度，Factor/Offset 表示 基准 = (值 - Offset) / Factor 的逆运算）
        Add("温度", "摄氏度", 1, new[] { "c", "°c", "℃", "摄氏度", "摄氏", "celsius", "centigrade" }, 0);
        Add("温度", "华氏度", 5.0 / 9.0, new[] { "f", "°f", "℉", "华氏度", "华氏", "fahrenheit" }, 32);
        Add("温度", "开尔文", 1, new[] { "k", "开尔文", "kelvin" }, 273.15);
    }

    /// <summary>是否长得像单位换算。</summary>
    public static bool LooksLikeConversion(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parsed = TryParse(text);
        return parsed is not null;
    }

    private sealed record Parsed(double Value, UnitDef From, UnitDef To);

    private static readonly string[] Separators =
    {
        "等于多少", "等于", "转换为", "转换成", "转为", "换算成", "换算", "->", "=>", "→", " to ", " in "
    };

    private static readonly Regex NumberUnitPattern = new(
        @"^\s*(?<num>[-+]?\d+(?:\.\d+)?)\s*(?<unit>.+?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static Parsed? TryParse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        // 逐个分隔词尝试，以"能解析出合法换算"为准，而不是取最早出现的那个：
        // "in" 既是英文分隔词（5 feet in cm）又是英寸单位（10 in to cm），
        // 取最早分隔符会把后者切成 "10" + "to cm"，直接换算不出来。
        foreach (var sep in Separators)
        {
            var from = 0;
            while (true)
            {
                var idx = text.IndexOf(sep, from, StringComparison.OrdinalIgnoreCase);
                if (idx <= 0) break;

                var parsed = TryBuild(text[..idx], text[(idx + sep.Length)..]);
                if (parsed is not null) return parsed;

                from = idx + 1;
            }
        }

        return null;
    }

    private static Parsed? TryBuild(string left, string right)
    {
        var m = NumberUnitPattern.Match(left);
        if (!m.Success) return null;

        if (!double.TryParse(m.Groups["num"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            return null;
        }

        var fromRaw = m.Groups["unit"].Value.Trim();
        var toRaw = right.Trim();
        // 「10 英寸等于多少厘米」里 to 可能是「多少厘米」，剥掉疑问词
        toRaw = Regex.Replace(toRaw, @"^(多少|几|什么)", string.Empty).Trim();
        toRaw = Regex.Replace(toRaw, @"(呢|吗|呀)\s*$", string.Empty).Trim();

        if (string.IsNullOrEmpty(fromRaw) || string.IsNullOrEmpty(toRaw)) return null;

        var from = Resolve(fromRaw);
        var to = Resolve(toRaw);
        if (from is null || to is null) return null;
        if (from.Category != to.Category) return null;
        if (ReferenceEquals(from, to)) return null;

        return new Parsed(value, from, to);
    }

    private static UnitDef? Resolve(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var key = raw.Trim();
        if (AliasMap.TryGetValue(key, out var def)) return def;

        // 允许带空格的多词别名（如 "fl oz"）
        var compact = key.Replace(" ", string.Empty);
        return AliasMap.TryGetValue(compact, out def) ? def : null;
    }

    /// <summary>执行换算，返回展示文本；失败返回 null。</summary>
    public static string? Convert(string text)
    {
        var parsed = TryParse(text);
        if (parsed is null) return null;

        double baseValue;
        if (parsed.From.Category == "温度")
        {
            // 先转到摄氏度
            baseValue = (parsed.Value - parsed.From.Offset) / parsed.From.Factor;
        }
        else
        {
            baseValue = parsed.Value * parsed.From.Factor;
        }

        double result;
        if (parsed.To.Category == "温度")
        {
            result = baseValue * parsed.To.Factor + parsed.To.Offset;
        }
        else
        {
            result = baseValue / parsed.To.Factor;
        }

        var fromText = $"{Format(parsed.Value)} {parsed.From.Canonical}";
        var toText = $"{Format(result)} {parsed.To.Canonical}";
        return $"{fromText} = {toText}";
    }

    /// <summary>换算结果数值（用于回车复制）。</summary>
    public static double? ConvertValue(string text)
    {
        var parsed = TryParse(text);
        if (parsed is null) return null;

        double baseValue = parsed.From.Category == "温度"
            ? (parsed.Value - parsed.From.Offset) / parsed.From.Factor
            : parsed.Value * parsed.From.Factor;

        return parsed.To.Category == "温度"
            ? baseValue * parsed.To.Factor + parsed.To.Offset
            : baseValue / parsed.To.Factor;
    }

    private static string Format(double v)
    {
        var rounded = Math.Round(v, 6, MidpointRounding.AwayFromZero);
        return rounded.ToString("0.######", CultureInfo.InvariantCulture);
    }
}
