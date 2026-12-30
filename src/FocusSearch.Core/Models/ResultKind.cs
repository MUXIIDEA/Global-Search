namespace FocusSearch.Core.Models;

/// <summary>结果类别，对应浏览模式与筛选语法。</summary>
public enum ResultKind
{
    App,
    File,
    Folder,
    Setting,
    Calculation,
    Conversion,
    Currency,
    Clipboard,
    Action,
    Web
}

/// <summary>浏览模式（Ctrl+1/2/3/4）。</summary>
public enum BrowseMode
{
    All = 0,
    Apps = 1,
    Files = 2,
    Actions = 3,
    Clipboard = 4
}

/// <summary>查询意图，命中不同检索链路。</summary>
public enum QueryIntent
{
    Empty,
    Keyword,
    Math,
    UnitConversion,
    Currency,
    ActionPhrase,
    Clipboard
}
