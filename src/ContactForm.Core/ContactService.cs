using System.Net;
using System.Net.Mail;
using System.Text;
using System.Text.RegularExpressions;

namespace ContactForm.Core;

/// <summary>
/// Verwerkt één formulierinzending: controleert site, origin, honeypot, Turnstile en de velden,
/// en stuurt de mail naar het vaste adres van die site.
/// </summary>
public sealed partial class ContactService(
    IReadOnlyDictionary<string, SiteOptions> sites,
    ITurnstileVerifier turnstile,
    IMailSender mail)
{
    public const int MaxFields = 20;
    public const int MaxValueLength = 5000;
    public const int MaxTotalLength = 20000;

    /// <summary>"www.Hippocampus.be" -> "hippocampus.be"</summary>
    public static string Domain(string? host)
    {
        var h = (host ?? "").Trim().TrimEnd('.').ToLowerInvariant();
        return h.StartsWith("www.") ? h[4..] : h;
    }

    /// <summary>
    /// "www.hippocampus.be" -> "hippocampus_be". App settings op Linux mogen alleen letters, cijfers,
    /// punten en underscores bevatten, en ".NET" leest punten niet goed, dus: alles behalve a-z0-9 wordt "_".
    /// </summary>
    public static string SiteKey(string? host) => NonAlnum().Replace(Domain(host), "_");

    /// <summary>Toegelaten origins voor een site.</summary>
    public static IReadOnlyList<string> AllowedOrigins(string domain, SiteOptions site)
    {
        if (!string.IsNullOrWhiteSpace(site.Origins))
            return site.Origins.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(o => o.TrimEnd('/').ToLowerInvariant()).ToList();
        return [$"https://{domain}", $"https://www.{domain}"];
    }

    /// <summary>Is deze origin toegelaten voor eender welke site? (bepaalt of het antwoord een CORS-header krijgt)</summary>
    public bool IsKnownOrigin(string? origin)
    {
        if (origin is null || !Uri.TryCreate(origin, UriKind.Absolute, out var u)) return false;
        var o = origin.TrimEnd('/').ToLowerInvariant();
        if (sites.TryGetValue(SiteKey(u.Host), out var s) && AllowedOrigins(Domain(u.Host), s).Contains(o)) return true;
        return sites.Values.Any(x => !string.IsNullOrWhiteSpace(x.Origins) && AllowedOrigins("", x).Contains(o));
    }

    public async Task<ContactResult> HandleAsync(ContactRequest? req, string? origin, string? remoteIp, CancellationToken ct)
    {
        if (req is null) return ContactResult.Bad("invalid_json");

        var domain = Domain(req.Site);
        if (!sites.TryGetValue(SiteKey(domain), out var site) || string.IsNullOrWhiteSpace(site.To))
            return ContactResult.Forbidden("unknown_site");

        var allowed = AllowedOrigins(domain, site);
        if (origin is null || !allowed.Contains(origin.TrimEnd('/').ToLowerInvariant()))
            return ContactResult.Forbidden("origin_not_allowed");

        // Honeypot ingevuld: doen alsof alles lukte, maar niets versturen.
        if (!string.IsNullOrEmpty(req.Website)) return ContactResult.Ok;

        if (string.IsNullOrWhiteSpace(req.TurnstileToken)) return ContactResult.Bad("captcha_missing");
        var host = await turnstile.VerifyAsync(req.TurnstileToken, remoteIp, ct);
        if (host is null) return ContactResult.Forbidden("captcha_failed");
        var originHost = new Uri(origin).Host.ToLowerInvariant();
        if (!string.Equals(host, originHost, StringComparison.OrdinalIgnoreCase))
            return ContactResult.Forbidden("captcha_host_mismatch");

        var fields = req.Fields ?? [];
        if (fields.Count == 0 || fields.Count > MaxFields) return ContactResult.Bad("invalid_fields");
        var total = 0;
        foreach (var (name, f) in fields)
        {
            if (!FieldName().IsMatch(name)) return ContactResult.Bad("invalid_field_name");
            var v = f?.Value ?? "";
            var l = f?.Label ?? "";
            if (v.Length > MaxValueLength || l.Length > 200) return ContactResult.Bad("field_too_long");
            total += v.Length + l.Length;
        }
        if (total > MaxTotalLength) return ContactResult.Bad("too_long");
        if (fields.Values.All(f => string.IsNullOrWhiteSpace(f?.Value))) return ContactResult.Bad("empty");

        string? replyTo = null;
        if (fields.TryGetValue(site.EmailField, out var emailField) && !string.IsNullOrWhiteSpace(emailField?.Value))
        {
            var e = emailField.Value!.Trim();
            if (!IsValidEmail(e)) return ContactResult.Bad("invalid_email");
            replyTo = e;
        }

        var message = BuildMessage(domain, site, req, fields, replyTo);
        try
        {
            await mail.SendAsync(message, ct);
        }
        catch (Exception ex)
        {
            // De reden (bv. "Brevo 401: Key not found") komt in de log, niet in het antwoord aan de browser.
            return ContactResult.Failed("mail_failed", $"{ex.GetType().Name}: {ex.Message}");
        }
        return ContactResult.Ok;
    }

    public static bool IsValidEmail(string e)
    {
        if (e.Length > 254 || e.Contains('\r') || e.Contains('\n')) return false;
        try
        {
            var a = new MailAddress(e);
            return a.Address == e && a.Host.Contains('.');
        }
        catch (FormatException)
        {
            return false;
        }
    }

    internal static MailMessage BuildMessage(string domain, SiteOptions site, ContactRequest req,
        Dictionary<string, ContactField> fields, string? replyTo)
    {
        var name = string.IsNullOrWhiteSpace(site.Name) ? domain : site.Name;
        var subject = !string.IsNullOrWhiteSpace(req.Subject)
            ? $"{name}: {Clean(req.Subject, 120)}"
            : string.IsNullOrWhiteSpace(site.Subject) ? $"Bericht via {name}" : site.Subject;

        var html = new StringBuilder();
        var text = new StringBuilder();
        html.Append("<table cellpadding=\"6\" style=\"border-collapse:collapse;font-family:Arial,sans-serif;font-size:14px\">");
        foreach (var (fname, f) in fields)
        {
            var label = string.IsNullOrWhiteSpace(f?.Label) ? fname : f!.Label!.Trim();
            var value = (f?.Value ?? "").Trim();
            html.Append("<tr><th align=\"left\" valign=\"top\" style=\"border-bottom:1px solid #ddd\">")
                .Append(WebUtility.HtmlEncode(label))
                .Append("</th><td style=\"border-bottom:1px solid #ddd\">")
                .Append(WebUtility.HtmlEncode(value).Replace("\n", "<br>"))
                .Append("</td></tr>");
            text.Append(label).Append(": ").Append(value).Append('\n');
        }
        html.Append("</table>");
        var footer = $"Verstuurd via het formulier op {domain}{Clean(req.Page, 200)} (taal: {Clean(req.Lang, 5)})";
        html.Append("<p style=\"color:#888;font-size:12px\">").Append(WebUtility.HtmlEncode(footer)).Append("</p>");
        text.Append('\n').Append(footer).Append('\n');

        string? replyName = null;
        if (fields.TryGetValue("Voornaam", out var vn) || fields.TryGetValue("Naam", out vn))
        {
            var n = $"{(fields.TryGetValue("Voornaam", out var a) ? a?.Value : "")} {(fields.TryGetValue("Naam", out var b) ? b?.Value : "")}";
            replyName = Clean(n.Trim(), 100);
        }

        return new MailMessage
        {
            To = site.To,
            Subject = Clean(subject, 150),
            Html = html.ToString(),
            Text = text.ToString(),
            ReplyTo = replyTo,
            ReplyToName = string.IsNullOrWhiteSpace(replyName) ? null : replyName,
            FromName = Clean($"Webformulier {name}", 100),
        };
    }

    /// <summary>Geen regeleinden (header-injectie) en een maximale lengte.</summary>
    private static string Clean(string? s, int max)
    {
        var c = Regex.Replace(s ?? "", @"[\r\n\t]+", " ").Trim();
        return c.Length > max ? c[..max] : c;
    }

    [GeneratedRegex("[^a-z0-9]")]
    private static partial Regex NonAlnum();

    [GeneratedRegex("^[A-Za-z0-9_-]{1,40}$")]
    private static partial Regex FieldName();
}
