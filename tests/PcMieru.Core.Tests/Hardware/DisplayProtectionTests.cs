using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using PcMieru.Core.Hardware.Display;
using PcMieru.Core.Hardware.Native;
using PcMieru.Core.Hardware.Sensors;
using PcMieru.Core.Tests.Collection;
using PcMieru.SensorHost;

namespace PcMieru.Core.Tests.Hardware;

public class DisplayProtectionTests
{
    private readonly ManualClock _displayClock = new();
    [Theory]
    [InlineData(true, true, null, "supported", "hdcpActive")]
    [InlineData(null, true, null, "supported", "hdcpActive")]
    [InlineData(false, true, null, "indeterminate", "conflictingEvidence")]
    [InlineData(false, false, null, "unsupported", "connectorLacksHdcp")]
    [InlineData(false, null, null, "unsupported", "connectorLacksHdcp")]
    [InlineData(true, false, null, "indeterminate", "hdcpInactive")]
    [InlineData(null, false, null, "indeterminate", "hdcpInactive")]
    [InlineData(true, null, null, "indeterminate", "apiUnavailable")]
    [InlineData(null, null, null, "indeterminate", "apiUnavailable")]
    [InlineData(true, true, "ambiguousOutput", "indeterminate", "ambiguousOutput")]
    [InlineData(true, true, "topologyChanged", "indeterminate", "topologyChanged")]
    [InlineData(true, true, "authenticationFailed", "indeterminate", "authenticationFailed")]
    [InlineData(false, false, "driverStatus", "indeterminate", "driverStatus")]
    [InlineData(true, true, "deadlineExceeded", "indeterminate", "deadlineExceeded")]
    [InlineData(true, true, "accessDenied", "indeterminate", "accessDenied")]
    public void Verdict_requires_authenticated_evidence_for_the_same_current_path(bool? capability, bool? actual,
        string? blocked, string verdict, string reason)
    {
        var row = DisplayProtection.WithEvidence(Row, Value.Ok("HDMI", DisplayProtection.Connector),
            Evidence(capability, DisplayProtection.Capability), Evidence(actual, DisplayProtection.Actual), blocked);
        Assert.Equal(verdict, row.Verdict);
        Assert.Equal(reason, Assert.Single(row.ReasonCodes));
    }

    [Fact]
    public void Target_mapping_uses_adapter_source_target_and_uniqueness()
    {
        var display = new ActiveDisplayPath(1, 2, 3, 4, 5, 60, 1920, 1080, "identical monitors", "path-A", 0, 0, false);
        var path = new ProtectionPath(display, 1, 2, "GDI-A", 0, true, 1, 1, 1);
        var extended = new ProtectionPath(display with { SourceId = 5, TargetId = 6, DevicePath = "path-B" },
            1, 2, "GDI-B", 0, true, 1, 1, 1);
        Assert.True(DisplayProtection.CanMap(path, [path, extended]));
        Assert.True(DisplayProtection.CanMap(extended, [path, extended]));
        Assert.True(DisplayProtection.MatchesSource(path, 1, 2, 3));
        Assert.False(DisplayProtection.MatchesSource(path, 9, 2, 3));
        Assert.False(DisplayProtection.MatchesSource(path, 1, 2, 5));

        var clone = extended with { Display = extended.Display with { SourceId = 3 }, GdiName = "GDI-A" };
        Assert.False(DisplayProtection.CanMap(path, [path, clone]));
        Assert.False(DisplayProtection.CanMap(path, [path, extended with { Display = extended.Display with { TargetId = 4 } }]));
        Assert.False(DisplayProtection.CanMap(path, [path, extended with { Display = extended.Display with { DevicePath = "path-A" } }]));
        var otherGpu = path with { SourceLuidLow = 9 };
        var indirect = path with { Display = path.Display with { OutputTechnology = 17 } };
        Assert.False(DisplayProtection.CanMap(otherGpu, [otherGpu]));
        Assert.False(DisplayProtection.CanMap(indirect, [indirect]));
    }

