// ==================================================
// MusicFlickerTests.cs - 音楽連動の光り方ごとに、ちらつかないことを確かめる（合成した曲。録音がなくても動く）
//   ModeSyncBench と同じ流れ（本物の分析に 10 ミリ秒ずつ流し、60 コマ／秒で描く）で、音の多い曲（テンポ 92・118・128・140）を光らせ、
//   LED ごとの送った値（0〜255）の向きの戻り・消えたり点いたりを数える
//     jit    … 2 段以上の変化で、4 コマ（0.07 秒）以内に向きが戻った回数（LED 1 個・1 秒あたり）
//     toggle … 1 段の変化でも数えた jit（ディザリングの 2・3・2・3 も数える）
//     blink  … 消える（0）と点く（1 以上）の行き来
// Dependencies: .NET 8 (MIT License)
// See CREDITS.txt for full license details.
// ==================================================

using ProFanController;
using static LogicTests.ModeSyncBenchTests;

namespace LogicTests;

public static class MusicFlickerTests
{
    /// <summary>合成する曲のテンポ（ModeSyncBench の TestWriteSynthSongs と同じ）</summary>
    private static readonly double[] Bpms = { 92, 118, 128, 140 };

    /// <summary>ちらつきの上限（LED 1 個・1 秒あたり）</summary>
    public const double MaxJit = 1.0, MaxToggle = 1.0, MaxBlink = 0.2;

    private static readonly Dictionary<string, Dictionary<string, ModeScore>> Cache = new();
    private static List<(double Bpm, float[] Buf, int Fs)>? _songs;

    private static List<(double Bpm, float[] Buf, int Fs)> Songs()
    {
        if (_songs is not null) return _songs;
        _songs = new();
        foreach (double bpm in Bpms)
        {
            var g = new SignalGen(48000, 60, seed: (int)bpm);
            g.DenseMix(bpm, 0.5, 59);
            _songs.Add((bpm, g.Buf, g.Fs));
        }
        return _songs;
    }

    /// <summary>
    /// 光り方ごとの、4 曲の平均（同じ条件は 1 回だけ計算して使い回す）。
    /// key = 条件の名前、device = 光らせるデバイス（null なら 24 個のテープ）、tweak = 設定の変え方
    /// </summary>
    public static Dictionary<string, ModeScore> Scores(string key = "default", string[]? modes = null, RgbDevice? device = null, Func<ResolvedMusic, ResolvedMusic>? tweak = null,
        IReadOnlyList<(string Label, RgbDeviceSettings Settings)>? settings = null)
    {
        if (Cache.TryGetValue(key, out var hit)) return hit;
        modes ??= new[] { MusicStyles.Sparkle }.ToArray();
        var all = new Dictionary<string, List<ModeScore>>();
        foreach (var (_, buf, fs) in Songs())
            foreach (var s in RunSong(buf, fs, modes, out _, out _, device, tweak, settings))
                (all.TryGetValue(s.Mode, out var l) ? l : all[s.Mode] = new()).Add(s);
        var avg = all.ToDictionary(kv => kv.Key, kv =>
        {
            var l = kv.Value;
            return new ModeScore(kv.Key, l.Average(x => x.Hit), l.Average(x => x.Beat), l.Average(x => x.OffMs), l.Average(x => x.Resp),
                l.Average(x => x.LagMs), l.Average(x => x.Loud), l.Average(x => x.Range), l.Average(x => x.Jit), (int)l.Average(x => x.Flashes))
                { Toggle = l.Average(x => x.Toggle), Blink = l.Average(x => x.Blink), Jits = l.Select(x => x.Jit).ToArray() };
        });
        Cache[key] = avg;
        return avg;
    }

    private static ResolvedMusic WithIntensity(string intensity, bool reduceFlashing)
    {
        var cfg = new RgbConfig { Mode = RgbModes.Music };
        MusicTuning.ApplyIntensity(cfg.Music, intensity);
        cfg.Music.ReduceFlashing = reduceFlashing;
        return MusicTuning.Resolve(cfg);
    }

