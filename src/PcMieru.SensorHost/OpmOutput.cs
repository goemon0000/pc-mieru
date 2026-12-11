using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using PcMieru.Core;
using PcMieru.Core.Hardware.Display;
using PcMieru.Core.Hardware.Native;

namespace PcMieru.SensorHost;

internal static unsafe class OpmOutput
{
    // Windows SDK opmapi.h (IOPMVideoOutputVtbl and OPM request GUIDs).
    private const int StartInitializationSlot = 3;
    private const int FinishInitializationSlot = 4;
    private const int GetInformationSlot = 5;
    private const int OpmSemantics = 1;
    private static readonly Guid ConnectorRequest = new("81d0bfd5-6afe-48c2-99c0-95a08f97c5da");
    private static readonly Guid CapabilityRequest = new("38f2a801-9a6c-48bb-9107-b6696e6f1797");
    private static readonly Guid ActualRequest = new("1957210a-7766-452a-b99a-d27aed54f03a");
    private const uint Hdcp = 0x8;
    private const int MacSize = 16;
    private const int NonceSize = 16;
    private const int RequestSize = MacSize + NonceSize + 16 + sizeof(uint) * 2 + 4056;
    private const int ResponseSize = MacSize + sizeof(uint) + 4076;
    private const int StandardInfoSize = NonceSize + sizeof(uint) * 4;
    private const int EncryptedInitSize = 256;
    private const int MaxCertificateBytes = 64 * 1024;

    public static DisplayProtectionRow Read(nint monitor, DisplayProtectionRow row, long deadline)
    {
        nint outputs = 0;
        uint count = 0;
        var apartment = CoInitializeEx(0, 0); // COINIT_MULTITHREADED
        if (apartment < 0)
        {
            return FromFailure(row, "CoInitializeEx", apartment);
        }

        try
        {
            CheckDeadline(deadline);
            var hr = OPMGetVideoOutputsFromHMONITOR(monitor, OpmSemantics, out count, out outputs);
            if (hr != 0)
            {
                return FromFailure(row, DisplayProtection.Enumeration, hr);
            }

            if (count != 1 || outputs == 0 || *(nint*)outputs == 0)
            {
                return MissingOutput(row, count);
            }

            return Query(*(nint*)outputs, row, deadline);
        }
        catch (TimeoutException)
        {
            return DisplayProtection.Missing(row, ValueStatus.Timeout, "deadlineExceeded", "OPM route deadline");
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return DisplayProtection.Missing(row, ValueStatus.Unsupported, "apiUnavailable",
                $"{DisplayProtection.Enumeration}: {ex.GetType().Name}");
        }
        catch (CryptographicException)
        {
            return DisplayProtection.Missing(row, ValueStatus.Unsupported, "authenticationFailed",
                "IOPMVideoOutput: cryptographic verification could not be completed");
        }
        finally
        {
            if (outputs != 0)
            {
                for (uint i = 0; i < count; i++)
                {
                    Dxgi.ReleaseCom(((nint*)outputs)[i]);
                }

                Marshal.FreeCoTaskMem(outputs);
            }

            CoUninitialize();
        }
    }

