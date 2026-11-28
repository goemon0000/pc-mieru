using System.Diagnostics;
using PcMieru.Party.Game;

namespace PcMieru.Party.Core.Tests;

/// <summary>
/// 保存の置き換えは、ほかで開かれていても（MCP の get_parts_life が FileShare.Delete を付けて読む）失われないこと。
/// FileShare.Delete を付けずに開かれ続けていれば、数回やり直した後に元の種類の例外のまま返し、古い中身を残し、.tmp を残さないこと。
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

    private FileStream OpenLikeTheReader(FileShare share = FileShare.ReadWrite | FileShare.Delete) =>
        new(StatePath, FileMode.Open, FileAccess.Read, share);

    private static bool AtomicReplace_IsContention(Exception e) => (e.HResult & 0xFFFF) is 32 or 5;

    [Fact]
    public void A_reader_that_shares_Delete_and_stays_open_does_not_block_the_save()
    {
        File.WriteAllText(StatePath, "old");
        using (var reader = OpenLikeTheReader())
        {
            // 読み手は呼び出しの間ずっと開いたまま。普通の File.Move ならここで断られる（これが本当の証明）
            PartyState.WriteAtomic(StatePath, "new");

            // 開いている読み手は自分の手元の古い中身を読み続け、名前を開き直した者は新しい中身を読む
            using var old = new StreamReader(reader);
            Assert.Equal("old", old.ReadToEnd());
            Assert.Equal("new", File.ReadAllText(StatePath));
        }

        Assert.Equal("new", File.ReadAllText(StatePath));
        Assert.False(File.Exists(StatePath + ".tmp"));
    }

    [Fact]
    public void Several_saves_in_a_row_all_land_while_a_reader_keeps_the_file_open()
    {
        File.WriteAllText(StatePath, "0");
        using var reader = OpenLikeTheReader();
        for (var i = 1; i <= 5; i++)
        {
            PartyState.WriteAtomic(StatePath, i.ToString());
            Assert.Equal(i.ToString(), File.ReadAllText(StatePath));
        }

        Assert.False(File.Exists(StatePath + ".tmp"));
    }

    [Fact]
    public void A_reader_without_Delete_sharing_fails_after_the_retries_with_the_original_exception_and_leaves_no_tmp()
    {
        File.WriteAllText(StatePath, "old");

        Exception? thrown;
        var clock = Stopwatch.StartNew();
        using (OpenLikeTheReader(FileShare.ReadWrite))
        {
            thrown = Record.Exception(() => PartyState.WriteAtomic(StatePath, "new"));
            clock.Stop();
        }

        // 元の拒否がそのまま返る: 包み直した例外ではなく、共有違反（IOException）か削除待ちのアクセス拒否（UnauthorizedAccessException）。
        // 普通の置き換えは同じ読み手に 5（アクセス拒否）、POSIX の名前替えは 32（共有違反）と返す。どちらも「掴まれている」の意味
        Assert.True(thrown is IOException or UnauthorizedAccessException, thrown?.GetType().FullName);
        Assert.True(AtomicReplace_IsContention(thrown!), "HResult 0x" + thrown!.HResult.ToString("x8"));
        // 5 回のうち 4 回は待っている（待ちの下限だけ見る。短すぎる＝やり直さずに諦めた）
        Assert.True(clock.ElapsedMilliseconds >= (PartyState.MoveAttempts - 1) * PartyState.MoveRetryDelayMs / 2,
            $"gave up after {clock.ElapsedMilliseconds} ms");
        Assert.Equal("old", File.ReadAllText(StatePath));
        Assert.False(File.Exists(StatePath + ".tmp"));
    }
}
