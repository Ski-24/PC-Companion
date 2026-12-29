using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PCCompanion.Watch;

internal sealed class WatchServer(Pairings clients, AudioControl control, Func<IPAddress, bool> allowed)
{
    public const int Port = 47832;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static string Fingerprint(RSA key) =>
        Convert.ToHexString(SHA256.HashData(key.ExportRSAPublicKey()));

    public static X509Certificate2 CreateCertificate(RSA key)
    {
        var request = new CertificateRequest("CN=PC Companion", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("pc-companion.local");
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection
            { new("1.3.6.1.5.5.7.3.1") }, false));
        using var leaf = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(90));
        // Schannel needs a user key container for TLS. Do not persist the
        // temporary certificate or install a trusted root.
        return new X509Certificate2(leaf.Export(X509ContentType.Pfx), (string?)null, X509KeyStorageFlags.UserKeySet);
    }

    // No defaults, config-driven endpoints, request logging, redirects or MVC.
    public IWebHost Build(IPAddress address, X509Certificate2 identity) =>
        new WebHostBuilder()
        .UseSetting(WebHostDefaults.PreventHostingStartupKey, "true")
        .PreferHostingUrls(false)
        .UseKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxConcurrentConnections = 12;
            options.Limits.MaxRequestBodySize = 2048;
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(5);
            options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(15);
            options.Listen(address, Port, endpoint =>
            {
                endpoint.Protocols = HttpProtocols.Http1;
                endpoint.UseHttps(tls =>
                {
                    tls.ServerCertificate = identity;
                    tls.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
                });
            });
        }).Configure(app => app.Run(Handle)).Build();

    private async Task Handle(HttpContext context)
    {
        var response = context.Response;
        response.Headers.CacheControl = "no-store";
        var request = context.Request;
        try
        {
            if (!request.IsHttps || context.Connection.RemoteIpAddress is not { } peer || !allowed(peer))
            {
                response.StatusCode = 403;
                return;
            }

            bool post = request.Method == "POST";
            if (request.QueryString.HasValue || request.Headers.ContainsKey("Origin"))
            {
                response.StatusCode = 400;
                return;
            }
            if (post && request.Path.Value == "/v1/pair")
            {
                var pair = await Body<PairRequest>(request);
                response.StatusCode = clients.Request(pair.Digest);
                return;
            }
            if (request.Path.Value != "/v1/audio" || (!post && request.Method != "GET"))
            {
                response.StatusCode = 404;
                return;
            }
            var auth = clients.Authorize(request.Headers.Authorization.ToString(), out var client);
            if (auth != 200)
            {
                response.StatusCode = auth;
                return;
            }

            var write = post ? await Body<AudioWrite>(request) : null;
            // Recheck after reading the body and acquiring the audio lock.
            // Revocation, disconnect or disable invalidates a waiting request.
            var (status, state) = control.Execute(client, write, () =>
                !context.RequestAborted.IsCancellationRequested && allowed(peer) &&
                clients.Authorize(request.Headers.Authorization.ToString(), out _) == 200);
            response.StatusCode = status;
            if (state != null) await response.WriteAsJsonAsync(state, Json, context.RequestAborted);
        }
        catch (JsonException) { response.StatusCode = 400; }
        catch (Microsoft.AspNetCore.Http.BadHttpRequestException ex) { response.StatusCode = ex.StatusCode; }
        catch (Exception) { if (!response.HasStarted) response.StatusCode = 503; }
    }

    private static async Task<T> Body<T>(HttpRequest request)
    {
        if (!request.HasJsonContentType() || request.ContentLength is 0 or > 2048)
            throw new JsonException();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(request.HttpContext.RequestAborted);
        limit.CancelAfter(TimeSpan.FromSeconds(3));
        using var document = await JsonDocument.ParseAsync(request.Body, cancellationToken: limit.Token);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException();
        var seen = new HashSet<string>();
        foreach (var item in root.EnumerateObject())
            if (!seen.Add(item.Name) || item.Value.ValueKind == JsonValueKind.Null) throw new JsonException();
        return root.Deserialize<T>(Json) ?? throw new JsonException();
    }
}
