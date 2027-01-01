// ==================================================
// BeatFlashTests.cs - 「ビートで色替え」が拍（つかめないときはキック）だけで光ることの確かめ
//   （合成の分析結果を手で渡して描く。録音で測るのは BeatFlashBench）
// Dependencies: .NET 8 (MIT License)
// See CREDITS.txt for full license details.
// ==================================================

using ProFanController;

namespace LogicTests;

public static class BeatFlashTests
{
    private const double Fps = 60, Period = 0.5, T0 = 1.0;

    /// <summary>描いた結果（コマの時刻と、LED のいちばん明るい成分の最大）</summary>
    private sealed record Trace(List<double> T, List<float> B)
    {
        /// <summary>明るさが 1 コマで minRise 以上上がった時刻（続けて上がったコマは 1 つにまとめる）</summary>
        public List<double> Rises(double from, double minRise = 0.04)
        {
            var list = new List<double>();
            for (int i = 1; i < B.Count; i++)
            {
                if (T[i] < from || B[i] - B[i - 1] < minRise) continue;
                if (list.Count > 0 && T[i] - list[^1] < 0.06) continue;
                list.Add(T[i]);
            }
            return list;
        }

        /// <summary>時刻 t から 0.1 秒の間のいちばん明るい値</summary>
        public float PeakAfter(double t)
        {
            float m = 0;
            for (int i = 0; i < T.Count; i++) if (T[i] >= t - 1e-9 && T[i] < t + 0.1) m = Math.Max(m, B[i]);
            return m;
        }
    }

    /// <summary>
    /// 光り方 style を、合成の分析結果で 1 秒〜end 秒まで 60 コマ／秒で描く。
    /// beat = テンポ（null ならつかめていない）、bass = 時刻 → 低音の強さ、events = 鳴った出来事（そのコマで届く）
    /// </summary>
    private static Trace Run(string style, BeatState? beat, Func<double, float> bass, IReadOnlyList<AudioEvent> events, double end = 7,
        Func<ResolvedMusic, ResolvedMusic>? tweak = null)
    {
        var cfg = new RgbConfig { Mode = RgbModes.Music, Brightness = 100, Gamma = false, StaticColor = "#6A00FF" };
        var m = MusicTuning.Resolve(cfg);
        if (tweak is not null) m = tweak(m);
        var dev = new RgbDevice(2, "Strip", 10, 4, null, "HID: x");
        var r = new DeviceRenderer(dev);
        var input = new RenderInput { Cfg = cfg, Music = m, Device = new RgbDeviceSettings { Name = dev.Name } };
        input.Frame.GateOpen = true;
        input.Frame.Activity = 1;
        // 音は鳴っている（デジタルの無音の中の予測の拍では光らないため）
        input.Frame.RmsDb = -20;
        var output = new Rgb[dev.LedCount];
        var tr = new Trace(new List<double>(), new List<float>());
        double last = double.NaN;
        int next = 0;
        for (int k = 0; ; k++)
        {
            double t = T0 + k / Fps;
            if (t > end) break;
            input.T = input.TEval = t;
            input.TPrevEval = double.IsNaN(last) ? t : last;
            input.Dt = double.IsNaN(last) ? 0 : t - last;
            input.Frame.T = t;
            input.Frame.BassE = input.Frame.Bass = bass(t);
            input.Frame.LoudVU = 0.5f;
            input.Beat = beat ?? BeatState.None;
            input.Events.Clear();
            while (next < events.Count && events[next].T <= t) input.Events.Add(events[next++]);
            r.Render(input, output);
            float b = 0;
            foreach (var c in r.LastLight) b = Math.Max(b, c.MaxChannel);
            tr.T.Add(t);
            tr.B.Add(b);
            last = t;
        }
        return tr;
    }

    /// <summary>120 BPM（1 拍 0.5 秒）。1 秒が 0 拍目 = 小節の頭</summary>
    private static BeatState Locked120 => new(Period, T0, 0, 1.0, true, 0);

