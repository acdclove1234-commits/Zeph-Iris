// ==================================================
// SparkleEffectTests.cs - 光り方「きらめき」(SparkleEffect): 単色で色合いが変わらない・音ごとの光の形
//                         （キックは全体・スネアは光のかたまり・ハイハットは小さな粒・ギターは走る帯・歌は全体の明るさ・パッドは呼吸）・
//                         小さいゾーン・遅いデバイス・点滅の数・連続したリズム
//   どれも SignalGen の合成音（InstrumentFeatures の手がかりが働くと確かめてある音。InstrumentFeatureTests）で確かめる。
//   本物の曲でどう見えるかは確かめていない
// Dependencies: .NET 8 (MIT License)
// See CREDITS.txt for full license details.
// ==================================================

using ProFanController;

namespace LogicTests;

/// <summary>1 コマ分の記録（曲の頭からの秒・光の量・送った値）</summary>
public sealed record SparkleFrame(double T, LinColor[] Light, Rgb[] Out)
{
    /// <summary>そのコマの手がかり（歌・パッド・ベースの大きさ・ギターと鍵盤・金管）</summary>
    public float Vocal, Pad, Bass, Guitar, Brass;
    /// <summary>最後にスネアのかたまり・ギターの帯・ハイハットの粒を出した時刻（曲の頭からの秒。まだなければ負の無限大）</summary>
    public double LumpT = double.NegativeInfinity, BandT = double.NegativeInfinity, HatT = double.NegativeInfinity, SpotT = double.NegativeInfinity;
    public (int Wanted, int Placed) LumpLeds;
    /// <summary>いま残っている連打のかたまりの、LED ごとの明るさ</summary>
    public float[] SpotLight = Array.Empty<float>();
    /// <summary>最後に出したスネアのかたまりの強さ</summary>
    public float LumpAmp;
    /// <summary>更新の遅いデバイス: 最後の拍のふくらみの時刻（曲の頭からの秒。まだなければ負の無限大）</summary>
    public double AccentT = double.NegativeInfinity;
}

/// <summary>「きらめき」を本物の分析に流して描き、LED ごとに記録する（MusicLight.Run と同じく、音を 80 ミリ秒先まで流しておく）</summary>
public static class SparkleRun
{
    public const int Fs = 48000;
    public const string Violet = "#6A00FF";
    private const double Lookahead = 0.08, T0 = 1000;

    public static RgbDevice Strip(int leds = 24) => new(0, "Strip", leds, 4, null, "HID: x");
    public static RgbDevice Dram() => new(1, "Dram", 8, RgbDevice.TypeDram, null, "I2C: x");

    /// <summary>単色（選んだ色だけ）の「きらめき」。強さ「ふつう」・点滅を抑える</summary>
    public static ResolvedMusic Solid() =>
        ResolvedMusic.Default with { Palette = Palettes.Solid };

    public static List<SparkleFrame> Run(float[] buf, ResolvedMusic m, RgbDevice? dev = null, bool gamma = true,
        List<(double T, AudioEventKind Kind, double Seen)>? events = null, double lead = double.NaN, List<double>? sendNow = null)
    {
        // lead = アプリと同じように、いま届いている音だけで、デバイスの遅れ（秒）の分だけ先の時刻を描く（出来事は遅れて届く）。NaN なら、音を Lookahead 秒先まで渡しておく
        bool live = !double.IsNaN(lead);
        double ahead = live ? 0 : Lookahead, shift = live ? lead : 0;
        dev ??= Strip();
        var e = new AudioEngine(Fs) { Settings = MusicTuning.EngineSettings(new RgbConfig { Mode = RgbModes.Music }) };
        var r = new DeviceRenderer(dev);
        var input = new RenderInput
        {
            Cfg = new RgbConfig { Mode = RgbModes.Music, Brightness = 100, Gamma = gamma, StaticColor = Violet },
            Music = m,
            Device = new RgbDeviceSettings { Name = dev.Name },
        };
        var output = new Rgb[dev.LedCount];
        var frames = new List<SparkleFrame>();
        long cursor = 0;
        int pos = 0;
        double last = double.NaN, total = buf.Length / (double)Fs;
        for (int k = 0; ; k++)
        {
            double sec = k / 60.0;
            if (sec + ahead > total) break;
            while (pos < buf.Length && pos / (double)Fs < sec + ahead)
            {
                int n = Math.Min(480, buf.Length - pos);
                e.Push(new ReadOnlySpan<float>(buf, pos, n), T0 + pos / (double)Fs);
                pos += n;
            }
            double t = T0 + sec + shift;
            input.T = t - shift;
            input.TEval = t;
            input.TPrevEval = double.IsNaN(last) ? t : last;
            input.Dt = double.IsNaN(last) ? 0 : t - last;
            input.Beat = e.Beat;
            input.Features = e.Features;
            if (!e.Features.Sample(t, input.Frame)) input.Frame.Clear();
            input.Events.Clear();
            e.Events.Read(ref cursor, t, input.Events);
            if (events is not null) foreach (var ev in input.Events) events.Add((ev.T - T0, ev.Kind, sec));
            r.Render(input, output);
            if (r.SendNowRequested) sendNow?.Add(sec);
            last = t;
            var fi = input.Frame;
            var fx = r.CurrentEffect as SparkleEffect;
            frames.Add(new SparkleFrame(sec + shift, r.LastLight.ToArray(), (Rgb[])output.Clone()) { Vocal = fi.Vocal, Pad = fi.Pad, Bass = fi.BassLevel, Guitar = fi.GuitarKeys, Brass = fi.Brass,
                LumpT = (fx?.Spawned.Lump ?? double.NegativeInfinity) - T0, BandT = (fx?.Spawned.Band ?? double.NegativeInfinity) - T0, HatT = (fx?.Spawned.Hat ?? double.NegativeInfinity) - T0, SpotT = (fx?.Spawned.Spot ?? double.NegativeInfinity) - T0,
                LumpAmp = fx?.LumpAmp ?? 0, LumpLeds = fx?.LumpLeds ?? default, SpotLight = fx is null ? Array.Empty<float>() : Enumerable.Range(0, output.Length).Select(fx.SpotLight).ToArray(),
                AccentT = (fx?.SlowState.AccentT ?? double.NegativeInfinity) - T0 });
        }
        return frames;
    }

    /// <summary>送った値のいちばん強い成分（0〜1）</summary>
    public static double Code(Rgb c) => Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0;

    /// <summary>LED [a, b) の送った値の平均（0〜1）</summary>
    public static double Mean(SparkleFrame f, int a, int b)
    {
        double s = 0;
        for (int i = a; i < b; i++) s += Code(f.Out[i]);
        return s / Math.Max(1, b - a);
    }

    public static double Mean(SparkleFrame f) => Mean(f, 0, f.Out.Length);

    /// <summary>
    /// LED [a, b) の、目で見た明るさの平均（送った値は光の量に比例するので、sRGB の曲線で目の感じ方に直す。0〜1）。
    /// 点滅の数は光の量（Mean）で数え、光り方が見て分かるかはこちらで見る
    /// </summary>
    public static double Perceived(SparkleFrame f, int a, int b)
    {
        double s = 0;
        for (int i = a; i < b; i++) s += OkLab.LinearToSrgb(Code(f.Out[i]));
        return s / Math.Max(1, b - a);
    }

    public static double Perceived(SparkleFrame f) => Perceived(f, 0, f.Out.Length);

    public static IEnumerable<SparkleFrame> Between(List<SparkleFrame> fr, double a, double b) => fr.Where(x => x.T >= a && x.T < b);

    /// <summary>光の量の OKLab（ガンマ補正ありの光の量 → OKLab）</summary>
    public static Lab LabOf(LinColor c) => OkLab.FromLinear(c.R, c.G, c.B);

    public static double HueDiffDeg(double a, double b)
    {
        double d = Math.Abs(a - b) % (2 * Math.PI);
        if (d > Math.PI) d = 2 * Math.PI - d;
        return d * 180 / Math.PI;
    }

    /// <summary>順位の相関（Spearman）</summary>
    public static double Spearman(IReadOnlyList<double> x, IReadOnlyList<double> y)
    {
        static double[] Rank(IReadOnlyList<double> v)
        {
            var idx = Enumerable.Range(0, v.Count).OrderBy(i => v[i]).ToArray();
            var r = new double[v.Count];
            for (int k = 0; k < idx.Length; k++) r[idx[k]] = k;
            return r;
        }
        var rx = Rank(x);
        var ry = Rank(y);
        double mx = rx.Average(), my = ry.Average(), sxy = 0, sxx = 0, syy = 0;
        for (int i = 0; i < rx.Length; i++) { sxy += (rx[i] - mx) * (ry[i] - my); sxx += (rx[i] - mx) * (rx[i] - mx); syy += (ry[i] - my) * (ry[i] - my); }
        return sxx > 0 && syy > 0 ? sxy / Math.Sqrt(sxx * syy) : 0;
    }

    /// <summary>
    /// 強い点滅: ゾーンの平均（送った値 0〜1）が 0.1 秒以内に 0.2 以上上がった、その始まりの時刻（続けて上がっている間は 1 回）
    /// </summary>
    public static List<double> StrongFlashes(IReadOnlyList<SparkleFrame> fr, int a, int b)
    {
        var m = fr.Select(f => Mean(f, a, b)).ToArray();
        var list = new List<double>();
        bool inFlash = false;
        for (int i = 1; i < m.Length; i++)
        {
            double lo = m[i];
            for (int k = 1; k <= 6 && i - k >= 0; k++) lo = Math.Min(lo, m[i - k]);
            bool rising = m[i] - lo >= 0.2;
            if (rising && !inFlash) list.Add(fr[i].T);
            inFlash = rising;
        }
        return list;
    }

    /// <summary>どの 1 秒の区間でも数えた、いちばん多い数</summary>
    public static int MaxPerSecond(List<double> times)
    {
        int best = 0;
        for (int i = 0; i < times.Count; i++)
        {
            int n = 0;
            for (int k = i; k < times.Count && times[k] < times[i] + 1.0; k++) n++;
            best = Math.Max(best, n);
        }
        return best;
    }
}

public static class SparkleEffectTests
{
    private const int Fs = SparkleRun.Fs;
    private static readonly double VioletHue = OkLab.FromRgb(Rgb.Parse(SparkleRun.Violet)).Hue;

