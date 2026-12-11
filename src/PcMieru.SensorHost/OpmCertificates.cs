using System.Formats.Asn1;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PcMieru.SensorHost;

internal static class OpmCertificates
{
    // This SPKI is embedded in Authenticode-verified System32/mfplat.dll
    // (Microsoft Windows, 10.0.26100.9278, file offset 0x1E0960).
    // Observed self-signed root DER SHA-256: 6A21AEA0CDCBD04DA40FD633B5D24D1667AC18D00CD370C230FEC5D02BFDE9CE.
    private const string MicrosoftRootPublicKeySha256 = "6C94424268A87BB09A5D6085EC2F71C8C76958F4A9375DBA0F314FAD7D10881F";

    // wincrypt.h
    private const uint LocalOnly = 0x0004 | 0x0100 | 0x2000; // CACHE_ONLY_URL_RETRIEVAL | DISABLE_AUTH_ROOT_AUTO_UPDATE | DISABLE_AIA
    private const uint UseLocalMachineStore = 0x0008;
    private const uint SignatureSubjectCertificate = 2;
    private const uint SignatureIssuerCertificate = 2;
    private const uint IgnoreNotTimeValid = 0x00000001; // CERT_CHAIN_POLICY_IGNORE_NOT_TIME_VALID_FLAG
    private static readonly nint MemoryStoreProvider = 2;
    private static readonly nint Pkcs7StoreProvider = 5;
    private static readonly nint BasePolicy = 1;
    private static readonly nint BasicConstraintsPolicy = 5;
    private const uint RequireEndEntity = 0x40000000;
    private const uint StoreAddNew = 1;
    private const uint Pkcs7AndX509Encoding = 0x00010001;
    private const uint ReadOnlyStore = 0x00008000;
    private const int CryptNotFound = unchecked((int)0x80092004);

    public static RSA? ReadVerifiedDriverKey(ReadOnlyMemory<byte> encodedChain, out string? failure) =>
        ReadVerifiedDriverKey(encodedChain, MicrosoftRootPublicKeySha256, out failure);

    internal static RSA? ReadVerifiedDriverKey(ReadOnlyMemory<byte> encodedChain, string rootPublicKeySha256,
        out string? failure)
    {
        failure = null;
        var store = CertOpenStore(MemoryStoreProvider, 0, 0, 0, 0);
        if (store == 0)
        {
            failure = NativeFailure("CertOpenStore", Marshal.GetLastPInvokeError());
            return null;
        }

        var certificates = new List<X509Certificate2>();
        RSA? result = null;
        nint roots = 0;
        nint engine = 0;
        try
        {
            if (!ReadCertificates(encodedChain, certificates))
            {
                failure = "driver certificate container could not be decoded";
                return null;
            }

            var matchingRoots = certificates.FindAll(certificate =>
                certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData) &&
                Convert.ToHexString(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo())) == rootPublicKeySha256);
            if (matchingRoots.Count != 1)
            {
                failure = "driver chain does not contain a unique certificate matching the pinned Microsoft OPM root key";
                return null;
            }

            var root = matchingRoots[0];
            if (!CryptVerifyCertificateSignatureEx(0, Pkcs7AndX509Encoding, SignatureSubjectCertificate, root.Handle,
                SignatureIssuerCertificate, root.Handle, 0, 0))
            {
                failure = "pinned Microsoft OPM root self-signature is invalid";
                return null;
            }

            roots = CertOpenStore(MemoryStoreProvider, 0, 0, 0, 0);
            if (roots == 0 || !CertAddCertificateContextToStore(roots, root.Handle, StoreAddNew, 0))
            {
                failure = NativeFailure("OPM root store", Marshal.GetLastPInvokeError());
                return null;
            }

            var config = new ChainEngineConfig
            {
                Size = (uint)Marshal.SizeOf<ChainEngineConfig>(),
                Flags = UseLocalMachineStore,
                ExclusiveRoot = roots
            };
            if (!CertCreateCertificateChainEngine(in config, out engine))
            {
                failure = NativeFailure("CertCreateCertificateChainEngine", Marshal.GetLastPInvokeError());
                return null;
            }

