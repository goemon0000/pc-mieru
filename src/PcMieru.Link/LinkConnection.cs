using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Unicode;

namespace PcMieru.Link;

/// <summary>One answer: the JSON object, the word of a refusal, and the raw bytes that followed.</summary>
internal sealed record LinkReply(JsonElement Body, LinkError? Refusal, byte[] Content);

/// <summary>One authenticated connection. Any failure leaves the stream out of step, so the owner drops it.</summary>
internal sealed class LinkConnection : IDisposable
{
    private const int MaxFrame = 256 * 1024;
    private const string Format = "pcmieru-link/1";

    private readonly Stream _stream;
    private long _id;

    private LinkConnection(Stream stream) => _stream = stream;

    public static async Task<LinkConnection> OpenAsync(
        string address, int port, string code, LinkSettings settings, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(settings.Connect);
        LinkConnection? connection = null;
        try
        {
            var (stream, certificate) = await LinkSocket.OpenAsync(address, port, settings.AllowLoopback, limit.Token).ConfigureAwait(false);
            connection = new LinkConnection(stream);
            await connection.ProveAsync(code, certificate, limit.Token).ConfigureAwait(false);
            return connection;
        }
        catch (Exception e)
        {
            connection?.Dispose();
            if (e is OperationCanceledException && !ct.IsCancellationRequested)
            {
                throw new LinkException(LinkError.Timeout);
            }

            if (e is IOException or ObjectDisposedException)
            {
                throw new LinkException(LinkError.Disconnected);
            }

            throw;
        }
    }

    private async Task ProveAsync(string code, byte[] certificate, CancellationToken ct)
    {
        var secret = Srp.NewSecret();
        await SendAsync(
            w =>
            {
                w.WriteString("format", Format);
                w.WriteString("a", Convert.ToHexStringLower(Srp.Public(secret)));
            },
            ct).ConfigureAwait(false);

        var hello = await ReceiveAsync(ct).ConfigureAwait(false);
        ThrowHandshakeError(hello);
        if (LinkReplies.Token(hello, "format", 32) != Format)
        {
            throw new LinkException(LinkError.Version);
        }

        var salt = LinkReplies.Hex(hello, "salt", 16);
        var serverPublic = LinkReplies.Hex(hello, "b", Srp.Size);
        var (client, server) = Srp.Answer(code, certificate, secret, salt, serverPublic);
        await SendAsync(w => w.WriteString("proof", Convert.ToHexStringLower(client)), ct).ConfigureAwait(false);

        var answer = await ReceiveAsync(ct).ConfigureAwait(false);
        ThrowHandshakeError(answer);
        // Nothing is asked of the other side until it has shown that it knows the code and saw the same certificate.
        if (!CryptographicOperations.FixedTimeEquals(LinkReplies.Hex(answer, "proof", 32), server))
        {
            throw new LinkException(LinkError.NotTheDevice);
        }
    }

    private static void ThrowHandshakeError(JsonElement body)
    {
        if (body.TryGetProperty("error", out _))
        {
            throw new LinkException(LinkReplies.Token(body, "error", 32) switch
            {
                "code" => LinkError.WrongCode,
                "version" => LinkError.Version,
                "inUse" => LinkError.InUse,
                _ => LinkError.Protocol,
            });
        }
    }

    /// <summary>Sends one request and reads its answer. <paramref name="content"/> says that raw bytes follow a good answer.</summary>
    public async Task<LinkReply> RequestAsync(
        string op, (string Name, string Value)? argument, bool content, TimeSpan timeout, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            var id = ++_id;
            await SendAsync(
                w =>
                {
                    w.WriteNumber("id", id);
                    w.WriteString("op", op);
                    if (argument is { } a)
                    {
                        w.WriteString(a.Name, a.Value);
                    }
                },
                limit.Token).ConfigureAwait(false);

            var body = await ReceiveAsync(limit.Token).ConfigureAwait(false);
            if (LinkReplies.Long(body, "id") != id)
            {
                throw new LinkException(LinkError.Protocol);
            }

            if (!LinkReplies.Bool(body, "ok"))
            {
                var refusal = LinkReplies.Token(body, "error", 32) switch
                {
                    "busy" => LinkError.Busy,
                    "notMeasured" => LinkError.NotMeasured,
                    "notFound" => LinkError.NotFound,
                    "private" => LinkError.Private,
                    "notAllowed" => LinkError.NotAllowed,
                    "failed" => LinkError.Failed,
                    _ => LinkError.Refused,
                };
                return new LinkReply(body, refusal, []);
            }

            if (!content)
            {
                // Bytes that nobody asked for would be read as the next frame.
                return body.TryGetProperty("bytes", out _) ? throw new LinkException(LinkError.Protocol) : new LinkReply(body, null, []);
            }

            var data = new byte[LinkReplies.FileLength(body)];
            await _stream.ReadExactlyAsync(data, limit.Token).ConfigureAwait(false);
            return new LinkReply(body, null, data);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new LinkException(LinkError.Timeout);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            throw new LinkException(LinkError.Disconnected);
        }
    }

    private async Task SendAsync(Action<Utf8JsonWriter> fill, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        buffer.Write(stackalloc byte[4]);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            fill(writer);
            writer.WriteEndObject();
        }

        var frame = buffer.ToArray();
        BinaryPrimitives.WriteInt32BigEndian(frame, frame.Length - 4);
        await _stream.WriteAsync(frame, ct).ConfigureAwait(false);
        await _stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private async Task<JsonElement> ReceiveAsync(CancellationToken ct)
    {
        var head = new byte[4];
        await _stream.ReadExactlyAsync(head, ct).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadUInt32BigEndian(head);
        if (length is 0 or > MaxFrame)
        {
            throw new LinkException(LinkError.Protocol);
        }

        var json = new byte[length];
        await _stream.ReadExactlyAsync(json, ct).ConfigureAwait(false);
        if (!Utf8.IsValid(json))
        {
            throw new LinkException(LinkError.Protocol);
        }

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new LinkException(LinkError.Protocol);
            }

            Decode(document.RootElement);
            return document.RootElement.Clone();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw new LinkException(LinkError.Protocol);
        }
    }

    /// <summary>A lone surrogate written as an escape parses but throws when read: find it here, once, instead of at every read.</summary>
    private static void Decode(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                _ = element.GetString();
                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    _ = property.Name;
                    Decode(property.Value);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Decode(item);
                }

                break;
        }
    }

    public void Dispose() => _stream.Dispose();
}
