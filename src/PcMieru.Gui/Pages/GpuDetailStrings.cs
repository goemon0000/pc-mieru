namespace PcMieru.Gui;

/// <summary>
/// The words of the GPU detail block of the parts page (SPEC-1208 3.3). One label per field of <see cref="PcMieru.Core.Hardware.Model.GpuDetailFields.Keys"/>
/// under <c>gui.gpu.f.&lt;key&gt;</c>; a test keeps the two lists in step. Target and measured fan values, and board, chip and limit power, are named apart
/// so a row never reads as another source's value.
/// </summary>
internal static class GpuDetailStrings
{
    public const string LabelPrefix = "gui.gpu.f.";

    public static readonly StringEntry[] All =
    [
        new("gui.gpu.f.vbios", "VBIOS（ベンダー）", "VBIOS (vendor library)"),
        new("gui.gpu.f.pcieGeneration", "PCIe 世代（現在のリンク）", "PCIe generation (current link)"),
        new("gui.gpu.f.pcieWidth", "PCIe レーン数（現在のリンク）", "PCIe lanes (current link)"),
        new("gui.gpu.f.pcieMaxGeneration", "PCIe 世代（最大）", "PCIe generation (maximum)"),
        new("gui.gpu.f.pcieMaxWidth", "PCIe レーン数（最大）", "PCIe lanes (maximum)"),
        new("gui.gpu.f.pcieDeviceMaxGeneration", "PCIe 世代（GPU 自体の最大）", "PCIe generation (GPU's own maximum)"),
        new("gui.gpu.f.gpuClockMhz", "GPU クロック", "GPU clock"),
        new("gui.gpu.f.memoryClockMhz", "VRAM クロック", "VRAM clock"),
        new("gui.gpu.f.vramType", "VRAM の種類", "VRAM type"),
        new("gui.gpu.f.memoryUsedBytes", "VRAM 使用量（ベンダー）", "VRAM used (vendor library)"),
        new("gui.gpu.f.memoryTotalBytes", "VRAM 総量（ベンダー）", "VRAM total (vendor library)"),
        new("gui.gpu.f.temperatureC", "GPU 温度", "GPU temperature"),
        new("gui.gpu.f.hotspotC", "ホットスポット温度", "Hotspot temperature"),
        new("gui.gpu.f.fanTargetPercent", "ファン目標（割合）", "Fan target (percent)"),
        new("gui.gpu.f.fanTargetRpm", "ファン目標（回転数）", "Fan target (rpm)"),
        new("gui.gpu.f.fanMeasuredRpm", "ファン実測（回転数）", "Fan measured (rpm)"),
        new("gui.gpu.f.gpuPowerWatts", "電力（チップ、またはドライバ報告）", "Power (chip, or as the driver reports)"),
        new("gui.gpu.f.boardPowerWatts", "電力（ボード全体）", "Power (whole board)"),
        new("gui.gpu.f.powerLimitWatts", "電力上限", "Power limit"),

        new("gui.gpu.u.gen", "Gen {n}", "Gen {n}"),
        new("gui.gpu.u.lanes", "x{n}", "x{n}"),
        new("gui.gpu.waiting", "最初の詳細値を待っています", "Waiting for the first detail reading"),
        new("gui.gpu.delayed", "{time}（遅れて届いた値）", "{time} (arrived late)"),
        new("gui.gpu.noReader", "この版にはベンダーライブラリから詳細を読む仕組みがありません", "This build has no way to read vendor-library detail"),
        new("gui.gpu.suspended", "最小化・スリープ・一時停止の間は、ライブ値を読みません", "Live values are not read while the window is minimized, the PC sleeps or sampling is paused"),
        new("gui.gpu.srcNote", "取得元: {source}。{note}", "Source: {source}. {note}"),
    ];
}
