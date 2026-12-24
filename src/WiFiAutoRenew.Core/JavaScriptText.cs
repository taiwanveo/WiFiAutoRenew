using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace WiFiAutoRenew.Core;

/// <summary>對入口腳本做最小限度的靜態讀取，不執行 JavaScript。</summary>
internal static partial class JavaScriptText
{
    /// <summary>移除 // 與 /* */ 註解，但保留字串常值內的相同字元（例如 'http://'）。</summary>
    public static string StripComments(string script)
    {
        var output = new StringBuilder(script.Length);
        var quote = '\0';
        for (var i = 0; i < script.Length; i++)
        {
            var c = script[i];
            var next = i + 1 < script.Length ? script[i + 1] : '\0';
            if (quote != '\0')
            {
                output.Append(c);
                if (c == '\\' && next != '\0')
                {
                    output.Append(next);
                    i++;
                }
                else if (c == quote || (c == '\n' && quote != '`'))
                {
                    quote = '\0';
                }
            }
            else if (c == '/' && next == '/')
            {
                while (i + 1 < script.Length && script[i + 1] != '\n')
                {
                    i++;
                }
            }
            else if (c == '/' && next == '*')
            {
                var end = script.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? script.Length : end + 1;
                output.Append(' ');
            }
            else
            {
                if (c is '\'' or '"' or '`')
                {
                    quote = c;
                }

                output.Append(c);
            }
        }

        return output.ToString();
    }

    /// <summary>
    /// 取得頁面內嵌腳本並移除註解。每段分開處理：正規表示式常值裡的引號可能讓掃描器誤判，
    /// 影響不能擴散到其他腳本。
    /// </summary>
    public static string InlineScripts(IDocument document) =>
        string.Join('\n', document.QuerySelectorAll("script:not([src])").Select(s => StripComments(s.TextContent)));

    public static string StripHtmlComments(string html) => HtmlComment().Replace(html, " ");

    /// <summary>找出 <c>name = '值'</c> 或 <c>name = 123</c> 的所有常值，包含 var/let/const 宣告。</summary>
    public static IReadOnlyList<string> LiteralAssignments(string script, string name) =>
        Collect(script, $@"(?<![\w$.]){Regex.Escape(name)}\s*=(?!=)\s*");

    /// <summary>找出 <c>form.name.value = '值'</c>、<c>getElementById('name').value = '值'</c> 等寫法的常值。</summary>
    public static IReadOnlyList<string> FieldValueAssignments(string script, string name) =>
        Collect(script, FieldTarget(name));

    /// <summary>腳本有設定該欄位，但不論右側是否為常值。</summary>
    public static bool AssignsField(string script, string name) =>
        Regex.IsMatch(script, FieldTarget(name), RegexOptions.None, Timeout);

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    private static string FieldTarget(string name) =>
        $@"(?:\.\s*{Regex.Escape(name)}|\(\s*['""]#?{Regex.Escape(name)}['""]\s*\)(?:\s*\[\s*0\s*\])?|\[\s*['""]{Regex.Escape(name)}['""]\s*\])\s*\.\s*value\s*=(?!=)\s*";

    private static string[] Collect(string script, string target) =>
        Regex.Matches(script, target + @"(?:(?<q>['""])(?<v>[^'""\r\n]*)\k<q>|(?<v>\d+)(?![\w.]))", RegexOptions.None, Timeout)
            .Select(m => m.Groups["v"].Value.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex HtmlComment();
}
