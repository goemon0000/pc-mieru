using System.Globalization;
using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Reporting;
using Xunit.Abstractions;

namespace PcMieru.Core.Tests.Hardware;

public class StaticPartsRealMachineTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "RealMachine")]
    public async Task Read_public_static_CPU_memory_and_board_fields()
    {
        var session = new StaticPartsSession();
        var redactor = new SimpleRedactor(RedactionContext.FromEnvironment(), enabled: true);
        var fields = new List<StaticPartField>();
        foreach (var category in new[] { HardwareCategory.Cpu, HardwareCategory.Memory, HardwareCategory.Board })
        {
            var details = await session.GetAsync(category);
            Write(category.ToString(), details.Fields);
            foreach (var section in details.Sections)
            {
                Write(category + "/" + section.Id, section.Fields);
            }
        }

        output.WriteLine("Static parts totals: " + string.Join(", ", fields.GroupBy(f => f.Value.Status).OrderBy(g => g.Key)
            .Select(g => FormattableString.Invariant($"{g.Key}={g.Count()}"))));
        Assert.All(fields, f =>
        {
            Assert.False(string.IsNullOrEmpty(f.Value.Source), f.Key);
            if (f.Value.Status == ValueStatus.Ok)
            {
                Assert.NotNull(f.Value.Data);
            }
            else
            {
                Assert.Null(f.Value.Data);
                Assert.False(string.IsNullOrEmpty(f.Value.Detail), f.Key);
            }
        });

        void Write(string path, IReadOnlyList<StaticPartField> rows)
        {
            fields.AddRange(rows);
            foreach (var row in rows)
            {
                var value = row.Value;
                var data = value.Data?.Text ?? value.Data?.Int32?.ToString(CultureInfo.InvariantCulture)
                    ?? value.Data?.Int64?.ToString(CultureInfo.InvariantCulture) ?? value.Data?.Boolean?.ToString();
                output.WriteLine(redactor.RedactText($"{path}/{row.Key} = {data} [{value.Status}; {value.Source}] {value.Detail}"));
            }
        }
    }
}
