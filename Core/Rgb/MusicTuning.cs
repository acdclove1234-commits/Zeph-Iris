// ==================================================
// MusicTuning.cs - 音楽連動の「強さ」「色の組み合わせ」と、設定から実際の値を決める計算
// Dependencies: .NET 8 (MIT License)
// See CREDITS.txt for full license details.
// ==================================================

namespace ProFanController;

public static class Intensities
{
    public const string Subtle = "Subtle";
    public const string Moderate = "Moderate";
    public const string High = "High";
    public const string Intense = "Intense";
    public static readonly string[] All = { Subtle, Moderate, High, Intense };

    public static string Label(string id) => id switch
    {
        Subtle => L("控えめ"),
        Moderate => L("ふつう"),
        High => L("強め"),
        Intense => L("激しい"),
        _ => id,
    };
}

/// <summary>色の組み合わせ（パレット）の名前。中身の色は Palette.cs</summary>
public static class Palettes
{
    public const string Rainbow = "Rainbow";
    public const string Neon = "Neon";
    public const string Sunset = "Sunset";
    public const string Ocean = "Ocean";
    public const string Fire = "Fire";
    public const string Vaporwave = "Vaporwave";
    public const string Forest = "Forest";
    public const string Ice = "Ice";
    /// <summary>選んだ色（StaticColor）と、その両隣の色</summary>
    public const string Mono = "Mono";
    /// <summary>選んだ色（StaticColor）だけ。色は変わらず、明るさだけで音に合わせる</summary>
    public const string Solid = "Solid";
    public static readonly string[] All = { Rainbow, Neon, Sunset, Ocean, Fire, Vaporwave, Forest, Ice, Mono, Solid };

    /// <summary>選んだ色（StaticColor）を使うパレットか</summary>
    public static bool UsesStaticColor(string? id) => id is Mono or Solid;

    public static string Label(string id) => id switch
    {
        Rainbow => L("レインボー"),
        Neon => L("ネオン"),
        Sunset => L("サンセット"),
        Ocean => L("オーシャン"),
        Fire => L("ファイア"),
        Vaporwave => L("ヴェイパーウェイヴ"),
        Forest => L("フォレスト"),
        Ice => L("アイス"),
        Mono => L("選んだ色と近い色"),
        Solid => L("選んだ色だけ（単色）"),
        _ => id,
    };
}

public static class IdleEffects
{
    public const string Mood = "Mood";
    public const string Breathing = "Breathing";
    public const string Static = "Static";
    public const string Off = "Off";
    public static readonly string[] All = { Mood, Breathing, Static, Off };

    public static string Label(string id) => id switch
    {
        Mood => L("ゆっくり色が変わる"),
        Breathing => L("呼吸"),
        Static => L("固定色"),
        Off => L("消灯"),
        _ => id,
    };
}

/// <summary>
/// 「強さ」ごとの値。
/// ColorStepBeats = 色を次へ進める間隔（拍）。CrossfadeMs = 色が切り替わるのにかける時間
/// </summary>
public sealed record IntensityProfile(
    string Name, double ReactionMs, double SmoothnessMs, double MinBrightness, double FlashAmp, double Punch,
    int ColorStepBeats, double CrossfadeMs);

/// <summary>LED の描画で使う、音楽連動の設定を決めたもの（1 コマごとに作り直さない。設定が変わったときだけ作る）</summary>
/// <param name="MinBrightness">いちばん暗いときの明るさ（0〜0.4。ガンマ補正の前の値）</param>
/// <param name="FlashAmp">ビートの光の強さ（0〜1）</param>
/// <param name="ColorStepBeats">色を次へ進める間隔（拍。1 / 2 / 4）</param>
/// <param name="CrossfadeMs">色の切り替えにかける時間（ミリ秒）</param>
/// <param name="AudioDelayMs">音の遅れの補正（ミリ秒。+ で LED を遅らせる）</param>
/// <param name="SmoothnessMs">滑らかさ（光が消えるまでの時間。60〜600 ms）</param>
/// <param name="Punch">メリハリ（0〜1。大きいほどドラム以外の光を控えめにする）</param>
public sealed record ResolvedMusic(
    string Intensity, string Palette, double MinBrightness, double FlashAmp, int ColorStepBeats,
    double CrossfadeMs, bool ReduceFlashing, double AudioDelayMs,
    string IdleEffect, double IdleDelaySec, string TempoMode,
    double SmoothnessMs = 220, double Punch = 0.55)
{
    public static readonly ResolvedMusic Default = MusicTuning.Resolve(new RgbConfig());
}

