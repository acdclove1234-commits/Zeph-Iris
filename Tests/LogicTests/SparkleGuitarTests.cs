// ==================================================
// SparkleGuitarTests.cs - 光り方「きらめき」が、ギターの多い曲でもキックを取りこぼさず、ギターの音の出だしで色の帯が走ることを確かめる
//   （「多くの曲によく反応するが、ギターにはほとんど反応しない」という声のため。合成した曲。録音がなくても動く）
//   アプリと同じ流れ（本物の分析に 10 ミリ秒ずつ流し、60 コマ／秒で描き、RgbDeviceChannel の送る・送らない・送ってから光るまでの遅れまで通す）
// Dependencies: .NET 8 (MIT License)
// See CREDITS.txt for full license details.
// ==================================================

using ProFanController;

namespace LogicTests;

public static class SparkleGuitarTests
{
    private const double Tick = 1.0 / 60, T0 = 1000;
    /// <summary>テンポをつかむまでの時間は数えない（秒）</summary>
    private const double Skip = 6;

    private sealed class Lane
    {
        public required string Dev;
        public required RgbDeviceChannel Ch;
        public required double LatSec;
        public Rgb[] Seen = Array.Empty<Rgb>();
        /// <summary>コマごと・LED ごとの見た目の明るさ（0〜1）</summary>
        public readonly List<float[]> P = new();

        /// <summary>音の時刻 t に見えているコマの番号</summary>
        public int Idx(double t) => (int)Math.Round((t - LatSec) * 60);
    }

    private sealed class Run
    {
        public readonly List<AudioEvent> Events = new();
        /// <summary>ギターの光を出した時刻（曲の頭からの秒）</summary>
        public readonly List<double> Sweeps = new();
        public readonly List<Lane> Lanes = new();
        public double Sec;
    }

    private static RgbDevice DeviceOf(string name) => name switch
    {
        "strip" => new RgbDevice(0, "Strip", 24, 4, null, "HID: x"),
        "zone4" => new RgbDevice(1, "Small", 4, 4, null, "HID: x"),
        _ => throw new ArgumentException(name),
    };

    /// <summary>曲を流して、きらめきをデバイスごとに描く</summary>
    private static Run Play(float[] buf, string[] devs, bool rf = false)
    {
        var run = new Run { Sec = buf.Length / (double)GuitarMixes.Fs };
        var baseCfg = new RgbConfig { Mode = RgbModes.Music };
        MusicTuning.ApplyIntensity(baseCfg.Music, Intensities.Moderate);
        var engine = new AudioEngine(GuitarMixes.Fs) { Settings = MusicTuning.EngineSettings(baseCfg) };
        foreach (var dn in devs)
        {
            var dev = DeviceOf(dn);
            var cfg = new RgbConfig { Mode = RgbModes.Music, MusicStyle = MusicStyles.Sparkle, Brightness = 100 };
            MusicTuning.ApplyIntensity(cfg.Music, Intensities.Moderate);
            cfg.Music.ReduceFlashing = rf;
            var ch = new RgbDeviceChannel(dev, T0) { SharedColor = new SharedColor() };
            ch.Configure(cfg, MusicTuning.Resolve(cfg), new RgbDeviceSettings { Name = dev.Name }, false);
            run.Lanes.Add(new Lane { Dev = dn, Ch = ch, LatSec = ch.EffectiveLatencyMs / 1000, Seen = new Rgb[dev.LedCount] });
        }
        {
            long cursor = 0;
            var evs = new List<AudioEvent>();
            int pos = 0, chunk = GuitarMixes.Fs / 100;
            for (int k = 0; ; k++)
            {
                double sec = k * Tick;
                if (sec + 0.15 > run.Sec) break;
                while (pos < buf.Length && pos / (double)GuitarMixes.Fs < sec + 0.1)
                {
                    int m = Math.Min(chunk, buf.Length - pos);
                    engine.Push(new ReadOnlySpan<float>(buf, pos, m), T0 + pos / (double)GuitarMixes.Fs);
                    pos += m;
                }
                double t = T0 + sec;
                evs.Clear();
                engine.Events.Read(ref cursor, t, evs);
                foreach (var e in evs) run.Events.Add(e with { T = e.T - T0 });
                foreach (var L in run.Lanes)
                {
                    var ch = L.Ch;
                    ch.Prepare(t, Tick, engine.Features, engine.Events, engine.Beat, null, false, false);
                    if (ch.Render())
                    {
                        double band = (ch.Renderer.CurrentEffect as SparkleEffect)?.Spawned.Band - T0 ?? double.NegativeInfinity;
                        if (double.IsFinite(band) && (run.Sweeps.Count == 0 || run.Sweeps[^1] != band) && L == run.Lanes[0]) run.Sweeps.Add(band);
                        var reason = ch.ShouldSend(t, Tick, true);
                        if (reason != SendReason.None)
                        {
                            ch.MarkSent(t, Tick, reason, 1);
                            Array.Copy(ch.Frame, L.Seen, L.Seen.Length);
                        }
                    }
                    var pv = new float[L.Seen.Length];
                    for (int j = 0; j < pv.Length; j++) { var q = L.Seen[j]; pv[j] = (float)Math.Pow(Math.Max(q.R, Math.Max(q.G, q.B)) / 255.0, 1 / 2.2); }
                    L.P.Add(pv);
                }
            }
        }
        return run;
    }

