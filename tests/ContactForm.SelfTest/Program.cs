// Eenvoudige zelftest zonder testframework: dotnet run --project tests/ContactForm.SelfTest
using ContactForm.Core;

var failures = 0;
void Check(string name, bool ok) { Console.WriteLine($"{(ok ? "OK  " : "FOUT")} {name}"); if (!ok) failures++; }

var sites = new Dictionary<string, SiteOptions>
{
    ["hippocampus_be"] = new() { To = "chef@hippocampus.be", Name = "Hippocampus" },
    ["adenso_be"] = new() { To = "info@adenso.be", Name = "Adenso", Origins = "https://www.adenso.be, https://test.adenso.be" },
};

ContactRequest Req(Action<ContactRequest>? tweak = null)
{
    var r = new ContactRequest
    {
        Site = "www.hippocampus.be", Lang = "nl", Page = "/contact/", TurnstileToken = "tok",
        Fields = new()
        {
            ["Voornaam"] = new() { Label = "Voornaam", Value = "Jan" },
            ["Naam"] = new() { Label = "Naam", Value = "Peeters" },
            ["Email"] = new() { Label = "E-mail", Value = "jan@example.com" },
            ["Bericht"] = new() { Label = "Uw bericht", Value = "Hallo <script>alert(1)</script>\nTweede regel" },
        },
    };
    tweak?.Invoke(r);
    return r;
}

async Task<(ContactResult r, FakeMail m)> Run(ContactRequest req, string? origin = "https://www.hippocampus.be", string? captchaHost = "www.hippocampus.be", bool mailFails = false)
{
    var mail = new FakeMail(mailFails);
    var svc = new ContactService(sites, new FakeTurnstile(captchaHost), mail);
    return (await svc.HandleAsync(req, origin, "1.2.3.4", default), mail);
}

var (ok, mail) = await Run(Req());
Check("geldige inzending wordt verstuurd", ok.StatusCode == 200 && mail.Sent.Count == 1);
var m = mail.Sent.Single();
Check("ontvanger is het vaste adres", m.To == "chef@hippocampus.be");
Check("reply-to is de bezoeker", m.ReplyTo == "jan@example.com" && m.ReplyToName == "Jan Peeters");
Check("HTML wordt ge-encodeerd", m.Html.Contains("&lt;script&gt;") && !m.Html.Contains("<script>"));
Check("regeleinden worden <br>", m.Html.Contains("<br>Tweede regel"));

(ok, mail) = await Run(Req(r => r.Fields!["EmailTo"] = new() { Label = "EmailTo", Value = "spam@evil.example" }));
Check("veld EmailTo verandert de ontvanger niet", mail.Sent.Single().To == "chef@hippocampus.be");

(ok, _) = await Run(Req(r => r.Site = "evil.example"));
Check("onbekende site -> 403", ok.StatusCode == 403 && ok.Code == "unknown_site");

(ok, _) = await Run(Req(), origin: "https://evil.example");
Check("vreemde origin -> 403", ok.StatusCode == 403 && ok.Code == "origin_not_allowed");

(ok, _) = await Run(Req(), origin: null);
Check("geen origin -> 403", ok.StatusCode == 403);

(ok, mail) = await Run(Req(r => r.Website = "http://spam"));
Check("honeypot: 200 maar niets verstuurd", ok.StatusCode == 200 && mail.Sent.Count == 0);

(ok, _) = await Run(Req(r => r.TurnstileToken = ""));
Check("geen captcha -> 400", ok.StatusCode == 400 && ok.Code == "captcha_missing");

(ok, _) = await Run(Req(), captchaHost: null);
Check("ongeldige captcha -> 403", ok.StatusCode == 403 && ok.Code == "captcha_failed");

(ok, _) = await Run(Req(), captchaHost: "other.example");
Check("captcha van ander domein -> 403", ok.Code == "captcha_host_mismatch");

(ok, _) = await Run(Req(r => r.Fields!["Email"].Value = "jan@example.com\r\nBcc: x@y.z"));
Check("header-injectie in e-mail -> 400", ok.Code == "invalid_email");

(ok, _) = await Run(Req(r => r.Fields!["Bericht"].Value = new string('x', 6000)));
Check("te lang veld -> 400", ok.Code == "field_too_long");

(ok, _) = await Run(Req(r => r.Fields!["bad name!"] = new() { Value = "x" }));
Check("ongeldige veldnaam -> 400", ok.Code == "invalid_field_name");

(ok, _) = await Run(Req(), mailFails: true);
Check("mailfout -> 502 met reden voor de log", ok.StatusCode == 502 && ok.Detail is not null && ok.Detail.Contains("kapot"));

(ok, mail) = await Run(Req(r => r.Site = "adenso.be"), origin: "https://test.adenso.be", captchaHost: "test.adenso.be");
Check("extra origin uit instellingen", ok.StatusCode == 200 && mail.Sent.Single().To == "info@adenso.be");

(ok, _) = await Run(Req(r => r.Site = "adenso.be"), origin: "https://adenso.be", captchaHost: "adenso.be");
Check("origin niet in expliciete lijst -> 403", ok.StatusCode == 403);

(ok, mail) = await Run(Req(r => r.Subject = "Reservatieaanvraag: za 13 dec 2026, 19:00, 4 pers.\r\nBcc: x@y.z"));
var subj = mail.Sent.Single().Subject;
Check("onderwerp uit formulier krijgt sitenaam en geen regeleinden",
    subj.StartsWith("Hippocampus: Reservatieaanvraag: za 13 dec 2026") && !subj.Contains('\n') && !subj.Contains('\r'));
(ok, mail) = await Run(Req());
Check("zonder onderwerp: standaardonderwerp", mail.Sent.Single().Subject == "Bericht via Hippocampus");

Check("SiteKey", ContactService.SiteKey("WWW.Hippocampus.be") == "hippocampus_be" && ContactService.SiteKey("be-happy.be") == "be_happy_be");
var svc0 = new ContactService(sites, new FakeTurnstile(null), new FakeMail(false));
Check("IsKnownOrigin", svc0.IsKnownOrigin("https://hippocampus.be/") && svc0.IsKnownOrigin("https://test.adenso.be") && !svc0.IsKnownOrigin("https://evil.example") && !svc0.IsKnownOrigin("https://adenso.be"));

Console.WriteLine(failures == 0 ? "Alles OK" : $"{failures} fout(en)");
return failures == 0 ? 0 : 1;

sealed class FakeTurnstile(string? host) : ITurnstileVerifier
{
    public Task<string?> VerifyAsync(string token, string? remoteIp, CancellationToken ct) => Task.FromResult(host);
}

sealed class FakeMail(bool fail) : IMailSender
{
    public List<MailMessage> Sent { get; } = [];
    public Task SendAsync(MailMessage message, CancellationToken ct)
    {
        if (fail) throw new InvalidOperationException("kapot");
        Sent.Add(message);
        return Task.CompletedTask;
    }
}