    /// <summary>
    /// 光が LED の上を動く光り方（メーター・波紋・スペクトラム）。いちばん暗いときの明るさが 3% の「激しい」では、
    /// 光が通り過ぎるたびに LED が消えて点く（拍ごとに 1 回点いて 1 回消える = 140 BPM で 1 秒に 4.7 回まで）のは光り方そのもの
    /// </summary>
    private static bool Moving(string mode) => mode is MusicStyles.Sparkle or MusicStyles.Sparkle or MusicStyles.Sparkle;

    /// <summary>光が通り過ぎて消えたり点いたりする回数の上限（LED 1 個・1 秒あたり。Moving の光り方）</summary>
    public const double MaxBlinkMoving = 3.0;

    internal static void CheckSteady(string label, ModeScore s)
    {
        string per = string.Join(" / ", s.Jits.Select(j => j.ToString("F2")));
        double maxBlink = Moving(s.Mode) ? MaxBlinkMoving : MaxBlink;
        T.Check(s.Jit < MaxJit && s.Toggle < MaxToggle && s.Blink < maxBlink,
            $"{label} {s.Mode}: no flicker (jit {s.Jit:F2}/s per LED [{per}], 1-step toggles {s.Toggle:F2}/s, blinks {s.Blink:F2}/s < {maxBlink})");
    }

    /// <summary>
    /// どの光り方も、音の多い曲でちらつかない（6.15.7 では、スペクトラム 5.67・パーツごとの役割 2.56・きらめき 2.48・
    /// ミックス 2.30・ビートで色替え 2.29・テンポ追従 1.73 回／秒。暗い LED のディザリングで 1 段の行き来は 4〜14 回／秒）
    /// </summary>
    public static void TestNoMusicStyleFlickers()
    {
        foreach (var s in Scores().Values)
        {
            T.Info(Format(s));
            CheckSteady("strip", s);
        }
    }

    /// <summary>
    /// ちらつきを止めても、拍に合って光るのはそのまま（6.15.7 の値: hit = 拍に乗った立ち上がりの割合、beat = 光った拍の割合）。
    /// 光り始めは遅らせない（拍に乗った立ち上がりのずれの中央値が、拍より 25 ミリ秒以上遅れない）
    /// </summary>
    public static void TestSteadyLightsStillFollowTheBeat()
    {
        // 6.15.7 の値（4 曲の平均）から 5 ポイントまで下がってよい
        var before = new Dictionary<string, (double Hit, double Beat)>
        {
            [MusicStyles.Sparkle] = (0.96, 1.00),
            [MusicStyles.Sparkle] = (0.99, 1.00), [MusicStyles.Sparkle] = (0.58, 1.00),
            [MusicStyles.Sparkle] = (0.98, 1.00), [MusicStyles.Sparkle] = (0.97, 1.00), [MusicStyles.Sparkle] = (0.98, 1.00),
            // きらめき（新しい光り方。入れたときの値 hit 98%・beat 100% から 2 ポイント下げた値を元にする）
            [MusicStyles.Sparkle] = (0.96, 1.00),
        };
        var scores = Scores();
        foreach (var (mode, (hit, beat)) in before)
        {
            var s = scores[mode];
            T.Check(s.Hit >= hit - 0.05 && s.Beat >= beat - 0.05 && !(s.OffMs > 25),
                $"{mode}: still on the beat (hit {s.Hit:P0} vs {hit:P0} before, beats lit {s.Beat:P0} vs {beat:P0}, offset {s.OffMs:F0} ms)");
        }
    }

    /// <summary>強さ「激しい」・点滅の制限オフ（ハイハット・スネアの粒がいちばん多い）でも、ちらつかない</summary>
    public static void TestIntenseStylesDoNotFlicker()
    {
        var modes = new[] { MusicStyles.Sparkle }.ToArray();
        foreach (var s in Scores("intense", modes, null, _ => WithIntensity(Intensities.Intense, false)).Values)
        {
            T.Info(Format(s));
            CheckSteady("intense", s);
        }
    }

