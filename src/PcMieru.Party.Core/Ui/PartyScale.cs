namespace PcMieru.Party.Ui;

/// <summary>
/// 窓の拡大率の吸着（⤢）。**物理ピクセルで整数倍になる値**だけを、下限〜上限の中で 3 段巡回する。
/// 窓の側（PartyWindow）に置くと試験できず、表示倍率 150% / 200% で下限 0.8 を割る不具合
/// （n を 1〜3 に決め打ちしていた）が出ても気づけないので、純粋関数として分けてある。
/// </summary>
public static class PartyScale
{
    /// <summary>浮動小数点の誤差で、ちょうど境目の値が 1 段ずれないようにする幅。</summary>
    private const double Eps = 1e-9;

    /// <summary>吸着の段数（物理の整数倍を何段で回すか）。</summary>
    private const int Steps = 3;

    /// <summary>
    /// 次の吸着の拡大率。物理ピクセルの整数倍 n（拡大率 = n / dpi）のうち、
    /// 下限を満たす最小の n（minN）から始めた 3 段（上限 maxN を超えない）で巡回する。
    /// 今の n が minN より小さければまず minN、そうでなければ次の段、最後の段の次は minN。
    /// 返り値は必ず <paramref name="min"/>〜<paramref name="max"/> に入る。
    /// </summary>
    /// <param name="scale">今の拡大率。</param>
    /// <param name="dpi">表示倍率（1.0 = 100%）。0 以下・数でない値は 1 とみなす。</param>
    public static double NextSnap(double scale, double dpi, double min = 0.8, double max = 6.0)
    {
        if (!(dpi > 0) || double.IsInfinity(dpi)) dpi = 1;

        double minN = Math.Ceiling(min * dpi - Eps);
        double maxN = Math.Floor(max * dpi + Eps);
        if (minN < 1) minN = 1;               // 物理 1px 未満には縮めない
        if (maxN < minN)                       // 範囲に整数倍が 1 つも入らない（通常は起きない）
            return Math.Clamp(scale, min, max);

        double top = Math.Min(minN + Steps - 1, maxN);
        double n = double.IsFinite(scale) ? Math.Round(scale * dpi) : 0;

        double next = (n < minN || n >= top) ? minN : n + 1;
        return Math.Clamp(next / dpi, min, max);
    }
}
