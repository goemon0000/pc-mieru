namespace PcMieru.Update.Bundle;

/// <summary>The fixed words of the pcm-bundle/1 contract (DESIGN-B 3.1) and the names of the files of a release, in one place.</summary>
public static class BundleFormat
{
    /// <summary>The "format" value of a manifest.</summary>
    public const string Format = "pcm-bundle/1";

    /// <summary>The only runtime identifier of v0.5.</summary>
    public const string Rid = "win-x64";

    /// <summary>The only gate protocol of v0.5 (an integer in the manifest).</summary>
    public const int GateProtocol = 1;

    /// <summary>The manifest inside the folder. It lists every file but itself.</summary>
    public const string InnerManifestName = "PCMieru.bundle.json";

    /// <summary>The gate file (DESIGN-B 4): fixed bytes, the same in every release (<c>PcMieru.Wire.Gate.GateFile</c> holds the text and its hash). Written by tools/publish.ps1 from assets/PCMieru.gate.txt.</summary>
    public const string GateFileName = PcMieru.Wire.Gate.GateFile.FileName;

    /// <summary>"PCMieru-X.Y.Z-win-x64": the top folder of the zip and of a manual unzip.</summary>
    public static string RootFolder(string version) => $"PCMieru-{version}-{Rid}";

    /// <summary>"PCMieru-X.Y.Z-win-x64.zip".</summary>
    public static string ZipName(string version) => RootFolder(version) + ".zip";

    /// <summary>"PCMieru-X.Y.Z-win-x64.manifest.json": the outer manifest next to the zip.</summary>
    public static string OuterManifestName(string version) => RootFolder(version) + ".manifest.json";

    /// <summary>"SHA256.txt": the hashes of the zip and of the outer manifest.</summary>
    public const string HashListName = "SHA256.txt";

    /// <summary>The "format" value of a delta descriptor (the app.json next to a delta zip; it is never a bundle manifest, see <see cref="DeltaDescriptor"/>).</summary>
    public const string DeltaFormat = "pcm-delta/1";

    /// <summary>The folder of the publish output that holds the delta assets, so that they stay apart from the three files of a release.</summary>
    public const string DeltaFolderName = "delta";

    /// <summary>"PCMieru-X.Y.Z-win-x64.app.zip": the zip that holds only the files a release changes (same root folder as the full zip).</summary>
    public static string DeltaZipName(string version) => RootFolder(version) + ".app.zip";

    /// <summary>"PCMieru-X.Y.Z-win-x64.app.json": the descriptor of the delta zip.</summary>
    public static string DeltaDescriptorName(string version) => RootFolder(version) + ".app.json";
}
