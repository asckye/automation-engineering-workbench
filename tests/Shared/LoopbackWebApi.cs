using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TiaMcp.Engine.Tests.Shared;

internal sealed class LoopbackWebApi : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new(TestDeadlines.Hang);
    private readonly X509Certificate2? certificate;
    private readonly Task serve;
    internal readonly ConcurrentQueue<string> Methods = new();
    private readonly Dictionary<string, JsonNode?> variables = new(StringComparer.Ordinal);
    internal Func<string?, bool>? AcceptPassword { get; init; }
    internal bool RefuseLogin { get; init; }
    internal bool ExpectCertificateRejection { get; set; }
    internal JsonNode ReadValue { get; init; } = JsonValue.Create(7)!;
    internal Exception? CertificateRejection { get; private set; }
    internal Task ServerCompletion => serve;
    internal string Host { get; }

    internal LoopbackWebApi(bool useTls = true)
    {
        if (useTls)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=runtime-fixture", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var selfSignedCertificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
            certificate = X509CertificateLoader.LoadPkcs12(selfSignedCertificate.Export(X509ContentType.Pfx), null);
        }
        listener.Start();
        Host = "127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
        serve = Serve();
    }

    private async Task Serve()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var client = await listener.AcceptTcpClientAsync(stop.Token);
                using var tls = certificate == null ? null : new SslStream(client.GetStream());
                if (tls != null)
                    await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, stop.Token);
                Stream stream = (Stream?)tls ?? client.GetStream();
                var header = new List<byte>();
                var one = new byte[1];
                while (!Encoding.ASCII.GetString(header.ToArray()).EndsWith("\r\n\r\n", StringComparison.Ordinal))
                {
                    await stream.ReadExactlyAsync(one, stop.Token);
                    header.Add(one[0]);
                }
                string lengthLine = Encoding.ASCII.GetString(header.ToArray()).Split("\r\n")
                    .Single(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                var body = new byte[int.Parse(lengthLine.Split(':')[1])];
                await stream.ReadExactlyAsync(body, stop.Token);
                var rpc = JsonNode.Parse(body)!;
                JsonNode Reply(JsonNode item)
                {
                    string method = item["method"]!.GetValue<string>();
                    Methods.Enqueue(method);
                    var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = item["id"]!.DeepClone() };
                    if (RefuseLogin || method == "Api.Login" && AcceptPassword?.Invoke((string?)item["params"]?["password"]) == false
                        || method is not ("Api.Login" or "PlcProgram.Read" or "Plc.ReadOperatingMode" or "PlcProgram.Write"))
                        reply["error"] = new JsonObject { ["code"] = 2, ["message"] = "Fixture API refusal." };
                    else if (method == "PlcProgram.Write")
                    {
                        variables[(string)item["params"]!["var"]!] = item["params"]!["value"]?.DeepClone();
                        reply["result"] = true;
                    }
                    else reply["result"] = method switch {
                        "Api.Login" => new JsonObject { ["token"] = "fixture-session-token" },
                        "PlcProgram.Read" => variables.GetValueOrDefault((string)item["params"]!["var"]!, ReadValue)?.DeepClone(),
                        "Plc.ReadOperatingMode" => JsonValue.Create("run"),
                        _ => throw new InvalidOperationException("Unexpected fixture method: " + method)
                    };
                    return reply;
                }
                var response = rpc is JsonArray batch ? new JsonArray(batch.Select(item => Reply(item!)).ToArray()) : Reply(rpc);
                byte[] payload = Encoding.UTF8.GetBytes(response.ToJsonString());
                byte[] headers = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: "
                    + payload.Length + "\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(headers, stop.Token);
                await stream.WriteAsync(payload, stop.Token);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error) when (ExpectCertificateRejection && (error is AuthenticationException or IOException))
        { CertificateRejection = error; }
    }

    internal void Stop()
    {
        stop.Cancel();
        listener.Stop();
    }

    public async ValueTask DisposeAsync()
    {
        Stop();
        try { await serve.WaitAsync(TestDeadlines.Hang); }
        finally { certificate?.Dispose(); stop.Dispose(); }
    }
}

// The channel constructs its usual HTTPS URI. Only this fixture's endpoint is routed to its HTTP listener.
internal sealed class LoopbackTransport : IDisposable
{
    private readonly Func<HttpClientHandler>? previous = TiaMcp.OnlineChannels.Runtime.S7WebApiChannel.HandlerFactory.Value;
    internal LoopbackTransport(string host) =>
        TiaMcp.OnlineChannels.Runtime.S7WebApiChannel.HandlerFactory.Value = () => new Handler(host) { UseProxy = false, AllowAutoRedirect = false };
    public void Dispose() => TiaMcp.OnlineChannels.Runtime.S7WebApiChannel.HandlerFactory.Value = previous;

    private sealed class Handler(string host) : HttpClientHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Xunit.Assert.Equal("https://" + host, uri.GetLeftPart(UriPartial.Authority));
            request.RequestUri = new UriBuilder(uri) { Scheme = "http" }.Uri;
            return base.SendAsync(request, cancellationToken);
        }
    }
}