public static class MusicTuning
{
    private static readonly IntensityProfile[] Profiles =
    {
        new(Intensities.Subtle, 40, 500, 28, 0.3, 32, 4, 500),
        new(Intensities.Moderate, 8, 220, 17, 0.55, 55, 2, 200),
        new(Intensities.High, 3, 150, 8, 0.85, 68, 1, 80),
        new(Intensities.Intense, 0, 90, 3, 1.0, 85, 1, 0),
    };

    public static IntensityProfile Profile(string intensity) =>
        Profiles.FirstOrDefault(p => p.Name == intensity) ?? Profiles[1];

    /// <summary>
    /// ハイハットへの反応（「強さ」と「激しい点滅を抑える」で決める）。ハイハットは 1 秒に何回も鳴るので、
    /// キック・スネアと同じ明るさで光らせると、ちかちかして落ち着かない（「ハイハットに過敏」）。
    ///   Gain = 光の明るさ・粒の数に掛ける倍率、MinGapSec = 同じまとまりで次に光らせるまでの最小の間隔（秒）
    /// </summary>
    public static (float Gain, double MinGapSec) HatResponse(ResolvedMusic m)
    {
        var (gain, gap) = m.Intensity switch
        {
            Intensities.Subtle => (0.45f, 0.20),
            Intensities.High => (0.85f, 0.08),
            Intensities.Intense => (1.0f, 0.05),
            _ => (0.7f, 0.12),
        };
        if (m.ReduceFlashing)
        {
            gain *= 0.85f;
            gap = Math.Max(gap, 0.08);
        }
        return (gain, gap);
    }

    /// <summary>「強さ」を選んだとき: 反応の速さ・滑らかさ・メリハリ・いちばん暗いときの明るさを、その強さの値にする</summary>
    public static void ApplyIntensity(MusicConfig m, string intensity)
    {
        var p = Profile(intensity);
        m.Intensity = p.Name;
        m.ReactionMs = p.ReactionMs;
        m.SmoothnessMs = p.SmoothnessMs;
        m.Punch = p.Punch;
        m.MinBrightness = p.MinBrightness;
    }

    /// <summary>「反応のしかた」の 1 つの値: 画面の名前・今の値・初期値・表示の書式</summary>
    public sealed record TuningValue(string Label, double Current, double Default, string Format)
    {
        /// <summary>初期値から変えているか</summary>
        public bool Changed => Math.Abs(Current - Default) > 1e-6;
        public string Show(double v) => string.Format(System.Globalization.CultureInfo.InvariantCulture, Format, v);
    }

    /// <summary>
    /// 「反応のしかた」の値と、その初期値。「強さ」に結びついた 4 つ（反応の速さ・滑らかさ・メリハリ・いちばん暗いとき）は
    /// 今の強さの値、それ以外はアプリの初期値。
    /// 音の遅れの補正は、イヤホン・スピーカーに合わせた値なので含めない
    /// </summary>
    public static IReadOnlyList<TuningValue> TuningValues(RgbConfig cfg)
    {
        var m = cfg.Music;
        var p = Profile(m.Intensity);
        var d = new MusicConfig();
        var dr = new RgbConfig();
        return new[]
        {
            new TuningValue(L("感度"), m.GainDb, d.GainDb, "{0:+0;-0;0} dB"),
            new TuningValue(L("反応の感度"), cfg.Sensitivity, dr.Sensitivity, "{0:F1}"),
            new TuningValue(L("滑らかさ"), m.SmoothnessMs, p.SmoothnessMs, "{0:F0} ms"),
            new TuningValue(L("メリハリ"), m.Punch, p.Punch, "{0:F0}%"),
            new TuningValue(L("いちばん暗いとき"), m.MinBrightness, p.MinBrightness, "{0:F0}%"),
            new TuningValue(L("明るさに使う音量の幅"), m.DynamicRangeDb, d.DynamicRangeDb, "{0:F0} dB"),
        };
    }

