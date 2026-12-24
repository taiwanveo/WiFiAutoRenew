using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;

namespace WiFiAutoRenew.Core;

/// <summary>
/// 判斷元素屬於哪個表單。入口把 &lt;form&gt; 直接包在表格列之間，解析後輸入框不會是表單的子元素；
/// 瀏覽器靠解析時「開啟中的表單」判斷歸屬，AngleSharp 沒有保留，因此以原始碼位置重建。
/// </summary>
internal sealed partial class FormOwnership
{
    private readonly string _markup;

    public FormOwnership(string html)
    {
        html = html.ReplaceLineEndings("\n");
        Document = new HtmlParser(new HtmlParserOptions { IsKeepingSourceReferences = true }).ParseDocument(html);

        // 腳本與註解裡的 "</form>" 只是文字，以等長空白取代以保持位置不變。
        _markup = NonMarkup().Replace(html, m => new string(' ', m.Length));
    }

    public IHtmlDocument Document { get; }

    public IReadOnlyList<IElement> ElementsOf(IHtmlFormElement form)
    {
        var start = PositionOf(form);
        var end = start < 0 ? -1 : _markup.IndexOf("</form", start, StringComparison.OrdinalIgnoreCase);
        if (start >= 0 && end < 0)
        {
            end = _markup.Length;
        }

        return Document.All.Where(e => e != form && Belongs(e)).ToArray();

        bool Belongs(IElement element)
        {
            if (element.GetAttribute("form") is { Length: > 0 } id)
            {
                return id == form.Id;
            }

            if (element.Closest("form") is { } ancestor)
            {
                return ancestor == form;
            }

            var position = PositionOf(element);
            return position > start && position < end;
        }
    }

    private static int PositionOf(IElement element) => element.SourceReference?.Position.Index ?? -1;

    [GeneratedRegex(@"<!--.*?-->|<(script|style|textarea)\b.*?</\1\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex NonMarkup();
}
