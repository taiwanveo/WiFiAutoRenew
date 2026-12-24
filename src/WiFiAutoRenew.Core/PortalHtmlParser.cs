using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using WiFiAutoRenew.Core.Models;

namespace WiFiAutoRenew.Core;

/// <summary>解析後可直接提交的登入表單，不含帳密。</summary>
public sealed record LoginForm(
    Uri Action,
    IReadOnlyList<KeyValuePair<string, string>> Fields,
    string UsernameField,
    string PasswordField,
    string VlanId,
    IReadOnlyList<string> Warnings)
{
    public IReadOnlyList<KeyValuePair<string, string>> WithCredentials(PortalCredentials credentials) =>
        Fields.Select(f =>
            f.Key == UsernameField ? KeyValuePair.Create(f.Key, credentials.Username)
            : f.Key == PasswordField ? KeyValuePair.Create(f.Key, credentials.Password)
            : f).ToArray();
}

/// <summary><paramref name="Detail"/> 只放欄位名稱等結構資訊，可安全寫入 Log。</summary>
public sealed record FormParseResult(LoginForm? Form, ErrorCode Error, string Detail)
{
    public static FormParseResult Fail(ErrorCode error, string detail) => new(null, error, detail);
}

/// <summary>以 AngleSharp 解析入口登入頁。任何無法確定的情況都回報錯誤，不猜測後提交。</summary>
public static partial class PortalHtmlParser
{
    private const string UsernameField = "username";
    private const string PasswordField = "password";
    private const string AccessCodeField = "accesscode";
    private const string VlanField = "vlan_id";

    public static bool ContainsLoginForm(string html) =>
        html.Contains("<form", StringComparison.OrdinalIgnoreCase) && FindLoginForm(new FormOwnership(html)) is not null;

    public static FormParseResult ParseLoginForm(string html, Uri pageUri)
    {
        var ownership = new FormOwnership(html);
        var document = ownership.Document;
        if (FindLoginForm(ownership) is not { } form)
        {
            return FormParseResult.Fail(ErrorCode.LoginPageFormatChanged, "login form not found");
        }

        if (!string.Equals(form.GetAttribute("method"), "post", StringComparison.OrdinalIgnoreCase))
        {
            return FormParseResult.Fail(ErrorCode.LoginPageFormatChanged, "form method is not POST");
        }

        var elements = ownership.ElementsOf(form);
        if (FindExtraVerification(document, elements) is { } challenge)
        {
            return FormParseResult.Fail(ErrorCode.AdditionalVerificationRequired, challenge);
        }

        var baseUri = document.QuerySelector("base[href]")?.GetAttribute("href") is { } href
            && Uri.TryCreate(pageUri, href, out var declared) ? declared : pageUri;
        var actionText = form.GetAttribute("action")?.Trim();
        if (!Uri.TryCreate(string.IsNullOrEmpty(actionText) ? pageUri : baseUri, actionText ?? "", out var action)
            || !PortalTrust.IsHttp(action))
        {
            return FormParseResult.Fail(ErrorCode.LoginPageFormatChanged, "form action is not usable");
        }

        var script = JavaScriptText.StripComments(string.Join('\n',
            document.QuerySelectorAll("script:not([src])").Select(s => s.TextContent)));
        var warnings = new List<string>();
        var fields = CollectFields(elements, script, warnings);

        if (ResolveVlanId(elements, script) is not { } vlanId)
        {
            return FormParseResult.Fail(ErrorCode.VlanIdUnresolved, "effective vlan_id could not be determined");
        }

        fields = fields.Select(f => f.Key == VlanField ? KeyValuePair.Create(f.Key, vlanId) : f).ToList();
        return new FormParseResult(
            new LoginForm(action, fields, UsernameField, PasswordField, vlanId, warnings), ErrorCode.None, "");
    }

    private static IHtmlFormElement? FindLoginForm(FormOwnership ownership)
    {
        var candidates = ownership.Document.Forms.Where(f =>
        {
            var elements = ownership.ElementsOf(f);
            return HasInput(elements, UsernameField) && HasInput(elements, PasswordField);
        }).ToArray();
        return candidates.FirstOrDefault(f => f.Id == "Enter" || f.GetAttribute("name") == "Enter")
            ?? (candidates.Length == 1 ? candidates[0] : null);
    }

    private static bool HasInput(IReadOnlyList<IElement> elements, string name) =>
        elements.OfType<IHtmlInputElement>().Any(i => i.Name == name && i.Type != "hidden");