    /// <summary>
    /// C13 きらめき: パレット「選んだ色だけ」と「レインボー」、24 個・4 個・1 個の LED、強さ「ふつう」・点滅を抑える／「激しい」・点滅の制限オフの全部で、ちらつかない（jit・toggle < 1.0、blink < 0.2 / LED・秒）。
    /// 1 回の分析で全部のレーンを描く（RenderLanes.Render。数え方は ModeSyncBench の DrawFrame と同じ）
    /// </summary>
    public static void TestSparkleDoesNotFlicker()
    {
        var lanes = new List<RenderLanes.LaneSpec>();
        foreach (var pal in new[] { Palettes.Solid, Palettes.Rainbow })
        foreach (int leds in new[] { 24, 4, 1 })
        foreach (var (intensity, reduce) in new[] { (Intensities.Moderate, true), (Intensities.Intense, false) })
        {
            var m = WithIntensity(intensity, reduce) with { Palette = pal };
            lanes.Add(new RenderLanes.LaneSpec($"{pal} {leds} LEDs {intensity}", new RgbDevice(0, "Strip", leds, 4, null, "HID: x"), m));
        }
        int nl = lanes.Count;
        var jit = new double[nl];
        var tog = new double[nl];
        var blink = new double[nl];
        foreach (var (_, buf, fs) in Songs())
        {
            var prev = new int[nl][];
            var dir = new int[nl][];
            var flip = new int[nl][];
            var dir1 = new int[nl][];
            var flip1 = new int[nl][];
            var frame = new int[nl];
            var cj = new long[nl];
            var ct = new long[nl];
            var cb = new long[nl];
            for (int k = 0; k < nl; k++)
            {
                int n = lanes[k].Dev.LedCount;
                prev[k] = new int[n]; dir[k] = new int[n]; flip[k] = new int[n]; dir1[k] = new int[n]; flip1[k] = new int[n];
            }
            RenderLanes.Render(buf, fs, lanes, (k, _, _, output, _) =>
            {
                int f = frame[k]++;
                for (int i = 0; i < output.Length; i++)
                {
                    int v = Math.Max(output[i].R, Math.Max(output[i].G, output[i].B));
                    if (f > 0)
                    {
                        int d1 = Math.Sign(v - prev[k][i]);
                        if (d1 != 0)
                        {
                            if (dir1[k][i] != 0 && d1 != dir1[k][i]) { if (f - flip1[k][i] <= 4) ct[k]++; flip1[k][i] = f; }
                            dir1[k][i] = d1;
                        }
                        if ((v == 0) != (prev[k][i] == 0)) cb[k]++;
                        int d = Math.Abs(v - prev[k][i]) >= 2 ? Math.Sign(v - prev[k][i]) : 0;
                        if (d != 0)
                        {
                            if (dir[k][i] != 0 && d != dir[k][i]) { if (f - flip[k][i] <= 4) cj[k]++; flip[k][i] = f; }
                            dir[k][i] = d;
                        }
                    }
                    prev[k][i] = v;
                }
            });
            for (int k = 0; k < nl; k++)
            {
                double per = Math.Max(1e-9, (frame[k] - 8 * 60) / 60.0 * lanes[k].Dev.LedCount);
                jit[k] += cj[k] / per / Bpms.Length;
                tog[k] += ct[k] / per / Bpms.Length;
                blink[k] += cb[k] / per / Bpms.Length;
            }
        }
        for (int k = 0; k < nl; k++)
        {
            T.Info($"{lanes[k].Label,-36} jit {jit[k]:F2}  toggle {tog[k]:F2}  blink {blink[k]:F2}");
            T.Check(jit[k] < MaxJit && tog[k] < MaxToggle && blink[k] < MaxBlink,
                $"Sparkle {lanes[k].Label}: no flicker (jit {jit[k]:F2}, 1-step toggles {tog[k]:F2}, blinks {blink[k]:F2} per LED per second)");
        }
    }
}