    /// <summary>初期値から変えている値の説明（例「反応の感度 2.0（初期 1.0）」。変えていなければ空）</summary>
    public static string ChangedTuningSummary(RgbConfig cfg) =>
        string.Join(L("、"), TuningValues(cfg).Where(v => v.Changed).Select(v => L($"{v.Label} {v.Show(v.Current)}（初期 {v.Show(v.Default)}）")));

    /// <summary>
    /// 「初期値に戻す」: 反応のしかたの値を初期値にする（光り方・強さ・色の組み合わせ・音の遅れの補正はそのまま）
    /// </summary>
    public static void ResetTuning(RgbConfig cfg)
    {
        var m = cfg.Music;
        var d = new MusicConfig();
        ApplyIntensity(m, m.Intensity);
        m.GainDb = d.GainDb;
        m.DynamicRangeDb = d.DynamicRangeDb;
        m.AutoBalance = d.AutoBalance;
        m.TrebleTilt = d.TrebleTilt;
        m.Contrast = d.Contrast;
        cfg.Sensitivity = new RgbConfig().Sensitivity;
    }

    /// <summary>分析エンジンの設定</summary>
    public static AudioEngineSettings EngineSettings(RgbConfig cfg)
    {
        var m = cfg.Music ?? new MusicConfig();
        var d = new MusicConfig();
        return new AudioEngineSettings(
            GainDb: Math.Clamp(m.GainDb, -12, 12),
            DynamicRangeDb: Math.Clamp(m.DynamicRangeDb, 24, 60),
            // 画面からなくした設定（6.15.13 まで）。前の版で変えてあっても、いつも初期値を使う
            AutoBalance: d.AutoBalance / 100,
            TrebleTilt: d.TrebleTilt,
            Contrast: d.Contrast,
            ReactionMs: Profile(m.Intensity).ReactionMs,
            SmoothnessMs: Math.Clamp(m.SmoothnessMs, 60, 600),
            Punch: Math.Clamp(m.Punch, 0, 100) / 100,
            BeatSensitivity: Math.Clamp(cfg.Sensitivity, 0.5, 3),
            TempoMode: m.TempoMode,
            TempoFactor: m.TempoFactor);
    }

    /// <summary>LED の描画で使う値</summary>
    public static ResolvedMusic Resolve(RgbConfig cfg)
    {
        var m = cfg.Music ?? new MusicConfig();
        var p = Profile(m.Intensity);
        return new ResolvedMusic(
            Intensity: p.Name,
            Palette: Palettes.All.Contains(m.Palette) ? m.Palette : Palettes.Rainbow,
            MinBrightness: Math.Clamp(m.MinBrightness, 0, 40) / 100,
            FlashAmp: p.FlashAmp,
            ColorStepBeats: p.ColorStepBeats,
            CrossfadeMs: p.CrossfadeMs,
            ReduceFlashing: m.ReduceFlashing,
            AudioDelayMs: Math.Clamp(m.AudioDelayMs, -100, 400),
            IdleEffect: IdleEffects.All.Contains(m.IdleEffect) ? m.IdleEffect : IdleEffects.Mood,
            IdleDelaySec: Math.Clamp(m.IdleDelaySec, 1, 10),
            TempoMode: m.TempoMode,
            SmoothnessMs: Math.Clamp(m.SmoothnessMs, 60, 600),
            Punch: Math.Clamp(m.Punch, 0, 100) / 100);
    }
}