    /// <summary>本物のキックのうち、40 ミリ秒以内にキックの出来事が出た割合と、本物のキックから離れたキックの数</summary>
    private static (double Recall, int Fake) Kicks(GuitarSong s, List<AudioEvent> ev)
    {
        double end = s.Sec - 1;
        var ks = s.Kicks.Where(t => t >= Skip && t < end).ToList();
        var kev = ev.Where(e => e.Kind == AudioEventKind.Kick && e.T >= Skip && e.T < end).ToList();
        int hit = ks.Count(t => kev.Any(e => Math.Abs(e.T - t) <= 0.04));
        int fake = kev.Count(e => !ks.Any(t => Math.Abs(e.T - t) <= 0.04));
        return (ks.Count == 0 ? double.NaN : hit / (double)ks.Count, fake);
    }

    /// <summary>ギターだけの音のうち帯が出た割合・遅れの中央値（ミリ秒）・音の数</summary>
    private static (double Share, double LatMs, int N) GuitarSeen(GuitarSong s, Run r)
    {
        var g = s.GuitarOnly(Skip, s.Sec - 1);
        var lat = new List<double>();
        foreach (double h in g)
        {
            var sw = r.Sweeps.Where(x => x >= h - 0.03 && x <= h + 0.06).ToList();
            if (sw.Count > 0) lat.Add(1000 * (sw[0] - h));
        }
        lat.Sort();
        return (g.Count == 0 ? double.NaN : lat.Count / (double)g.Count, lat.Count == 0 ? double.NaN : lat[lat.Count / 2], g.Count);
    }

    private static double SweepRate(Run r) => r.Sweeps.Count(x => x >= Skip && x < r.Sec - 1) / (r.Sec - 1 - Skip);

    /// <summary>粒の光り始め（1 秒あたり）: LED が 0.1 秒以内に 0.15 以上明るくなり、ゾーンの平均はそれより 0.1 以上小さくしか上がっていない</summary>
    private static double ParticleStarts(Lane l, double from, double to)
    {
        int a = Math.Max(6, l.Idx(from)), b = Math.Min(l.P.Count - 1, l.Idx(to));
        int n = l.P[0].Length, c = 0;
        var m = l.P.Select(x => (double)x.Average()).ToArray();
        for (int j = 0; j < n; j++)
        {
            int last = -1000;
            for (int i = a; i <= b; i++)
            {
                double lo = 9, mlo = 9;
                for (int q = i - 6; q < i; q++) { lo = Math.Min(lo, l.P[q][j]); mlo = Math.Min(mlo, m[q]); }
                double rise = l.P[i][j] - lo;
                if (rise >= 0.15 && rise - (m[i] - mlo) >= 0.1 && i - last >= 6) { c++; last = i; }
            }
        }
        return c / (to - from);
    }