    /// <summary>依瀏覽器規則收集會被送出的欄位；form.submit() 不會帶出按鈕。</summary>
    private static List<KeyValuePair<string, string>> CollectFields(IReadOnlyList<IElement> elements, string script, List<string> warnings)
    {
        var fields = new List<KeyValuePair<string, string>>();
        foreach (var element in elements)
        {
            var name = element.GetAttribute("name");
            if (string.IsNullOrEmpty(name) || element.HasAttribute("disabled"))
            {
                continue;
            }

            switch (element)
            {
                case IHtmlInputElement { Type: "submit" or "button" or "reset" or "image" or "file" }:
                    break;
                case IHtmlInputElement { Type: "checkbox" or "radio" } box:
                    if (box.IsDefaultChecked)
                    {
                        fields.Add(new(name, box.GetAttribute("value") ?? "on"));
                    }

                    break;
                case IHtmlInputElement { Type: "hidden" } hidden:
                    fields.Add(new(name, ResolveHiddenValue(hidden, name, script, warnings)));
                    break;
                case IHtmlInputElement input:
                    // 帳密欄位稍後填入；頁面預填的值不沿用。
                    fields.Add(new(name, name is UsernameField or PasswordField ? "" : input.DefaultValue ?? ""));
                    break;
                case IHtmlSelectElement { SelectedOptions.Length: > 0 } select:
                    fields.Add(new(name, select.Value ?? ""));
                    break;
                case IHtmlTextAreaElement area:
                    fields.Add(new(name, area.DefaultValue ?? ""));
                    break;
            }
        }

        return fields;
    }

    private static string ResolveHiddenValue(IHtmlInputElement hidden, string name, string script, List<string> warnings)
    {
        var value = hidden.GetAttribute("value") ?? "";
        if (value.Length > 0 || name == VlanField || !JavaScriptText.AssignsField(script, name))
        {
            return value;
        }

        // 空白欄位由腳本填值：唯一常值才採用，否則保留空白並留下線索供排查。
        if (JavaScriptText.FieldValueAssignments(script, name) is [var literal])
        {
            return literal;
        }

        warnings.Add(name);
        return value;
    }

    /// <summary>JavaScript 的設定值優先於 HTML 初始值；0、缺漏或互相矛盾都視為無法解析。</summary>
    private static string? ResolveVlanId(IReadOnlyList<IElement> elements, string script)
    {
        var input = elements.OfType<IHtmlInputElement>().FirstOrDefault(i => i.Name == VlanField);
        if (input is null)
        {
            return null;
        }

        var assigned = JavaScriptText.LiteralAssignments(script, VlanField)
            .Concat(JavaScriptText.FieldValueAssignments(script, VlanField))
            .Where(v => v.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var value = assigned.Length switch
        {
            0 => input.GetAttribute("value")?.Trim(),
            1 => assigned[0],
            _ => null,
        };

        return int.TryParse(value, out var id) && id is > 0 and <= 4094 ? value : null;
    }

    private static string? FindExtraVerification(IHtmlDocument document, IReadOnlyList<IElement> elements)
    {
        if (document.Scripts.Any(s => ChallengeScript().IsMatch(s.Source ?? "")))
        {
            return "challenge script present";
        }

        if (elements.Where(e => e.LocalName is "img" or "iframe" or "canvas" or "div")
            .Any(e => ChallengeName().IsMatch($"{e.Id} {e.ClassName} {e.GetAttribute("src")}")))
        {
            return "challenge widget present";
        }

        foreach (var element in elements)
        {
            if (element is not (IHtmlInputElement or IHtmlSelectElement or IHtmlTextAreaElement))
            {
                continue;
            }

            var name = element.GetAttribute("name") ?? element.Id ?? "";
            if (ChallengeName().IsMatch(name))
            {
                return $"challenge field: {name}";
            }

            // 需要人填寫、但我們不認得的欄位，一律交給使用者處理。
            if (element is IHtmlInputElement { Type: "text" or "password" or "tel" or "number" or "email" } input
                && name is not (UsernameField or PasswordField or AccessCodeField)
                && string.IsNullOrEmpty(input.DefaultValue))
            {
                return $"unknown input field: {name}";
            }
        }

        return null;
    }

    [GeneratedRegex(@"captcha|turnstile", RegexOptions.IgnoreCase)]
    private static partial Regex ChallengeScript();

    [GeneratedRegex(@"captcha|turnstile|(?:^|[_\-\s])(?:otp|mfa|totp|2fa)(?:$|[_\-\s])|verif(?:y|ication)_?code|one_?time", RegexOptions.IgnoreCase)]
    private static partial Regex ChallengeName();
}