    /// <summary>調べる用: SPARKLE_DIAG=名前（kick・snare・hat・bass・vocal・strum・pad・brass）で、その合成音の光を 2 秒ぶん出す</summary>
    public static void TestSparkleDiag()
    {
        if (Environment.GetEnvironmentVariable("SPARKLE_DIAG") is not { Length: > 0 } name) return;
        var g = Source(name, 20);
        if (Environment.GetEnvironmentVariable("SPARKLE_DIAG_RAW") == "1") LedSteady.Enabled = false;
        var evs = new List<(double T, AudioEventKind Kind, double Seen)>();
        var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid(), events: evs);
        double t0 = double.Parse(Environment.GetEnvironmentVariable("SPARKLE_DIAG_T") ?? "5", System.Globalization.CultureInfo.InvariantCulture);
        int i0 = (int)(60 * t0);
        LedSteady.Enabled = true;
        foreach (var e in evs.Where(x => x.T >= t0 && x.T < t0 + 2)) T.Info($"event {e.Kind} at {e.T:F3} s (seen at frame {e.Seen:F3})");
        for (int i = i0; i < Math.Min(fr.Count, i0 + 120); i += 2)
        {
            var f = fr[i];
            T.Info($"{f.T:F3} lump{f.LumpT:F2} band{f.BandT:F2} v{f.Vocal:F2} p{f.Pad:F2} b{f.Bass:F2} g{f.Guitar:F2} br{f.Brass:F2} mean {SparkleRun.Mean(f):F3} " + string.Join(" ", f.Out.Select(o => SparkleRun.Code(o).ToString("F2"))));
        }
    }

    /// <summary>楽器 1 つだけの合成音（0.5 秒から sec 秒まで）</summary>
    private static SignalGen Source(string name, double sec, int seed = 3)
    {
        var g = new SignalGen(Fs, sec, seed: seed);
        switch (name)
        {
            case "kick": g.Loop(120, 0.5, sec, hats: false); break;
            case "snare": g.Loop(120, 0.5, sec, hats: false, snare: true); break;
            case "hat": for (double t = 0.5; t < sec - 0.2; t += 0.125) g.Hat(t, 0.08); break;
            case "bass": g.BassLine(0.5, sec, 2, InstrumentSources.BassNotes); break;
            case "vocal": for (double t = 0.5; t < sec - 2; t += 4) g.VocalTone(t, t + 2, InstrumentSources.VocalNotes, 0.6); break;
            case "strum": for (double t = 0.5; t < sec - 0.5; t += 1) g.Strum(t, new[] { 392.0, 493.9, 587.3, 784 }, 0.08, 0.03); g.Tone(261.6, 0.02, 0.2, sec); g.Pink(-48, 0.2, sec); break;
            case "pad": g.PadChord(0.5, sec - 0.2, InstrumentSources.PadChord1); break;
            case "brass": g.BrassTone(0.5, sec, InstrumentSources.BrassNotes, 0.45); break;
            default: throw new ArgumentException(name);
        }
        return g;
    }

    /// <summary>全部の楽器を重ねた合成音（DenseMix・歌・ギター・パッド・金管）</summary>
    private static float[] Everything(double sec = 20)
    {
        var g = new SignalGen(Fs, sec, seed: 9);
        g.DenseMix(118, 0.5, sec - 0.2);
        g.VocalTone(2, 8, InstrumentSources.VocalNotes, 0.6);
        for (double t = 6; t < 14; t += 0.5) g.Strum(t, new[] { 196.0, 246.9, 293.7, 392 }, 0.06);
        g.PadChord(10, 16, InstrumentSources.PadChord1);
        g.BrassTone(14, sec - 0.5, InstrumentSources.BrassNotes, 0.45);
        return g.Buf;
    }

    /// <summary>
    /// C1: パレット「選んだ色だけ」なら、どの楽器が鳴っても色合いは選んだ色のまま（光っている LED の OKLab の色相が ±3° 以内）。
    /// 変わるのは明るさ・場所・動きと、粒の白さ（鮮やかさ）だけ
    /// </summary>
    public static void TestSolidKeepsTheChosenHue()
    {
        var buf = Everything();
        foreach (var (label, m) in new (string, ResolvedMusic)[]
        {
            ("moderate", SparkleRun.Solid()),
            ("intense", SparkleRun.Solid() with { Intensity = Intensities.Intense, ReduceFlashing = false }),
        })
        {
            var fr = SparkleRun.Run(buf, m);
            double worst = 0, worstOut = 0;
            int lit = 0, litOut = 0;
            foreach (var f in fr.Where(x => x.T > 1))
            {
                for (int j = 0; j < f.Light.Length; j++)
                {
                    var lab = SparkleRun.LabOf(f.Light[j]);
                    if (lab.Chroma > 0.03f)
                    {
                        lit++;
                        worst = Math.Max(worst, SparkleRun.HueDiffDeg(lab.Hue, VioletHue));
                    }
                    // 送った値（0〜255 に丸めた後）でも、十分明るい LED は同じ色合い（白に近い粒は、丸めだけで 3° ほどずれる）
                    var o = f.Out[j];
                    if (Math.Max(o.R, Math.Max(o.G, o.B)) >= 96)
                    {
                        litOut++;
                        worstOut = Math.Max(worstOut, SparkleRun.HueDiffDeg(OkLab.FromLinear(o.R / 255.0, o.G / 255.0, o.B / 255.0).Hue, VioletHue));
                    }
                }
            }
            T.Check(lit > 1000 && worst <= 3, $"Solid {label}: every lit LED keeps the chosen hue (worst {worst:F2}° over {lit} lit LED frames, light before rounding)");
            T.Check(litOut > 100 && worstOut <= 4, $"Solid {label}: sent colours keep the hue too (worst {worstOut:F2}° over {litOut} LED frames ≥ 96)");
        }
    }

    /// <summary>キックの時刻ごとの、ゾーンの平均の上がり方（直前の平均・いちばん明るいコマ・その時刻・そのコマの LED のばらつき）</summary>
    private static List<(double Base, double Peak, double PeakT, double Cv, double RiseT)> Pulses(List<SparkleFrame> fr, IEnumerable<double> times, int a, int b)
    {
        var list = new List<(double, double, double, double, double)>();
        foreach (double tk in times)
        {
            var before = SparkleRun.Between(fr, tk - 0.08, tk - 0.01).ToList();
            var after = SparkleRun.Between(fr, tk - 0.01, tk + 0.15).ToList();
            if (before.Count == 0 || after.Count == 0) continue;
            double bs = before.Average(f => SparkleRun.Perceived(f, a, b));
            var pk = after.OrderByDescending(f => SparkleRun.Perceived(f, a, b)).First();
            double peak = SparkleRun.Perceived(pk, a, b);
            // ハイハットの粒（同時に N/12 個まで。消えかけの分も）を除いた、残りの LED のばらつき
            int cut = (b - a) / 12;
            var lv = Enumerable.Range(a, b - a).Select(i => SparkleRun.Code(pk.Out[i])).OrderBy(x => x).Skip(cut).SkipLast(cut).ToArray();
            double mean = lv.Average(), sd = Math.Sqrt(lv.Average(x => (x - mean) * (x - mean)));
            // 上がり始め: 直前の平均から、上がった分の半分を超えた最初のコマ
            double rise = after.First(f => SparkleRun.Perceived(f, a, b) >= bs + 0.5 * (peak - bs)).T;
            list.Add((bs, peak, pk.T, mean > 0 ? sd / mean : 0, rise - tk));
        }
        return list;
    }

    /// <summary>C2: キックだけのループ: キックのたびにゾーン全体が光り（30 ミリ秒以内に上がり始め、深さ 0.25 以上）、光ったコマは、ハイハットの粒のほかは LED ごとの差が小さい</summary>
    public static void TestKickPulsesTheWholeZone()
    {
        var g = Source("kick", 12);
        var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid());
        var p = Pulses(fr, g.KickTimes.Where(t => t > 3), 0, 24);
        double depth = p.Min(x => x.Peak - x.Base), rise = p.Max(x => x.RiseT), cv = p.Max(x => x.Cv);
        T.Info($"kicks {p.Count}: perceived depth min {depth:F2} mean {p.Average(x => x.Peak - x.Base):F2}, rise max {rise * 1000:F0} ms, LED spread at the peak (sd/mean) max {cv:F3}");
        foreach (var x in p.OrderBy(x => x.Peak - x.Base).Take(2).Concat(p.OrderByDescending(x => x.Cv).Take(2))) T.Info($"  shallowest or most uneven: peak at {x.PeakT:F3} s base {x.Base:F2} peak {x.Peak:F2} spread {x.Cv:F3}");
        T.Check(p.Count >= 15 && depth >= 0.25, $"every kick pulses the zone mean by ≥ 0.25 of full scale (min {depth:F2})");
        T.Check(rise <= 0.03, $"the pulse starts within 30 ms of the kick (worst {rise * 1000:F0} ms)");
        T.Check(cv < 0.1, $"the kick lights the whole zone evenly (sd/mean at the peak ≤ {cv:F3} < 0.1)");
    }

    /// <summary>
    /// C3: スネアだけ: スネアのたびに、続けて並んだ LED のかたまりが、まわりより明るく・反対側の色で光る。場所はスネアごとに変わる
    /// （かたまりの長さは SnareLength、キックのないスネアだけの曲なので、ゾーン全体の光は弱い）
    /// </summary>
    public static void TestSnareLightsALump()
    {
        var g = Source("snare", 20);
        foreach (var pal in new[] { Palettes.Solid, Palettes.Rainbow })
        {
            var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid() with { Palette = pal });
            var lens = new List<int>();
            var gaps = new List<double>();
            var hues = new List<double>();
            var places = new HashSet<int>();
            foreach (double ts in g.SnareTimes.Where(t => t > 3))
            {
                // かたまりが出たあとのコマ（粒はその前から光っていることがある）
                var pk = SparkleRun.Between(fr, ts - 0.01, ts + 0.12).Where(f => f.LumpT > ts - 0.05 && f.T >= f.LumpT).Take(3).LastOrDefault();
                if (pk is null) { lens.Add(0); continue; }
                // 下地の色（中央の値の LED）からの離れ方
                var labs = pk.Light.Select(SparkleRun.LabOf).ToArray();
                var ground = labs.OrderBy(x => x.L).ElementAt(labs.Length / 2);
                double D(Lab x) => Math.Sqrt((x.L - ground.L) * (x.L - ground.L) + (x.A - ground.A) * (x.A - ground.A) + (x.B - ground.B) * (x.B - ground.B));
                var far = labs.Select(D).ToArray();
                // いちばん長く続いた、下地と違う LED（粒は 1 個ずつなので、かたまりのほうが長い）
                double top = far.Max();
                int a = 0, b = -1;
                for (int i = 0; i < far.Length; i++)
                {
                    int e = i;
                    while (e < far.Length && far[e] > Math.Max(0.06, 0.2 * top)) e++;
                    if (e - i > b - a + 1) (a, b) = (i, e - 1);
                    i = Math.Max(i, e);
                }
                int at = a + (b - a) / 2;
                lens.Add(b - a + 1);
                gaps.Add(far[at]);
                places.Add(a);
                if (ground.Chroma > 0.03f && labs[at].Chroma > 0.03f) hues.Add(SparkleRun.HueDiffDeg(ground.Hue, labs[at].Hue));
            }
            T.Info($"{pal}: snares {lens.Count}, lump {lens.Min()}–{lens.Max()} LEDs, colour distance min {gaps.Min():F2}, {places.Count} places, hue difference median {(hues.Count == 0 ? 0 : hues.OrderBy(x => x).ElementAt(hues.Count / 2)):F0}°");
            T.Check(lens.Count >= 12 && lens.Count(l => l is >= 2 and <= 8) >= lens.Count * 0.9, $"{pal}: each snare lights a lump of neighbouring LEDs ({lens.Min()}–{lens.Max()} of 24)");
            // テンポをつかむ前のスネアは弱め（UnlockedSnare）なので、いちばん弱いものは 0.1 を少し切る
            T.Check(gaps.Min() >= 0.08 && gaps.Average() >= 0.12, $"{pal}: the lump stands out from the rest (OKLab distance min {gaps.Min():F2})");
            T.Check(places.Count >= 5, $"{pal}: the lump moves from snare to snare ({places.Count} places)");
            if (pal == Palettes.Rainbow) T.Check(hues.OrderBy(x => x).ElementAt(hues.Count / 2) >= 60, "the lump has a clearly different colour");
        }
    }

    /// <summary>C4: ハイハットだけ: 光るのは離れた小さな粒（どのコマでも、まわりより 0.15 以上明るい LED は 1 回 N/12 個・続けて 2 回分まで）で、ゾーン全体の平均はほとんど変わらない</summary>
    public static void TestHatsAreSmallSparkles()
    {
        foreach (int leds in new[] { 24, 8 })
        {
            var g = Source("hat", 12);
            var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid(), SparkleRun.Strip(leds));
            int most = 0, sparkles = 0;
            double worstMean = 0;
            foreach (var f in fr.Where(x => x.T > 3))
            {
                var c = f.Out.Select(SparkleRun.Code).OrderBy(x => x).ToArray();
                double median = c[c.Length / 2];
                int n = c.Count(x => x > median + 0.15);
                most = Math.Max(most, n);
                if (n > 0) sparkles++;
            }
            foreach (double th in g.HatTimes.Where(t => t > 3))
            {
                double before = SparkleRun.Between(fr, th - 0.05, th - 0.01).Select(f => SparkleRun.Mean(f)).DefaultIfEmpty(0).Average();
                double peak = SparkleRun.Between(fr, th - 0.01, th + 0.1).Select(f => SparkleRun.Mean(f)).DefaultIfEmpty(0).Max();
                worstMean = Math.Max(worstMean, peak - before);
            }
            // 1 回のハイハットで N/12 個まで。16 分音符では、前の粒が消えきらないうちに次の粒が光るので、2 回分まで
            int limit = Math.Max(1, leds / 12 * 2);
            T.Info($"{leds} LEDs: frames with a sparkle {sparkles}, most sparkling LEDs in one frame {most}, largest zone-mean rise per hat {worstMean:F3}");
            T.Check(sparkles > 50 && most <= limit, $"{leds} LEDs: hats light at most {limit} LED(s) at a time ({most}), never the whole zone");
            // LED が少ないほど 1 個の割合が大きい（8 個なら 1 個で 12.5%）
            double meanLimit = leds >= 24 ? 0.05 : 0.10;
            T.Check(worstMean <= meanLimit, $"{leds} LEDs: a hat moves the zone mean by ≤ {meanLimit * 100:F0}% ({worstMean:F3})");
        }
    }

    /// <summary>C6: 歌（2 秒鳴って 2 秒止まる）: ゾーン全体の明るさがなめらかについてくる（遅れ 0.3 秒以内・1 コマの変化は 3 段まで）</summary>
    public static void TestVocalMovesTheWholeBrightnessSmoothly()
    {
        var g = Source("vocal", 20);
        var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid());
        // 遅れは、声らしさ（InstrumentFeatures の Vocal）が上がりきるまでの半分に来た時刻から、ゾーンの平均が上がった分の半分に来るまで。
        // 声らしさそのものは、声が始まってから 0.25〜0.3 秒かかって上がる（手がかりの遅れ。ここでは別に数えて表示する）
        var lags = new List<double>();
        var total = new List<double>();
        double steady = 0;
        for (double t = 4.5; t < 16; t += 4)
        {
            var seg = SparkleRun.Between(fr, t - 0.2, t + 2).ToList();
            double lo = seg.Take(10).Average(f => SparkleRun.Mean(f));
            double hi = seg.Skip(seg.Count - 30).Average(f => SparkleRun.Mean(f));
            steady = Math.Max(steady, hi - lo);
            var light = seg.FirstOrDefault(f => f.T >= t && SparkleRun.Mean(f) >= lo + 0.5 * (hi - lo));
            var cue = seg.FirstOrDefault(f => f.T >= t && f.Vocal >= 0.5f * seg.Skip(seg.Count - 30).Average(x => x.Vocal));
            lags.Add(light is null || cue is null ? 9 : light.T - cue.T);
            total.Add(light is null ? 9 : light.T - t);
        }
        int maxStep = 0;
        double stepT = 0;
        for (int i = 1; i < fr.Count; i++)
            if (fr[i].T > 3)
                for (int j = 0; j < fr[i].Out.Length; j++)
                {
                    int st = Math.Abs((int)Math.Round(SparkleRun.Code(fr[i].Out[j]) * 255) - (int)Math.Round(SparkleRun.Code(fr[i - 1].Out[j]) * 255));
                    if (st > maxStep) { maxStep = st; stepT = fr[i].T; }
                }
        T.Info($"vocal on/off: rise {steady:F2}, half-way lag behind the vocal cue {string.Join(" / ", lags.Select(x => x.ToString("F2")))} s, behind the voice itself {string.Join(" / ", total.Select(x => x.ToString("F2")))} s, largest per-frame step {maxStep} codes at {stepT:F2} s");
        T.Check(steady >= 0.05, $"the voice raises the whole zone ({steady:F2})");
        T.Check(lags.Max() <= 0.3, $"the brightness follows the vocal cue within 0.3 s (worst {lags.Max():F2} s; {total.Max():F2} s after the voice starts, most of it the cue itself)");
        // 歌の層はゾーン全体なので、ゾーンの平均の 1 コマの変化で見る（LED ごとの値は、ちらつき止め（LedSteady）が保っていた値を放すときに少し大きく動く）
        double meanStep = 0;
        double meanStepT = 0;
        for (int i = 1; i < fr.Count; i++)
        {
            double st = Math.Abs(SparkleRun.Mean(fr[i]) - SparkleRun.Mean(fr[i - 1])) * 255;
            if (fr[i].T > 3 && st > meanStep) { meanStep = st; meanStepT = fr[i].T; }
        }
        T.Info($"largest per-frame step of the zone mean {meanStep:F1} codes at {meanStepT:F2} s (single LED {maxStep} codes)");
        T.Check(meanStep <= 6, $"the whole-zone brightness steps by at most 6 codes per frame ({meanStep:F1}; single LED {maxStep}: the anti-flicker filter LedSteady holds a turning LED until it moves by 2.5 codes + 6%, then lets go)");
        // 光り方そのもの（ちらつき止めの前）は、どの LED も 1 コマ 4 段まで（歌の立ち上がり τ 0.25 秒で、明るさ 0.35 あたりの 1 コマが約 3 段。丸めで 1 段増えることがある）
        bool saved = LedSteady.Enabled;
        int rawStep = 0, rawLed = -1;
        double rawT = 0;
        try
        {
            LedSteady.Enabled = false;
            var raw = SparkleRun.Run(g.Buf, SparkleRun.Solid());
            for (int i = 1; i < raw.Count; i++)
                if (raw[i].T > 3)
                    for (int j = 0; j < raw[i].Out.Length; j++)
                    {
                        int st = Math.Abs((int)Math.Round(SparkleRun.Code(raw[i].Out[j]) * 255) - (int)Math.Round(SparkleRun.Code(raw[i - 1].Out[j]) * 255));
                        if (st > rawStep) { rawStep = st; rawT = raw[i].T; rawLed = j; }
                    }
        }
        finally { LedSteady.Enabled = saved; }
        T.Check(rawStep <= 4, $"the effect itself (before LedSteady) never steps any LED by more than 4 codes per frame ({rawStep} at {rawT:F2} s, LED {rawLed})");
    }

    /// <summary>
    /// C7: ギターの音の出だし: テンポをつかんでいる曲では、続けて並んだ LED が端から端へ順に光る（帯）。向きはゾーンの向き（「逆向き」なら逆）。
    /// ケースの中の場所を決めたゾーンでは、ケースの中の位置の順に、全部の LED を 1 つの波が通る。
    /// テンポをつかんでいないとき（話し声・映画の効果音）は出さない
    /// </summary>
    public static void TestGuitarSweepsABand()
    {
        var c = new EffectContext { Music = SparkleRun.Solid(), Pal = ColorPalette.Get(Palettes.Rainbow, null), LedCount = 24, SegmentCount = 1,
            Segments = new[] { new LedSegment(0, 24, false, false) }, Dt = 1 / 60f, HasTempo = true, Locked = true, Beat = BeatState.None };
        var fx = new SparkleEffect();
        fx.Reset(c);
        var dst = new LinColor[24];
        // 帯の LED が光り始めた順番（1 = 番号の小さいほうから、−1 = 逆）
        int Direction(bool locked)
        {
            c.Locked = locked;
            for (int k = 0; k < 60; k++) Step(null);
            var before = (LinColor[])dst.Clone();
            var first = new int[24];
            Array.Fill(first, -1);
            for (int k = 0; k < 8; k++)
            {
                Step(k == 0 ? new AudioEvent(1, AudioEventKind.Tonal, c.T + c.Dt, 2f) : null);
                for (int j = 0; j < 24; j++)
                    if (first[j] < 0 && Math.Abs(dst[j].R - before[j].R) + Math.Abs(dst[j].G - before[j].G) + Math.Abs(dst[j].B - before[j].B) > 0.05f) first[j] = k;
            }
            var lit = Enumerable.Range(0, 24).Where(j => first[j] >= 0).ToArray();
            if (lit.Length == 0) return 0;
            T.Check(lit.Length is >= 3 and <= 6 && lit[^1] - lit[0] == lit.Length - 1, $"a guitar onset lights a band of neighbouring LEDs ({lit.Length})");
            return Math.Sign(first[lit[^1]] - first[lit[0]]);
        }
        void Step(AudioEvent? ev)
        {
            c.TPrev = c.T;
            c.T += c.Dt;
            c.Events.Clear();
            if (ev is { } e) c.Events.Add(e);
            fx.Update(c);
            fx.Render(c, c.Segments[0], dst);
        }
        int a = Direction(true), b = Direction(true), off = Direction(false);
        c.Segments[0] = new LedSegment(0, 24, false, true);
        int back = Direction(true);
        T.Check(a == 1 && b == 1 && back == -1, $"the band sweeps along the zone, backwards when it is reversed ({a}, {b}, {back})");
        T.Check(off == 0, "no band without a tempo");

        // ケースの中の配置: 位置 P の小さい LED から順に、全部が光る
        c.Segments[0] = new LedSegment(0, 24, false, false, false, CaseLayout.Span);
        c.P = Enumerable.Range(0, 24).Select(j => 1 - j / 23f).ToArray();
        for (int k = 0; k < 90; k++) Step(null);
        var dark = (LinColor[])dst.Clone();
        var at = new int[24];
        Array.Fill(at, -1);
        for (int k = 0; k < 40; k++)
        {
            Step(k == 0 ? new AudioEvent(1, AudioEventKind.Tonal, c.T + c.Dt, 2f) : null);
            for (int j = 0; j < 24; j++)
                if (at[j] < 0 && Math.Abs(dst[j].R - dark[j].R) + Math.Abs(dst[j].G - dark[j].G) + Math.Abs(dst[j].B - dark[j].B) > 0.05f) at[j] = k;
        }
        T.Check(at.All(x => x >= 0) && Enumerable.Range(1, 23).All(j => at[j] <= at[j - 1]) && at[0] - at[23] is >= 15 and <= 30,
            $"case layout: one wave runs through the whole case in the flow direction ({string.Join(" ", at)})");
        // 0.5 秒ごとに続けて来ても、前の波の残りの光は 1 コマで消えない（なめらかに消えていく）
        float drop = 0;
        for (int k = 0; k < 150; k++)
        {
            var was = (LinColor[])dst.Clone();
            Step(k % 31 == 0 ? new AudioEvent(1, AudioEventKind.Tonal, c.T + c.Dt, 2f) : null);
            for (int j = 0; j < 24; j++) drop = Math.Max(drop, Math.Max(was[j].R - dst[j].R, Math.Max(was[j].G - dst[j].G, was[j].B - dst[j].B)));
        }
        T.Check(drop <= 0.04f, $"case layout: the light of the last wave fades out when the next one is on its way (largest drop per frame {drop:F3})");
    }

    /// <summary>C8: パッドだけ: ゾーン全体がゆっくり呼吸する（周期は BreathSec の ±20%・振れ幅 0.15 まで）。どの LED も 4 コマ以内に向きが戻らない</summary>
    public static void TestPadBreathesSlowly()
    {
        var g = Source("pad", 30);
        var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid());
        var seg = fr.Where(f => f.T > 6).ToList();
        var m = seg.Select(f => SparkleRun.Mean(f)).ToArray();
        // 1 秒でならした値を引いて残る、ゆっくりした波の周期（自己相関の最初の山）
        double mean = m.Average();
        var d = m.Select(x => x - mean).ToArray();
        double best = double.NegativeInfinity;
        int bestLag = 0;
        for (int lag = 90; lag <= 480; lag++)
        {
            double s = 0;
            for (int i = 0; i + lag < d.Length; i++) s += d[i] * d[i + lag];
            s /= d.Length - lag;
            if (s > best) { best = s; bestLag = lag; }
        }
        double period = bestLag / 60.0, amp = m.Max() - m.Min();
        int reversals = 0, revLed = -1;
        double revT = 0;
        for (int j = 0; j < 24; j++)
        {
            int dir = 0, flip = -100;
            for (int i = 1; i < seg.Count; i++)
            {
                int v = (int)Math.Round(SparkleRun.Code(seg[i].Out[j]) * 255), u = (int)Math.Round(SparkleRun.Code(seg[i - 1].Out[j]) * 255);
                int s = Math.Abs(v - u) >= 2 ? Math.Sign(v - u) : 0;
                if (s == 0) continue;
                if (dir != 0 && s != dir) { if (i - flip <= 4) { reversals++; revT = seg[i].T; revLed = j; } flip = i; }
                dir = s;
            }
        }
        T.Info($"pad: breathing period {period:F2} s (BreathSec {SparkleEffect.BreathSec} s without a tempo), swing {amp:F3}, quick reversals {reversals} (last at {revT:F2} s, LED {revLed})");
        T.Check(Math.Abs(period - SparkleEffect.BreathSec) <= 0.2 * SparkleEffect.BreathSec, $"the pad breathes with a {SparkleEffect.BreathSec} s period ±20% ({period:F2} s)");
        T.Check(amp > 0.01 && amp <= 0.15, $"the breathing is gentle (swing {amp:F3} ≤ 0.15)");
        T.Check(reversals == 0, $"no LED reverses direction within 4 frames ({reversals})");
    }

    /// <summary>
    /// C10: 小さいゾーン（1 個・4 個）と 24 個のテープで、音の多い曲（140 BPM）・「激しい点滅を抑える」: 強い点滅（ゾーンの平均が 0.1 秒以内に 0.2 以上上がる）は、
    /// どの 1 秒にも 3 回まで
    /// </summary>
    public static void TestFlashLimitOnEveryZoneSize()
    {
        var g = new SignalGen(Fs, 30, seed: 140);
        g.DenseMix(140, 0.5, 29.5);
        g.VocalTone(8, 20, InstrumentSources.VocalNotes, 0.6);
        for (double t = 12; t < 24; t += 0.43) g.Strum(t, new[] { 196.0, 246.9, 293.7, 392 }, 0.06);
        foreach (int leds in new[] { 1, 4, 24 })
        foreach (bool mono in new[] { true, false })
        {
            var m = SparkleRun.Solid() with { Palette = mono ? Palettes.Solid : Palettes.Rainbow };
            var fr = SparkleRun.Run(g.Buf, m, SparkleRun.Strip(leds)).Where(f => f.T > 3).ToList();
            var fl = SparkleRun.StrongFlashes(fr, 0, leds);
            int most = SparkleRun.MaxPerSecond(fl);
            T.Info($"{leds,2} LEDs {(mono ? "Solid" : "Rainbow")}: strong flashes {fl.Count} in {fr.Count / 60.0:F0} s, most in any 1 s {most}");
            T.Check(most <= 3, $"{leds} LEDs {(mono ? "Solid" : "Rainbow")}: ≤ 3 strong flashes in every 1 s window ({most})");
        }
    }

    /// <summary>
    /// C11: 更新の遅いデバイス（メモリ）: 一瞬の光（キック・ハイハットの光）はなく、ゾーンの平均が 0.1 秒で 10% より大きく上がるのは
    /// 拍のふくらみ（SparkleEffect.SwellAmp）のときだけ。ふくらみは SwellGapSec 以上あけ、上がり幅は 40% まで（20% では、メモリで拍がほとんど見えなかった）
    /// </summary>
    /// <remarks>
    /// 6.15.8 までは「0.1 秒で 10% より大きく上がらない」だけを確かめていた（遅いデバイスは明るさをゆっくり変えるだけ）。
    /// 本物の曲では、遅いデバイスの「きらめき」が 84〜95% の時間止まって見え（直接書き込むグラボで 43%、単色で 86%）、
    /// グラボがずっと同じ色に見えると言われたので、拍で明るさをふくらませるようにした（1 秒に 2.9 回まで。光感受性の目安の 3 回より少ない）。
    /// それ以外の上がり（キック・ハイハットの一瞬の光・場所の動き）は、これまでどおり 10% までにする
    /// </remarks>
    public static void TestSlowDeviceStaysCalm()
    {
        var buf = Everything();
        foreach (var pal in new[] { Palettes.Solid, Palettes.Rainbow })
        {
            var fr = SparkleRun.Run(buf, SparkleRun.Solid() with { Palette = pal }, SparkleRun.Dram()).Where(f => f.T > 3).ToList();
            double worst = 0, worstOther = 0, worstT = 0, worstOtherT = 0;
            // 色が変わるパレットでは、目で見た明るさ（OKLab の L）で見る（最大の成分は、色が移る途中だけで大きく変わる）
            var m = fr.Select(f => pal == Palettes.Solid ? SparkleRun.Mean(f) : f.Light.Average(o => SparkleRun.LabOf(o).L)).ToArray();
            for (int i = 6; i < m.Length; i++)
            {
                double r = m[i] - m.Skip(i - 6).Take(6).Min();
                // 拍のふくらみ（このコマから 0.1 秒前までに始まった）による上がりか
                bool swell = fr[i].T - fr[i].AccentT is >= -0.02 and <= 0.12;
                if (r > worst) { worst = r; worstT = fr[i].T; }
                if (!swell && r > worstOther) { worstOther = r; worstOtherT = fr[i].T; }
            }
            var accents = fr.Select(f => f.AccentT).Where(double.IsFinite).Distinct().OrderBy(x => x).ToList();
            double minGap = accents.Zip(accents.Skip(1), (a, b) => b - a).DefaultIfEmpty(double.PositiveInfinity).Min();
            T.Info($"DRAM {pal}: largest zone-mean rise within 0.1 s {worst:F3} (at {worstT:F2} s), apart from beat swells {worstOther:F3} (at {worstOtherT:F2} s); {accents.Count} swells, closest {minGap:F2} s apart");
            if (Environment.GetEnvironmentVariable("SPARKLE_DIAG") == "slow") foreach (var f in fr.Where(x => Math.Abs(x.T - worstOtherT) < 0.3)) T.Info($"{f.T:F3} v{f.Vocal:F2} p{f.Pad:F2} br{f.Brass:F2} g{f.Guitar:F2} acc{f.AccentT:F2} " + string.Join(" ", f.Out.Take(2).Select(o => $"{o.R},{o.G},{o.B}")));
            T.Check(worstOther <= 0.10, $"slow device {pal}: apart from beat swells, no rise above 10% within 100 ms ({worstOther:F3})");
            // 下地を暗くした（SlowMinBrightness 0.75 → 0.5）ので、ふくらみは前（40% まで）より大きい。回数は SwellGapSec で 1 秒に 3 回まで（TestMemoryStaysSafeOnFastHits）
            T.Check(worst <= 0.65, $"slow device {pal}: a beat swell rises at most 65% ({worst:F3})");
            T.Check(accents.Count >= 10 && minGap >= SparkleEffect.SwellGapSec - 1e-6, $"slow device {pal}: beat swells happen ({accents.Count}) and at least {SparkleEffect.SwellGapSec} s apart ({minGap:F2})");
        }
    }

    /// <summary>
    /// C11b: 直接書き込むグラボ（明るさを変えてもちかちかしない）は、下地を低くして拍のふくらみを大きくする（メモリと同じ大きさでは、
    /// ほとんど止まって見えた）。ふくらみはメモリより大きく、「激しい点滅を抑える」がオンなら FlashLimiter.MinGapSec 以上あけ、
    /// 強い点滅（0.1 秒で平均 +0.2）は 1 秒に 3 回まで。メモリは C11
    /// </summary>
    public static void TestDirectGpuSwellIsVisible()
    {
        var buf = Everything();
        var pny = new RgbDevice(7, "PNY GeForce RTX 5070Ti ARGB Epic-X OC", 41, RgbDevice.TypeGpu, new[] { 4, 20, 17 }, "I2C: Nvidia NvAPI I2C on GPU 0, address 0x60") { DirectGpu = true };
        var music = SparkleRun.Solid() with { Palette = Palettes.Rainbow, ReduceFlashing = true };
        double MedianSwell(List<SparkleFrame> fr)
        {
            // ふくらみの始まりから 0.15 秒の、いちばん明るい平均 − 始まる直前の平均（送った値）
            var rises = new List<double>();
            foreach (double a in fr.Select(f => f.AccentT).Where(double.IsFinite).Distinct())
            {
                var before = fr.LastOrDefault(f => f.T < a);
                var during = fr.Where(f => f.T >= a && f.T <= a + 0.15).ToList();
                if (before is null || during.Count == 0) continue;
                rises.Add(during.Max(f => SparkleRun.Mean(f)) - SparkleRun.Mean(before));
            }
            rises.Sort();
            return rises.Count == 0 ? 0 : rises[rises.Count / 2];
        }
        var direct = SparkleRun.Run(buf, music, pny).Where(f => f.T > 3).ToList();
        var dram = SparkleRun.Run(buf, music, SparkleRun.Dram()).Where(f => f.T > 3).ToList();
        double sDirect = MedianSwell(direct), sDram = MedianSwell(dram);
        var accents = direct.Select(f => f.AccentT).Where(double.IsFinite).Distinct().OrderBy(x => x).ToList();
        double minGap = accents.Zip(accents.Skip(1), (a, b) => b - a).DefaultIfEmpty(double.PositiveInfinity).Min();
        int most = FlashGuardTests.MostPerSecond(direct.Select(f => f.T).ToList(), direct.Select(f => SparkleRun.Mean(f)).ToList());
        T.Info($"direct GPU: {accents.Count} swells, closest {minGap:F2} s apart, median swell {sDirect:F3} (DRAM {sDram:F3}), most strong flashes in 1 s {most}");
        T.Check(accents.Count >= 10 && minGap >= FlashLimiter.MinGapSec - 1e-6, $"direct GPU: beat swells happen ({accents.Count}) and at least {FlashLimiter.MinGapSec} s apart with reduce flashing ({minGap:F2})");
        T.Check(sDirect >= 0.15 && sDirect >= 1.2 * sDram, $"direct GPU: the swell is clearly visible ({sDirect:F3}) and larger than on DRAM ({sDram:F3})");
        T.Check(most <= 3, $"direct GPU: ≤ 3 strong flashes in every 1 s window ({most})");

        // 速い拍（テンポをつかめない 0.2〜0.4 秒おきのキック・スネア）: 「激しい点滅を抑える」がオンなら、拍の時刻でもふくらみを描き始めたコマでも
        // DirectLimitedGapSec 以上あけ、強い点滅は 1 秒に 3 回まで（FlashGuard に頼らない）。オフなら DirectSwellGapSec まで詰める
        var fast = new SignalGen(Fs, 20, seed: 13);
        fast.PadChord(0.5, 19.8, InstrumentSources.PadChord1);
        fast.RandomHits(0.5, 19.5, meanGap: 0.3, minGap: 0.2);
        (int N, double Beat, double Frame, int Most) Gaps(bool reduce)
        {
            var fr = SparkleRun.Run(fast.Buf, music with { ReduceFlashing = reduce }, pny).Where(f => f.T > 3).ToList();
            var beats = fr.Select(f => f.AccentT).Where(double.IsFinite).Distinct().OrderBy(x => x).ToList();
            var starts = new List<double>();
            for (int i = 1; i < fr.Count; i++) if (fr[i].AccentT != fr[i - 1].AccentT && double.IsFinite(fr[i].AccentT)) starts.Add(fr[i].T);
            static double Closest(List<double> v) => v.Zip(v.Skip(1), (a, b) => b - a).DefaultIfEmpty(double.PositiveInfinity).Min();
            int m = FlashGuardTests.MostPerSecond(fr.Select(f => f.T).ToList(), fr.Select(f => SparkleRun.Mean(f)).ToList());
            return (beats.Count, Closest(beats), Closest(starts), m);
        }
        var on = Gaps(true);
        var off = Gaps(false);
        T.Info($"direct GPU, fast hits: reduce flashing on {on.N} swells, closest {on.Beat:F3} s (beats) / {on.Frame:F3} s (frames), most strong flashes in 1 s {on.Most}; off {off.N} swells, closest {off.Beat:F3} / {off.Frame:F3} s");
        T.Check(on.N >= 20 && on.Beat >= SparkleEffect.DirectLimitedGapSec - 1e-6 && on.Frame >= SparkleEffect.DirectLimitedGapSec - 1e-6 && on.Most <= 3,
            $"direct GPU, fast hits, reduce flashing on: swells ≥ {SparkleEffect.DirectLimitedGapSec:F3} s apart in beat time ({on.Beat:F3}) and frame time ({on.Frame:F3}), ≤ 3 strong flashes in 1 s ({on.Most})");
        T.Check(off.Beat >= SparkleEffect.DirectSwellGapSec - 1e-6 && off.Beat < SparkleEffect.DirectLimitedGapSec && off.N > on.N,
            $"direct GPU, fast hits, reduce flashing off: swells may come closer ({off.Beat:F3} s, ≥ {SparkleEffect.DirectSwellGapSec} s) and more often ({off.N} vs {on.N})");
    }

    /// <summary>
    /// C13: 更新の遅いデバイス（直接書き込むグラボ・メモリ・OpenRGB を通すグラボ）でも、「きらめき」が拍に合わせて動いて見える。
    /// 本物の送り方（RgbDeviceChannel: 送る回数の上限・早めに送る・小さな変化は送らない）で送った色で確かめる（合成した 120 BPM の曲、20 秒）:
    ///   ・2 秒の間、送った色がまったく変わらない時間は 10% まで（6.15.8 は本物の曲で 42〜95%。グラボが同じ色のまま、と言われた）
    ///   ・明るさを変えてよいデバイス: 明るくなった送信の 70% 以上が拍（± 80 ms）。明るくなる間は 0.4 秒以上あく（1 秒に 2.5 回まで）
    ///   ・明るさを変えないグラボ: 明るさ（いちばん強い成分）は変えず、拍で白へ寄せた色を送り、0.5 秒以内に元の色へ戻す送信がある
    /// </summary>
    public static void TestSlowDevicesShowTheBeat()
    {
        var (l, _, beats) = SlowDeviceBenchTests.Synth(120, 20, 120);
        const double T0 = 1000, Tick = 1.0 / 60, From = 6;
        var lanes = new List<(string Name, RgbDeviceChannel Ch, List<(double T, Rgb[] F)> Sends)>();
        foreach (var dn in new[] { "direct", "dram", "gpu" })
            foreach (var pal in new[] { Palettes.Solid, Palettes.Rainbow })
            {
                var dev = SlowDeviceBenchTests.DeviceOf(dn);
                var ch = new RgbDeviceChannel(dev, T0) { SharedColor = new SharedColor() };
                ch.Configure(new RgbConfig { Mode = RgbModes.Music, MusicStyle = MusicStyles.Sparkle, Brightness = 100, StaticColor = SparkleRun.Violet },
                    ResolvedMusic.Default with { Palette = pal }, new RgbDeviceSettings { Name = dev.Name }, false);
                lanes.Add(($"{dn}/{pal}", ch, new()));
            }
        var e = new AudioEngine(Fs) { Settings = MusicTuning.EngineSettings(new RgbConfig { Mode = RgbModes.Music }) };
        int pos = 0;
        double total = l.Length / (double)Fs;
        for (int k = 0; k / 60.0 + 0.15 < total; k++)
        {
            double sec = k * Tick;
            while (pos < l.Length && pos / (double)Fs < sec + 0.1)
            {
                int n = Math.Min(480, l.Length - pos);
                e.Push(new ReadOnlySpan<float>(l, pos, n), T0 + pos / (double)Fs);
                pos += n;
            }
            foreach (var (_, ch, sends) in lanes)
            {
                ch.Prepare(T0 + sec, Tick, e.Features, e.Events, e.Beat, null, false, false);
                if (!ch.Render()) continue;
                var reason = ch.ShouldSend(T0 + sec, Tick, true);
                if (reason == SendReason.None) continue;
                ch.MarkSent(T0 + sec, Tick, reason, 1);
                sends.Add((sec + ch.EffectiveLatencyMs / 1000.0, (Rgb[])ch.Frame.Clone()));
            }
        }
        static double Max(Rgb c) => Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0;
        static double Min(Rgb c) => Math.Min(c.R, Math.Min(c.G, c.B)) / 255.0;
        static double Median(Rgb[] f) => f.Select(Max).OrderBy(x => x).ElementAt(f.Length / 2);
        foreach (var (name, ch, sends) in lanes)
        {
            var s = sends.Where(x => x.T >= From).ToList();
            // 2 秒の窓で、送った色が 1 度も変わらなかった割合
            int still = 0, wins = 0;
            for (double w = From; w + 2 <= total - 0.2; w += 0.5)
            {
                wins++;
                var inWin = sends.Where(x => x.T >= w && x.T < w + 2).ToList();
                var prev = sends.LastOrDefault(x => x.T < w).F;
                bool change = inWin.Any(x => prev is null || !x.F[0].Equals(prev[0])) && inWin.Count > 0;
                if (!change) still++;
            }
            double stillShare = still / (double)Math.Max(1, wins);
            if (!ch.Device.IsLowWrite)
            {
                // 明るくなった送信（全体の光 = 真ん中の値の LED のいちばん強い成分が 0.03 以上上がった。かたまり・粒・帯の LED は拍の間にも光るので数えない）
                var rises = new List<double>();
                for (int i = 1; i < s.Count; i++)
                    if (Median(s[i].F) - Median(s[i - 1].F) >= 0.03) rises.Add(s[i].T);
                double onBeat = rises.Count == 0 ? 0 : rises.Count(t => beats.Any(b => Math.Abs(b - t) < 0.08)) / (double)rises.Count;
                double gap = rises.Zip(rises.Skip(1), (a, b) => b - a).DefaultIfEmpty(1).Min();
                T.Info($"{name,-16} sends {s.Count / (total - From):F1}/s  still {stillShare * 100:F0}%  brighter sends {rises.Count} ({onBeat * 100:F0}% on the beat, closest {gap:F2} s apart)");
                T.Check(stillShare <= 0.10, $"{name}: Sparkle does not look frozen ({stillShare * 100:F0}% of 2 s windows without a change)");
                T.Check(rises.Count >= 10 && onBeat >= 0.7, $"{name}: brighter sends come on the beat ({onBeat * 100:F0}% of {rises.Count})");
                T.Check(gap >= 0.4, $"{name}: brighter sends at least 0.4 s apart ({gap:F2} s)");
            }
            else
            {
                // 白へ寄せた送信（いちばん弱い成分が上がった）と、0.5 秒以内に戻す送信
                int whiter = 0, back = 0;
                double bright = s.Count == 0 ? 0 : s.Max(x => Math.Abs(Max(x.F[0]) - Max(s[0].F[0])));
                for (int i = 1; i < s.Count; i++)
                {
                    if (Min(s[i].F[0]) - Min(s[i - 1].F[0]) < 0.03) continue;
                    whiter++;
                    double floor = Min(s[i - 1].F[0]) + 0.01;
                    if (s.Skip(i + 1).TakeWhile(x => x.T <= s[i].T + 0.5).Any(x => Min(x.F[0]) <= floor)) back++;
                }
                T.Info($"{name,-16} sends {s.Count / (total - From):F1}/s  still {stillShare * 100:F0}%  whiter sends {whiter}, returned within 0.5 s {back}, brightness change {bright:F3}");
                T.Check(stillShare <= 0.10, $"{name}: Sparkle does not look frozen ({stillShare * 100:F0}% of 2 s windows without a change)");
                T.Check(whiter >= 10 && back >= whiter - 1, $"{name}: beat accents turn the colour whiter and come back within 0.5 s ({back} of {whiter})");
            }
        }
    }

    /// <summary>時刻ごとの、目で見た明るさの上がり幅（ゾーンの平均。0.15 秒以内のいちばん明るいコマ − 直前 70 ミリ秒の平均。下がったときは 0）</summary>
    private static List<double> Rises(List<SparkleFrame> fr, IEnumerable<double> times, int leds = 24)
    {
        var list = new List<double>();
        foreach (double tk in times)
        {
            var before = SparkleRun.Between(fr, tk - 0.08, tk - 0.01).ToList();
            var after = SparkleRun.Between(fr, tk - 0.01, tk + 0.15).ToList();
            if (before.Count == 0 || after.Count == 0) continue;
            list.Add(Math.Max(0, after.Max(f => SparkleRun.Perceived(f, 0, leds)) - before.Average(f => SparkleRun.Perceived(f, 0, leds))));
        }
        return list;
    }

    private static double MeanRise(List<SparkleFrame> fr, IEnumerable<double> times, int leds = 24) => Rises(fr, times, leds).DefaultIfEmpty(0).Average();

    /// <summary>設定画面で強さを選んだときと同じ値の「きらめき」（単色・点滅を抑える）</summary>
    private static ResolvedMusic AtIntensity(string intensity)
    {
        var cfg = new RgbConfig { Mode = RgbModes.Music, MusicStyle = MusicStyles.Sparkle };
        MusicTuning.ApplyIntensity(cfg.Music, intensity);
        return MusicTuning.Resolve(cfg) with { Palette = Palettes.Solid, ReduceFlashing = true };
    }

    /// <summary>
    /// C14: キック・スネアがはっきり光る（6.15.11。「きらめき」はメリハリが足りないと言われた。6.15.10 はキックの上がり幅が 0.2 ほどで、
    /// ハイハットの粒のほうがキックより明るかった）:
    ///   ・キックだけ: キックの光（ゾーンの平均・目で見た明るさ）は、ハイハットだけのときの粒（いちばん明るい LED）より 0.1 以上明るい
    ///   ・音の多い曲（DenseMix・歌・ギター・パッド・金管）でも、キックでゾーンの平均が 0.3 以上上がり、スネアでも 0.2 以上上がる
    /// </summary>
    public static void TestKicksAndSnaresStandOut()
    {
        var k = Source("kick", 12);
        var fk = SparkleRun.Run(k.Buf, SparkleRun.Solid());
        double kickPeak = k.KickTimes.Where(t => t > 3).Average(t => SparkleRun.Between(fk, t - 0.01, t + 0.15).Max(f => SparkleRun.Perceived(f)));
        var h = Source("hat", 12);
        var fh = SparkleRun.Run(h.Buf, SparkleRun.Solid()).Where(f => f.T > 3).ToList();
        double hatPeak = fh.Max(f => SparkleRun.Perceived(f)) - fh.Min(f => SparkleRun.Perceived(f));
        T.Info($"kick-only zone-mean peak {kickPeak:F3}, zone-mean swing of hats {hatPeak:F3} (perceived)");
        T.Check(kickPeak >= 4 * hatPeak, $"a kick lights the whole zone, a hat only a few LEDs (zone mean {kickPeak:F3} ≥ 4 × {hatPeak:F3})");

        var g = new SignalGen(Fs, 20, seed: 9);
        g.DenseMix(118, 0.5, 19.8);
        g.VocalTone(2, 8, InstrumentSources.VocalNotes, 0.6);
        for (double t = 6; t < 14; t += 0.5) g.Strum(t, new[] { 196.0, 246.9, 293.7, 392 }, 0.06);
        g.PadChord(10, 16, InstrumentSources.PadChord1);
        var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid());
        var snares = g.SnareTimes.Where(t => t > 3).ToHashSet();
        double kick = MeanRise(fr, g.KickTimes.Where(t => t > 3 && !snares.Contains(t)));
        double snare = MeanRise(fr, snares);
        T.Info($"dense mix: perceived zone-mean rise at kicks {kick:F3}, at kick + snare {snare:F3}");
        T.Check(kick >= 0.3, $"dense mix: a kick raises the zone mean by ≥ 0.3 ({kick:F3})");
        T.Check(snare >= 0.2, $"dense mix: a snare raises the zone mean by ≥ 0.2 ({snare:F3})");
    }

    /// <summary>
    /// C15: 強さの設定で、キックの光の大きさが変わる（「控えめ」&lt;「ふつう」&lt;「強め」≤「最大」。6.15.10 は「強め」と「最大」が同じで、
    /// 下地だけが変わっていた）。どの強さでも、「激しい点滅を抑える」がオンなら強い点滅は 1 秒に 3 回まで
    /// </summary>
    public static void TestIntensityScalesTheHits()
    {
        var g = new SignalGen(Fs, 16, seed: 21);
        g.DenseMix(124, 0.5, 15.8);
        var kicks = g.KickTimes.Where(t => t > 3 && !g.SnareTimes.Contains(t)).ToList();
        var rises = new List<double>();
        foreach (var i in Intensities.All)
        {
            var fr = SparkleRun.Run(g.Buf, AtIntensity(i));
            rises.Add(MeanRise(fr, kicks));
            int most = SparkleRun.MaxPerSecond(SparkleRun.StrongFlashes(fr.Where(f => f.T > 3).ToList(), 0, 24));
            T.Check(most <= 3, $"{i}: ≤ 3 strong flashes in every 1 s window with reduce flashing ({most})");
        }
        T.Info("kick rise by intensity " + string.Join(" / ", Intensities.All.Zip(rises, (i, r) => $"{i} {r:F3}")));
        T.Check(rises[0] + 0.03 < rises[1] && rises[1] + 0.03 < rises[2] && rises[3] >= rises[2] - 0.005,
            $"the kick grows with the intensity setting (Subtle {rises[0]:F3} < Moderate {rises[1]:F3} < High {rises[2]:F3} ≤ Intense {rises[3]:F3})");
    }

    /// <summary>
    /// C16: 「激しい点滅を抑える」がオンでテンポをつかんでいるとき、拍の間の音（ブリッジミュートの刻み）が点滅の制限を先に使って、
    /// 拍のキック・スネアが弱くなることがない（6.15.10 は、先に来た音から順に制限を使ったので、ロックの刻みの曲で拍の間だけが光り続けることがあった）。
    /// 拍の頭（キック・スネア）の上がり幅は 0.25 以上で、拍の間の刻みの上がり幅の 2 倍以上。
    /// 拍の間でも、拍の頭よりずっと大きな音（ゲームの銃声など）は今までどおり光る
    /// </summary>
    public static void TestBeatKeepsTheFlashBudget()
    {
        var s = GuitarMixes.Rock();
        // A メロ（ブリッジミュートの 8 分の刻み）の、テンポをつかんだあとの所
        double p = 60 / s.Bpm, t0 = 0.5, from = 6, to = t0 + 10 * 4 * p;
        var on = new List<double>();
        var off = new List<double>();
        for (double t = t0; t < to - 1e-9; t += p)
        {
            if (t < from) continue;
            on.Add(t);
            double o = t + p / 2;
            if (!s.Kicks.Any(x => Math.Abs(x - o) < 0.02)) off.Add(o);
        }
        var fr = SparkleRun.Run(s.With, SparkleRun.Solid());
        double beat = MeanRise(fr, on), between = MeanRise(fr, off);
        T.Info($"rock verse, reduce flashing: rise on the beat {beat:F3}, between beats (palm-muted chugs) {between:F3}");
        T.Check(beat >= 0.25 && beat >= 2 * between, $"the beat keeps its flash (on the beat {beat:F3} ≥ 0.25 and ≥ 2× between beats {between:F3})");

        // 拍の間の大きな音: 120 BPM のドラムの上に、拍の間（裏拍の少し前）に 9 dB 大きな破裂音
        var g = new SignalGen(Fs, 20, seed: 31);
        g.Loop(120, 0.5, 19.5, snare: true, kickAmp: 0.4);
        var shots = new List<double>();
        for (double t = 6.85; t < 19; t += 1.5) { g.Snare(t, 1.0); g.Kick(t, 1.0); shots.Add(t); }
        var fg = SparkleRun.Run(g.Buf, SparkleRun.Solid());
        var ps = Rises(fg, shots);
        int lit = ps.Count(x => x >= 0.2);
        T.Info($"loud off-beat hits over a beat: {lit} of {ps.Count} raise the zone mean by ≥ 0.2 (mean {ps.Average():F3})");
        T.Check(ps.Count >= 7 && lit >= ps.Count - 1, $"a much louder hit between beats still flashes ({lit} of {ps.Count})");
    }

    /// <summary>
    /// C17: ベースの音の出だし（太鼓の「カツッ」という高い音がない）をキックと取り違えても、大きくは光らせない
    /// （キックを大きくしたので、ベースだけの曲でゾーン全体が点滅しないように）。本物のキックの光は、その 1.6 倍以上
    /// </summary>
    public static void TestBassNotesDoNotFlashLikeKicks()
    {
        var b = Source("bass", 12);
        var evs = new List<(double T, AudioEventKind Kind, double Seen)>();
        var fb = SparkleRun.Run(b.Buf, SparkleRun.Solid(), events: evs);
        var bassKicks = evs.Where(e => e.Kind == AudioEventKind.Kick && e.T > 3).Select(e => e.T).ToList();
        double bass = MeanRise(fb, bassKicks);
        var k = Source("kick", 12);
        double kick = MeanRise(SparkleRun.Run(k.Buf, SparkleRun.Solid()), k.KickTimes.Where(t => t > 3));
        T.Info($"bass line: {bassKicks.Count} kick events, rise {bass:F3}; real kicks rise {kick:F3}");
        T.Check(bassKicks.Count == 0 || kick >= 1.6 * bass, $"bass notes taken for kicks light much less than real kicks ({bass:F3} vs {kick:F3}, ≥ 1.6×)");
    }

    /// <summary>
    /// C18: テンポをつかんでいるとき、拍の間のキック・スネアで、ゾーン全体が明るくなる量は拍の光の半分より弱い（「激しい点滅を抑える」がオフでも同じ）。
    /// 拍の頭にキックのない曲では、拍の間のキックも弱めない（ドラムンベース。BeatHueMusicTests で確かめる）
    /// </summary>
    public static void TestOffBeatHitsAreDimmed()
    {
        const double p = 60 / 120.0;
        var g = new SignalGen(Fs, 24, seed: 41);
        g.Loop(120, 0.5, 23.5);
        var on = new List<double>();
        var offKick = new List<double>();
        var offSnare = new List<double>();
        for (int bar = 0; 0.5 + (bar + 1) * 4 * p < 23.5; bar++)
        {
            double b = 0.5 + bar * 4 * p;
            g.Kick(b + 1.5 * p, 0.7);
            g.Snare(b + 3.5 * p, 0.35);
            if (b < 10) continue;
            on.Add(b);
            on.Add(b + 2 * p);
            offKick.Add(b + 1.5 * p);
            offSnare.Add(b + 3.5 * p);
        }
        // スネアのかたまり: 2・4 拍目のスネアより、拍の間の小さいスネアのほうが弱いが、見える強さで光る（速いデバイスと、直接書き込むグラボ）
        var h = new SignalGen(Fs, 24, seed: 43);
        var onSnare = new List<double>();
        var ghost = new List<double>();
        for (int n = 0; 0.5 + n * p < 23; n++)
        {
            double t = 0.5 + n * p;
            if (n % 2 == 0) h.Kick(t); else h.Snare(t, 0.5);
            h.Hat(t + p / 2, 0.08);
            if (n % 4 == 1) h.Snare(t + p / 2, 0.35);
            if (t < 10) continue;
            if (n % 2 == 1) onSnare.Add(t);
            if (n % 4 == 1) ghost.Add(t + p / 2);
        }
        var gpu = new RgbDevice(7, "Direct GPU", 41, RgbDevice.TypeGpu, new[] { 4, 20, 17 }, "") { DirectGpu = true };
        foreach (var dev in new[] { SparkleRun.Strip(), gpu })
        {
            var gf = SparkleRun.Run(h.Buf, SparkleRun.Solid(), dev);
            // その時刻のスネアで出たかたまりの強さ（出なければ 0）
            double Lump(double t) => SparkleRun.Between(gf, t, t + 0.12).Where(f => Math.Abs(f.LumpT - t) < 0.04).Select(f => (double)f.LumpAmp).DefaultIfEmpty(0).Max();
            double back = onSnare.Average(Lump), between = ghost.Average(Lump);
            T.Info($"{dev.Name}: lump on beats 2 and 4 {back:F3}, between beats {between:F3} (seen {ghost.Count(x => Lump(x) > 0)}/{ghost.Count})");
            T.Check(back > 0.3 && between <= 0.75 * back && between >= 0.35 * back, $"{dev.Name}: a snare between beats gives a visible lump, weaker than one on the beat ({between:F3} vs {back:F3})");
        }
        foreach (bool reduce in new[] { true, false })
        {
            var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid() with { ReduceFlashing = reduce });
            double beat = MeanRise(fr, on), kick = MeanRise(fr, offKick), snare = MeanRise(fr, offSnare);
            T.Info($"reduce flashing {reduce}: rise on the beat {beat:F3}, kick between beats {kick:F3}, snare between beats {snare:F3}");
            T.Check(beat >= 0.25 && kick <= 0.5 * beat && snare <= 0.5 * beat,
                $"reduce flashing {(reduce ? "on" : "off")}: hits between beats light at most half as much as the beat (kick {kick:F3}, snare {snare:F3}, beat {beat:F3})");
        }
    }

    /// <summary>
    /// t の直後に、赤・緑・青のどれかがいちばん大きく上がった LED（ゾーンの 1/24、2 個以上）の、上がった量（目の感じ方）の平均。
    /// 拍の光で全体が明るい間の粒は、明るさではなく白さで見えるので、色ごとに見る
    /// </summary>
    private static double LocalRise(List<SparkleFrame> fr, double t, double late = 0)
    {
        t -= fr[0].T;
        int a = (int)Math.Round((t - 0.03) * 60), b = (int)Math.Round(t * 60), end = Math.Min(fr.Count - 1, (int)Math.Round((t + 0.09 + late) * 60)), n = fr[0].Out.Length;
        double Seen(int k, int j, int ch) => OkLab.LinearToSrgb((ch == 0 ? fr[k].Out[j].R : ch == 1 ? fr[k].Out[j].G : fr[k].Out[j].B) / 255.0);
        return Enumerable.Range(0, n).Select(j => Enumerable.Range(0, 3).Max(ch => Enumerable.Range(b, end - b + 1).Max(k => Seen(k, j, ch)) - Math.Min(Seen(a, j, ch), Seen(a + 1, j, ch))))
            .OrderByDescending(x => x).Take(Math.Max(2, n / 24)).Average();
    }

    /// <summary>128 BPM の曲で、kind（kick・snare・hat・bass・kick and bass）が連続するリズム。off = 拍の間の音の時刻。ハイハットは、測る音と同じ時刻には鳴らさない（粒を、測る光と取り違えない）。clearSnare = 2・4 拍目のスネアに、キック・ベースを重ねない（重なるとスネアとして検出されないことがある）</summary>
    private static (SignalGen G, List<double> Off, List<double> OnSnare) RunOf(string kind, bool clearSnare = false)
    {
        const double p = 60 / 128.0;
        var g = new SignalGen(Fs, 22, seed: 53);
        var off = new List<double>();
        var onSnare = new List<double>();
        for (int s = 0; 0.5 + s * p / 4 < 21.4; s++)
        {
            double t = 0.5 + s * p / 4;
            int q = s % 16;
            bool alone = clearSnare && (q is 4 or 12);
            if (q is 0 or 8 || !alone && (kind is "kick" or "kick and bass") && q % 2 == 0) g.Kick(t, 0.8);
            if (q is 4 or 12) g.Snare(t, 0.4); else if (kind == "snare" && q % 4 == 2) g.Snare(t, 0.3);
            if (kind == "hat" || q % 4 == 0) g.Hat(t, kind == "hat" ? 0.2 : 0.12);
            if ((kind is "bass" or "kick and bass") && !alone && q % 2 == 0) g.BassLine(t, t + 0.45 * p, 2 / p, new[] { new[] { 55, 65.4, 49, 73.4 }[s / 16 % 4] });
            if (t <= 8) continue;
            if (kind == "hat" ? q % 4 != 0 : q % 4 == 2) off.Add(t);
            if (q is 4 or 12) onSnare.Add(t);
        }
        return (g, off, onSnare);
    }

    /// <summary>4 個の小さいゾーンがあるマザーボード（全部で 24 個なので、連打のかたまりも出る）</summary>
    private static RgbDevice SmallZoneBoard() => new(0, "Board", 24, 0, new[] { 4, 20 }, "HID: x");

    private static RgbDevice DirectCard() => new(7, "Direct GPU", 41, RgbDevice.TypeGpu, new[] { 4, 20, 17 }, "") { DirectGpu = true };

    /// <summary>
    /// C18c: 連続したリズム（8 分のキック・スネア・ベース、16 分のハイハット）は、拍の間の音も 1 音ごとに見えるように光る（テープと、直接書き込むグラボ）。
    /// グラボは、アプリと同じように音が届いてから 36 ミリ秒先の時刻を描いても（出来事が 0.05 秒以上遅れて届く）同じ
    /// </summary>
    public static void TestRunsOfHitsLight()
    {
        foreach (var (name, min) in new[] { ("kick", 0.85), ("snare", 0.8), ("hat", 0.8), ("bass", 0.7) })
        {
            var (g, off, _) = RunOf(name);
            foreach (var (label, dev, lead) in new[] { ("strip", SparkleRun.Strip(60), double.NaN), ("strip live", SparkleRun.Strip(60), 0.008), ("direct GPU", DirectCard(), double.NaN), ("direct GPU live", DirectCard(), 0.036) })
            {
                var fr = SparkleRun.Run(g.Buf, AtIntensity(Intensities.High), dev, lead: lead);
                double late = double.IsNaN(lead) ? 0 : 0.05;
                double seen = off.Count(t => LocalRise(fr, t, late) >= 0.2) / (double)off.Count;
                T.Info($"{label}, run of {name} notes: {seen:P0} of {off.Count} hits between beats light visibly");
                T.Check(seen >= min, $"{label}: a run of {name} notes lights on the hits between beats too ({seen:P0}, at least {min:P0})");
                if (name is not ("kick" or "bass")) continue;
                var spots = fr.Select(f => f.SpotT).Where(double.IsFinite).Distinct().ToList();
                double placed = off.Count(t => spots.Any(x => Math.Abs(x - t) < 0.04)) / (double)off.Count;
                T.Check(placed >= min - 0.1, $"{label}: and it is the patch for the {name} that lights, not something else ({placed:P0})");
                T.Check(!spots.Zip(spots.Skip(1)).Any(x => Math.Abs(x.Second - x.First) < 0.06), $"{label}: one {name} makes one patch, not two");
            }
        }
    }

    /// <summary>
    /// C18e: 連打のかたまりは、点滅の数（ゾーン・デバイスの 4 分の 1 の平均が 0.2 以上上がる回数）を使わない。使うと、FlashGuard が次の拍の光を弱める。
    /// FlashGuard を切って、光り方そのものが 1 秒に 3 回までに収まることと、入れても拍の光が 4 分の 1 ごとに弱くならないことを確かめる
    /// </summary>
    public static void TestRunsLeaveTheFlashBudgetToTheBeat()
    {
        // 21〜30 個は、かたまりの区切りとデバイスの 4 分の 1 の境目がそろわない
        var devs = new[] { 8, 12, 14, 22, 23, 24, 27, 30, 60, 120 }.Select(n => ($"{n} LEDs", SparkleRun.Strip(n), new[] { (0, n) })).Append(("direct GPU", DirectCard(), new[] { (0, 4), (4, 24), (24, 41) }))
            .Append(("4 fans of 8", new RgbDevice(0, "Fans", 32, 4, new[] { 8, 8, 8, 8 }, "HID: x"), new[] { (0, 8), (8, 16), (16, 24), (24, 32) }))
            .Append(("3 fans of 10", new RgbDevice(0, "Fans", 30, 4, new[] { 10, 10, 10 }, "HID: x"), new[] { (0, 10), (10, 20), (20, 30) }))
            .Append(("zones of 4 and 20", SmallZoneBoard(), new[] { (0, 4), (4, 24) }));
        foreach (var (label, dev, zones) in devs)
        {
            int n = dev.LedCount;
            var areas = zones.Append((0, n)).Concat(Enumerable.Range(0, 4).Select(q => (q * n / 4, (q + 1) * n / 4))).Distinct().ToList();
            foreach (string kind in new[] { "kick", "snare", "bass", "kick and bass" })
            {
                var (g, off, _) = RunOf(kind);
                List<SparkleFrame> free;
                DeviceRenderer.NoFlashGuard = true;
                try { free = SparkleRun.Run(g.Buf, AtIntensity(Intensities.High), dev); }
                finally { DeviceRenderer.NoFlashGuard = false; }
                var late = free.Where(f => f.T > 8).ToList();
                double Rise(List<SparkleFrame> fr, double t, (int A, int B) z)
                {
                    double before = SparkleRun.Between(fr, t - 0.05, t - 0.01).Select(f => SparkleRun.Mean(f, z.A, z.B)).DefaultIfEmpty(0).Min();
                    return SparkleRun.Between(fr, t - 0.01, t + 0.08).Select(f => SparkleRun.Mean(f, z.A, z.B)).DefaultIfEmpty(0).Max() - before;
                }
                double At(double q) => areas.Max(z => off.Select(t => Rise(free, t, z)).OrderBy(x => x).ElementAt((int)(q * (off.Count - 1))));
                // 同じ時刻のハイハットの粒が、たまたま同じ区域に重なることがあるので、真ん中の値で見る（かたまりだけの量は、下で全部確かめる）
                double worst = At(0.5);
                // 4 個のゾーンは、ハイハットの粒 1 つでも平均が大きく動くので、制限なしの回数は見ない（実際には FlashGuard が 3 回までにする。かたまりの量と、拍が弱まらないことは見る）
                int most = areas.Take(zones.Length).Where(z => z.Item2 - z.Item1 >= SparkleEffect.SpotCellMin).Max(z => SparkleRun.MaxPerSecond(SparkleRun.StrongFlashes(late, z.Item1, z.Item2)));
                var kept = SparkleRun.Run(g.Buf, AtIntensity(Intensities.High), dev);
                var beats = Enumerable.Range(0, 60).Select(k => 0.5 + k * 60 / 128.0).Where(t => t > 8 && t < 21).ToList();
                double loss = areas.Skip(zones.Length).Max(z => beats.Average(t => Rise(free, t, z)) - beats.Average(t => Rise(kept, t, z)));
                T.Info($"{label}, run of {kind} notes: half of the hits between beats raise any area by at most {worst:F3}, 90% by {At(0.9):F3}; most strong flashes per second {most}; the flash guard takes {loss:F3} from the beat");
                // かたまりだけの光が、FlashGuard が見る 0.1 秒（6 コマ）の間に上がる量
                double patch = areas.Max(z =>
                {
                    var m = late.Select(f => f.SpotLight.Skip(z.Item1).Take(z.Item2 - z.Item1).DefaultIfEmpty(0).Average()).ToList();
                    return Enumerable.Range(6, m.Count - 6).Max(k => m[k] - m.GetRange(k - 6, 6).Min());
                });
                T.Check(patch <= SparkleEffect.SpotRise + 1e-4, $"{label}: the patches of a run of {kind} notes never raise a zone or a quarter by more than {SparkleEffect.SpotRise} ({patch:F3})");
                T.Check(worst < FlashGuard.StrongRise - 0.006, $"{label}: a run of {kind} notes does not count as strong flashes in any zone or quarter ({worst:F3})");
                T.Check(most <= 3, $"{label}: a run of {kind} notes keeps to 3 strong flashes per second without the guard ({most})");
                T.Check(loss <= 0.03, $"{label}: the beat stays as bright during a run of {kind} notes ({loss:F3} lost to the guard)");
            }
        }
    }

    /// <summary>
    /// C18e2: 拍の間のキックのすぐあと（0.03〜0.09 秒）にスネアが入っても、2 つのかたまりを別の場所に出して 1 区域の上がりを 2 つ分にしない
    /// （直す前は、弱いキックの 45 ミリ秒あとの強いスネアで 0.156 になった）
    /// </summary>
    public static void TestKickAndSnareTogetherShareOnePatch()
    {
        const double p = 60 / 128.0;
        const int n = 60;
        foreach (double gap in new[] { 0.03, 0.045, 0.06, 0.09 })
        {
            var g = new SignalGen(Fs, 22, seed: 53);
            var pairs = new List<double>();
            for (int s = 0; 0.5 + s * p / 2 < 21.4; s++)
            {
                double t = 0.5 + s * p / 2;
                int q = s % 8;
                if (q is 0 or 4) g.Kick(t, 0.8);
                if (q is 2 or 6) g.Snare(t, 0.4);
                if (q % 2 == 0) g.Hat(t, 0.12);
                if (q != 5) continue;
                g.Kick(t, 0.3);
                g.Snare(t + gap, 0.8);
                if (t > 8) pairs.Add(t);
            }
            var fr = SparkleRun.Run(g.Buf, AtIntensity(Intensities.High), SparkleRun.Strip(n));
            double rise = pairs.Max(t => Enumerable.Range(0, 4).Max(q =>
            {
                var m = SparkleRun.Between(fr, t - 0.03, t + 0.25).Select(f => f.SpotLight.Skip(q * n / 4).Take(n / 4).Average()).ToList();
                return Enumerable.Range(1, m.Count - 1).Max(k => m[k] - m.GetRange(Math.Max(0, k - 6), Math.Min(k, 6)).Min());
            }));
            T.Check(rise > 0.05 && rise <= SparkleEffect.SpotRise + 1e-4, $"a kick and a snare {gap * 1000:F0} ms later between beats raise a quarter by one patch at most ({rise:F3})");
        }
    }

    /// <summary>C18f: 拍の間のキック・ベースのかたまりが残っていても、次の拍のスネアのかたまりは欠けない（小さいゾーンでも）</summary>
    public static void TestRunsDoNotCutTheSnareLump()
    {
        foreach (var dev in new[] { SmallZoneBoard(), SparkleRun.Strip(24), DirectCard() })
            foreach (string kind in new[] { "kick", "bass" })
            {
                var (g, _, snares) = RunOf(kind, clearSnare: true);
                var fr = SparkleRun.Run(g.Buf, AtIntensity(Intensities.High), dev);
                var at = snares.Select(t => SparkleRun.Between(fr, t, t + 0.1).FirstOrDefault(f => Math.Abs(f.LumpT - t) < 0.04)).Where(f => f is not null).ToList();
                int holes = at.Count(f => f!.LumpLeds.Placed < f.LumpLeds.Wanted);
                T.Check(at.Count >= snares.Count * 0.8 && holes == 0, $"{dev.Name} ({dev.LedCount} LEDs): the snare lump is complete during a run of {kind} notes ({holes} of {at.Count} with missing LEDs)");
            }
    }

    /// <summary>
    /// C18g: 遅い曲（80 BPM）で、2 小節に 1 回だけ入るキック（拍の真ん中・拍の 0.125 秒前。いつもある音ではないので、予測の拍のふくらみは出ない）も、
    /// 直接書き込むグラボで光る
    /// </summary>
    public static void TestRareKicksLightOnTheGpu()
    {
        const double p = 60 / 80.0;
        foreach (var (name, phase) in new[] { ("halfway between beats", 0.5), ("just before a beat", 5 / 6.0) })
        {
            var g = new SignalGen(Fs, 40, seed: 59);
            var rare = new List<double>();
            for (int n = 0; 0.5 + n * p < 39; n++)
            {
                double t = 0.5 + n * p;
                if (n % 2 == 0) g.Kick(t, 0.8); else g.Snare(t, 0.4);
                g.Hat(t, 0.1);
                if (n % 8 != 2) continue;
                g.Kick(t + phase * p, 0.8);
                if (t > 10) rare.Add(t + phase * p);
            }
            foreach (bool reduce in new[] { true, false })
            {
                var fr = SparkleRun.Run(g.Buf, AtIntensity(Intensities.High) with { ReduceFlashing = reduce }, DirectCard());
                // 次の拍のふくらみが入らない間だけを見る
                int seen = rare.Count(t => LocalRise(fr, t, phase > 0.6 ? 0 : 0.03) >= 0.15 && fr.Any(f => Math.Abs(f.SpotT - t) < 0.04));
                T.Check(rare.Count >= 4 && seen >= rare.Count - 1, $"direct GPU, 80 BPM, reduce flashing {(reduce ? "on" : "off")}: a kick {name} every second bar lights ({seen} of {rare.Count})");
            }
        }
    }

    /// <summary>
    /// C18h: 拍の間のキック・スネアは、次の拍までを数えても 1 秒に 3 回までに収まるときだけ、全体も強く光る（SparkleEffect.TakeSync）。
    /// どのテンポでも、FlashGuard を切っても 1 秒に 3 回までで、FlashGuard を入れても、拍の光も拍の間の光も弱められない
    /// </summary>
    public static void TestOffBeatHitsUseOnlyTheSpareFlashes()
    {
        foreach (string kind in new[] { "kick", "snare" })
        foreach (double bpm in new[] { 84.0, 97, 104, 110, 118, 126 })
        foreach (int every in new[] { 4, 2, 1 })
        {
            double p = 60 / bpm;
            var g = new SignalGen(Fs, 24, seed: 61);
            List<double> off = new(), on = new();
            for (int n = 0; 0.5 + n * p < 23; n++)
            {
                double t = 0.5 + n * p;
                if (n % 2 == 0) g.Kick(t, 0.9); else g.Snare(t, 0.5);
                g.Hat(t, 0.1);
                if (t > 11 && t < 22) on.Add(t);
                if (t < 9 || n % every != every - 1) continue;
                if (kind == "kick") g.Kick(t + p / 2, 0.8); else g.Snare(t + p / 2, 0.5);
                if (t > 11 && t < 22) off.Add(t + p / 2);
            }
            List<SparkleFrame> free;
            DeviceRenderer.NoFlashGuard = true;
            try { free = SparkleRun.Run(g.Buf, AtIntensity(Intensities.High), SparkleRun.Strip(60)); }
            finally { DeviceRenderer.NoFlashGuard = false; }
            var kept = SparkleRun.Run(g.Buf, AtIntensity(Intensities.High), SparkleRun.Strip(60));
            int most = SparkleRun.MaxPerSecond(SparkleRun.StrongFlashes(free.Where(f => f.T > 11).ToList(), 0, 60));
            double lossOn = MeanRise(free, on) - MeanRise(kept, on), lossOff = MeanRise(free, off) - MeanRise(kept, off), seen = off.Count(t => LocalRise(kept, t) >= 0.15) / (double)off.Count;
            string label = $"{bpm} BPM, a {kind} between every {every} beats";
            T.Info($"{label}: rise on the beat {MeanRise(kept, on):F3}, between {MeanRise(kept, off):F3}, strong flashes per second {most}");
            T.Check(most <= 3, $"{label}: at most 3 strong flashes per second without the guard ({most})");
            T.Check(lossOn <= 0.03 && lossOff <= 0.03, $"{label}: the guard dims neither the beat ({lossOn:F3}) nor the hits between ({lossOff:F3})");
            T.Check(seen >= 0.8, $"{label}: the hits between beats light visibly ({seen:P0})");
            // 1 小節に 1 回なら、120 BPM までは空きがあるので、全体も光る
            if (every == 4 && bpm < 119 && kind == "kick") T.Check(MeanRise(kept, off) >= FlashGuard.StrongRise, $"{label}: there is room, so the whole strip lights ({MeanRise(kept, off):F3})");
        }
    }

    /// <summary>
    /// C18i: LED の本当の数が分からない端子（上限の 100 個のまま）では、付いている LED が前の 8 個だけでも、スネア・ハイハット・拍の間のキックが光る。
    /// 数を決めた端子（LooseZones が false）は、これまでどおり端子全体で 1 つのまとまり
    /// </summary>
    public static void TestUnsetHeadersLightWhereTheLedsAre()
    {
        RgbDevice Board(bool loose) => new(0, "Board", 310, 0, new[] { 1, 100, 100, 9, 100 }, "HID: x")
        {
            ZoneNames = new[] { "RGB LED 1 Header", "Addressable Header 1", "Addressable Header 2", "PCB", "Addressable Header 3" },
            LooseZones = new[] { false, loose, loose, false, loose },
        };
        foreach (string kind in new[] { "kick", "snare", "hat" })
        {
            var (g, off, _) = RunOf(kind);
            double Seen(bool loose, int start) => SeenAt(SparkleRun.Run(g.Buf, AtIntensity(Intensities.High), Board(loose)), off, start);
            foreach (int start in new[] { 1, 210 })
            {
                double set = Seen(false, start), unset = Seen(true, start);
                T.Info($"{kind}, first 8 LEDs from {start}: {unset:P0} of the hits seen, as one long zone {set:P0}");
                T.Check(unset >= 0.6 && unset > set + 0.1, $"a run of {kind} notes shows on the first 8 LEDs of an unset header (from LED {start}: {unset:P0}, one long zone {set:P0})");
            }
        }
        // 分け方: どのまとまりも 6 個以上・すきまなし。数を決めたゾーン・固定のゾーンは 1 つのまま
        var layout = SegmentsOf(Board(true), new RgbDeviceSettings());
        T.Check(layout.Sum(s => s.Count) == 310 && layout.Zip(layout.Skip(1)).All(x => x.First.Start + x.First.Count == x.Second.Start), "the parts cover every LED once");
        T.Check(layout.Count(s => s.Tile) == 30 && layout.Where(s => s.Tile).All(s => !s.Small && !s.Mirror) && layout.Count(s => !s.Tile) == 2, $"each unset header is split into 10 parts ({layout.Length} in all)");
        T.Check(SegmentsOf(Board(false), new RgbDeviceSettings()).All(s => !s.Tile), "headers with a set count stay whole");
        // ファンごとに分けた端子も、元の端子の数が分からなければ分ける
        var fans = SegmentsOf(Board(true), new RgbDeviceSettings { Zones = new() { new RgbZoneSettings { Name = "Addressable Header 1", Fans = 4 } } });
        T.Check(fans.Where(s => s.Start is >= 1 and < 101).All(s => s.Tile) && fans.Sum(s => s.Count) == 310, "a header split into fans is still treated as unset");
    }

    /// <summary>
    /// C18k: 半分のテンポでつかむ速い曲（140・146・150 BPM）で、拍のすぐあとの 8 分にキックが入っても、次の本物の拍（つかんだ拍の真ん中）の光は弱まらない
    /// （直す前は、8 分のキックが点滅の数を使い、次の拍が 0.1 倍になった）
    /// </summary>
    public static void TestFastSongsKeepEveryBeatWithOffBeatKicks()
    {
        foreach (double bpm in new[] { 140.0, 146, 150 })
        {
            double p = 60 / bpm;
            var g = new SignalGen(Fs, 30, seed: 67);
            List<double> plain = new(), after = new();
            for (int n = 0; 0.5 + n * p < 29; n++)
            {
                double t = 0.5 + n * p;
                if (n % 2 == 0) g.Kick(t, 0.9); else g.Snare(t, 0.5);
                g.Hat(t, 0.1);
                bool extra = t > 12 && n % 8 == 0;
                if (extra) g.Kick(t + p / 2, 0.8);
                if (t < 14 || n % 2 == 0) continue;
                (n % 8 == 1 ? after : plain).Add(t);
            }
            var fr = SparkleRun.Run(g.Buf, AtIntensity(Intensities.High), SparkleRun.Strip(60));
            double a = MeanRise(fr, after), b = MeanRise(fr, plain);
            T.Check(a >= 0.6 * b && b > 0.12, $"{bpm} BPM: the beat after an off-beat kick stays bright ({a:F3}, other beats {b:F3})");
        }
    }

    /// <summary>C18l: 「激しい点滅を抑える」をオフにしても、拍の間のキックの全体の光は、オンのときより弱くならない</summary>
    public static void TestOffBeatKicksAreNotWeakerWithoutTheLimit()
    {
        const double p = 0.6;
        var g = new SignalGen(Fs, 24, seed: 61);
        var off = new List<double>();
        for (int n = 0; 0.5 + n * p < 23; n++)
        {
            double t = 0.5 + n * p;
            // どの拍にもキックを入れる（拍の間のキックが拍より大きいと、弱める対象にならない）
            g.Kick(t, 0.9);
            if (n % 2 == 1) g.Snare(t, 0.4);
            g.Hat(t, 0.1);
            if (t < 9 || n % 4 != 3) continue;
            g.Kick(t + p / 2, 0.7);
            if (t > 11) off.Add(t + p / 2);
        }
        double Rise(bool reduce) => MeanRise(SparkleRun.Run(g.Buf, AtIntensity(Intensities.High) with { ReduceFlashing = reduce }, SparkleRun.Strip(60)), off);
        double on = Rise(true), none = Rise(false);
        T.Check(on >= FlashGuard.StrongRise && none >= on - 0.03, $"kicks between beats light the strip as much with the limit off ({none:F3}) as with it on ({on:F3})");
    }

    private static double SeenAt(List<SparkleFrame> fr, List<double> at, int start)
    {
        var part = fr.Select(f => f with { Out = f.Out.Skip(start).Take(8).ToArray() }).ToList();
        return at.Count(t => LocalRise(part, t) >= 0.2) / (double)at.Count;
    }

    private static LedSegment[] SegmentsOf(RgbDevice dev, RgbDeviceSettings settings)
    {
        settings.Name = dev.Name;
        var r = new DeviceRenderer(dev);
        var input = new RenderInput { Cfg = new RgbConfig { Mode = RgbModes.Music }, Music = SparkleRun.Solid(), Device = settings, T = 1, TEval = 1 };
        r.Render(input, new Rgb[dev.LedCount]);
        return r.Segments.ToArray();
    }

    /// <summary>C18j: 1 秒に 10 回しか送らないグラボでは、拍の間のキック・スネアのかたまりを置いたコマは、定期便を待たずに送る</summary>
    public static void TestDirectGpuSendsHitsAtOnce()
    {
        foreach (string kind in new[] { "kick", "snare" })
        {
            var (g, off, _) = RunOf(kind);
            var sends = new List<double>();
            SparkleRun.Run(g.Buf, AtIntensity(Intensities.High), DirectCard(), sendNow: sends);
            double asked = off.Count(t => sends.Any(x => x >= t - 0.02 && x < t + 0.05)) / (double)off.Count;
            T.Check(asked >= 0.8, $"direct GPU: a {kind} between beats asks for an early send ({asked:P0})");
        }
    }

    /// <summary>C18d: 拍の間に低い音の出だしがない曲（伸ばしたベース・和音・小さなノイズ）では、拍の間に連打のかたまりを出さない（低い音の揺れをベースの音と取り違えない）</summary>
    public static void TestHeldBassMakesNoSpots()
    {
        foreach (double bpm in new[] { 92.0, 128 })
        {
            double p = 60 / bpm;
            var g = new SignalGen(Fs, 24, seed: (int)bpm);
            g.DenseMix(bpm, 0.5, 23.5);
            var spots = SparkleRun.Run(g.Buf, SparkleRun.Solid()).Where(f => f.T > 8).Select(f => f.SpotT).Where(t => t > 8).Distinct().ToList();
            int stray = spots.Count(t => { double x = (t - 0.5) / p; return Math.Abs(x - Math.Round(x)) * p > 0.08; });
            T.Info($"{bpm} BPM, held bass: {spots.Count} spots, {stray} away from the beat in 15 s");
            T.Check(stray <= 2, $"{bpm} BPM: a held bass note makes no lights between beats ({stray} in 15 s)");
        }
    }

    /// <summary>
    /// C18b: 140 BPM 以上の曲は半分のテンポでつかむ。つかんだ拍の真ん中に来る本物の拍（2・4 拍目のスネア、4 つ打ちの 2・4 拍目のキック）を弱めない
    /// </summary>
    public static void TestFastSongsKeepEveryBeat()
    {
        const double p = 60 / 150.0;
        foreach (bool fourOnTheFloor in new[] { false, true })
        {
            var g = new SignalGen(Fs, 24, seed: 47);
            var a = new List<double>();
            var b = new List<double>();
            int n = 0;
            for (double t = 0.5; t < 23.5; t += p, n++)
            {
                if (fourOnTheFloor || n % 2 == 0) g.Kick(t); else g.Snare(t, 0.4);
                g.Hat(t + p / 2, 0.08);
                if (t > 14) (n % 2 == 0 ? a : b).Add(t);
            }
            var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid());
            double ra = MeanRise(fr, a), rb = MeanRise(fr, b);
            T.Info($"150 BPM {(fourOnTheFloor ? "four on the floor" : "kick / snare")}: rise on beats 1 and 3 {ra:F3}, on beats 2 and 4 {rb:F3}");
            T.Check(Math.Min(ra, rb) >= (fourOnTheFloor ? 0.6 : 0.35) * Math.Max(ra, rb) && Math.Min(ra, rb) >= 0.12, $"every beat of a fast song lights ({ra:F3}, {rb:F3})");
            int most = SparkleRun.MaxPerSecond(SparkleRun.StrongFlashes(fr.Where(f => f.T > 3).ToList(), 0, 24));
            T.Check(most <= 3, $"and stays within 3 strong flashes per second ({most})");
        }
    }

    /// <summary>
    /// C18b2: 174 BPM（つかむのは 87 BPM）で、2・4 拍目が 25 ミリ秒早い・遅い曲でも、どの拍も光る。点滅の制限は、間隔を縮めてもどの 1 秒にも 3 回まで
    /// </summary>
    public static void TestFastSongsWithUnevenBeats()
    {
        const double p = 60 / 174.0;
        foreach (double shift in new[] { -0.025, 0.025 })
        {
            var g = new SignalGen(Fs, 24, seed: 53);
            var a = new List<double>();
            var b = new List<double>();
            int n = 0;
            for (double t = 0.5; t < 23.4; t += p, n++)
            {
                double at = n % 2 == 0 ? t : t + shift;
                g.Kick(at);
                g.Hat(t + p / 2, 0.08);
                if (t > 14) (n % 2 == 0 ? a : b).Add(at);
            }
            var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid());
            double ra = MeanRise(fr, a), rb = MeanRise(fr, b);
            T.Check(Math.Min(ra, rb) >= 0.5 * Math.Max(ra, rb), $"174 BPM, every second beat {shift * 1000:+0;-0} ms: both beats light ({ra:F3}, {rb:F3})");
            int most = SparkleRun.MaxPerSecond(SparkleRun.StrongFlashes(fr.Where(f => f.T > 3).ToList(), 0, 24));
            T.Check(most <= 3, $"and stays within 3 strong flashes per second ({most})");
        }
        // 制限だけを、でたらめな間隔で確かめる
        var rnd = new Random(5);
        var lim = new FlashLimiter();
        var taken = new List<double>();
        for (double t = 0; t < 600; t += 0.07 + 0.3 * rnd.NextDouble())
            if (lim.Decide(t, float.NaN, null, rnd.Next(2) == 0 ? FlashLimiter.EvenGapSec : FlashLimiter.MinGapSec) == 1f) taken.Add(t);
        double shortest = Enumerable.Range(3, taken.Count - 3).Min(i => taken[i] - taken[i - 3]);
        T.Check(shortest >= 0.998 && taken.Zip(taken.Skip(1), (x, y) => y - x).Any(d => d < FlashLimiter.MinGapSec), $"the shorter gap never lets 4 flashes into one second (4 flashes take at least {shortest:F3} s)");
    }

    /// <summary>C18c: 「滑らかさ」で光の消える速さが、「メリハリ」でドラム以外の光の大きさが変わる</summary>
    public static void TestSmoothnessAndPunchChangeTheLight()
    {
        var k = Source("kick", 12);
        var kicks = k.KickTimes.Where(t => t > 3).ToList();
        double Left(double ms) => kicks.Average(t => SparkleRun.Between(SparkleRun.Run(k.Buf, SparkleRun.Solid() with { SmoothnessMs = ms }), t + 0.2, t + 0.3).Average(f => SparkleRun.Perceived(f)));
        double quick = Left(60), slow = Left(600);
        double Loud(double ms) => kicks.Average(t => SparkleRun.Between(SparkleRun.Run(k.Buf, SparkleRun.Solid() with { SmoothnessMs = ms, FlashAmp = 1 }), t + 0.2, t + 0.3).Average(f => SparkleRun.Perceived(f)));
        double q1 = Loud(60), s1 = Loud(600);
        T.Check(s1 >= q1 + 0.1, $"Smoothness also works at the strongest intensity ({q1:F3} at 60 ms, {s1:F3} at 600 ms)");
        T.Check(slow >= quick + 0.1, $"Smoothness: the kick light fades more slowly at 600 ms than at 60 ms ({quick:F3} → {slow:F3} 0.2–0.3 s after the kick)");
        var v = Source("vocal", 12);
        double Voice(double punch) => SparkleRun.Run(v.Buf, SparkleRun.Solid() with { Punch = punch }).Where(f => f.T > 3).Average(f => SparkleRun.Perceived(f));
        double soft = Voice(0), hard = Voice(1);
        T.Check(soft >= hard + 0.03, $"Punch: the light of the voice is lower at 100% than at 0% ({soft:F3} → {hard:F3})");
        T.Check(SparkleEffect.FadeScale(ResolvedMusic.Default) == 1 && SparkleEffect.SustainScale(ResolvedMusic.Default) == 1, "the Moderate values change nothing");
    }

    /// <summary>C18d: 左右対称のゾーン（LED 30 個以上は自動）: スネアのかたまりは左右の同じ場所に出る。左右対称でなければ 1 か所だけ</summary>
    public static void TestMirrorShowsTheLumpOnBothSides()
    {
        var g = Source("snare", 12);
        double Asym(int leds)
        {
            var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid(), SparkleRun.Strip(leds));
            return g.SnareTimes.Where(t => t > 3).Average(ts =>
            {
                var pk = SparkleRun.Between(fr, ts, ts + 0.12).OrderByDescending(f => f.Out.Max(SparkleRun.Code)).First();
                return Enumerable.Range(0, leds / 2).Average(j => Math.Abs(SparkleRun.Code(pk.Out[j]) - SparkleRun.Code(pk.Out[leds - 1 - j])));
            });
        }
        double plain = Asym(24), mirrored = Asym(60);
        T.Info($"snare: left/right difference 24 LEDs {plain:F3}, 60 LEDs {mirrored:F3}");
        // ハイハットの粒は片側だけに出るので、60 個でも差は 0 にならない
        T.Check(plain >= 0.04 && mirrored <= 0.4 * plain, $"a long strip shows the lump on both sides ({mirrored:F3} vs {plain:F3})");
    }

    /// <summary>C19: 静かなところで急に鳴った大きな音（爆発・銃声）は、テンポがなくてもゾーン全体が光る</summary>
    public static void TestSuddenHitsLightTheWholeZone()
    {
        var g = new SignalGen(Fs, 20, seed: 43);
        g.Pink(-45, 0, 20);
        var hits = new[] { 5.0, 8.7, 11.3, 16.1 };
        foreach (double h in hits) g.Kick(h, 0.9);
        var ps = Pulses(SparkleRun.Run(g.Buf, SparkleRun.Solid()), hits, 0, 24);
        T.Info("sudden hits: perceived peak " + string.Join(" / ", ps.Select(x => $"{x.Peak:F2} (spread {x.Cv:F2})")));
        T.Check(ps.Count == hits.Length && ps.All(x => x.Peak - x.Base >= 0.35 && x.Cv < 0.1), "every sudden hit lights the whole zone (rise ≥ 0.35, even)");
    }

    /// <summary>C20: キック・スネアのない曲では、ベルの 1 音ごとに全体が明るくなる（ピアノは SoundSyncTests で確かめる）</summary>
    public static void TestNotesLightWithoutDrums()
    {
        var (g, played) = MusicLight.TrebleMelody();
        var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid());
        var notes = played.Where(t => t > 4).ToList();
        double rise = MeanRise(fr, notes);
        T.Info($"bells without drums: {notes.Count} notes, zone-mean rise {rise:F3}");
        T.Check(notes.Count >= 4 && rise >= 0.1, $"each note lights the zone ({notes.Count} notes, rise {rise:F3} ≥ 0.1)");
        int most = SparkleRun.MaxPerSecond(SparkleRun.StrongFlashes(fr.Where(f => f.T > 3).ToList(), 0, 24));
        T.Check(most <= 3, $"notes stay within 3 strong flashes per second ({most})");
    }

    /// <summary>C21: ちかちかしやすいグラボ（SparkleStep）は、キックが鳴っても明るさが変わらず、色だけが切り替わる</summary>
    public static void TestStepVariantChangesColourOnly()
    {
        T.Check(EffectCatalog.Resolve(isSlow: true, isFlickerProne: true) == EffectVariant.SparkleStep, "a flicker-prone device uses the step variant");
        var c = new EffectContext { SlowDevice = true, F0 = 1, Dt = 0.1f, Music = ResolvedMusic.Default, Pal = ColorPalette.Get(Palettes.Neon, null) };
        var effect = new SparkleEffect(slow: true, step: true);
        effect.Reset(c);
        var output = new LinColor[1];
        LinColor Draw()
        {
            effect.Update(c);
            effect.Render(c, new LedSegment(0, 1, false, false), output);
            return output[0];
        }
        var quiet = Draw();
        c.T += 0.1;
        c.Frame.Activity = c.Frame.KickEnv = c.Frame.BassE = 1;
        c.Events.Add(new AudioEvent(1, AudioEventKind.Kick, c.T, 1));
        T.Check(Draw() == quiet, "a kick does not change the light by itself");
        c.Color.Reset(0.25);
        T.Check(Draw() == c.ColorAt(0) && output[0] != quiet, "a colour step shows the next palette colour at full level");
    }

    /// <summary>明るさを変えないグラボ: 拍がないときも、下地の色は FixedColorWaitSec 待って一度に替わる（途中の色は書かない）</summary>
    public static void TestFixedBrightnessChangesColourWithoutDrums()
    {
        var c = new EffectContext { SlowDevice = true, FixedBrightness = true, F0 = 1, Dt = 0.1f, Music = ResolvedMusic.Default };
        var effect = new SparkleEffect(slow: true);
        effect.Reset(c);
        c.Frame.Activity = 1;
        var output = new LinColor[1];
        var seen = new List<LinColor>();
        void Run(int frames)
        {
            for (int i = 0; i < frames; i++)
            {
                c.TPrev = c.T;
                c.T += c.Dt;
                effect.Update(c);
                effect.Render(c, new LedSegment(0, 1, false, false), output);
                if (seen.Count == 0 || seen[^1] != output[0]) seen.Add(output[0]);
            }
        }
        // 色は BaseCycleSec で 1 周し、FixedColorSteps 回に分けて替わる
        double step = SparkleEffect.BaseCycleSec(c.Music) / SparkleEffect.FixedColorSteps;
        Run(200);
        int changes = seen.Count - 1;
        T.Check(Math.Abs(changes - 20 / step) <= 1 && double.IsNegativeInfinity(effect.SlowState.AccentT), $"without a beat the colour still moves on, in single steps ({changes} in 20 s, one every {step} s)");
    }

    /// <summary>直接書き込むグラボ（1 秒に 10 回）でも、スネアのかたまり・ハイハットの粒が見える</summary>
    public static void TestDirectGpuShowsTheSparkle()
    {
        var gpu = new RgbDevice(7, "Direct GPU", 41, RgbDevice.TypeGpu, new[] { 4, 20, 17 }, "") { DirectGpu = true };
        foreach (var source in new[] { "snare", "hat" })
        {
            var signal = Source(source, 12);
            var frames = SparkleRun.Run(signal.Buf, SparkleRun.Solid(), gpu);
            var spread = frames.Where((f, i) => f.T > 3 && i % 6 == 0)
                .Select(f => f.Out.Skip(4).Take(20).Max(SparkleRun.Code) - f.Out.Skip(4).Take(20).Min(SparkleRun.Code))
                .OrderBy(x => x).ToArray();
            double upper = spread[spread.Length * 3 / 4];
            T.Check(upper >= 0.05, $"direct GPU {source}: spatial brightness range at 10 Hz (75th percentile {upper:F3})");
        }
    }

    /// <summary>メモリ（ゾーン全体を 1 色）: スネアのあとは白へ寄り、LED ごとの差はない</summary>
    public static void TestDramTurnsWhiterOnSnares()
    {
        var g = Source("snare", 16);
        var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid(), SparkleRun.Dram());
        static double Sat(SparkleFrame f) { var l = SparkleRun.LabOf(f.Light[0]); return l.L < 0.05 ? 1 : l.Chroma / l.L; }
        var sn = g.SnareTimes.Where(t => t > 4 && t < 15).ToList();
        double at = sn.Average(t => SparkleRun.Between(fr, t, t + 0.12).Min(Sat)), before = sn.Average(t => SparkleRun.Between(fr, t - 0.12, t - 0.02).Average(Sat));
        T.Info($"DRAM: chroma/L before a snare {before:F3}, after {at:F3}");
        T.Check(at <= 0.9 * before, $"a snare turns the memory whiter ({before:F3} → {at:F3})");
        T.Check(fr.All(f => f.Out.All(o => o.Equals(f.Out[0]))), "the memory stays one colour");
    }

    /// <summary>
    /// 予測した拍の光: キックが 3 秒に 1 回だけになっても、キックのない拍もゾーン全体が光る（どのデバイスの種類でも）。
    /// ドラムが止まって PulseDrumSec 秒たったら、ハイハットだけの部分では拍で光らない
    /// </summary>
    public static void TestBeatsWithoutAKickStillLight()
    {
        const double p = 0.5, end = 16;
        var g = new SignalGen(Fs, 30, seed: 12);
        var missing = new List<double>();
        var after = new List<double>();
        g.PadChord(0.5, 29, InstrumentSources.PadChord1);
        for (int b = 0; 0.5 + b * p < 29; b++)
        {
            double t = 0.5 + b * p;
            g.Hat(t, 0.25);
            g.Hat(t + p / 2, 0.2);
            bool kick = t < 7 || b % 6 == 0;
            if (t < end && kick) g.Kick(t, 0.8);
            if (t is > 7 and < end - 1 && !kick) missing.Add(t);
            if (t > end + SparkleEffect.PulseDrumSec + 1) after.Add(t);
        }
        foreach (var (name, dev, leds, need) in new[] { ("strip", SparkleRun.Strip(24), 24, 0.2), ("DRAM", SparkleRun.Dram(), SparkleRun.Dram().LedCount, 0.02) })
        {
            var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid(), dev);
            var rises = Rises(fr, missing, leds);
            int lit = rises.Count(x => x >= need);
            T.Check(rises.Count >= 8 && lit >= rises.Count - 1, $"{name}: beats without a kick light too ({lit} of {rises.Count}, mean rise {rises.Average():F3})");
            if (leds != 24) continue;
            double late = MeanRise(fr, after, leds);
            T.Check(late <= 0.08, $"{name}: without drums for {SparkleEffect.PulseDrumSec} s the beats no longer flash (mean rise {late:F3})");
        }
        // 160 BPM（半分の 80 BPM でつかむ）: 本物の拍がどれも光り、1 秒 3 回までは守る
        var q = new SignalGen(Fs, 24, seed: 13);
        var beats = new List<double>();
        for (int b = 0; 0.5 + b * 0.375 < 23; b++)
        {
            double t = 0.5 + b * 0.375;
            q.Hat(t, 0.2);
            if (b % 4 is 0 or 1) q.Kick(t, 0.8);
            else if (b % 4 == 2) q.Snare(t, 0.4);
            if (t is > 12 and < 22) beats.Add(t);
        }
        var fq = SparkleRun.Run(q.Buf, SparkleRun.Solid());
        var up = Rises(fq, beats);
        int seen = up.Count(x => x >= 0.12), most = SparkleRun.MaxPerSecond(SparkleRun.StrongFlashes(fq.Where(f => f.T > 3).ToList(), 0, 24));
        T.Check(seen >= 0.85 * up.Count, $"160 BPM: the real beats light ({seen} of {up.Count})");
        T.Check(most <= 3, $"160 BPM: at most 3 strong flashes per second ({most})");
    }

    /// <summary>
    /// 前の曲の拍の並びを、いつまでも信用しない: 曲 → 6 秒の無音 → 拍から外れた「ドン」1 回。「ドン」は光り、そのあと前の曲の拍では光らない（テープ・メモリ）。
    /// 80 BPM の曲で、1 小節に 1 回だけ裏拍にキックが入っても、音のない裏拍では光らない
    /// </summary>
    public static void TestOldBeatAndEmptyHalfBeatsStayDark()
    {
        var g = new SignalGen(Fs, 28, seed: 14);
        g.Loop(120, 0.5, 14, snare: true, kickAmp: 0.6);
        const double thump = 20.23;
        g.Pink(-52, 19, 28);
        g.Kick(thump, 0.9);
        foreach (var (name, dev, leds, need) in new[] { ("strip", SparkleRun.Strip(24), 24, 0.2), ("DRAM", SparkleRun.Dram(), SparkleRun.Dram().LedCount, 0.08) })
        {
            var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid(), dev);
            double hit = MeanRise(fr, new[] { thump }, leds);
            var old = Enumerable.Range(0, 20).Select(k => 21.0 + 0.5 * k).Where(t => t < 27);
            double worst = Rises(fr, old, leds).Max();
            T.Check(hit >= need, $"{name}: a thump after silence lights ({hit:F3})");
            T.Check(worst <= 0.05, $"{name}: the old beat does not flash after it (largest rise {worst:F3})");
        }

        var q = new SignalGen(Fs, 24, seed: 15);
        var beats = new List<double>();
        var empty = new List<double>();
        for (int b = 0; 0.5 + b * 0.75 < 23; b++)
        {
            double t = 0.5 + b * 0.75;
            if (b % 2 == 0) q.Kick(t, 0.8); else q.Snare(t, 0.4);
            q.Hat(t, 0.12);
            if (b % 4 == 2) q.Kick(t + 0.375, 0.7);
            else if (t is > 9 and < 22) empty.Add(t + 0.375);
            if (t is > 9 and < 22) beats.Add(t);
        }
        var fq = SparkleRun.Run(q.Buf, SparkleRun.Solid());
        double on = MeanRise(fq, beats), off = MeanRise(fq, empty);
        T.Check(on >= 0.25 && off <= 0.2 * on, $"80 BPM with one off-beat kick per bar: half beats without a sound stay dark (beats {on:F3}, half beats {off:F3})");
    }

    /// <summary>
    /// 前の曲の覚えが、次の音に残らない:
    ///   160 BPM の曲のあとの 80 BPM の曲（1 小節に 1 回だけ裏拍のキック）でも、音のない裏拍では光らない。
    ///   曲のあと、静かな音だけが続いてから前の曲の拍ちょうどに「ドン」が 1 回鳴っても、前の曲の拍では光らない。
    ///   72 BPM の曲で裏拍のキックが 1 小節に 2 回なら、キックのない裏拍は拍よりずっと弱い
    /// </summary>
    public static void TestLastSongDoesNotLeakIntoTheNext()
    {
        var devs = new[] { ("strip", SparkleRun.Strip(24), 24), ("DRAM", SparkleRun.Dram(), SparkleRun.Dram().LedCount) };

        var g = new SignalGen(Fs, 50, seed: 16);
        for (int b = 0; 0.5 + b * 0.375 < 20; b++)
        {
            double t = 0.5 + b * 0.375;
            if (b % 4 == 2) g.Snare(t, 0.4); else if (b % 4 != 3) g.Kick(t, 0.8);
            g.Hat(t, 0.12);
        }
        g.PadChord(25, 49, InstrumentSources.PadChord1);
        var beats = new List<double>();
        var empty = new List<double>();
        for (int b = 0; 25 + b * 0.75 < 49; b++)
        {
            double t = 25 + b * 0.75;
            if (b % 2 == 0) g.Kick(t, 0.8); else g.Snare(t, 0.4);
            g.Hat(t, 0.12);
            if (b % 4 == 2) g.Kick(t + 0.375, 0.7);
            else if (t is > 34 and < 48) empty.Add(t + 0.375);
            if (t is > 34 and < 48) beats.Add(t);
        }
        foreach (var (name, dev, leds) in devs)
        {
            var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid(), dev);
            double on = MeanRise(fr, beats, leds), off = MeanRise(fr, empty, leds);
            T.Check(on >= (leds == 24 ? 0.2 : 0.06) && off <= 0.25 * on, $"{name}: 80 BPM after a 160 BPM song: half beats without a sound stay dark (beats {on:F3}, half beats {off:F3})");
        }

        var q = new SignalGen(Fs, 30, seed: 17);
        q.Loop(120, 0.5, 14, snare: true, kickAmp: 0.6);
        q.Pink(-44, 14, 30);
        q.PadChord(14, 30, InstrumentSources.PadChord1);
        q.Kick(22.5, 0.9);
        foreach (var (name, dev, leds) in devs)
        {
            var fr = SparkleRun.Run(q.Buf, SparkleRun.Solid(), dev);
            double worst = Rises(fr, Enumerable.Range(0, 10).Select(k => 23.0 + 0.5 * k), leds).Max();
            T.Check(worst <= 0.06, $"{name}: one thump on the old beat does not bring the old beat back (largest rise {worst:F3})");
        }

        var h = new SignalGen(Fs, 40, seed: 18);
        double p = 60.0 / 72;
        var main = new List<double>();
        var none = new List<double>();
        h.PadChord(0.5, 39, InstrumentSources.PadChord1);
        for (int b = 0; 0.5 + b * p < 39; b++)
        {
            double t = 0.5 + b * p;
            // はじめの 14 秒は拍だけ（遅いテンポでつかませる。はじめから裏拍があると、倍のテンポでつかむことがある）
            if (b % 4 == 0 || t < 14 && b % 2 == 0) h.Kick(t, 0.8); else if (b % 2 == 1) h.Snare(t, 0.4);
            h.Hat(t, 0.12);
            if (t < 14) continue;
            if (b % 4 is 1 or 2) h.Kick(t + p / 2, 0.7);
            else if (t is > 21 and < 38) none.Add(t + p / 2);
            if (t is > 21 and < 38 && b % 4 != 2) main.Add(t);
        }
        var fh = SparkleRun.Run(h.Buf, SparkleRun.Solid());
        double onH = MeanRise(fh, main), offH = MeanRise(fh, none);
        T.Check(onH >= 0.25 && offH <= 0.5 * onH, $"72 BPM with two off-beat kicks per bar: half beats without a kick stay weak (beats {onH:F3}, half beats {offH:F3})");
    }

    /// <summary>
    /// 拍の真ん中の光が、じゃまをしない:
    ///   3 拍子の遅い曲で、裏拍のキックが 1 小節に 1 回だけなら、音のない裏拍では光らない（小節の中の位置は 4 拍ごとに覚えるので、3 拍子ではずれていく）。
    ///   86 BPM などの曲で裏拍のキックが 1 小節に 2 回でも、メモリとグラボは本物の拍で光る（半拍がふくらみの間隔とほぼ同じか短いと、裏拍と拍の片方しか光れない）
    /// </summary>
    public static void TestHalfBeatsDoNotStealOrInventBeats()
    {
        var g = new SignalGen(Fs, 40, seed: 19);
        double p = 60.0 / 84;
        var beats = new List<double>();
        var empty = new List<double>();
        g.PadChord(0.5, 39, InstrumentSources.PadChord1);
        for (int b = 0; 0.5 + b * p < 39; b++)
        {
            double t = 0.5 + b * p;
            if (b % 3 == 0) g.Kick(t, 0.8); else g.Snare(t, 0.35);
            g.Hat(t, 0.12);
            if (t < 14) continue;
            if (b % 3 == 0) g.Kick(t + p / 2, 0.7);
            else if (t is > 21 and < 38) empty.Add(t + p / 2);
            if (t is > 21 and < 38 && b % 3 != 1) beats.Add(t);
        }
        var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid());
        double on = MeanRise(fr, beats), off = MeanRise(fr, empty);
        T.Check(on >= 0.25 && off <= 0.1 * on, $"3/4 at 84 BPM with one off-beat kick per bar: half beats without a sound stay dark (beats {on:F3}, half beats {off:F3})");

        var gpu = new RgbDevice(2, "PNY GeForce RTX 5070Ti ARGB Epic-X OC", 41, RgbDevice.TypeGpu, new[] { 4, 20, 17 }, "I2C: NVIDIA, address 0x60", "Direct", 7) { DirectGpu = true };
        foreach (var (bpm, late) in new[] { (86.0, 0.0), (86.0, 0.006), (86.0, 0.012), (83.0, 0.006), (80.0, 0.006), (76.0, 0.006) })
        {
            var q = new SignalGen(Fs, 40, seed: 20);
            double r = 60.0 / bpm;
            var main = new List<double>();
            q.PadChord(0.5, 39, InstrumentSources.PadChord1);
            for (int b = 0; 0.5 + b * r < 39; b++)
            {
                // ときどき少し遅れる演奏（拍の並びが少しずつ直される）
                double t = 0.5 + b * r + (b % 8 >= 4 ? late : 0);
                if (b % 4 == 0 || t < 14 && b % 2 == 0) q.Kick(t, 0.8); else if (b % 2 == 1) q.Snare(t, 0.4);
                q.Hat(t, 0.12);
                if (t < 14) continue;
                if (b % 4 is 1 or 2) q.Kick(t + r / 2, 0.7);
                if (t is > 18 and < 38) main.Add(t);
            }
            foreach (var (name, dev) in new[] { ("DRAM", SparkleRun.Dram()), ("direct GPU", gpu) })
            {
                var acc = SparkleRun.Run(q.Buf, SparkleRun.Solid(), dev).Select(f => f.AccentT).Where(double.IsFinite).Distinct().ToList();
                int lit = main.Count(t => acc.Any(a => Math.Abs(a - t) <= 0.07));
                T.Check(lit >= 0.9 * main.Count, $"{name} at {bpm:F0} BPM with two off-beat kicks per bar (timing +{late * 1000:F0} ms): the real beats swell, not only the half beats ({lit} of {main.Count})");
            }
        }
    }

    /// <summary>PNY のグラボ（アプリが直接書き込む。1 秒に 10 回）</summary>
    private static RgbDevice DirectGpu() =>
        new(2, "PNY GeForce RTX 5070Ti ARGB Epic-X OC", 41, RgbDevice.TypeGpu, new[] { 4, 20, 17 }, "I2C: NVIDIA, address 0x60", "Direct", 7) { DirectGpu = true };

    /// <summary>ドラムが止まってベースだけが同じ拍で続く間奏（テンポはつかんだまま）: グラボ・メモリも、テープと同じように拍の光が弱くなる</summary>
    public static void TestBreakdownCalmsSlowDevicesToo()
    {
        var g = new SignalGen(Fs, 34, seed: 4);
        g.Loop(120, 0.5, 14, snare: true, kickAmp: 0.7);
        g.PadChord(0.5, 33, InstrumentSources.PadChord1);
        g.BassLine(0.5, 33, 2, new[] { 55.0, 55, 65.4, 49 }, 0.3);
        foreach (var (name, dev) in new[] { ("strip", SparkleRun.Strip(24)), ("direct GPU", DirectGpu()), ("DRAM", SparkleRun.Dram()) })
        {
            var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid(), dev);
            double with = MeanRise(fr, Enumerable.Range(0, 14).Select(k => 6.5 + 0.5 * k).ToList(), dev.LedCount);
            double after = MeanRise(fr, Enumerable.Range(0, 24).Select(k => 20.5 + 0.5 * k).ToList(), dev.LedCount);
            T.Check(with > 0.1 && after <= 0.6 * with, $"{name}: the beat light calms down when only the bass is left ({with:F3} with drums, {after:F3} without)");
        }
    }

    /// <summary>「先読みしない」（TempoModes.KickOnly）でも、曲のテンポをつかんでいればギターの帯が出て、キックの光は「自動」と同じくらい強い。Off では帯は出ない</summary>
    public static void TestKickOnlyModeStillTreatsMusicAsMusic()
    {
        var s = GuitarMixes.Rock();
        (int Bands, double Rise) See(string mode)
        {
            var fr = SparkleRun.Run(s.With, SparkleRun.Solid() with { TempoMode = mode });
            return (fr.Where(f => f.T > 6).Select(f => f.BandT).Where(double.IsFinite).Distinct().Count(), MeanRise(fr, s.Kicks.Where(t => t > 6 && t < s.Sec - 1).ToList()));
        }
        var auto = See(TempoModes.Auto);
        var kick = See(TempoModes.KickOnly);
        var off = See(TempoModes.Off);
        T.Check(auto.Bands >= 5 && kick.Bands >= 0.7 * auto.Bands && off.Bands == 0, $"no prediction: guitar bands still appear ({kick.Bands}, automatic {auto.Bands}, off {off.Bands})");
        T.Check(kick.Rise >= 0.8 * auto.Rise, $"no prediction: kicks are about as strong as with prediction ({kick.Rise:F3} vs {auto.Rise:F3})");
    }

    /// <summary>歌だけ・ピアノだけの出だしでは、グラボ・メモリもドラムのときよりずっと控えめに光る（歌では光らせない）。ドラムが入ると大きくふくらむ</summary>
    public static void TestQuietIntroStaysCalmOnSlowDevices()
    {
        foreach (bool voice in new[] { true, false })
        {
            var g = new SignalGen(Fs, 34, seed: 5);
            double[] hz = { 261.6, 329.6, 392, 523.3 };
            if (voice) for (double t = 0.5; t < 17; t += 4) g.VocalTone(t, t + 3, InstrumentSources.VocalNotes, 0.5);
            else for (int k = 0; k < 35; k++) MusicLight.Pluck(g, 0.5 + 0.5 * k, hz[k % 4], 0.25, 0.5);
            g.Loop(120, 18.5, 33, snare: true, kickAmp: 0.8);
            foreach (var (name, dev) in new[] { ("direct GPU", DirectGpu()), ("DRAM", SparkleRun.Dram()) })
            {
                var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid(), dev);
                var intro = SparkleRun.Between(fr, 4, 17).Select(f => SparkleRun.Mean(f)).ToList();
                double swing = intro.Max() - intro.Min(), drums = MeanRise(fr, Enumerable.Range(0, 20).Select(k => 22.5 + 0.5 * k).ToList(), dev.LedCount);
                double notes = MeanRise(fr, Enumerable.Range(0, 25).Select(k => 4.5 + 0.5 * k).ToList(), dev.LedCount);
                T.Info($"{name}, {(voice ? "voice" : "piano")}: swing {swing:F3}, note rise {notes:F3}, drums {drums:F3}");
                T.Check(drums > 0.1 && (voice ? swing <= 0.35 * drums : notes <= 0.6 * drums && swing <= 1.1 * drums), $"{name}, {(voice ? "voice" : "piano")} only: calmer than with drums (swing {swing:F3}, per note {notes:F3}, a beat with drums {drums:F3})");
            }
        }
    }

    /// <summary>
    /// 直接書き込むグラボ: ハイハットのない曲では、キックのカチッという音で粒を出さず、拍の光をゾーンごとに 1 回の書き込みで塗る。ハイハットのある曲では粒を出す
    /// </summary>
    public static void TestDirectGpuPaintsPlainBeatsInOneWrite()
    {
        foreach (bool hats in new[] { false, true })
        {
            var g = new SignalGen(Fs, 20, seed: 3);
            g.Loop(120, 0.5, 19.5, hats: hats, kickAmp: 0.7);
            var fr = SparkleRun.Between(SparkleRun.Run(g.Buf, SparkleRun.Solid(), DirectGpu()), 5, 19).ToList();
            double even = fr.Average(f => new[] { (0, 4), (4, 20), (24, 17) }.Count(z => f.Out.Skip(z.Item1).Take(z.Item2).Distinct().Count() == 1) / 3.0);
            T.Check(hats ? even < 0.5 : even >= 0.95, $"direct GPU, {(hats ? "with" : "no")} hi-hats: {even:P0} of the zones are one colour");
        }
    }

    /// <summary>「ほかのデバイスの色に合わせる」がオン（はじめの設定）でも、メモリは自分で拍に合わせて光る。OpenRGB を通すグラボだけが合わせる</summary>
    public static void TestMemoryIsNotAFollower()
    {
        var cfg = new RgbConfig { Mode = RgbModes.Music };
        T.Check(cfg.MatchSlowDevices && !RgbSync.IsFollower(new RgbDeviceChannel(SparkleRun.Dram(), 0), cfg), "memory draws its own beat swells by default");
        T.Check(RgbSync.IsFollower(new RgbDeviceChannel(new RgbDevice(3, "GPU", 4, RgbDevice.TypeGpu, null, "I2C: x"), 0), cfg), "a GPU written through OpenRGB still matches the other devices");
        T.Check(!RgbSync.IsFollower(new RgbDeviceChannel(DirectGpu(), 0), cfg), "a directly written GPU does not");
    }

    /// <summary>メモリの拍のふくらみが見て分かり、速い曲でも強い点滅は 1 秒に 3 回まで</summary>
    public static void TestMemoryBeatIsVisibleAndSafe()
    {
        foreach (double bpm in new[] { 90.0, 128, 176 })
        {
            var g = new SignalGen(Fs, 24, seed: 8);
            g.Loop(bpm, 0.5, 23.5, snare: true, kickAmp: 0.8);
            var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid(), SparkleRun.Dram()).Where(f => f.T > 5).ToList();
            double swing = Enumerable.Range(6, 16).Average(s => { var m = SparkleRun.Between(fr, s, s + 1).Select(f => SparkleRun.Mean(f)).ToList(); return m.Max() - m.Min(); });
            int most = SparkleRun.MaxPerSecond(SparkleRun.StrongFlashes(fr, 0, 8));
            T.Check(swing >= 0.45 && most <= 3, $"memory at {bpm:F0} BPM: brightness swing {swing:F3} per second, at most {most} strong flashes per second");
        }
    }

    /// <summary>ばらばらの速い音でも、メモリの強い点滅は 1 秒に 3 回まで（送る直前の制限 FlashGuard がなくても、ふくらみの間隔だけで守る）</summary>
    public static void TestMemoryStaysSafeOnFastHits()
    {
        bool old = DeviceRenderer.NoFlashGuard;
        try
        {
            DeviceRenderer.NoFlashGuard = true;
            int most = 0;
            for (int seed = 1; seed <= 4; seed++)
            {
                var g = new SignalGen(Fs, 24, seed: seed);
                g.RandomHits(1, 23, 0.25, 0.12);
                most = Math.Max(most, SparkleRun.MaxPerSecond(SparkleRun.StrongFlashes(SparkleRun.Run(g.Buf, SparkleRun.Solid(), SparkleRun.Dram()), 0, 8)));
            }
            T.Check(most is >= 1 and <= 3, $"memory, irregular fast hits, no output guard: at most 3 strong flashes per second ({most})");
        }
        finally { DeviceRenderer.NoFlashGuard = old; }
    }

    /// <summary>ドラムが入る直前の歌・ピアノの 1 音が、最初のキックの光を消さない（グラボ・メモリ）。強い点滅は 1 秒に 3 回まで</summary>
    public static void TestPickupDoesNotHideTheFirstKick()
    {
        bool old = DeviceRenderer.NoFlashGuard;
        try
        {
            DeviceRenderer.NoFlashGuard = true;
            foreach (var (name, dev) in new[] { ("direct GPU", DirectGpu()), ("DRAM", SparkleRun.Dram()) })
            {
                double least = 1;
                int most = 0;
                foreach (bool voice in new[] { true, false })
                    foreach (double d in new[] { 0.1, 0.15, 0.2, 0.25 })
                    {
                        var g = new SignalGen(Fs, 16, seed: 6);
                        double[] hz = { 261.6, 329.6, 392, 523.3 };
                        if (voice) { for (double t = 0.5; t < 7; t += 3) g.VocalTone(t, t + 2, InstrumentSources.VocalNotes, 0.5); g.VocalTone(10 - d, 12, InstrumentSources.VocalNotes, 0.5); }
                        else for (double t = 10 - d, k = 0; t > 0.3; k++, t -= 0.55 + 0.17 * ((int)k * 5 % 7)) MusicLight.Pluck(g, t, hz[(int)k % 4], 0.25, 0.5);   // 間隔をばらす（テンポをつかませない）
                        g.Loop(120, 10, 15.5, snare: true, kickAmp: 0.8);
                        var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid(), dev);
                        double floor = SparkleRun.Between(fr, 8, 10 - d - 0.02).Min(f => SparkleRun.Mean(f)), peak = SparkleRun.Between(fr, 10, 10.2).Max(f => SparkleRun.Mean(f));
                        least = Math.Min(least, peak - floor);
                        most = Math.Max(most, SparkleRun.MaxPerSecond(SparkleRun.StrongFlashes(fr, 0, dev.LedCount)));
                    }
                T.Check(least >= 0.3 && most <= 3, $"{name}: the first kick lights right after a voice or a piano note (least {least:F3} above the ground), at most {most} strong flashes per second");
            }
        }
        finally { DeviceRenderer.NoFlashGuard = old; }
    }

    /// <summary>高い音のない低いキック（808 など）でも、スネアのある曲なら、テンポをつかむ前から弱くならない（グラボ・メモリ）</summary>
    public static void TestSoftKicksAreNotDimmedInDrumSongs()
    {
        var g = new SignalGen(Fs, 12, seed: 12);
        var kicks = new List<double>();
        for (int b = 0; b < 22; b++)
        {
            double t = 0.5 + 0.5 * b;
            if (b % 2 == 0) { g.Kick(t, 0.8, click: false); if (t is > 2 and < 5) kicks.Add(t); } else g.Snare(t, 0.4);
            g.Hat(t + 0.25, 0.12);
        }
        foreach (var (name, dev, need) in new[] { ("direct GPU", DirectGpu(), 0.5), ("DRAM", SparkleRun.Dram(), 0.33) })
        {
            double rise = MeanRise(SparkleRun.Run(g.Buf, SparkleRun.Solid(), dev), kicks, dev.LedCount);
            T.Check(rise >= need, $"{name}: soft kicks light fully before the tempo is locked ({rise:F3} ≥ {need})");
        }
    }

    /// <summary>直接書き込むグラボ: 1 小節に 1 回だけのハイハット・シンバルでも粒が出る</summary>
    public static void TestRareHatsStillSparkleOnTheDirectGpu()
    {
        var g = new SignalGen(Fs, 26, seed: 14);
        var hats = new List<double>();
        for (int b = 0; 0.5 + 0.6 * b < 25; b++)
        {
            double t = 0.5 + 0.6 * b;
            g.Kick(t, 0.7);
            if (b % 8 == 3) { g.Hat(t + 0.3, 0.2); if (t > 4) hats.Add(t + 0.3); }
        }
        var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid(), DirectGpu());
        int lit = hats.Count(h => SparkleRun.Between(fr, h, h + 0.12).Any(f => new[] { (0, 4), (4, 20), (24, 17) }.Any(z => f.Out.Skip(z.Item1).Take(z.Item2).Distinct().Count() > 1)));
        T.Check(hats.Count >= 3 && lit == hats.Count, $"direct GPU: a hi-hat every 4.8 s still sparkles ({lit} of {hats.Count})");
    }

    /// <summary>大きな曲のすぐあとの、ごく小さな音で、前の曲の拍がもう一度強く光らない</summary>
    public static void TestQuietSoundAfterASongDoesNotFlash()
    {
        var g = new SignalGen(Fs, 20, seed: 4);
        g.Loop(120, 0.5, 14, snare: true, kickAmp: 0.7);
        g.PadChord(0.5, 14, InstrumentSources.PadChord1);
        g.VocalTone(14.9, 19, InstrumentSources.VocalNotes, 0.5, 0.01);
        foreach (var (name, dev) in new[] { ("strip", SparkleRun.Strip(24)), ("direct GPU", DirectGpu()), ("DRAM", SparkleRun.Dram()) })
        {
            var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid(), dev);
            int n = SparkleRun.StrongFlashes(fr.Where(f => f.T > 14.8).ToList(), 0, dev.LedCount).Count;
            T.Check(n == 0, $"{name}: no strong flash on a very quiet voice after a loud song ({n})");
        }
    }

    /// <summary>
    /// メモリは、OpenRGB を通すグラボが合わせる元の色にしない（スネアの白・静かな場面の別の色が混ざるため）。
    /// 速いデバイスがなければ、グラボは自分の光り方で拍を見せる
    /// </summary>
    public static void TestMemoryDoesNotLeadTheGpu()
    {
        RgbDeviceChannel Ch(RgbDevice d) => new(d, 0);
        T.Check(!RgbSync.IsLeader(Ch(SparkleRun.Dram())), "memory is not a colour source for the GPU");
        T.Check(RgbSync.IsLeader(Ch(SparkleRun.Strip())) && RgbSync.IsLeader(Ch(DirectGpu())), "fans, strips and a directly written GPU are");
        T.Check(!RgbSync.IsLeader(Ch(new RgbDevice(7, "Logitech G610", 104, 5, null, "HID: k"))), "a white-only keyboard is not");
    }

    /// <summary>反対側の色のかたまりが、下地の色（赤）と混ざる途中でも灰色ににごらない（いちばん強い LED の間の LED も、赤か水色のどちらかに見える）</summary>
    public static void TestLumpKeepsItsColour()
    {
        var g = new SignalGen(Fs, 14, seed: 21);
        g.Loop(120, 0.5, 13, snare: true, kickAmp: 0.7);
        foreach (int leds in new[] { 8, 24 })
        {
            var fr = SparkleRun.Run(g.Buf, SparkleRun.Solid() with { Palette = Palettes.Rainbow }, SparkleRun.Strip(leds));
            int grey = 0, all = 0;
            foreach (var f in fr.Where(f => f.T > 5 && f.T - f.LumpT is >= 0 and < 0.3))
                foreach (var o in f.Light)
                {
                    float hi = Math.Max(o.R, Math.Max(o.G, o.B)), lo = Math.Min(o.R, Math.Min(o.G, o.B));
                    if (hi < 0.1f) continue;
                    all++;
                    if (lo > 0.45f * hi) grey++;
                }
            // 直す前は 8 個で 36%・24 個で 13%。残りは、ハイハットの白い粒と、色あいが切り替わる短い間
            T.Check(all > 200 && grey <= (leds == 8 ? 0.2 : 0.08) * all, $"{leds} LEDs, Rainbow: few LEDs turn grey while a snare lump fades ({100.0 * grey / Math.Max(1, all):F1}% of {all})");
        }
    }

    /// <summary>テンポのない速いスネア（1 秒に 5 回）でも、小さいゾーンの強い点滅は、最後の守り（FlashGuard）がなくても 1 秒に 3 回まで</summary>
    public static void TestSmallZoneLumpsKeepTheFlashBudget()
    {
        var g = new SignalGen(Fs, 16, seed: 77);
        var rng = new Random(77);
        for (double t = 1; t < 15; t += 0.2 + 0.05 * (rng.NextDouble() - 0.5)) g.Snare(t, 0.4);
        bool old = DeviceRenderer.NoFlashGuard;
        try
        {
            DeviceRenderer.NoFlashGuard = true;
            foreach (int leds in new[] { 4, 6, 10 })
            {
                var fl = SparkleRun.StrongFlashes(SparkleRun.Run(g.Buf, SparkleRun.Solid(), SparkleRun.Strip(leds)).Where(f => f.T > 3).ToList(), 0, leds);
                int most = SparkleRun.MaxPerSecond(fl);
                T.Check(most <= 3, $"{leds} LEDs: snares at 5 per second give at most 3 strong flashes in 1 s without the last guard ({most})");
            }
        }
        finally { DeviceRenderer.NoFlashGuard = old; }
    }

    /// <summary>「強さ」を変えると色の巡る速さが変わり、色の位置も飛ぶ。1 コマで切り替わらず、クロスフェードする</summary>
    public static void TestIntensityChangeFadesTheColour()
    {
        var dev = SparkleRun.Strip();
        var r = new DeviceRenderer(dev);
        var o = new Rgb[24];
        var input = new RenderInput { Cfg = new RgbConfig { Mode = RgbModes.Music, Brightness = 100 }, Device = new RgbDeviceSettings { Name = dev.Name } };
        input.Frame.GateOpen = true;
        input.Frame.Activity = 1;
        input.Frame.RmsDb = -20;
        double most = 0, total = 0;
        Lab? prev = null, first = null;
        for (int k = 0; k < 120; k++)
        {
            double t = 3610 + k / 60.0;
            input.Music = ResolvedMusic.Default with { Palette = Palettes.Rainbow, Intensity = k < 60 ? Intensities.Moderate : Intensities.High };
            input.T = input.TEval = t;
            input.TPrevEval = k == 0 ? t : t - 1 / 60.0;
            input.Dt = k == 0 ? 0 : 1 / 60.0;
            r.Render(input, o);
            var c = r.LastLight[0];
            float m = Math.Max(1e-4f, c.MaxChannel);
            var lab = OkLab.FromLinear(c.R / m, c.G / m, c.B / m);
            if (k >= 59)
            {
                double D(Lab a) => Math.Sqrt((a.A - lab.A) * (a.A - lab.A) + (a.B - lab.B) * (a.B - lab.B));
                if (prev is { } p) most = Math.Max(most, D(p));
                if (first is { } q) total = D(q);
                prev = lab;
                first ??= lab;
            }
        }
        T.Check(total >= 0.1 && most <= 0.4 * total, $"changing the intensity fades to the new colour (largest step {most:F3} of {total:F3})");
    }

    /// <summary>
    /// 遅いデバイスをほかのデバイスの色に合わせるとき: スネアのかたまり（反対側の色）が出ても、合わせる色は下地の色のまま。
    /// 書き込みを減らすグラボは、色を 1 秒に 1 回より多く替えない
    /// </summary>
    public static void TestFollowersKeepTheGroundColour()
    {
        foreach (double bri in new[] { 100.0, 10.0 }) FollowersAt(bri);
    }

    private static void FollowersAt(double bri)
    {
        var g = new SignalGen(Fs, 24, seed: 41);
        g.Loop(120, 0.5, 23.5, hats: true);
        var e = new AudioEngine(Fs) { Settings = MusicTuning.EngineSettings(new RgbConfig { Mode = RgbModes.Music }) };
        var dev = SparkleRun.Strip();
        var r = new DeviceRenderer(dev);
        var o = new Rgb[24];
        var input = new RenderInput { Cfg = new RgbConfig { Mode = RgbModes.Music, Brightness = bri }, Music = ResolvedMusic.Default with { Palette = Palettes.Rainbow }, Device = new RgbDeviceSettings { Name = dev.Name } };
        var ram = new RgbDeviceChannel(SparkleRun.Dram(), 1000);
        var gpu = new RgbDeviceChannel(new RgbDevice(3, "GPU", 4, RgbDevice.TypeGpu, null, "I2C: x"), 1000);
        long cursor = 0;
        int pos = 0, n = 0, changes = 0, onHit = 0;
        double worst = 0, plain = 0;
        LinColor? last = null;
        for (int k = 0; k < 23 * 60; k++)
        {
            double sec = k / 60.0, t = 1000 + sec;
            while (pos < g.Buf.Length && pos / (double)Fs < sec + 0.08) { int m = Math.Min(480, g.Buf.Length - pos); e.Push(new ReadOnlySpan<float>(g.Buf, pos, m), 1000 + pos / (double)Fs); pos += m; }
            input.T = input.TEval = t;
            input.TPrevEval = k == 0 ? t : t - 1 / 60.0;
            input.Dt = k == 0 ? 0 : 1 / 60.0;
            input.Beat = e.Beat;
            input.Features = e.Features;
            if (!e.Features.Sample(t, input.Frame)) input.Frame.Clear();
            input.Events.Clear();
            e.Events.Read(ref cursor, t, input.Events);
            r.Render(input, o);
            var sc = new SceneColor();
            sc.Add(r.LastLight, r.MusicGround);
            ram.SetFollow(true, true, sc, bri, t);
            gpu.SetFollow(true, true, sc, bri, t);
            if (sec < 6 || r.MusicGround is not { } ground || ram.Input.FollowColor is not { } f || gpu.Input.FollowColor is not { } q) continue;
            n++;
            var all = new SceneColor();
            all.Add(r.LastLight);
            if (all.TryGet(out var avg, out _)) plain = Math.Max(plain, Far(avg, ground));
            worst = Math.Max(worst, Far(f, ground));
            if (last is { } was && was != q)
            {
                changes++;
                if (g.KickTimes.Concat(g.SnareTimes).Any(h => sec - h is >= -0.02 and <= 0.08)) onHit++;
            }
            last = q;
        }
        static double Far(LinColor a, LinColor b)
        {
            Lab x = OkLab.FromLinear(a.R, a.G, a.B), y = OkLab.FromLinear(b.R / b.MaxChannel, b.G / b.MaxChannel, b.B / b.MaxChannel);
            return Math.Sqrt((x.L - y.L) * (x.L - y.L) + (x.A - y.A) * (x.A - y.A) + (x.B - y.B) * (x.B - y.B));
        }
        T.Info($"followers at {bri:F0}%: {n} frames, distance from the ground colour {worst:F3} (plain average {plain:F3}), low-write colour changes {changes}, {onHit} on a hit");
        T.Check(n > 900 && worst <= 0.02, $"snare lumps and particles do not move the followers' colour ({worst:F3})");
        T.Check(plain >= 0.1, $"(reference) the plain average of the LEDs moves on snares ({plain:F3})");
        T.Check(changes is >= 3 and <= 17, $"{bri:F0}%: a low-write GPU changes its colour at most once a second ({changes} in 17 s)");
        T.Check(onHit >= 0.8 * changes, $"{bri:F0}%: … and on a kick or a snare ({onHit} of {changes})");
    }

    /// <summary>LED 3 個までのゾーンは、どの LED も同じ色（場所を使う光を出さない）</summary>
    public static void TestTinyZonesStayEven()
    {
        foreach (int leds in new[] { 1, 3 })
        {
            var fr = SparkleRun.Run(Everything(12), SparkleRun.Solid() with { Palette = Palettes.Rainbow }, SparkleRun.Strip(leds));
            T.Check(fr.All(f => f.Out.All(o => o.Equals(f.Out[0]))), $"{leds} LED(s): the whole zone has one colour");
        }
    }
}
