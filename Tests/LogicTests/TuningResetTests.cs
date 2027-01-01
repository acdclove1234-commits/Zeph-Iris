// ==================================================
// TuningResetTests.cs - 音楽連動の「反応のしかた」の初期値の表示と「初期値に戻す」のテスト
// Dependencies: .NET 8 (MIT License)
// See CREDITS.txt for full license details.
// ==================================================

using ProFanController;

namespace LogicTests;

public static class TuningResetTests
{
    public static void TestChangedValuesAreListedAndReset()
    {
        var cfg = new RgbConfig { Mode = RgbModes.Music };
        T.Check(MusicTuning.ChangedTuningSummary(cfg).Length == 0, "fresh settings: nothing changed");

        cfg.Sensitivity = 2;
        cfg.Music.Punch = 70;
        cfg.Music.DynamicRangeDb = 50;
        cfg.Music.AudioDelayMs = 180;
        string s = MusicTuning.ChangedTuningSummary(cfg);
        T.Check(s.Contains("反応の感度 2.0（初期 1.0）") && s.Contains("メリハリ 70%（初期 55%）") && s.Contains("明るさに使う音量の幅 50 dB（初期 40 dB）"),
            $"changed values listed with their defaults ({s})");
        T.Check(!s.Contains("遅れ"), "the audio delay is not listed (it is a per-speaker calibration)");

        MusicTuning.ResetTuning(cfg);
        T.Check(MusicTuning.ChangedTuningSummary(cfg).Length == 0, "after reset: nothing changed");
        T.Check(cfg.Sensitivity == 1 && cfg.Music.Punch == 55 && cfg.Music.DynamicRangeDb == 40, "values are back to the defaults");
        T.Check(cfg.Music.AudioDelayMs == 180, "the audio delay is kept");
    }

    /// <summary>強さに結びついた 4 つの値の初期値は、選んだ強さの値。戻すとその値になる</summary>
    public static void TestDefaultsFollowTheIntensity()
    {
        var cfg = new RgbConfig { Mode = RgbModes.Music };
        MusicTuning.ApplyIntensity(cfg.Music, Intensities.High);
        var hi = MusicTuning.Profile(Intensities.High);
        var smooth = MusicTuning.TuningValues(cfg).First(v => v.Label == "滑らかさ");
        T.Check(smooth.Default == hi.SmoothnessMs && !smooth.Changed, $"defaults of the intensity-linked values follow the chosen intensity ({smooth.Default} ms)");

        // どの強さでも、4 つの値の初期値はその強さの値
        foreach (var intensity in Intensities.All)
        {
            var p = MusicTuning.Profile(intensity);
            MusicTuning.ApplyIntensity(cfg.Music, intensity);
            var v = MusicTuning.TuningValues(cfg).ToDictionary(x => x.Label);
            T.Check(v["滑らかさ"].Default == p.SmoothnessMs && v["メリハリ"].Default == p.Punch && v["いちばん暗いとき"].Default == p.MinBrightness
                && v.Values.All(x => !x.Changed),
                $"{intensity}: the defaults are that intensity's values and nothing counts as changed");
        }

        // 強さに結びついた値を変えて戻すと、強さの値に戻る（色はそのまま）
        MusicTuning.ApplyIntensity(cfg.Music, Intensities.Subtle);
        cfg.Music.Palette = Palettes.Mono;
        cfg.Music.MinBrightness = 10;
        cfg.Music.Punch = 90;
        var sub = MusicTuning.Profile(Intensities.Subtle);
        MusicTuning.ResetTuning(cfg);
        T.Check(cfg.Music.MinBrightness == sub.MinBrightness && cfg.Music.Punch == sub.Punch && cfg.Music.Palette == Palettes.Mono,
            $"reset brings back the intensity values and keeps the palette ({cfg.Music.MinBrightness}%, {cfg.Music.Punch}%, {cfg.Music.Palette})");
    }
}

public static class RemovedFeatureConfigTests
{
    /// <summary>なくした機能（AI 冷却アドバイザー・楽器の AI）の設定は、古い設定ファイルから読んでも保存し直さない。ほかの知らない項目は残す</summary>
    public static void TestRemovedKeysAreDropped()
    {
        var cfg = AppConfig.FromJson("{\"Advisor\":{\"Enabled\":true,\"OllamaUrl\":\"http://localhost:11434\",\"Model\":\"x\"},\"Future\":1," +
                                     "\"Rgb\":{\"MusicScenes\":true,\"FutureRgb\":2,\"Brightness\":55}}");
        string json = cfg.ToJson();
        T.Check(!json.Contains("Advisor", StringComparison.Ordinal) && !json.Contains("11434", StringComparison.Ordinal), "the old cooling advisor settings are dropped");
        T.Check(!json.Contains("MusicScenes", StringComparison.Ordinal), "the old instrument AI switch is dropped");
        T.Check(json.Contains("FutureRgb", StringComparison.Ordinal) && json.Contains("\"Future\"", StringComparison.Ordinal) && cfg.Rgb.Brightness == 55, "other settings and unknown keys are kept");
    }
}
