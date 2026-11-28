using System.Text.Json.Serialization;

namespace ContactForm.Core;

/// <summary>Wat het formulier op de website doorstuurt (JSON).</summary>
public sealed class ContactRequest
{
    [JsonPropertyName("site")] public string? Site { get; set; }
    [JsonPropertyName("lang")] public string? Lang { get; set; }
    [JsonPropertyName("page")] public string? Page { get; set; }
    [JsonPropertyName("turnstileToken")] public string? TurnstileToken { get; set; }

    /// <summary>
    /// Optioneel onderwerp vanuit het formulier, bv. "Reservatieaanvraag: za 13 dec 2026, 19:00, 4 pers.".
    /// Wordt opgeschoond en krijgt altijd de naam van de site ervoor; het ontvangstadres blijft vast.
    /// </summary>
    [JsonPropertyName("subject")] public string? Subject { get; set; }

    /// <summary>Honeypot: een mens laat dit leeg.</summary>
    [JsonPropertyName("website")] public string? Website { get; set; }

    [JsonPropertyName("fields")] public Dictionary<string, ContactField>? Fields { get; set; }
}

public sealed class ContactField
{
    [JsonPropertyName("label")] public string? Label { get; set; }
    [JsonPropertyName("value")] public string? Value { get; set; }
}

/// <summary>Instellingen per website (app settings: Sites__&lt;sleutel&gt;__To, ...).</summary>
public sealed class SiteOptions
{
    /// <summary>Vast ontvangstadres. Komt nooit uit het formulier.</summary>
    public string To { get; set; } = "";

    /// <summary>Weergavenaam van de website, bv. "Hippocampus".</summary>
    public string Name { get; set; } = "";

    /// <summary>Toegelaten origins, komma-gescheiden. Leeg = https://&lt;domein&gt; en https://www.&lt;domein&gt;.</summary>
    public string Origins { get; set; } = "";

    /// <summary>Naam van het veld met het e-mailadres van de bezoeker (wordt Reply-To).</summary>
    public string EmailField { get; set; } = "Email";

    /// <summary>Optionele onderwerpregel; standaard "Bericht via &lt;Name&gt;".</summary>
    public string Subject { get; set; } = "";
}

public sealed class MailMessage
{
    public required string To { get; init; }
    public required string Subject { get; init; }
    public required string Html { get; init; }
    public required string Text { get; init; }
    public string? ReplyTo { get; init; }
    public string? ReplyToName { get; init; }
    public string? FromName { get; init; }
}

/// <summary>
/// Resultaat van een inzending. <see cref="Detail"/> is alleen voor de log (bv. de foutmelding van Brevo)
/// en gaat nooit terug naar de browser.
/// </summary>
public sealed record ContactResult(int StatusCode, string Code, string? Detail = null)
{
    public static readonly ContactResult Ok = new(200, "ok");
    public static ContactResult Bad(string code) => new(400, code);
    public static ContactResult Forbidden(string code) => new(403, code);
    public static ContactResult Failed(string code, string? detail = null) => new(502, code, detail);
}

public interface ITurnstileVerifier
{
    /// <summary>Geeft de hostname terug waarop de captcha werd opgelost, of null als de token ongeldig is.</summary>
    Task<string?> VerifyAsync(string token, string? remoteIp, CancellationToken ct);
}

public interface IMailSender
{
    Task SendAsync(MailMessage message, CancellationToken ct);
}