    private static DisplayProtectionRow Query(nint output, DisplayProtectionRow row, long deadline)
    {
        var vtbl = *(nint**)output;
        var start = (delegate* unmanaged[Stdcall]<nint, byte*, nint*, uint*, int>)vtbl[StartInitializationSlot];
        var finish = (delegate* unmanaged[Stdcall]<nint, byte*, int>)vtbl[FinishInitializationSlot];
        Span<byte> initialization = stackalloc byte[NonceSize + MacSize + 2 * sizeof(uint)];
        byte[]? encrypted = null;
        nint certificate = 0;
        uint size = 0;
        try
        {
            CheckDeadline(deadline);
            int hr;
            fixed (byte* plain = initialization)
            {
                hr = start(output, plain, &certificate, &size);
            }

            if (hr != 0)
            {
                return FromFailure(row, "IOPMVideoOutput::StartInitialization", hr);
            }

            CheckDeadline(deadline);
            using var key = ReadDriverKey(certificate, size, out var certificateFailure);
            if (key is null)
            {
                return DisplayProtection.Missing(row, ValueStatus.Unsupported, "authenticationFailed",
                    FormattableString.Invariant($"StartInitialization: certificate verification failed ({size} bytes); {certificateFailure}"));
            }

            CheckDeadline(deadline);
            RandomNumberGenerator.Fill(initialization[NonceSize..]);
            var sequence = BinaryPrimitives.ReadUInt32LittleEndian(initialization[(NonceSize + MacSize)..]);
            // Microsoft OPM Example Code specifies RSAES-OAEP with SHA-512 for this handshake.
            encrypted = key.Encrypt(initialization, RSAEncryptionPadding.OaepSHA512);
            if (encrypted.Length != EncryptedInitSize)
            {
                return DisplayProtection.Missing(row, ValueStatus.Unsupported, "authenticationFailed",
                    "FinishInitialization: unexpected RSA ciphertext size");
            }

            CheckDeadline(deadline);
            fixed (byte* ciphertext = encrypted)
            {
                hr = finish(output, ciphertext);
            }

            return hr == 0
                ? ReadFields(output, initialization.Slice(NonceSize, MacSize), sequence, row, deadline)
                : FromFailure(row, "IOPMVideoOutput::FinishInitialization", hr);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(initialization);
            if (encrypted is not null)
            {
                CryptographicOperations.ZeroMemory(encrypted);
            }

            if (certificate != 0)
            {
                if (size <= MaxCertificateBytes)
                {
                    CryptographicOperations.ZeroMemory(new Span<byte>((void*)certificate, (int)size));
                }

                Marshal.FreeCoTaskMem(certificate);
            }
        }
    }