    /// <summary>8 分音符ごとのベース（0.25 秒ごとに 0.9 まで上がって 0.08 秒で下がる）</summary>
    private static float EighthBass(double t)
    {
        double x = (t - T0) % 0.25;
        return (float)(0.9 * Math.Exp(-x / 0.08));
    }

    private static double Nearest(IEnumerable<double> xs, double t) => xs.Select(x => Math.Abs(x - t)).DefaultIfEmpty(double.PositiveInfinity).Min();

    /// <summary>
    /// 曲が変わった（AudioEngine.NewSong）: 覚えている前の曲のテンポを忘れ、拍の並びを確かめる（拍の並びを「前の曲のもの」とし、確かめる間はロックしていないことにする）。
    /// 同じ音が続くなら（拍が続いている曲がつながったアルバム・DJ ミックスなど）、続く 3 拍で確かめて、ロックも拍の並びもそのまま使う。
    /// BeatTracker.Reset（取り込み直しなど）では、覚えているテンポも忘れる
    /// </summary>
    public static void TestNewSongForgetsTempoMemory()
    {
        var mem = typeof(BeatTracker).GetField("_memPeriod", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var g = new SignalGen(48000, 16, seed: 120);
        g.Loop(120, 0.2, 16, hats: true);
        var e = new AudioEngine(48000);
        var run = new EngineRun(e).Feed(g.Buf, 0, 12);
        double before = (double)mem.GetValue(e.Tracker)!;
        var old = run.Beats[^1];
        int steers = e.Tracker.SteerCount;
        T.Check(before > 0 && old.Locked, $"120 BPM loop: locked and the tempo is remembered (memory {before:F1} frames)");
        e.NewSong();
        run.Feed(g.Buf, 12, 12.2);
        T.Check((double)mem.GetValue(e.Tracker)! == 0, "NewSong: the remembered tempo is forgotten");
        T.Check(e.Tracker.Lock == BeatLock.Unlocked && e.Tracker.GridStale && run.Beats[^1].Stale && !run.Beats[^1].Locked,
            $"NewSong: while the grid is checked, it is not trusted (lock {e.Tracker.Lock}, stale {e.Tracker.GridStale})");
        run.Feed(g.Buf, 12.2, 16);
        int from = run.Frames.FindIndex(f => f.T >= run.At(12.2));
        int relock = from < 0 ? -1 : run.Locks.FindIndex(from, l => l == BeatLock.Locked);
        double relockSec = relock < 0 ? double.NaN : run.Frames[relock].T - run.At(12);
        var now = run.Beats[^1];
        // 同じ並びのまま（拍の時刻が前の並びの延長から 20 ms 以内）
        double drift = (now.LastBeatT - old.LastBeatT) / old.Period;
        drift = Math.Abs(drift - Math.Round(drift)) * old.Period;
        T.Check(relock >= 0 && relockSec < 2.5 && !now.Stale && now.Locked && drift < 0.02 && e.Tracker.SteerCount == steers,
            $"same music after NewSong: the lock comes back on the same grid after the check ({relockSec:F1} s, grid moved {drift * 1000:F0} ms, stale {now.Stale})");
        e.Tracker.Reset();
        T.Check((double)mem.GetValue(e.Tracker)! == 0 && !e.Tracker.GridStale, "BeatTracker.Reset: the remembered tempo is forgotten too (and the grid is not stale)");
    }

    /// <summary>
    /// 曲が変わった（NewSong）とき、拍の並びがそのまま続いてロックし続けても、そのテンポを覚え直さない（ロックが一度外れるか、
    /// MemHoldSec 秒たつまで）。覚え直すと、曲が変わった合図の効き目がなくなる
    /// </summary>
    public static void TestNewSongDoesNotRememberOldTempoAgain()
    {
        var mem = typeof(BeatTracker).GetField("_memPeriod", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var g = new SignalGen(48000, 30, seed: 121);
        g.Loop(120, 0.2, 30, hats: true);
        var e = new AudioEngine(48000);
        var run = new EngineRun(e).Feed(g.Buf, 0, 12);
        T.Check((double)mem.GetValue(e.Tracker)! > 0 && run.Beats[^1].Locked, "120 BPM loop: locked and the tempo is remembered");
        e.NewSong();
        run.Feed(g.Buf, 12, 22);
        T.Check((double)mem.GetValue(e.Tracker)! == 0 && run.Beats[^1].Locked,
            $"NewSong: still locked 10 s later, but the tempo is not remembered again (memory {(double)mem.GetValue(e.Tracker)!:F1})");
        double saved = BeatTracker.Tune.MemHoldSec;
        try
        {
            BeatTracker.Tune.MemHoldSec = 3;
            e.NewSong();
            run.Feed(g.Buf, 22, 30);
            T.Check((double)mem.GetValue(e.Tracker)! > 0, "NewSong: after MemHoldSec, a lock that keeps going is remembered again");
        }
        finally { BeatTracker.Tune.MemHoldSec = saved; }
    }

    /// <summary>
    /// 曲名がちらついて NewSong が何度も届いても（0.5 秒ごと）、新しい曲のテンポでロックできる
    /// （前の知らせから SongMinGapSec 秒たっていなければ、探し直さない。探し直すたびに立ち上がりの記録を捨てると、テンポを求められなかった）
    /// </summary>
    public static void TestRepeatedNewSongStillLocks()
    {
        var g = new SignalGen(48000, 30, seed: 123);
        g.Loop(120, 0.2, 12, hats: true);
        g.Loop(96, 12.17, 30, hats: true);
        var e = new AudioEngine(48000);
        var run = new EngineRun(e).Feed(g.Buf, 0, 12.5);
        for (double t = 12.5; t < 24; t += 0.5)
        {
            e.NewSong();
            run.Feed(g.Buf, t, t + 0.5);
        }
        run.Feed(g.Buf, 24, 30);
        var end = run.Beats[^1];
        T.Check(end.Locked && !end.Stale && Math.Abs(end.Period / 0.625 - 1) < 0.03,
            $"NewSong every 0.5 s for 11.5 s: locked on the new song anyway ({60 / end.Period:F1} BPM, locked {end.Locked}, stale {end.Stale})");
    }

    /// <summary>
    /// 曲が変わった（SongChanged）あとに音が止まり、拍の並びを忘れた（無音 4 秒）: 公開している値も「前の曲の拍の並び」でなくなる
    /// </summary>
    public static void TestStaleClearsAfterSilence()
    {
        var g = new SignalGen(48000, 20, seed: 124);
        g.Loop(120, 0.2, 12, hats: true);
        var e = new AudioEngine(48000);
        var run = new EngineRun(e).Feed(g.Buf, 0, 12);
        e.Tracker.SongChanged();
        T.Check(e.Tracker.GridStale, "SongChanged while locked: the grid is the old song's");
        run.Feed(g.Buf, 12, 20);
        var b = run.Beats[^1];
        T.Check(!e.Tracker.GridStale && !b.Stale && !b.Locked && b.Confidence == 0,
            $"8 s of silence: the grid is forgotten and not published as stale (stale {b.Stale}, tracker {e.Tracker.GridStale})");
    }

    /// <summary>
    /// 遅いデバイス用の光り方（c.Slow）は、つかめていなくても予測した拍で光るが、拍の並びが前の曲のもの（GridStale）の間は光らない
    /// </summary>
    public static void TestSlowDeviceDoesNotFlashOnStaleGrid()
    {
        foreach (bool stale in new[] { false, true })
        {
            var d = new BeatDriver();
            var c = FlashContext(reduce: false);
            c.Slow = true;
            c.Beat = new BeatState(0.5, 1.0, 0, 0.8, false, 0) { Stale = stale };
            c.HasTempo = true;
            c.Locked = false;
            c.GridStale = stale;
            c.Conf = 0.8f;
            c.Period = 0.5;
            double v = d.FlashAt(c, 1.01);
            if (stale) T.Check(v == 0, $"slow device, stale grid: no flash on the predicted beat ({v:F2})");
            else T.Check(v > 0.5, $"slow device, unlocked grid of this song: flashes on the predicted beat ({v:F2})");
        }
    }

    /// <summary>
    /// 曲間なしで別のテンポの曲に変わり、少し遅れて NewSong が届いた: 前の曲の拍の並びは使わず（GridStale）、
    /// 新しい曲のテンポと拍の位置で又ロックする（前の曲の並びのまま光り続けない）
    /// </summary>
    public static void TestSongChangeLocksOnTheNewSong()
    {
        var g = new SignalGen(48000, 30, seed: 122);
        g.Loop(120, 0.2, 12, hats: true);
        // 次の曲: 96 BPM、拍の位置も前の並びの延長からずらす
        g.Loop(96, 12.17, 30, hats: true);
        var newKicks = g.KickTimes.Where(t => t >= 12.1).ToList();
        foreach (bool reverify in new[] { true, false })
        {
            bool saved = BeatTracker.Tune.SongReverify;
            try
            {
                BeatTracker.Tune.SongReverify = reverify;
                var e = new AudioEngine(48000);
                var run = new EngineRun(e).Feed(g.Buf, 0, 13);
                T.Check(!reverify || run.Beats[^1].Locked, "120 BPM: locked (still on the old grid 1 s after the change)");
                e.NewSong();
                run.Feed(g.Buf, 13, 13.1);
                if (reverify) T.Check(e.Tracker.Lock == BeatLock.Unlocked && run.Beats[^1].Stale && !run.Beats[^1].Locked, "NewSong: the old grid is not trusted any more (unlocked, stale)");
                run.Feed(g.Buf, 13.1, 30);
                // 新しい曲のテンポ（±3%）で、拍の頭がキックから 40 ms 以内でロックした最初の時刻
                double first = double.NaN;
                for (int i = 0; i < run.Frames.Count; i++)
                {
                    double s = run.Frames[i].T - run.T0;
                    var b = run.Beats[i];
                    if (s < 13 || run.Locks[i] != BeatLock.Locked || Math.Abs(b.Period / 0.625 - 1) > 0.03) continue;
                    double off = newKicks.Min(k => { double x = (run.At(k) - b.LastBeatT) / b.Period; return Math.Abs(x - Math.Round(x)) * b.Period; });
                    if (off < 0.04) { first = s - 12.17; break; }
                }
                var end = run.Beats[^1];
                bool onNew = Math.Abs(end.Period / 0.625 - 1) < 0.03 && end.Locked && !end.Stale;
                if (reverify)
                    T.Check(!double.IsNaN(first) && first < 9 && onNew,
                        $"after the change, locked on the new song's tempo and beat {first:F1} s after the change (end {60 / end.Period:F1} BPM, stale {end.Stale})");
                else T.Info($"SongReverify off: locked on the new song {first:F1} s after the change (end {60 / end.Period:F1} BPM)");
            }
            finally { BeatTracker.Tune.SongReverify = saved; }
        }
    }

    // ---- BeatFlash を直接動かす確かめ（1 コマずつ、出来事と拍の頭を手で渡す）

    private static EffectContext FlashContext(bool reduce) => new()
    {
        Music = ResolvedMusic.Default with { TempoMode = TempoModes.Auto, ReduceFlashing = reduce, FlashAmp = 1 },
        Gamma = false,
        // 音は鳴っている（デジタルの無音の中の予測の拍では光らないため）
        Frame = new AudioFrame { RmsDb = -20 },
    };

}
