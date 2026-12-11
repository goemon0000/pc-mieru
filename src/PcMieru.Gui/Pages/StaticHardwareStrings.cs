namespace PcMieru.Gui;

internal sealed class StaticHardwareStrings
{
    private readonly Dictionary<string, StringEntry> _entries =
        CreateEntries().ToDictionary(entry => entry.Key, StringComparer.Ordinal);

    internal static StringEntry[] CreateEntries() =>
    [
        new("gui.hw.f.cpuGeneration", "CPU の世代", "CPU generation"),
        new("gui.hw.f.microarchitecture", "マイクロアーキテクチャ", "Microarchitecture"),
        new("gui.hw.f.cpuidBaseMhz", "公称クロック（CPUID）", "Nominal clock (CPUID)"),
        new("gui.hw.f.cpuidMaxMhz", "最大クロック（CPUID）", "Maximum clock (CPUID)"),
        new("gui.hw.f.cpuidReferenceMhz", "参照クロック（CPUID）", "Reference clock (CPUID)"),
        new("gui.hw.f.smbiosMaxMhz", "最大クロック（SMBIOS）", "Maximum clock (SMBIOS)"),
        new("gui.hw.f.smbiosExternalMhz", "外部クロック（SMBIOS）", "External clock (SMBIOS)"),
        new("gui.hw.f.packageCount", "CPU ソケット数", "CPU socket count"),
        new("gui.hw.f.smtCores", "SMT が有効なコア数", "Cores with SMT"),
        new("gui.hw.f.processorGroups", "プロセッサグループ数", "Processor groups"),
        new("gui.hw.f.efficiencyClasses", "効率クラス別のコア数", "Cores by efficiency class"),
        new("gui.hw.f.groupLogicalCpus", "グループの論理 CPU", "Group logical CPUs"),
        new("gui.hw.f.coreLogicalCpus", "コアの論理 CPU", "Core logical CPUs"),
        new("gui.hw.f.efficiencyClass", "効率クラス", "Efficiency class"),
        new("gui.hw.f.l1DataBytes", "L1 データ容量（合計）", "L1 data capacity (total)"),
        new("gui.hw.f.l1InstructionBytes", "L1 命令容量（合計）", "L1 instruction capacity (total)"),
        new("gui.hw.f.l2StaticBytes", "L2 容量（合計）", "L2 capacity (total)"),
        new("gui.hw.f.l3StaticBytes", "L3 容量（合計）", "L3 capacity (total)"),
        new("gui.hw.f.cacheSizeBytes", "キャッシュ容量", "Cache capacity"),
        new("gui.hw.f.cacheLineBytes", "キャッシュライン長", "Cache line size"),
        new("gui.hw.f.cacheSharing", "共有する論理 CPU", "Logical CPUs sharing the cache"),
        new("gui.hw.f.declaredMemoryDevices", "申告メモリデバイス数", "Declared memory device count"),
        new("gui.hw.f.installedMemoryDevices", "実装メモリデバイス数", "Installed memory device count"),
        new("gui.hw.f.spdTimings", "SPD タイミング", "SPD timings"),
        new("gui.hw.f.xmpProfiles", "XMP プロファイル", "XMP profiles"),
        new("gui.hw.f.expoProfiles", "EXPO プロファイル", "EXPO profiles"),
        new("gui.hw.f.activeTimings", "稼働中のメモリタイミング", "Active memory timings"),
        new("gui.hw.f.activeMemoryProfile", "選択中のメモリプロファイル", "Selected memory profile"),
        new("gui.hw.f.bankLocator", "バンク位置", "Bank locator"),
        new("gui.hw.f.memoryOccupied", "実装状態", "Population"),
        new("gui.hw.f.ratedSpeedMtPerSec", "定格速度", "Rated speed"),
        new("gui.hw.f.setSpeedMtPerSec", "設定速度", "Configured speed"),
        new("gui.hw.f.minStaticMillivolts", "最小電圧", "Minimum voltage"),
        new("gui.hw.f.maxStaticMillivolts", "最大電圧", "Maximum voltage"),
        new("gui.hw.f.configuredStaticMillivolts", "設定電圧", "Configured voltage"),
        new("gui.hw.static.isaCpu", "CPU の命令セット対応", "CPU instruction support"),
        new("gui.hw.static.isaOs", "Windows で使える命令", "Usable in Windows"),
        new("gui.hw.static.isaProcess", "この .NET プロセスで使える命令", "Usable in this .NET process"),
        new("gui.hw.static.cpuTopology", "コアとグループ", "Cores and groups"),
        new("gui.hw.static.l1Data", "L1 データキャッシュ", "L1 data cache"),
        new("gui.hw.static.l1Instruction", "L1 命令キャッシュ", "L1 instruction cache"),
        new("gui.hw.static.l2Static", "L2 キャッシュ", "L2 cache"),
        new("gui.hw.static.l3Static", "L3 キャッシュ", "L3 cache"),
        new("gui.hw.static.memorySlots", "メモリスロット", "Memory slots"),
        new("gui.hw.static.emptySlot", "空き", "Empty"),
        new("gui.hw.static.occupiedSlot", "実装済み", "Populated"),
        new("gui.hw.static.reason.notReported", "値が申告されていません", "not reported"),
        new("gui.hw.static.reason.emptyFirmware", "ファームウェアの欄が空です", "empty in firmware"),
        new("gui.hw.static.reason.template", "ファームウェアに既定のひな形が残っています", "firmware left a template string"),
        new("gui.hw.static.reason.noStructure", "SMBIOS に対応する構造がありません", "structure not present in SMBIOS"),
        new("gui.hw.static.reason.cpuidLeaf", "必要な CPUID leaf が公開されていません", "required CPUID leaf was not exposed"),
        new("gui.hw.static.reason.generation", "公開資料と CPUID から世代を一意に特定できません", "CPUID does not uniquely identify a documented CPU generation"),
        new("gui.hw.static.reason.virtualCpu", "仮想 CPU の申告は裏取りできません", "virtual CPU reports cannot be verified"),
        new("gui.hw.static.reason.cache", "Windows がこのキャッシュを報告していません", "Windows did not report this cache"),
        new("gui.hw.static.reason.socket", "SMBIOS Type 4 のソケットを一意に対応付けられません", "no unambiguous Type 4 socket mapping"),
        new("gui.hw.static.reason.logicalCpu", "論理 CPU を対応付けられません", "no logical CPU mapping"),
        new("gui.hw.static.reason.occupancyCount", "SMBIOS から全スロットの実装状態を確認できません", "SMBIOS does not enumerate the occupancy of every memory device"),
        new("gui.hw.static.reason.arrayCount", "配列ごとの SMBIOS Type 17 の件数と Type 16 の申告数が一致しません", "SMBIOS Type 17 records do not match the Type 16 counts by array"),
        new("gui.hw.static.reason.noDeviceCount", "SMBIOS Type 16 にメモリデバイス数がありません", "no memory device count in SMBIOS Type 16"),
        new("gui.hw.static.reason.noDevices", "SMBIOS Type 17 にメモリデバイスがありません", "no SMBIOS Type 17 memory devices"),
        new("gui.hw.static.reason.spd", "SMBIOS では取得できません。SPD を SMBus 経由で読むにはドライバが必要です。", "SMBIOS does not expose SPD data. Reading SPD over SMBus requires a driver."),
        new("gui.hw.static.reason.activeTimings", "稼働中のタイミングは SMBIOS と Windows WMI では取得できません。機種固有の読み取り手段が必要です。", "SMBIOS and Windows WMI do not expose active memory timings. A platform-specific reader is required."),
        new("gui.hw.static.reason.activeProfile", "選択中のメモリプロファイルは SMBIOS と Windows WMI では取得できません。速度と電圧だけでは特定できません。", "SMBIOS and Windows WMI do not report which memory profile is selected. Speed and voltage alone cannot identify it."),
        new("gui.hw.static.reason.occupancy", "SMBIOS がスロットの実装状態を報告していません", "SMBIOS does not report slot occupancy"),
        new("gui.hw.static.reason.capacity", "SMBIOS がメモリ容量を報告していません", "SMBIOS does not report memory capacity"),
        new("gui.hw.static.reason.slotEmpty", "スロットが空です", "slot is empty"),
        new("gui.hw.static.reason.speedUnits", "この SMBIOS の版は速度を MT/s で定義していません", "this SMBIOS version does not define speeds in MT/s"),
        new("gui.hw.static.reason.extendedSpeed", "拡張速度が申告されていません", "extended memory speed was not reported"),
        new("gui.hw.static.reason.smbiosShort", "SMBIOS のデータが途中で切れています", "SMBIOS data was too short"),
        new("gui.hw.static.reason.denied", "アクセスが拒否されました", "access denied"),
    ];