    private static readonly Lazy<GuitarSong> Rock = new(GuitarMixes.Rock), Dense = new(GuitarMixes.RockDense),
        Arpeggio = new(GuitarMixes.Arpeggio), Alone = new(GuitarMixes.GuitarAlone);
    private static readonly Lazy<Run> RockRun = new(() => Play(Rock.Value.With, new[] { "strip", "zone4" })),
        DenseRun = new(() => Play(Dense.Value.With, new[] { "strip", "zone4" }));

    /// <summary>
    /// 打楽器らしさ: 音の多い曲（1〜5 kHz がキックの包絡線から 20 dB 以内）では、目立ちが 6.5 dB でもキックにする。
    /// ベースの音（1〜5 kHz がずっと小さい）は今までどおり
    /// </summary>
    public static void TestDenseMixKickPercussiveness()
    {
        double dense = OnsetDetector.Percussiveness(1.0, -12, 6.5);
        double bass = OnsetDetector.Percussiveness(1.0, -30, 5.5);
        double bassProm = OnsetDetector.Percussiveness(1.0, -30, 6.5);
        T.Check(dense >= 0.5, $"dense mix: prominence 6.5 dB with 1-5 kHz 12 dB below the kick counts as a kick ({dense:F2} >= 0.5)");
        T.Check(bass == 0, $"bass note (1-5 kHz 30 dB below): prominence 5.5 dB stays 0 ({bass:F2})");
        T.Check(bassProm < 0.5, $"bass note (1-5 kHz 30 dB below): prominence 6.5 dB stays below the gate ({bassProm:F2})");
        double old = OnsetDetector.KickTune.DenseRelDb;
        try
        {
            OnsetDetector.KickTune.DenseRelDb = 0;
            double off = OnsetDetector.Percussiveness(1.0, -12, 6.5);
            T.Check(off < 0.5, $"without the dense-mix rule the same cue is not a kick ({off:F2} < 0.5)");
        }
        finally { OnsetDetector.KickTune.DenseRelDb = old; }
    }

    /// <summary>
    /// ひずんだギターを 8 分で弾き続ける曲でも、本物のキックの 9 割以上がキックの出来事になる
    /// （今までは「カチッ」がギターに埋もれて、キックの 5〜8 割をベースの音にしていた。きらめきの「キックで全体がふわっと」が消えていた）
    /// </summary>
    public static void TestKickRecallUnderGuitarWall()
    {
        foreach (var (s, r) in new[] { (Rock.Value, RockRun.Value), (Dense.Value, DenseRun.Value) })
        {
            var (rec, fake) = Kicks(s, r.Events);
            double old = OnsetDetector.KickTune.DenseRelDb;
            (double Recall, int Fake) off;
            try
            {
                OnsetDetector.KickTune.DenseRelDb = 0;
                var engine = new AudioEngine(GuitarMixes.Fs) { Settings = MusicTuning.EngineSettings(new RgbConfig { Mode = RgbModes.Music }) };
                var er = new EngineRun(engine, T0).Feed(s.With);
                off = Kicks(s, er.Events.Select(e => e with { T = e.T - T0 }).ToList());
            }
            finally { OnsetDetector.KickTune.DenseRelDb = old; }
            T.Info($"{s.Name}: kick recall {rec * 100:F0}% fake {fake} (without the dense-mix rule {off.Recall * 100:F0}% fake {off.Fake})");
            T.Check(rec >= 0.9, $"{s.Name}: at least 90% of the kicks are found under the guitar wall ({rec * 100:F0}%)");
            T.Check(fake <= off.Fake + 2, $"{s.Name}: no new false kicks ({fake} vs {off.Fake})");
            T.Check(off.Recall < rec - 0.2, $"{s.Name}: the dense-mix rule is what finds them ({off.Recall * 100:F0}% without it)");
        }
    }