    [Theory]
    [InlineData(0x10DEu, "nvidia")]
    [InlineData(0x1002u, "amd")]
    [InlineData(0x8086u, "intel")]
    [InlineData(0x1022u, "other")]
    [InlineData(null, "unknown")]
    public void Adapter_vendor_uses_both_halves_of_the_target_luid_and_the_pci_vendor_id(uint? vendorId, string expected)
    {
        var target = new ActiveDisplayPath(1, 2, 3, 4, 5, 60, 1920, 1080, null, null, 0, 0, false);
        var differentHigh = new DxgiAdapter("private adapter name", 0x1414, 0, 0, 0, 0, 0, 0, 1, 3, 0);
        var differentLow = differentHigh with { LuidLow = 4, LuidHigh = 2 };
        var adapters = new List<DxgiAdapter> { differentHigh, differentLow };
        if (vendorId is { } vendor)
        {
            adapters.Add(differentHigh with { LuidHigh = 2, VendorId = vendor });
        }

        Assert.Equal(expected, DisplayProtection.AdapterVendor(target, adapters));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("nvidia")]
    public void Display_protection_protocol_accepts_rows_with_and_without_an_adapter_vendor(string? vendor)
    {
        var report = Report with { Displays = [Row with { AdapterVendor = vendor }] };
        var line = DisplayProtectionProtocol.Line(new(1, 0, DisplayProtectionProtocol.Done, report));
        Assert.Equal(vendor is not null, line.Contains("\"adapterVendor\"", StringComparison.Ordinal));
        var parsed = DisplayProtectionProtocol.Parse(line);
        Assert.Equal(vendor, Assert.Single(parsed!.Report!.Displays).AdapterVendor);
    }

    [Theory]
    [InlineData(15, "indirectOutput")]
    [InlineData(16, "indirectOutput")]
    [InlineData(17, "indirectOutput")]
    [InlineData(-1, "ambiguousOutput")]
    [InlineData(0, "ambiguousOutput")]
    [InlineData(5, "ambiguousOutput")]
    [InlineData(10, "ambiguousOutput")]
    [InlineData(14, "ambiguousOutput")]
    [InlineData(18, "ambiguousOutput")]
    [InlineData(int.MinValue, "ambiguousOutput")]
    public void Only_output_technologies_15_16_17_are_reported_as_indirectOutput(int technology, string reason)
    {
        var display = new ActiveDisplayPath(1, 2, 3, 4, technology, 60, 1920, 1080, null, null, 0, 0, false);
        var path = new ProtectionPath(display, 1, 2, "GDI-A", 0, true, 1, 1, 1);
        Assert.Equal(reason, DisplayProtection.UnmappableReason(path));
        Assert.Equal(reason == "indirectOutput", DisplayProtection.IsIndirect(display));
        var row = DisplayProtection.Missing(Row, ValueStatus.Unsupported, DisplayProtection.UnmappableReason(path), "DisplayConfig: no unique local source");
        Assert.Equal("indeterminate", row.Verdict);
        Assert.Equal(reason, Assert.Single(row.ReasonCodes));
    }

    [Theory]
    [InlineData("indirectOutput")]
    [InlineData("aReasonFromAFutureSensorHost")]
    [InlineData(null)]
    public void Display_protection_protocol_passes_any_reason_word_and_an_empty_list_through_unharmed(string? reason)
    {
        // An older SensorHost sends no new words and a newer one may send words this reader does not know:
        // the frame must still parse, leaving the words as plain strings for the MCP layer to fold.
        var report = Report with { Displays = [Row with { ReasonCodes = reason is null ? [] : [reason] }] };
        var parsed = DisplayProtectionProtocol.Parse(DisplayProtectionProtocol.Line(new(1, 0, DisplayProtectionProtocol.Done, report)));
        Assert.Equal(reason is null ? [] : [reason], Assert.Single(parsed!.Report!.Displays).ReasonCodes);
    }

