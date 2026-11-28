using PcMieru.Party.Game;

namespace PcMieru.Party.Core.Tests;

/// <summary>
/// 置き換えの瞬間に保存がほかで開かれていても（MCP の get_parts_life が読む約 1 ms）、短く待ってやり直し、保存を失わないこと。
/// 開きっぱなしなら、やり直しの後に例外のまま返すこと（黙って成功にしない）。
/// </summary>
public sealed class WriteAtomicRetryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "party-writeretry-test-" + Guid.NewGuid().ToString("N"));
    private string StatePath => Path.Combine(_dir, "state.json");

    public WriteAtomicRetryTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private FileStream OpenLikeTheReader() =>
        new(StatePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    [Fact]
    public async Task A_reader_that_lets_go_shortly_does_not_lose_the_save()
    {
        File.WriteAllText(StatePath, "old");
        var reader = OpenLikeTheReader();
        var release = Task.Run(async () =>
        {
            await Task.Delay(PartyState.MoveRetryDelayMs * 2);
            reader.Dispose();
        });

        PartyState.WriteAtomic(StatePath, "new");
        await release;

        Assert.Equal("new", File.ReadAllText(StatePath));
        Assert.False(File.Exists(StatePath + ".tmp"));
    }

    [Fact]
    public void A_reader_that_never_lets_go_still_fails_loudly()
    {
        File.WriteAllText(StatePath, "old");
        using (OpenLikeTheReader())
        {
            Assert.ThrowsAny<Exception>(() => PartyState.WriteAtomic(StatePath, "new"));
        }
        Assert.Equal("old", File.ReadAllText(StatePath));
    }
}