    /// <summary>ベースとひずんだギターだけ（ドラムなし）では、キックが増えない（ベースの音をキックにしない）</summary>
    public static void TestBassAndGuitarWithoutDrumsAddNoKicks()
    {
        foreach (bool wall in new[] { true, false })
        {
            var buf = GuitarMixes.BassAndGuitar(wall);
            double Rate()
            {
                var engine = new AudioEngine(GuitarMixes.Fs) { Settings = MusicTuning.EngineSettings(new RgbConfig { Mode = RgbModes.Music }) };
                var er = new EngineRun(engine, T0).Feed(buf);
                return er.Events.Count(e => e.Kind == AudioEventKind.Kick && e.T - T0 >= 2) / 14.0;
            }
            double on = Rate(), old = OnsetDetector.KickTune.DenseRelDb, off;
            try { OnsetDetector.KickTune.DenseRelDb = 0; off = Rate(); }
            finally { OnsetDetector.KickTune.DenseRelDb = old; }
            T.Check(on <= off + 0.1, $"bass + distorted guitar ({(wall ? "8th wall" : "whole notes")}), no drums: kicks {on:F2}/s (without the dense-mix rule {off:F2}/s)");
        }
    }

    /// <summary>
    /// ギターだけの音（ドラムから離れた音）の半分以上で、ギターの光（色の帯）が 15 ミリ秒以内に出る。
    /// テープの粒の光り始めも、Tonal の出来事を出さないときより増える
    /// </summary>
    public static void TestGuitarOnsetsLight()
    {
        foreach (var s in new[] { Arpeggio.Value, Alone.Value, Rock.Value })
        {
            var r = ReferenceEquals(s, Rock.Value) ? RockRun.Value : Play(s.With, new[] { "strip" });
            var (share, lat, n) = GuitarSeen(s, r);
            Run off;
            bool old = OnsetDetector.EventTune.Tonal;
            try { OnsetDetector.EventTune.Tonal = false; off = Play(s.With, new[] { "strip" }); }
            finally { OnsetDetector.EventTune.Tonal = old; }
            double end = s.Sec - 1;
            double pst = ParticleStarts(r.Lanes[0], Skip, end), pstOff = ParticleStarts(off.Lanes[0], Skip, end);
            T.Info($"{s.Name}: guitar-only onsets {n}, lit {share * 100:F0}% (median {lat:F0} ms), sweeps {SweepRate(r):F2}/s | strip particle starts {pst:F1}/s (no Tonal {pstOff:F1}/s)");
            T.Check(share >= 0.5, $"{s.Name}: at least half of the guitar-only onsets get a guitar light ({share * 100:F0}%)");
            T.Check(lat <= 15, $"{s.Name}: the guitar light starts within 15 ms of the onset ({lat:F0} ms)");
            T.Check(off.Sweeps.Count == 0, $"{s.Name}: no guitar light without the Tonal events ({off.Sweeps.Count})");
            T.Check(pst > pstOff, $"{s.Name}: the strip shows more particle starts with the guitar light ({pst:F1}/s vs {pstOff:F1}/s)");
        }
    }

    /// <summary>ギターの音がない曲・せりふ・映画では、ギターの光がほとんど出ない（1 秒に 0.1 回まで。映画は 0）</summary>
    public static void TestNoGuitarLightWithoutGuitar()
    {
        foreach (var (name, buf, max) in new (string, Func<float[]>, double)[]
        {
            ("hiphop", () => MusicMixes.HipHop().Buf, 0.1), ("edm", () => MusicMixes.Edm().Buf, 0.1),
            ("dialogue", GuitarMixes.Dialogue, 0.1), ("film", GuitarMixes.Film, 0),
        })
        {
            var r = Play(buf(), new[] { "strip" });
            double rate = SweepRate(r);
            T.Check(rate <= max, $"{name}: guitar lights {rate:F2}/s (at most {max:F1}/s)");
        }
    }
}