    private static RSA? ReadDriverKey(nint certificate, uint size, out string? failure)
    {
        if (certificate == 0 || size is 0 or > MaxCertificateBytes)
        {
            failure = "invalid driver certificate buffer";
            return null;
        }

        var bytes = new ReadOnlySpan<byte>((void*)certificate, (int)size).ToArray();
        try
        {
            return OpmCertificates.ReadVerifiedDriverKey(bytes, out failure);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static DisplayProtectionRow ReadFields(nint output, ReadOnlySpan<byte> key, uint sequence, DisplayProtectionRow row, long deadline)
    {
        var connector = ReadInformation(output, key, ref sequence, ConnectorRequest, DisplayProtection.Connector, deadline);
        var capability = ReadNext(output, key, ref sequence, CapabilityRequest, DisplayProtection.Capability, connector, deadline);
        var actual = ReadNext(output, key, ref sequence, ActualRequest, DisplayProtection.Actual, capability, deadline);
        Reading[] readings = [connector, capability, actual];
        var authentication = readings.FirstOrDefault(r => r.Reason == "authenticationFailed");
        if (authentication.Reason is not null)
        {
            return DisplayProtection.Missing(row, ValueStatus.Unsupported, authentication.Reason,
                $"{authentication.Value.Source}: {authentication.Value.Detail}");
        }

        var kind = connector.Value.Map(ConnectorType) with { Detail = connector.Value.Detail };
        if (kind.IsOk && kind.Data == "UNKNOWN")
        {
            kind = Value.Unsupported<string>(DisplayProtection.Connector,
                AppendDetail(kind.Detail, $"Unknown OPM connector 0x{connector.Value.Data:X8}"));
        }
        else if (kind.IsOk && kind.Data != row.OutputTechnology.Data)
        {
            kind = kind with { Detail = AppendDetail(kind.Detail, "The OPM physical connector differs from the DisplayConfig path technology") };
        }

        var hasHdcp = capability.Value.Map(bits => (bits & Hdcp) != 0);
        if (hasHdcp.IsOk)
        {
            hasHdcp = hasHdcp with { Detail = AppendDetail(capability.Value.Detail, $"Protection flags 0x{capability.Value.Data:X8}") };
        }

        var active = actual.Value.Map(level => level == 1) with { Detail = actual.Value.Detail }; // OPM_HDCP_ON
        var reason = readings.FirstOrDefault(r => r.Reason is not null and not "apiUnavailable").Reason;
        if (actual.Value.IsOk && actual.Value.Data > 1) // OPM_HDCP_OFF = 0, OPM_HDCP_ON = 1
        {
            active = Value.Unsupported<bool>(DisplayProtection.Actual,
                AppendDetail(active.Detail, $"Unrecognized protection level {actual.Value.Data}"));
            reason ??= "driverStatus";
        }

        return DisplayProtection.WithEvidence(row, kind, hasHdcp, active, reason);
    }

    private static string AppendDetail(string? existing, string detail) =>
        existing is null ? detail : $"{existing}. {detail}";

    private static Reading ReadNext(nint output, ReadOnlySpan<byte> key, ref uint sequence, Guid query, string api,
        Reading previous, long deadline) =>
        previous.Stop
            ? new Reading(Value.Missing<uint>(previous.Value.Status, api, $"Session stopped at {previous.Value.Source}: {previous.Value.Detail}"),
                previous.Reason, true)
            : ReadInformation(output, key, ref sequence, query, api, deadline);

    private static Reading ReadInformation(nint output, ReadOnlySpan<byte> key, ref uint sequence, Guid query, string api, long deadline)
    {
        CheckDeadline(deadline);
        var vtbl = *(nint**)output;
        var read = (delegate* unmanaged[Stdcall]<nint, byte*, byte*, int>)vtbl[GetInformationSlot];
        Span<byte> request = stackalloc byte[RequestSize];
        Span<byte> response = stackalloc byte[ResponseSize];
        request.Clear();
        response.Clear();
        try
        {
            var nonce = request.Slice(MacSize, NonceSize);
            RandomNumberGenerator.Fill(nonce);
            _ = query.TryWriteBytes(request[(MacSize + NonceSize)..]);
            var fields = request[(MacSize + NonceSize + 16)..];
            BinaryPrimitives.WriteUInt32LittleEndian(fields, sequence);
            if (query == ActualRequest)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(fields[sizeof(uint)..], sizeof(uint));
                BinaryPrimitives.WriteUInt32LittleEndian(fields[(sizeof(uint) * 2)..], Hdcp);
            }

            ComputeMac(key, request[MacSize..], request[..MacSize]);
            int hr;
            fixed (byte* input = request, result = response)
            {
                hr = read(output, input, result);
            }

            if (hr != 0)
            {
                var (status, reason) = HResult(hr);
                // The actual-level method may explicitly refuse HDCP on this output. Only the
                // authenticated capabilities response can establish non-support.
                var hdcpUnavailable = query == ActualRequest && hr == unchecked((int)0xC0262513);
                return new Reading(Value.Missing<uint>(status, api, $"GetInformation HRESULT 0x{hr:X8}"),
                    hdcpUnavailable ? null : reason, status is ValueStatus.Denied or ValueStatus.Gone);
            }

            sequence = unchecked(sequence + 1);
            return ValidateResponse(key, nonce, response, api);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(request);
            CryptographicOperations.ZeroMemory(response);
        }
    }

    internal static Reading ValidateResponse(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> response, string api)
    {
        if (response.Length != ResponseSize ||
            BinaryPrimitives.ReadUInt32LittleEndian(response[MacSize..]) != StandardInfoSize)
        {
            return Invalid("unexpected OPM_STANDARD_INFORMATION length");
        }

        Span<byte> expected = stackalloc byte[MacSize];
        ComputeMac(key, response[MacSize..], expected);
        var macMatches = CryptographicOperations.FixedTimeEquals(expected, response[..MacSize]);
        CryptographicOperations.ZeroMemory(expected);
        if (!macMatches)
        {
            return Invalid("OMAC mismatch");
        }

        var info = response[(MacSize + sizeof(uint))..];
        if (!CryptographicOperations.FixedTimeEquals(nonce, info[..NonceSize]))
        {
            return Invalid("response nonce mismatch");
        }

        // The documented reserved fields should be zero. An authenticated nonzero value is diagnostic detail.
        var reservedDetail = BinaryPrimitives.ReadUInt64LittleEndian(info[(NonceSize + 2 * sizeof(uint))..]) == 0
            ? null : "OPM_STANDARD_INFORMATION reserved fields are nonzero";
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(info[NonceSize..]);
        if (flags != 0) // OPM_STATUS_NORMAL
        {
            return new Reading(Value.Failed<uint>(api, AppendDetail(reservedDetail, StatusFlags(flags))), "driverStatus", true);
        }

        var value = Value.Ok(BinaryPrimitives.ReadUInt32LittleEndian(info[(NonceSize + sizeof(uint))..]), api);
        return new Reading(value with { Detail = reservedDetail });

        Reading Invalid(string detail) => new(Value.Unsupported<uint>(api, detail), "authenticationFailed", true);
    }

    private static string StatusFlags(uint flags)
    {
        var names = new List<string>();
        if ((flags & 1) != 0) names.Add("OPM_STATUS_LINK_LOST");
        if ((flags & 2) != 0) names.Add("OPM_STATUS_RENEGOTIATION_REQUIRED");
        if ((flags & 4) != 0) names.Add("OPM_STATUS_TAMPERING_DETECTED");
        if ((flags & 8) != 0) names.Add("OPM_STATUS_REVOKED_HDCP_DEVICE_ATTACHED");
        return $"OPM status 0x{flags:X8} {string.Join(", ", names)}".TrimEnd();
    }

    private static string ConnectorType(uint value)
    {
        if (value == uint.MaxValue)
        {
            return "OTHER"; // OPM_CONNECTOR_TYPE_OTHER
        }

        // OPM Connector Type Flags says to ignore the COPP-only INTERNAL bit.
        return (value & 0x7FFFFFFF) switch
        {
            14 => "RESERVED",
            var type when type <= 15 => DisplayProtection.Technology((int)type),
            _ => "UNKNOWN",
        };
    }

    internal static DisplayProtectionRow MissingOutput(DisplayProtectionRow row, uint count) =>
        DisplayProtection.Missing(row, ValueStatus.Unsupported, count == 0 ? "apiUnavailable" : "ambiguousOutput",
            FormattableString.Invariant($"{DisplayProtection.Enumeration}: returned {count} outputs; one non-null output is required"));

    private static DisplayProtectionRow FromFailure(DisplayProtectionRow row, string api, int hr)
    {
        var (status, reason) = HResult(hr);
        return DisplayProtection.Missing(row, status, reason, $"{api}: HRESULT 0x{hr:X8}");
    }

    internal static (ValueStatus Status, string Reason) HResult(int hr) => unchecked((uint)hr) switch
    {
        0x80070005 => (ValueStatus.Denied, "accessDenied"), // E_ACCESSDENIED
        0xC026251A or 0xC026251B => (ValueStatus.Gone, "topologyChanged"), // VIDEO_OUTPUT_NO_LONGER_EXISTS / SESSION_TYPE_CHANGE_IN_PROGRESS
        0xC0262503 or 0xC026251D => (ValueStatus.Unsupported, "authenticationFailed"), // Invalid encrypted parameters / sequence or OMAC.
        0x80004001 or 0x80004002 or 0x80070032 or 0xC0262500 or 0xC0262505 or 0xC0262513 or 0xC026251F =>
            (ValueStatus.Unsupported, "apiUnavailable"), // E_NOTIMPL / unsupported OPM output or request
        _ => (ValueStatus.Error, "driverStatus"),
    };

    internal readonly record struct Reading(Value<uint> Value, string? Reason = null, bool Stop = false);

    private static void CheckDeadline(long deadline)
    {
        if (Environment.TickCount64 >= deadline)
        {
            throw new TimeoutException();
        }
    }

    // AES-CMAC is OMAC1. CNG owns the hash object and key; all input/output buffers stay in this process.
    internal static void ComputeMac(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data, Span<byte> mac)
    {
        // BCRYPT_AES_CMAC_ALG_HANDLE pseudo-handle (bcrypt.h); no provider handle needs closing.
        fixed (byte* keyPtr = key, dataPtr = data, output = mac)
        {
            if (BCryptHash(0x101, keyPtr, key.Length, dataPtr, data.Length, output, mac.Length) != 0)
            {
                throw new CryptographicException("AES-CMAC failed");
            }
        }
    }

    [DllImport("bcrypt.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int BCryptHash(nint algorithm, byte* key, int keySize, byte* data, int dataSize, byte* output, int outputSize);

    [DllImport("dxva2.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int OPMGetVideoOutputsFromHMONITOR(nint monitor, int semantics, out uint outputCount, out nint outputs);

    [DllImport("ole32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CoInitializeEx(nint reserved, uint apartment);

    [DllImport("ole32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void CoUninitialize();
}