    internal string Get(string key) => _entries.TryGetValue(key, out var entry)
        ? Strings.Current == Language.Ja ? entry.Ja : entry.En
        : Strings.Get(key);

    internal string Label(string key) => _entries.TryGetValue("gui.hw.f." + key, out var entry)
        ? Strings.Current == Language.Ja ? entry.Ja : entry.En
        : PartsModel.Label(key);

    internal string? Reason(string? detail) => detail switch
    {
        "not reported" => Get("gui.hw.static.reason.notReported"),
        "empty in firmware" => Get("gui.hw.static.reason.emptyFirmware"),
        "firmware left a template string" => Get("gui.hw.static.reason.template"),
        "structure not present in SMBIOS" => Get("gui.hw.static.reason.noStructure"),
        "required CPUID leaf was not exposed" => Get("gui.hw.static.reason.cpuidLeaf"),
        "CPUID does not uniquely identify a documented CPU generation" => Get("gui.hw.static.reason.generation"),
        "virtual CPU reports cannot be verified" => Get("gui.hw.static.reason.virtualCpu"),
        "Windows did not report this cache" => Get("gui.hw.static.reason.cache"),
        "no unambiguous Type 4 socket mapping" => Get("gui.hw.static.reason.socket"),
        "no logical CPU mapping" => Get("gui.hw.static.reason.logicalCpu"),
        "SMBIOS does not enumerate the occupancy of every memory device" => Get("gui.hw.static.reason.occupancyCount"),
        "SMBIOS Type 17 records do not match the Type 16 counts by array" => Get("gui.hw.static.reason.arrayCount"),
        "no memory device count in SMBIOS Type 16" => Get("gui.hw.static.reason.noDeviceCount"),
        "no SMBIOS Type 17 memory devices" => Get("gui.hw.static.reason.noDevices"),
        "SMBIOS does not expose SPD data. Reading SPD over SMBus requires a driver." => Get("gui.hw.static.reason.spd"),
        "SMBIOS and Windows WMI do not expose active memory timings. A platform-specific reader is required." => Get("gui.hw.static.reason.activeTimings"),
        "SMBIOS and Windows WMI do not report which memory profile is selected. Speed and voltage alone cannot identify it." => Get("gui.hw.static.reason.activeProfile"),
        "SMBIOS does not report slot occupancy" => Get("gui.hw.static.reason.occupancy"),
        "SMBIOS does not report memory capacity" => Get("gui.hw.static.reason.capacity"),
        "slot is empty" => Get("gui.hw.static.reason.slotEmpty"),
        "this SMBIOS version does not define speeds in MT/s" => Get("gui.hw.static.reason.speedUnits"),
        "extended memory speed was not reported" => Get("gui.hw.static.reason.extendedSpeed"),
        "SMBIOS data was too short" => Get("gui.hw.static.reason.smbiosShort"),
        "access denied" => Get("gui.hw.static.reason.denied"),
        _ => detail,
    };
}