    [Fact]
    public void A_certificate_outside_local_Microsoft_trust_cannot_supply_an_OPM_key()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Untrusted synthetic display driver", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var rejectedKey = OpmCertificates.ReadVerifiedDriverKey(certificate.Export(X509ContentType.Cert), out var failure);
        Assert.Null(rejectedKey);
        Assert.NotNull(failure);
        Assert.Null(OpmCertificates.ReadVerifiedDriverKey(new byte[] { 0x30, 0x01, 0x00 }, out var malformed));
        Assert.Equal("driver certificate container could not be decoded", malformed);
    }

    [Theory]
    [InlineData("valid", null)]
    [InlineData("wrong pin", "pinned Microsoft OPM root key")]
    [InlineData("bad leaf signature", "0x80096004")]
    [InlineData("bad root signature", "self-signature is invalid")]
    [InlineData("expired pinned chain", null)]
    [InlineData("future pinned chain", null)]
    [InlineData("expired unpinned chain", "pinned Microsoft OPM root key")]
    [InlineData("expired with bad leaf signature", "0x80096004")]
    [InlineData("expired with bad intermediate signature", "0x80096004")]
    public void Only_a_valid_chain_with_the_pinned_root_key_releases_the_driver_key(string scenario, string? expectedFailure)
    {
        var now = DateTimeOffset.UtcNow;
        using var rootKey = RSA.Create(2048);
        var rootRequest = new CertificateRequest("CN=Synthetic OPM root", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        using var root = rootRequest.CreateSelfSigned(now.AddDays(-10), now.AddDays(10));

        var expired = scenario.StartsWith("expired", StringComparison.Ordinal);
        var future = scenario == "future pinned chain";
        using var intermediateKey = RSA.Create(2048);
        var intermediateRequest = new CertificateRequest("CN=Synthetic OPM issuing CA", intermediateKey,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        intermediateRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        intermediateRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        using var intermediateCertificate = intermediateRequest.Create(root,
            now.AddDays(future ? 1 : -5), now.AddDays(expired ? -1 : 5), [1]);
        using var intermediate = intermediateCertificate.CopyWithPrivateKey(intermediateKey);

        using var driverKey = RSA.Create(2048);
        var driverRequest = new CertificateRequest("CN=Synthetic OPM driver", driverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        driverRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        using var driver = driverRequest.Create(intermediate, now.AddDays(future ? 2 : -4),
            now.AddDays(expired ? -2 : 4), [2]);

        var rootDer = root.RawData;
        var intermediateDer = intermediate.RawData;
        var driverDer = driver.RawData;
        if (scenario == "bad root signature")
        {
            rootDer[^1] ^= 1;
        }
        if (scenario is "bad leaf signature" or "expired with bad leaf signature")
        {
            driverDer[^1] ^= 1;
        }
        if (scenario == "expired with bad intermediate signature")
        {
            intermediateDer[^1] ^= 1;
        }

        var pin = Convert.ToHexString(SHA256.HashData(rootKey.ExportSubjectPublicKeyInfo()));
        if (scenario == "wrong pin")
        {
            pin = Convert.ToHexString(SHA256.HashData(driverKey.ExportSubjectPublicKeyInfo()));
        }

        byte[] chain = [.. driverDer, .. intermediateDer, .. rootDer];
        string? failure;
        using var verified = scenario == "expired unpinned chain"
            ? OpmCertificates.ReadVerifiedDriverKey(chain, out failure)
            : OpmCertificates.ReadVerifiedDriverKey(chain, pin, out failure);
        if (expectedFailure is null)
        {
            Assert.Null(failure);
            Assert.NotNull(verified);
            Assert.Equal(driverKey.ExportSubjectPublicKeyInfo(), verified.ExportSubjectPublicKeyInfo());
        }
        else
        {
            Assert.Null(verified);
            Assert.Contains(expectedFailure, failure);
        }
    }

    [Fact]
    public void Cng_OMAC1_matches_AES_CMAC_known_answer()
    {
        var key = Convert.FromHexString("2B7E151628AED2A6ABF7158809CF4F3C");
        Span<byte> mac = stackalloc byte[16];
        OpmOutput.ComputeMac(key, [], mac);
        Assert.Equal("BB1D6929E95937287FA37D129B756746", Convert.ToHexString(mac));
    }

    [Theory]
    [InlineData("valid", ValueStatus.Ok, null)]
    // Reserved fields should be zero, but an authenticated nonzero value is only diagnostic detail.
    [InlineData("reserved", ValueStatus.Ok, null)]
    [InlineData("omac", ValueStatus.Unsupported, "authenticationFailed")]
    [InlineData("nonce", ValueStatus.Unsupported, "authenticationFailed")]
    [InlineData("length", ValueStatus.Unsupported, "authenticationFailed")]
    [InlineData("flags", ValueStatus.Error, "driverStatus")]
    public void Only_authenticated_well_formed_responses_can_report_OPM_status(string change, ValueStatus status, string? reason)
    {
        var nonce = Enumerable.Repeat((byte)0xAA, 16).ToArray();
        var key = new byte[16];
        var response = new byte[4096]; // OPM_REQUESTED_INFORMATION
        BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(16), change == "length" ? 31u : 32);
        nonce.AsSpan().CopyTo(response.AsSpan(20, 16));
        BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(40), 1);
        if (change == "flags")
        {
            BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(36), 1); // OPM_STATUS_LINK_LOST
        }

        if (change == "nonce")
        {
            response[20] ^= 1; // A valid MAC on somebody else's response.
        }

        if (change == "reserved")
        {
            response[44] = 1;
        }

        OpmOutput.ComputeMac(key, response.AsSpan(16), response.AsSpan(0, 16));
        if (change == "omac")
        {
            response[0] ^= 1;
        }

        var reading = OpmOutput.ValidateResponse(key, nonce, response, DisplayProtection.Actual);
        Assert.Equal(status, reading.Value.Status);
        Assert.Equal(reason, reading.Reason);
        if (status == ValueStatus.Ok)
        {
            Assert.Equal(1u, reading.Value.Data);
            Assert.False(reading.Stop);
            Assert.Equal(change == "reserved" ? "OPM_STANDARD_INFORMATION reserved fields are nonzero" : null, reading.Value.Detail);
        }
    }

    [Theory]
    [InlineData(0xC026251Bu, ValueStatus.Gone, "topologyChanged")]
    [InlineData(0xC026251Au, ValueStatus.Gone, "topologyChanged")]
    [InlineData(0x80070005u, ValueStatus.Denied, "accessDenied")]
    public void OPM_session_transition_requires_a_new_check(uint hr, ValueStatus status, string reason)
    {
        Assert.Equal((status, reason), OpmOutput.HResult(unchecked((int)hr)));
    }

    [Theory]
    [InlineData(0x80004001u, ValueStatus.Unsupported, "apiUnavailable")]
    [InlineData(0xC0262500u, ValueStatus.Unsupported, "apiUnavailable")]
    [InlineData(0xC0262505u, ValueStatus.Unsupported, "apiUnavailable")]
    [InlineData(0xC026251Fu, ValueStatus.Unsupported, "apiUnavailable")]
    [InlineData(0xC0262503u, ValueStatus.Unsupported, "authenticationFailed")]
    [InlineData(0xC026251Du, ValueStatus.Unsupported, "authenticationFailed")]
    [InlineData(0xC026250Eu, ValueStatus.Error, "driverStatus")]
    public void OPM_distinguishes_unavailable_API_from_authentication_and_driver_errors(uint hr, ValueStatus status, string reason)
    {
        Assert.Equal((status, reason), OpmOutput.HResult(unchecked((int)hr)));
    }

    [Theory]
    [InlineData(0u, "apiUnavailable")]
    [InlineData(1u, "ambiguousOutput")]
    [InlineData(2u, "ambiguousOutput")]
    public void No_usable_output_reports_the_native_count(uint count, string reason)
    {
        var row = OpmOutput.MissingOutput(Row, count);
        Assert.Equal("indeterminate", row.Verdict);
        Assert.Equal(reason, Assert.Single(row.ReasonCodes));
        Assert.Contains($"returned {count} outputs", row.HdcpActual.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0u, 0, ValueStatus.Ok, false)]
    [InlineData(0u, 1, ValueStatus.Ok, true)]
    [InlineData(0u, 2, ValueStatus.Error, false)]
    [InlineData(0x80073D54u, 1, ValueStatus.Unsupported, false)]
    [InlineData(0x80070005u, 1, ValueStatus.Denied, false)]
    [InlineData(0x80004005u, 1, ValueStatus.Error, false)]
    public void PlayReady_capability_uses_only_a_successful_WinRT_boolean(uint hr, byte nativeValue, ValueStatus status, bool value)
    {
        var result = PlayReadyProbe.FromResult(unchecked((int)hr), nativeValue);
        Assert.Equal(status, result.Status);
        Assert.Equal(value, result.Data);
        if (hr != 0)
        {
            Assert.Equal($"CheckSupportedHardware: HRESULT 0x{hr:X8}", result.Detail);
        }
    }

    [Fact]
    public void The_OPM_interop_has_only_the_three_read_side_slots_and_no_protection_setting_calls()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PcMieru.slnx")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        var directory = Path.Combine(root.FullName, "src", "PcMieru.SensorHost");
        string[] sourceFiles = ["OpmOutput.cs", "OpmCertificates.cs", "DisplayProtectionDesktop.cs", "DisplayProtectionProbe.cs", "PlayReadyProbe.cs", "Program.cs"];
        var source = string.Join("\n", sourceFiles.Select(name => File.ReadAllText(Path.Combine(directory, name))));
        Assert.DoesNotMatch(@"(?i)\b(?:Configure|ConfigureProtectedOutput|SetProtectionLevel|OPM_SET_\w+|SetDisplayConfig|ResetHardwareDRMDisabled)\s*(?:\(|=|\b)", source);
        var opm = File.ReadAllText(Path.Combine(directory, "OpmOutput.cs"));
        var slots = Regex.Matches(opm, @"const int (\w+Slot) = (\d+);")
            .Select(match => $"{match.Groups[1].Value}={match.Groups[2].Value}").ToArray();
        Assert.Equal(new[] { "StartInitializationSlot=3", "FinishInitializationSlot=4", "GetInformationSlot=5" }, slots);

        // Every vtable pointer acquisition must use the checked local. Its only uses are the three calls.
        const string pointerCast = @"\(\s*nint\s*\*\s*\*\s*\)";
        Assert.Equal(2, Regex.Matches(opm, pointerCast).Count);
        Assert.Equal(2, Regex.Matches(opm, @"\bvar\s+vtbl\s*=\s*\*\s*" + pointerCast + @"\s*output\s*;").Count);
        var accesses = Regex.Matches(opm, @"\bvtbl\b(?:\s*\[([^\]]*)\])?")
            .Select(match => match.Groups[1].Value.Trim()).ToArray();
        Assert.Equal(new[] { "", "StartInitializationSlot", "FinishInitializationSlot", "", "GetInformationSlot" }, accesses);
    }

    [Fact]
    public void Per_route_deadline_never_extends_the_overall_deadline()
    {
        var deadline = new DisplayProtectionDeadline(8000);
        deadline.BeginRoute(1000);
        Assert.True(deadline.Accepts(3000));
        Assert.False(deadline.Accepts(3001));
        deadline.EndRoute();
        deadline.BeginRoute(7500);
        Assert.True(deadline.Accepts(8000));
        Assert.False(deadline.Accepts(8001));
    }

    [Fact]
    public async Task A_diagnostic_only_host_is_reaped_and_a_new_request_reruns_it()
    {
        // Freeze the diagnostic deadline while the fake host is waiting for its frames.
        var factory = new FakeSensorProcessFactory();
        using var client = CreateClient(factory);
        var pending = client.ReadDisplayProtectionAsync();
        var (child, request) = await NextRequest(factory, 1);
        var joined = client.ReadDisplayProtectionAsync();
        Reply(child, request, DisplayProtectionProtocol.Done, Report, "token-A");
        var first = await pending.WaitAsync(Pulse.SafetyNet);
        var second = await joined.WaitAsync(Pulse.SafetyNet);
        Assert.Equal(ValueStatus.Ok, first.DisplaysState);
        Assert.Equal(first.TopologyGeneration, second.TopologyGeneration);
        Assert.True(child.IsDisposed);

        var repeated = client.ReadDisplayProtectionAsync();
        var (newChild, repeatRequest) = await NextRequest(factory, 2);
        Reply(newChild, repeatRequest, DisplayProtectionProtocol.Done, Report, "token-A");
        Assert.Equal(first.TopologyGeneration, (await repeated.WaitAsync(Pulse.SafetyNet)).TopologyGeneration);
        Assert.NotEqual(request, repeatRequest);
        Assert.True(newChild.IsDisposed);
    }

    [Fact]
    public async Task Topology_invalidation_discards_in_flight_evidence_and_the_next_check_uses_a_new_generation()
    {
        // Keep the deadline parked so invalidation and delivery determine the outcome.
        var factory = new FakeSensorProcessFactory();
        using var client = CreateClient(factory);
        var pending = client.ReadDisplayProtectionAsync();
        var (child, request) = await NextRequest(factory, 1);
        client.InvalidateDisplayProtection();
        Reply(child, request, DisplayProtectionProtocol.Done, Report, "token-A");
        var discarded = await pending.WaitAsync(Pulse.SafetyNet);
        Assert.Equal(ValueStatus.Gone, discarded.DisplaysState);
        Assert.Equal("topologyChanged", discarded.Detail);
        Assert.Empty(discarded.Displays);

        var repeated = client.ReadDisplayProtectionAsync();
        var (next, nextRequest) = await NextRequest(factory, 2);
        Reply(next, nextRequest, DisplayProtectionProtocol.Done, Report, "token-B");
        Assert.True((await repeated.WaitAsync(Pulse.SafetyNet)).TopologyGeneration > discarded.TopologyGeneration);
    }

    [Fact]
    public async Task A_hung_route_returns_the_listing_with_timeout_and_kills_the_child()
    {
        var factory = new FakeSensorProcessFactory();
        using var client = CreateClient(factory);
        var pending = client.ReadDisplayProtectionAsync();
        var (child, request) = await NextRequest(factory, 1);
        Reply(child, request, DisplayProtectionProtocol.Baseline, Report, "token-A");
        Reply(child, request, DisplayProtectionProtocol.BeginRoute);

        // The route timer proves the client consumed both frames before a deadline can fire.
        await _displayClock.Pulse.UntilAsync(() => _displayClock.PendingMs.Contains(DisplayProtection.RouteMs), () => "the route deadline");
        _displayClock.Advance(TimeSpan.FromMilliseconds(DisplayProtection.RouteMs - 1));
        Assert.False(pending.IsCompleted);
        _displayClock.AdvanceToNextTimer();
        var timeout = await pending.WaitAsync(Pulse.SafetyNet);
        var row = Assert.Single(timeout.Displays);
        Assert.Equal(ValueStatus.Timeout, row.HdcpActual.Status);
        Assert.Equal("deadlineExceeded", Assert.Single(row.ReasonCodes));
        Assert.True(child.KillCount > 0);
        Assert.True(child.IsDisposed);
    }

    [Fact]
    public async Task An_existing_sensor_child_is_reused_and_kept_after_completion()
    {
        // The fake child's command and reply order drives reuse even if its reader starts late.
        var factory = new FakeSensorProcessFactory();
        using var client = CreateClient(factory);
        using var cancel = new CancellationTokenSource();
        var gpu = client.ReadGpuAsync(cancel.Token);
        var pending = client.ReadDisplayProtectionAsync();
        var (child, request) = await NextRequest(factory, 1);
        Reply(child, request, DisplayProtectionProtocol.Done, Report, "token-A");
        Assert.Equal(ValueStatus.Ok, (await pending.WaitAsync(Pulse.SafetyNet)).DisplaysState);
        Assert.Single(factory.Started);
        Assert.False(child.IsDisposed);
        child.EndOutput();
        await gpu;
    }

    [Theory]
    [InlineData("""{"displays":[{"outputTechnology":{"status":1},"reasonCodes":[]}]}""")]
    [InlineData("""{"displays":[{"outputTechnology":{"status":"ok","value":null},"reasonCodes":[]}]}""")]
    [InlineData("""{"displays":null}""")]
    [InlineData("""{"displays":[{"reasonCodes":null}]}""")]
    [InlineData("""{"displays":[null]}""")]
    public async Task A_malformed_diagnostic_frame_is_discarded_without_stopping_sensor_frames(string malformedReport)
    {
        // Freeze the display clock so a slow reader still handles the queued frames in order.
        var factory = new FakeSensorProcessFactory();
        using var client = CreateClient(factory);
        var gpu = client.ReadGpuAsync();
        var pending = client.ReadDisplayProtectionAsync();
        var (child, request) = await NextRequest(factory, 1);
        var badFrame = $$"""{"request":{{request}},"tick":{{_displayClock.GetTimestamp()}},"kind":"done","report":{{malformedReport}} }""";
        child.Push(DisplayProtectionProtocol.Prefix + badFrame);
        child.Push(SensorFixtures.FrameLine(SensorFixtures.Reading("luid_a")));
        Reply(child, request, DisplayProtectionProtocol.Done, Report, "token-A");

        Assert.True((await gpu).IsOk);
        Assert.Equal(Row.DisplayId, Assert.Single((await pending.WaitAsync(Pulse.SafetyNet)).Displays).DisplayId);
        Assert.Single(factory.Started);
    }

    private SensorHostClient CreateClient(FakeSensorProcessFactory factory) =>
        // The GPU first-reading timeout is only a guard for these scripted frames, separate from the diagnostic clock.
        new(factory, new SensorHostOptions
        {
            WatchdogInterval = TimeSpan.Zero,
            FirstReadingWait = TimeSpan.FromSeconds(60),
            StaleAfter = TimeSpan.FromSeconds(120),
        }, displayTime: _displayClock);

    private static async Task<(FakeSensorProcess Child, long Request)> NextRequest(FakeSensorProcessFactory factory, int count)
    {
        using var limit = new CancellationTokenSource(Pulse.SafetyNet);
        while (factory.Started.Count < count)
        {
            await Task.Delay(10, limit.Token);
        }

        var child = factory.Last;
        var command = await child.DisplayCommands.Reader.ReadAsync(limit.Token);
        Assert.True(DisplayProtectionProtocol.TryCommand(command, out var request, out _, out _));
        return (child, request);
    }

    private void Reply(FakeSensorProcess child, long request, string kind, DisplayProtectionReport? report = null, string? token = null) =>
        child.Push(DisplayProtectionProtocol.Line(new DisplayProtectionMessage(request, _displayClock.GetTimestamp(), kind, report, token)));

    private static Value<bool> Evidence(bool? evidence, string api) =>
        evidence is { } value ? Value.Ok(value, api) : Value.Unsupported<bool>(api);

    private static DisplayProtectionRow Row => new("test-id", "Screen 1", DateTime.UtcNow, Value.Ok("HDMI", DisplayProtection.Ccd),
        Value.Unsupported<string>(DisplayProtection.Connector), Value.Unsupported<bool>(DisplayProtection.Capability),
        Value.Unsupported<bool>(DisplayProtection.Actual), "indeterminate", ["apiUnavailable"]);

    private static DisplayProtectionReport Report =>
        new(DateTime.UtcNow, 0, ValueStatus.Ok, [Row], Value.Unsupported<bool>(DisplayProtection.PlayReady), 0);
}
