using FocusSearch.Core.Models;

namespace FocusSearch.Core.Providers;

/// <summary>
/// 搜索提供器。意图分流的关键：算式与单位走本地求值，应用与设置走内存表，
/// 文件走索引，动作与剪贴板走各自注册表。
/// </summary>
public interface ISearchProvider
{
    /// <summary>提供器名称，用于设置里的来源开关。</summary>
    string Name { get; }

    /// <summary>是否参与本次查询。</summary>
    bool CanHandle(SearchQuery query);

    /// <summary>执行检索。实现需自行控制耗时，不得抛异常。</summary>
    IReadOnlyList<SearchResult> Search(SearchQuery query);
}
