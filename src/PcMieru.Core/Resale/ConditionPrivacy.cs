using System.Text.RegularExpressions;
using PcMieru.Core.Reporting;

namespace PcMieru.Core.Resale;

/// <summary>
/// The last look at the texts of a condition document. The form has no field for a serial number, an address or a name, but a maker can write
/// one into a model name. Such a text is not shown in part: the whole reading becomes "not measured", which the listing then says.
/// The same rules run where a document is made (with the names of this PC) and where one is read (without them: it is about another PC).
/// </summary>
internal sealed partial class ConditionPrivacy(RedactionContext owner)
{
    public static readonly ConditionPrivacy AnyPc = new(new("", "", ""));

    private readonly SimpleRedactor _redactor = new(owner, enabled: true);

    /// <param name="version">A version may be written 1.2.3.4, which is not an address there.</param>
    public bool Identifies(string text, bool version = false) => _redactor.Identifies(text, version) || MailRegex().IsMatch(text);

    // The end is a name, not a number: "i7-4770@3.40GHz" is a clock speed. The USB collector has the same rule (MAIL).
    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex MailRegex();

    internal ConditionValue<string> Text(ConditionValue<string> value) =>
        value is { IsOk: true, Data: { } text } && Identifies(text) ? new(ValueStatus.Error, null, value.Source) : value;

    private ConditionValue<string> Version(ConditionValue<string> value) =>
        value is { IsOk: true, Data: { } text } && Identifies(text, version: true) ? new(ValueStatus.Error, null, value.Source) : value;

    private static ConditionValue<T[]> Each<T>(ConditionValue<T[]> list, Func<T, T> clean) =>
        list is { IsOk: true, Data: { } items } ? list with { Data = items.Select(clean).ToArray() } : list;

    /// <summary>Every free text of the form. A new text field must be added here (the test walks the whole form).</summary>
    public ConditionDocument Clean(ConditionDocument d) => d with
    {
        System = d.System with
        {
            Manufacturer = Text(d.System.Manufacturer), Product = Text(d.System.Product),
            BoardManufacturer = Text(d.System.BoardManufacturer), BoardProduct = Text(d.System.BoardProduct),
            BiosVersion = Version(d.System.BiosVersion), TpmVersion = Version(d.System.TpmVersion)
        },
        Cpu = d.Cpu with { Name = Text(d.Cpu.Name) },
        Memory = d.Memory with
        {
            Modules = Each(d.Memory.Modules, m => m with
            {
                Slot = Text(m.Slot), Manufacturer = Text(m.Manufacturer), PartNumber = Text(m.PartNumber)
            })
        },
        Gpus = Each(d.Gpus, g => g with { Name = Text(g.Name), Vendor = Text(g.Vendor) }),
        Storage = Each(d.Storage, s => s with { Model = Text(s.Model), Firmware = Version(s.Firmware) }),
        Battery = d.Battery is { IsOk: true, Data: { } battery }
            ? d.Battery with { Data = battery with { Chemistry = Text(battery.Chemistry) } } : d.Battery,
        Network = Each(d.Network, n => n with { WifiStandard = Text(n.WifiStandard) }),
        Os = d.Os with { Name = Text(d.Os.Name), Edition = Text(d.Os.Edition), DisplayVersion = Version(d.Os.DisplayVersion) }
    };
}
