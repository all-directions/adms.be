using System.Net;
using System.Text.Json;
using ContactForm.Core;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;

namespace ContactForm.Functions;

/// <summary>POST /api/contact - ontvangt een formulier van een van de geconfigureerde websites.</summary>
public sealed class ContactFunction(ContactService service, ILogger<ContactFunction> log)
{
    private const int MaxBodyBytes = 64 * 1024;

    [Function("contact")]
    public async Task<HttpResponseData> Run(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "contact")] HttpRequestData req,
        CancellationToken ct)
    {
        // De formulieren posten als text/plain (een "simple request"), dus de browser stuurt geen
        // CORS-preflight (OPTIONS). Die zou op Flex Consumption de Function ook niet bereiken.
        // Zet in de Function App GEEN CORS-instellingen: de header hieronder volstaat.
        var origin = Header(req, "Origin");
        var known = service.IsKnownOrigin(origin);

        ContactRequest? body = null;
        try
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int n;
            while ((n = await req.Body.ReadAsync(chunk, ct)) > 0)
            {
                buffer.Write(chunk, 0, n);
                if (buffer.Length > MaxBodyBytes) return await Json(req, origin, known, HttpStatusCode.RequestEntityTooLarge, "too_large");
            }
            buffer.Position = 0;
            body = await JsonSerializer.DeserializeAsync<ContactRequest>(buffer, cancellationToken: ct);
        }
        catch (JsonException)
        {
            body = null;
        }

        var result = await service.HandleAsync(body, origin, ClientIp(req), ct);
        if (result.StatusCode == 200)
            log.LogInformation("Formulier verwerkt voor {Site}", body?.Site);
        else if (result.StatusCode >= 500)
            log.LogError("Formulier niet verstuurd: {Code} (site {Site}): {Detail}", result.Code, body?.Site, result.Detail);
        else
            log.LogWarning("Formulier geweigerd: {Code} (site {Site}, origin {Origin})", result.Code, body?.Site, origin);

        return await Json(req, origin, known, (HttpStatusCode)result.StatusCode, result.Code);
    }

    private static async Task<HttpResponseData> Json(HttpRequestData req, string? origin, bool known, HttpStatusCode status, string code)
    {
        var resp = req.CreateResponse(status);
        if (known) AddCors(resp, origin!);
        resp.Headers.Add("Content-Type", "application/json; charset=utf-8");
        resp.Headers.Add("Cache-Control", "no-store");
        await resp.WriteStringAsync(JsonSerializer.Serialize(new { ok = status == HttpStatusCode.OK, code }));
        return resp;
    }

    /// <summary>Zonder deze header mag de browser het antwoord niet lezen (en toont het formulier een fout).</summary>
    private static void AddCors(HttpResponseData resp, string origin)
    {
        resp.Headers.Add("Access-Control-Allow-Origin", origin);
        resp.Headers.Add("Vary", "Origin");
    }

    private static string? Header(HttpRequestData req, string name) =>
        req.Headers.TryGetValues(name, out var v) ? v.FirstOrDefault() : null;

    /// <summary>Bezoekers-IP (eerste adres in X-Forwarded-For, zonder poort). Alleen een hint voor Turnstile.</summary>
    private static string? ClientIp(HttpRequestData req)
    {
        var ip = Header(req, "X-Forwarded-For")?.Split(',')[0].Trim();
        if (string.IsNullOrEmpty(ip)) return null;
        if (IPAddress.TryParse(ip, out var parsed)) return parsed.ToString();
        var colon = ip.LastIndexOf(':');   // "1.2.3.4:56789"
        return colon > 0 && IPAddress.TryParse(ip[..colon].Trim('[', ']'), out parsed) ? parsed.ToString() : null;
    }
}
