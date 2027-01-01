// ==================================================
// EffectCatalog.cs - 音楽連動の光り方の版の選び方 (ふつう・更新の遅いデバイス用・ちかちかしやすいグラボ用)
// Dependencies: .NET 8 (MIT License)
// See CREDITS.txt for full license details.
// ==================================================

namespace ProFanController;

/// <summary>音楽連動の光り方の版（見た目の考え方は同じで、デバイスの速さに合わせて描き方を変える）</summary>
public enum EffectVariant
{
    /// <summary>ふつうの版（LED ごとのかたまり・粒・帯もある）</summary>
    Sparkle,
    /// <summary>更新の遅いデバイス用の版（ゾーン全体を 1 色で、拍でふくらませる）</summary>
    SparkleSlow,
    /// <summary>ちかちかしやすいグラボ用の版（明るさは一定で、色だけをキックに合わせて切り替える。書き込みがいちばん少ない）</summary>
    SparkleStep,
}

/// <summary>音楽連動の光り方の、どの版を使うかを決める（光り方は 1 つだけ。6.15.13 までは 7 つから選べた）</summary>
public static class EffectCatalog
{
    /// <summary>以前の版の設定で「全体の光り方に合わせる」を表す値（設定の読み込みだけで使う）</summary>
    public const string Auto = "Auto";

    public static readonly int VariantCount = Enum.GetValues<EffectVariant>().Length;

    /// <summary>そのデバイスで使う版</summary>
    public static EffectVariant Resolve(bool isSlow, bool isFlickerProne = false) =>
        isFlickerProne ? EffectVariant.SparkleStep : isSlow ? EffectVariant.SparkleSlow : EffectVariant.Sparkle;

    /// <summary>遅いデバイス用の版か（ビートの光の消え方・色の切り替えを遅くする）</summary>
    public static bool IsSlowVariant(EffectVariant v) => v is EffectVariant.SparkleSlow or EffectVariant.SparkleStep;

    /// <summary>光り方を作る（デバイスごとに 1 回だけ。毎コマは作らない）</summary>
    public static IMusicEffect Create(EffectVariant v) => new SparkleEffect(slow: v == EffectVariant.SparkleSlow, step: v == EffectVariant.SparkleStep);
}