            if (certificates.Any(certificate => !CertAddCertificateContextToStore(store, certificate.Handle, StoreAddNew, 0)))
            {
                failure = NativeFailure("CertAddCertificateContextToStore", Marshal.GetLastPInvokeError());
                return null;
            }

            foreach (var certificate in certificates)
            {
                if (ReferenceEquals(certificate, root))
                {
                    continue;
                }

                var error = VerifyMicrosoftChain(certificate, store, engine, root, certificates);
                if (error is not null)
                {
                    // Prefer a chain failure for an end entity over the expected rejection of a CA.
                    if (failure is null || !error.StartsWith("BasicConstraints", StringComparison.Ordinal))
                    {
                        failure = error;
                    }
                    continue;
                }

                using var key = certificate.GetRSAPublicKey();
                if (key is null || key.KeySize != 2048 || result is not null)
                {
                    failure = "driver certificate has no unique 2048-bit RSA key";
                    return null;
                }

                result = RSA.Create(key.ExportParameters(false));
            }

            var verified = result;
            result = null;
            if (verified is not null)
            {
                failure = null;
            }
            return verified;
        }
        catch (Exception ex) when (ex is AsnContentException or CryptographicException)
        {
            failure = "driver certificate container could not be decoded";
            return null;
        }
        finally
        {
            result?.Dispose();
            if (engine != 0)
            {
                CertFreeCertificateChainEngine(engine);
            }

            if (roots != 0)
            {
                _ = CertCloseStore(roots, 0);
            }

            foreach (var certificate in certificates)
            {
                certificate.Dispose();
            }

            _ = CertCloseStore(store, 0);
        }
    }

    private static bool ReadCertificates(ReadOnlyMemory<byte> encodedChain, List<X509Certificate2> certificates)
    {
        // DER X.509 certificates and the standardized PKCS #7 SignedData certificate container.
        // CertOpenStore decodes only the latter here. Its contents still have to pass the local chain policies.
        var reader = new AsnReader(encodedChain, AsnEncodingRules.DER);
        var first = reader.ReadSequence();
        if (first.HasData && first.PeekTag().HasSameClassAndValue(new Asn1Tag(UniversalTagNumber.ObjectIdentifier)))
        {
            return !reader.HasData && first.ReadObjectIdentifier() == "1.2.840.113549.1.7.2"
                && ReadPkcs7(encodedChain.Span, certificates);
        }

        reader = new AsnReader(encodedChain, AsnEncodingRules.DER);
        while (reader.HasData)
        {
            certificates.Add(X509CertificateLoader.LoadCertificate(reader.ReadEncodedValue().Span));
        }

        return certificates.Count != 0;
    }

    private static unsafe bool ReadPkcs7(ReadOnlySpan<byte> encoded, List<X509Certificate2> certificates)
    {
        fixed (byte* data = encoded)
        {
            var blob = new DataBlob { Size = (uint)encoded.Length, Data = (nint)data };
            var store = CertOpenStore(Pkcs7StoreProvider, Pkcs7AndX509Encoding, 0, ReadOnlyStore, (nint)(&blob));
            if (store == 0)
            {
                return false;
            }

            nint certificate = 0;
            try
            {
                while ((certificate = CertEnumCertificatesInStore(store, certificate)) != 0)
                {
                    certificates.Add(new X509Certificate2(certificate));
                }

                return certificates.Count != 0 && Marshal.GetLastPInvokeError() == CryptNotFound;
            }
            finally
            {
                if (certificate != 0)
                {
                    _ = CertFreeCertificateContext(certificate);
                }

                _ = CertCloseStore(store, 0);
            }
        }
    }

    private static string? VerifyMicrosoftChain(X509Certificate2 leaf, nint additionalStore, nint engine,
        X509Certificate2 root, List<X509Certificate2> supplied)
    {
        var parameters = new ChainParameters { Size = (uint)Marshal.SizeOf<ChainParameters>() };
        if (!CertGetCertificateChain(engine, leaf.Handle, 0, additionalStore, in parameters, LocalOnly, 0, out var chain))
        {
            return NativeFailure("CertGetCertificateChain", Marshal.GetLastPInvokeError());
        }

        try
        {
            var error = Verify(chain, BasicConstraintsPolicy, RequireEndEntity, "BasicConstraints");
            if (error is not null)
            {
                return error;
            }

            using var builtChain = new X509Chain(chain);
            var elements = builtChain.ChainElements;
            try
            {
                if (elements.Count < 2 ||
                    !elements[^1].Certificate.RawDataMemory.Span.SequenceEqual(root.RawDataMemory.Span) ||
                    elements.Cast<X509ChainElement>().Any(element => !supplied.Any(certificate =>
                        element.Certificate.RawDataMemory.Span.SequenceEqual(certificate.RawDataMemory.Span))))
                {
                    return "driver chain does not contain the verified path to the pinned Microsoft OPM root";
                }

                // The exact supplied path ends at the already pinned, self-signed root.
                // OPM driver certificates can outlive their dates. Base still checks every
                // chain signature and its other policies. This chain does not fetch revocation data.
                return Verify(chain, BasePolicy, IgnoreNotTimeValid, "Base");
            }
            finally
            {
                foreach (var element in elements)
                {
                    element.Certificate.Dispose();
                }
            }
        }
        finally
        {
            CertFreeCertificateChain(chain);
        }
    }

    private static string? Verify(nint chain, nint policy, uint flags, string policyName)
    {
        var parameters = new PolicyParameters { Size = (uint)Marshal.SizeOf<PolicyParameters>(), Flags = flags };
        var status = new PolicyStatus { Size = (uint)Marshal.SizeOf<PolicyStatus>() };
        if (!CertVerifyCertificateChainPolicy(policy, chain, in parameters, ref status))
        {
            return NativeFailure("CertVerifyCertificateChainPolicy", Marshal.GetLastPInvokeError());
        }

        return status.Error switch
        {
            0 => null,
            0x800B0101 => "driver certificate chain has a certificate outside its validity period (0x800B0101)",
            _ => NativeFailure(policyName + " chain policy", unchecked((int)status.Error))
        };
    }

    private static string NativeFailure(string stage, int code) => $"{stage} 0x{code:X8}";

    [StructLayout(LayoutKind.Sequential)]
    private struct ChainEngineConfig
    {
        public uint Size;
        public nint RestrictedRoot;
        public nint RestrictedTrust;
        public nint RestrictedOther;
        public uint AdditionalStoreCount;
        public nint AdditionalStores;
        public uint Flags;
        public uint UrlRetrievalTimeout;
        public uint MaximumCachedCertificates;
        public uint CycleDetectionModulus;
        public nint ExclusiveRoot;
        public nint ExclusiveTrustedPeople;
        public uint ExclusiveFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ChainParameters
    {
        public uint Size;
        public uint UsageMatchType;
        public uint UsageCount;
        public nint UsageIdentifiers;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PolicyParameters
    {
        public uint Size;
        public uint Flags;
        public nint Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PolicyStatus
    {
        public uint Size;
        public uint Error;
        public int ChainIndex;
        public int ElementIndex;
        public nint Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public uint Size;
        public nint Data;
    }

    [DllImport("crypt32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint CertOpenStore(nint provider, uint encoding, nint cryptProvider, uint flags, nint parameters);

    [DllImport("crypt32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CertAddCertificateContextToStore(nint store, nint certificate, uint disposition, nint context);

    [DllImport("crypt32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CertCloseStore(nint store, uint flags);

    [DllImport("crypt32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint CertEnumCertificatesInStore(nint store, nint previous);

    [DllImport("crypt32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CertFreeCertificateContext(nint certificate);

    [DllImport("crypt32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptVerifyCertificateSignatureEx(nint cryptProvider, uint encoding, uint subjectType,
        nint subject, uint issuerType, nint issuer, uint flags, nint extra);

    [DllImport("crypt32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CertCreateCertificateChainEngine(in ChainEngineConfig config, out nint engine);

    [DllImport("crypt32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void CertFreeCertificateChainEngine(nint engine);

    [DllImport("crypt32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CertGetCertificateChain(nint engine, nint certificate, nint time, nint store,
        in ChainParameters parameters, uint flags, nint reserved, out nint chain);

    [DllImport("crypt32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CertVerifyCertificateChainPolicy(nint policy, nint chain, in PolicyParameters parameters, ref PolicyStatus status);

    [DllImport("crypt32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void CertFreeCertificateChain(nint chain);
}
