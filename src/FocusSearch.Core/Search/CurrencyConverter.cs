using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FocusSearch.Core.Search;

/// <summary>
/// 货币换算（FR-16）。
/// 汇率来源：open.er-api.com（免费、无需密钥），本地缓存 6 小时。
/// 离线或取数失败时明确提示不可用，不给出过期数据。
/// </summary>
public sealed class CurrencyConverter : IDisposable
{
    private static readonly Dictionary<string, string> CurrencyAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["usd"] = "USD", ["美元"] = "USD", ["美金"] = "USD", ["刀"] = "USD",
        ["cny"] = "CNY", ["人民币"] = "CNY", ["元"] = "CNY", ["rmb"] = "CNY",
        ["eur"] = "EUR", ["欧元"] = "EUR",
        ["jpy"] = "JPY", ["日元"] = "JPY", ["円"] = "JPY",
        ["gbp"] = "GBP", ["英镑"] = "GBP",
        ["hkd"] = "HKD", ["港币"] = "HKD", ["港元"] = "HKD",
        ["krw"] = "KRW", ["韩元"] = "KRW",
        ["aud"] = "AUD", ["澳元"] = "AUD", ["澳币"] = "AUD",
        ["cad"] = "CAD", ["加元"] = "CAD", ["加币"] = "CAD",
        ["chf"] = "CHF", ["瑞士法郎"] = "CHF",
        ["sgd"] = "SGD", ["新加坡元"] = "SGD", ["新币"] = "SGD",
        ["twd"] = "TWD", ["新台币"] = "TWD", ["台币"] = "TWD",
        ["inr"] = "INR", ["印度卢比"] = "INR",
        ["rub"] = "RUB", ["卢布"] = "RUB",
        ["thb"] = "THB", ["泰铢"] = "THB",
        ["nzd"] = "NZD", ["新西兰元"] = "NZD",
        ["myr"] = "MYR", ["马来西亚林吉特"] = "MYR", ["马币"] = "MYR"
    };

    private static readonly string[] Separators =
    {
        "等于多少", "等于", "转换为", "转换成", "转为", "换算成", "换算", "->", "=>", "→", " to ", " in "
    };

    private static readonly Regex NumberUnitPattern = new(
        @"^\s*(?<num>[-+]?\d+(?:\.\d+)?)\s*(?<unit>.+?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly object _gate = new();
    private Dictionary<string, double>? _rates;
    private DateTime _fetchedAt = DateTime.MinValue;
    private bool _lastFetchFailed;

    /// <summary>是否正有一次取数在跑。取数串行化：并发检索不会再各自发一遍请求。</summary>
    private bool _fetching;

    /// <summary>失败退避截止时间。离线时每个字符都重试一次 6 秒请求会把输入拖垮。</summary>
    private DateTime _retryAfterUtc = DateTime.MinValue;

    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(6);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromSeconds(60);

    public CurrencyConverter()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("FocusSearch/1.0");
    }

    /// <summary>最近一次取数时间，设置页展示用。</summary>
    public DateTime LastUpdated => _fetchedAt;

    /// <summary>是否可用（有过成功取数且未过期）。</summary>
    public bool IsAvailable
    {
        get
        {
            lock (_gate)
            {
                return _rates is not null && !_lastFetchFailed;
            }
        }
    }

    public static bool LooksLikeCurrency(string text)
    {
        var parsed = TryParse(text);
        return parsed is not null;
    }

    private sealed record Parsed(double Value, string From, string To);

    private static Parsed? TryParse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var cut = -1;
        var sepLen = 0;
        foreach (var sep in Separators)
        {
            var idx = text.IndexOf(sep, StringComparison.OrdinalIgnoreCase);
            if (idx > 0 && (cut < 0 || idx < cut))
            {
                cut = idx;
                sepLen = sep.Length;
            }
        }
        if (cut < 0) return null;

        var left = text[..cut];
        var right = text[(cut + sepLen)..];

        var m = NumberUnitPattern.Match(left);
        if (!m.Success) return null;
        if (!double.TryParse(m.Groups["num"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            return null;
        }

        var fromRaw = m.Groups["unit"].Value.Trim();
        var toRaw = Regex.Replace(right.Trim(), @"^(多少|几|什么)", string.Empty).Trim();
        toRaw = Regex.Replace(toRaw, @"(呢|吗|呀)\s*$", string.Empty).Trim();

        if (!CurrencyAliases.TryGetValue(fromRaw, out var from)) return null;
        if (!CurrencyAliases.TryGetValue(toRaw, out var to)) return null;
        if (from == to) return null;

        return new Parsed(value, from, to);
    }

    /// <summary>执行换算。离线返回提示文本，<paramref name="isError"/> 标记不可用。</summary>
    public string Convert(string text, out bool isError)
    {
        isError = false;
        var parsed = TryParse(text);
        if (parsed is null) return string.Empty;

        var rates = EnsureRates();
        if (rates is null)
        {
            isError = true;
            return "货币换算不可用：无法获取汇率（离线或网络受限）";
        }

        if (!rates.TryGetValue(parsed.From, out var fromRate) ||
            !rates.TryGetValue(parsed.To, out var toRate))
        {
            isError = true;
            return $"货币换算不可用：缺少 {parsed.From} 或 {parsed.To} 的汇率";
        }

        // rates 以 USD 为基准
        var usd = parsed.Value / fromRate;
        var result = usd * toRate;

        return $"{Format(parsed.Value)} {parsed.From} = {Format(result)} {parsed.To}";
    }

    /// <summary>换算结果数值，回车复制用。</summary>
    public double? ConvertValue(string text)
    {
        var parsed = TryParse(text);
        if (parsed is null) return null;
        var rates = EnsureRates();
        if (rates is null) return null;
        if (!rates.TryGetValue(parsed.From, out var fromRate) ||
            !rates.TryGetValue(parsed.To, out var toRate)) return null;
        return parsed.Value / fromRate * toRate;
    }

    /// <summary>启动时预取一次汇率，避免首次查询才等网络。</summary>
    public void WarmUp()
    {
        _ = Task.Run(() =>
        {
            try { EnsureRates(); } catch (Exception) { /* 忽略 */ }
        });
    }

    private Dictionary<string, double>? EnsureRates()
    {
        lock (_gate)
        {
            if (_rates is not null && DateTime.UtcNow - _fetchedAt < CacheLifetime)
            {
                return _rates;
            }

            // 已经有一次取数在跑：本次直接按"不可用"返回，等它出结果后下一次查询自然命中缓存
            if (_fetching) return null;

            // 退避窗口内不再发请求，避免离线时每敲一个字符就挂一个 6 秒的超时请求
            if (DateTime.UtcNow < _retryAfterUtc) return null;

            _fetching = true;
        }

        try
        {
            var json = _http.GetStringAsync("https://open.er-api.com/v6/latest/USD")
                .GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("rates", out var ratesElement))
            {
                MarkFailed();
                return null;
            }

            var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in ratesElement.EnumerateObject())
            {
                if (prop.Value.TryGetDouble(out var v)) map[prop.Name] = v;
            }

            lock (_gate)
            {
                _rates = map;
                _fetchedAt = DateTime.UtcNow;
                _lastFetchFailed = false;
                _retryAfterUtc = DateTime.MinValue;
            }
            return map;
        }
        catch (Exception)
        {
            MarkFailed();
            return null;
        }
        finally
        {
            lock (_gate)
            {
                _fetching = false;
            }
        }
    }

    private void MarkFailed()
    {
        lock (_gate)
        {
            _lastFetchFailed = true;
            _rates = null;
            _retryAfterUtc = DateTime.UtcNow + RetryAfterFailure;
        }
    }

    private static string Format(double v)
    {
        var rounded = Math.Round(v, 4, MidpointRounding.AwayFromZero);
        return rounded.ToString("0.####", CultureInfo.InvariantCulture);
    }

    public void Dispose() => _http.Dispose();
}
