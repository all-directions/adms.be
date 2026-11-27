using ContactForm.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var host = new HostBuilder()
    .ConfigureFunctionsWorkerDefaults()
    .ConfigureServices((ctx, services) =>
    {
        var cfg = ctx.Configuration;
        string Required(string key) =>
            cfg[key] is { Length: > 0 } v ? v : throw new InvalidOperationException($"App setting '{key.Replace(":", "__")}' ontbreekt.");

        // Sites__<sleutel>__To / __Name / __Subject / __Origins / __EmailField
        var sites = cfg.GetSection("Sites").GetChildren().ToDictionary(
            s => s.Key.ToLowerInvariant(),
            s => new SiteOptions
            {
                To = s["To"] ?? "",
                Name = s["Name"] ?? "",
                Subject = s["Subject"] ?? "",
                Origins = s["Origins"] ?? "",
                EmailField = s["EmailField"] is { Length: > 0 } ef ? ef : "Email",
            });

        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        services.AddSingleton(new ContactService(
            sites,
            new TurnstileVerifier(http, Required("Turnstile:SecretKey")),
            new BrevoMailSender(http, Required("Brevo:ApiKey"), Required("Mail:From"))));
    })
    .Build();

host.Run();
