using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ContactForm.Core;

/// <summary>Controleert een Cloudflare Turnstile-token via siteverify.</summary>
public sealed class TurnstileVerifier(HttpClient http, string secretKey) : ITurnstileVerifier
{
    private const string Url = "https://challenges.cloudflare.com/turnstile/v0/siteverify";

    public async Task<string?> VerifyAsync(string token, string? remoteIp, CancellationToken ct)
    {
        var form = new Dictionary<string, string> { ["secret"] = secretKey, ["response"] = token };
        if (!string.IsNullOrWhiteSpace(remoteIp)) form["remoteip"] = remoteIp;
        using var resp = await http.PostAsync(Url, new FormUrlEncodedContent(form), ct);
        if (!resp.IsSuccessStatusCode) return null;
        var r = await resp.Content.ReadFromJsonAsync<SiteVerify>(cancellationToken: ct);
        return r is { Success: true } ? r.Hostname ?? "" : null;
    }

    private sealed class SiteVerify
    {
        [JsonPropertyName("success")] public bool Success { get; set; }
        [JsonPropertyName("hostname")] public string? Hostname { get; set; }
    }
}

/// <summary>Verstuurt via de transactionele API van Brevo (https://api.brevo.com/v3/smtp/email).</summary>
public sealed class BrevoMailSender(HttpClient http, string apiKey, string fromAddress) : IMailSender
{
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public async Task SendAsync(MailMessage m, CancellationToken ct)
    {
        var body = new
        {
            sender = new { email = fromAddress, name = m.FromName },
            to = new[] { new { email = m.To } },
            replyTo = m.ReplyTo is null ? null : new { email = m.ReplyTo, name = m.ReplyToName },
            subject = m.Subject,
            htmlContent = m.Html,
            textContent = m.Text,
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.brevo.com/v3/smtp/email")
        {
            Content = JsonContent.Create(body, options: Json),
        };
        req.Headers.Add("api-key", apiKey);
        req.Headers.Add("accept", "application/json");
        using var resp = await http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var detail = await resp.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException($"Brevo {(int)resp.StatusCode}: {detail}");
        }
    }
}
