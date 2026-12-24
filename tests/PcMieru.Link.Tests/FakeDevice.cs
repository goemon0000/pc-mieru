using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

namespace PcMieru.Link.Tests;

/// <summary>What the fake device does with a request instead of its normal answer.</summary>
internal sealed record Answer(byte[] Raw, bool Close = false)
{
    public static Answer Silent => new([]);

    public static Answer Drop => new([], Close: true);
}

/// <summary>The USB side as the specification describes it, on 127.0.0.1 only.</summary>
internal sealed class FakeDevice : IDisposable
{
    public const string RightCode = "12345678";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly X509Certificate2 _certificate = NewCertificate();
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentBag<TcpClient> _clients = [];
    private int _connections;
    private int _wrong;

    public FakeDevice()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptAsync();
    }

    public int Port { get; }

    public int Connections => _connections;

    public int WrongCodes => _wrong;

    public string Code { get; set; } = RightCode;

    /// <summary>Set to make the proofs cover another certificate than the one on the wire: a PC in the middle that passes them on.</summary>
    public bool Relayed { get; set; }

    /// <summary>A device that does not know the code and makes the last proof up.</summary>
    public bool Forges { get; set; }

    /// <summary>Changes the first handshake answer.</summary>
    public Func<JsonObject, byte[]>? Greeting { get; set; }

    public Func<string, JsonObject, long, Answer?>? On { get; set; }

    public ConcurrentQueue<JsonObject> Requests { get; } = new();

    public List<(string Name, byte[] Data)> Files { get; } = [];

    public JsonObject Status { get; set; } = NewStatus(1);

    /// <summary>What the PC says it was started for. Null leaves it out.</summary>
    public string? Mode { get; set; } = "check";

    public static JsonObject NewStatus(long revision, JsonNode? job = null) => new()
    {
        ["job"] = job,
        ["busy"] = false,
        ["measured"] = true,
        ["saved"] = false,
        ["records"] = new JsonObject { ["display"] = "passed" },
        ["revision"] = revision,
    };

    public IEnumerable<string> Ops => Requests.Select(r => (string)r["op"]!);

    public Task<LinkedPc> ConnectAsync(LinkSettings? settings = null, string code = RightCode) =>
        LinkedPc.ConnectAsync("127.0.0.1", Port, code, LinkLanguage.Japanese, settings ?? Samples.Quiet, CancellationToken.None);

    public void DropAll()
    {
        while (_clients.TryTake(out var client))
        {
            client.Dispose();
        }
    }

    public void StopListening() => _listener.Stop();

    public static byte[] Frame(string json) => Frame(Encoding.UTF8.GetBytes(json));

    public static byte[] Frame(byte[] body)
    {
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        return frame;
    }

    public static Answer Ok(long id, JsonObject body, byte[]? content = null)
    {
        body["id"] = id;
        body["ok"] = true;
        return new Answer([.. Frame(body.ToJsonString()), .. content ?? []]);
    }

    public static Answer Refuse(long id, string word) =>
        new(Frame(new JsonObject { ["id"] = id, ["ok"] = false, ["error"] = word }.ToJsonString()));

    public static JsonObject Entry(string name, int bytes, string sha) => new() { ["name"] = name, ["bytes"] = bytes, ["sha256"] = sha };

    private Answer Normal(string op, JsonObject request, long id)
    {
        switch (op)
        {
            case "hello":
                var hello = new JsonObject
                {
                    ["version"] = "0.3.0",
                    ["vendor"] = "Contoso",
                    ["product"] = "Book 14",
                    ["modules"] = new JsonArray(new JsonObject { ["key"] = "display", ["title"] = "Screen", ["auto"] = true }),
                };
                if (Mode is not null)
                {
                    hello["mode"] = Mode;
                }

                return Ok(id, hello);
            case "status":
                return Ok(id, (JsonObject)Status.DeepClone());
            case "results":
                return Ok(id, new JsonObject
                {
                    ["files"] = new JsonArray([.. Files.Select(f => (JsonNode)Entry(f.Name, f.Data.Length, Samples.Sha(f.Data)))]),
                });
            case "file":
                var found = Files.FirstOrDefault(f => f.Name == (string)request["name"]!);
                return found.Name is null
                    ? Refuse(id, "notFound")
                    : Ok(id, new JsonObject { ["bytes"] = found.Data.Length, ["sha256"] = Samples.Sha(found.Data) }, found.Data);
            case "start" or "cancel" or "erase":
                return Ok(id, []);
            default:
                return Refuse(id, "unknown");
        }
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                Interlocked.Increment(ref _connections);
                _clients.Add(client);
                _ = ServeAsync(client);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        try
        {
            using var tls = new SslStream(client.GetStream());
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, _stop.Token);
            if (!await ProveAsync(tls))
            {
                return;
            }

            while (true)
            {
                var request = await ReadAsync(tls);
                Requests.Enqueue(request);
                var (op, id) = ((string)request["op"]!, (long)request["id"]!);
                var answer = On?.Invoke(op, request, id) ?? Normal(op, request, id);
                await tls.WriteAsync(answer.Raw, _stop.Token);
                await tls.FlushAsync(_stop.Token);
                if (answer.Close)
                {
                    return;
                }
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException
            or System.Security.Authentication.AuthenticationException)
        {
        }
        finally
        {
            client.Dispose();
        }
    }

    private async Task<bool> ProveAsync(Stream tls)
    {
        var first = await ReadAsync(tls);
        var der = _certificate.RawData;
        var device = new SrpDevice(Code, Relayed ? [.. der, 0] : der);
        var greeting = new JsonObject
        {
            ["format"] = "pcmieru-link/1",
            ["salt"] = Convert.ToHexStringLower(device.Salt),
            ["b"] = Convert.ToHexStringLower(device.Public),
        };
        await tls.WriteAsync(Greeting?.Invoke(greeting) ?? Frame(greeting.ToJsonString()), _stop.Token);

        var second = await ReadAsync(tls);
        var proof = device.Check(Convert.FromHexString((string)first["a"]!), Convert.FromHexString((string)second["proof"]!));
        if (Forges)
        {
            proof = RandomNumberGenerator.GetBytes(32);
        }

        if (proof is null)
        {
            Interlocked.Increment(ref _wrong);
            await tls.WriteAsync(Frame("""{"error":"code"}"""), _stop.Token);
            await tls.FlushAsync(_stop.Token);
            return false;
        }

        await tls.WriteAsync(Frame(new JsonObject { ["proof"] = Convert.ToHexStringLower(proof) }.ToJsonString()), _stop.Token);
        return true;
    }

    private async Task<JsonObject> ReadAsync(Stream stream)
    {
        var head = new byte[4];
        await stream.ReadExactlyAsync(head, _stop.Token);
        var body = new byte[BinaryPrimitives.ReadInt32BigEndian(head)];
        await stream.ReadExactlyAsync(body, _stop.Token);
        return (JsonObject)JsonNode.Parse(body)!;
    }

    private static X509Certificate2 NewCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=pcmieru-link test", key, HashAlgorithmName.SHA256);
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        // SChannel will not serve with a key that only lives in memory.
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        DropAll();
        _certificate.Dispose();
    }
}
