// ==================================================
// BeatGenreTests.cs - 拍のロックを、ジャンルごとの合成曲（前奏・本編・音の小さいところ・本編、72 秒）で確かめる。
//                     拍の AI は「本当の拍を返す代わり」「半分のテンポを返す代わり」「なし」の 3 通り。
//                     140 BPM より速い曲は 1 拍おきに光ること、テンポが行き来しないこと、光る拍が表と裏を行き来しないことも見る
// Dependencies: .NET 8 (MIT License)
// See CREDITS.txt for full license details.
// ==================================================

using ProFanController;

namespace LogicTests;

public static class BeatGenre
{
    public const double Seconds = 72, IntroEnd = 4, QuietFrom = 32, QuietTo = 40, MeasureFrom = 12;
    public const double T0 = 1000;

    /// <summary>1 曲の作り方。halfOk = 140 BPM 以下でも半分のテンポで光ってよい、doubleOk = 倍のテンポでもよい</summary>
    public sealed record Spec(string Name, double Bpm, string Kick, string Snare, string Hats, double Swing = 0, double JitterMs = 0,
        double DriftTo = 0, bool HalfOk = false, bool DoubleOk = false, double BackingBpm = 0, double KickAmp = 0.7, double SnareAmp = 0.4,
        double HatAmp = 0.06, bool MayStayUnlocked = false);

    public sealed record Song(Spec S, float[] Buf, List<double> Beats);

    public enum Ai { Oracle, Half, None }

    public static IEnumerable<Spec> Specs()
    {
        yield return new("house 128", 128, "x...x...x...x...", "....x.......x...", "..o...o...o...o.");
        yield return new("rock 120", 120, "x.......x.x.....", "....x.......x...", "x.x.x.x.x.x.x.x.");
        yield return new("hip-hop 90 swing", 90, "x......x..x.....", "....x.......x...", "x.x.x.x.x.x.x.x.", Swing: 0.33, HalfOk: true);
        yield return new("trap 140 half-time", 140, "x..........x....", "........x.......", "xxxxxxxxxxxxxxxx", HalfOk: true, BackingBpm: 70, HatAmp: 0.05);
        yield return new("drum & bass 174", 174, "x.........x.....", "....x.......x...", "x.x.x.x.x.x.x.x.");
        yield return new("reggaeton 95", 95, "x...x...x...x...", "...x..x....x..x.", "x.x.x.x.x.x.x.x.", HalfOk: true);
        yield return new("funk 105 syncopated", 105, "x..x..x...x..x..", "..g.x..g.g..x..g", "xxxxxxxxxxxxxxxx", HatAmp: 0.04, MayStayUnlocked: true);
        yield return new("live rock 116→124", 116, "x.......x.x.....", "....x.......x...", "x.x.x.x.x.x.x.x.", JitterMs: 10, DriftTo: 124, BackingBpm: 120);
        yield return new("fast rock 158 with a gap", 158, "x.......x.......x.......x.......", "....x.......x.......x...........", "x.x.x.x.x.x.x.x.x.x.x.x.x.x.....");
        yield return new("punk 184", 184, "x.......x.......", "....x.......x...", "x.x.x.x.x.x.x.x.");
        yield return new("metal double kick 150", 150, "xxxxxxxxxxxxxxxx", "....x.......x...", "x...x...x...x...", KickAmp: 0.45);
        yield return new("one-drop reggae 76", 76, "........x.......", "........x.......", "..x...x...x...x.", HalfOk: true, DoubleOk: true);
        yield return new("2-step garage 132", 132, "x.........x.x...", "....x.......x...", "..x...x...x...x.");
        yield return new("off-beat kicks 100", 100, "..x...x...x...x.", "....x.......x...", "x.x.x.x.x.x.x.x.");
        yield return new("ballad 76 no kick", 76, "................", "....x.......x...", "x.x.x.x.x.x.x.x.", HalfOk: true, DoubleOk: true, HatAmp: 0.05, MayStayUnlocked: true);
    }

    public static Song Make(Spec s, int fs = 48000, int seed = 1, bool kickClick = true)
    {
        var g = new SignalGen(fs, Seconds, seed);
        double start = 0.2;
        // ドラムは前奏で鳴らさず、音の小さいところで 1/10 にする（伴奏はそのまま）。拍の時刻は 1 本の並びのまま
        var beats = MusicBench.Pattern(g, s.Bpm, start, Seconds, s.Kick, s.Snare, s.Hats,
            s.Swing, s.JitterMs, s.DriftTo, seed, s.KickAmp, s.SnareAmp, s.HatAmp, kickClick);
        Scale(g.Buf, fs, 0, IntroEnd, 0);
        Scale(g.Buf, fs, QuietFrom, QuietTo, 0.1);
        MusicBench.Backing(g, s.BackingBpm > 0 ? s.BackingBpm : s.Bpm, start, Seconds);
        return new Song(s, g.Buf, beats);
    }

    /// <summary>[from, to) 秒の音を gain 倍にする（端は 50 ミリ秒でなめらかに）</summary>
    private static void Scale(float[] buf, int fs, double from, double to, double gain)
    {
        const double ramp = 0.05;
        int b = Math.Min(buf.Length, (int)((to + ramp) * fs));
        for (int i = Math.Max(0, (int)((from - ramp) * fs)); i < b; i++)
        {
            double t = i / (double)fs;
            double w = t < from ? (from - t) / ramp : t >= to ? (t - to) / ramp : 0;
            w = Math.Clamp(w, 0, 1);
            buf[i] = (float)(buf[i] * (w + (1 - w) * gain));
        }
    }

    /// <summary>140 BPM より速いと 1 拍おき（LockedHalveBpm）。曲の時刻 t の本当のテンポ</summary>
    public static double TrueBpm(Spec s, List<double> beats, double t)
    {
        int k = beats.BinarySearch(t);
        if (k < 0) k = ~k;
        k = Math.Clamp(k, 1, beats.Count - 1);
        return 60 / (beats[k] - beats[k - 1]);
    }

    public sealed record Result(string Name, Ai Ai, double Locked, double LockedQuiet, double WrongTempo, int OctaveSwitches,
        int Flashes, double OnBeat, double MedianAbsMs, int ParitySwitches, int Unlocks, string Shown);

    public static Result Run(Song song, Ai ai, BeatThis? model = null, bool diag = false)
    {
        var s = song.S;
        int fs = 48000;
        var engine = new AudioEngine(fs);
        double audioT = T0;
        var truth = song.Beats.Select(b => T0 + b).ToList();
        BeatAssist? assist = null;
        if (model is not null) assist = new BeatAssist(model, fs) { Inline = true };
        else if (ai != Ai.None)
        {
            var given = ai == Ai.Oracle ? truth : truth.Where((_, i) => i % 2 == 0).ToList();
            assist = new BeatAssist((_, n) =>
            {
                double end = audioT, startT = end - n / (double)BeatThis.SampleRate;
                return (given.Where(t => t >= startT && t <= end).Select(t => t - startT).ToList(), new List<double>());
            }, engine.AnalysisRate) { Inline = true };
        }
        if (assist is not null) engine.Assist = assist;
        // 調査用: 1 秒ごとの追跡の様子・追跡のログ・AI の結果と判断を出す
        var tr = engine.Tracker;
        double nextPrint = 1;
        if (diag)
        {
            tr.DiagLog = m => T.Info($"      [{audioT - T0,6:F2}] {m}");
            if (assist is not null)
                assist.Analyzed = r =>
                {
                    var bs = r.Beats.Where(b => b >= r.WindowEndT - 8).Select(b => $"{b - T0:F2}");
                    T.Info($"      [{audioT - T0,6:F2}] AI window end {r.WindowEndT - T0:F2}: {r.Beats.Count} beats, last {string.Join(" ", bs.TakeLast(6))}");
                };
        }
        int agreedSeen = 0, steeredSeen = 0;
        var run = new EngineRun(engine, T0).Feed(song.Buf, before: sec =>
        {
            audioT = T0 + sec + 0.01;
            if (!diag) return;
            if (assist is not null && (assist.Agreed != agreedSeen || assist.Steered != steeredSeen))
            {
                T.Info($"      [{sec,6:F2}] assist agreed {assist.Agreed} steered {assist.Steered}");
                agreedSeen = assist.Agreed; steeredSeen = assist.Steered;
            }
            if (sec < nextPrint) return;
            nextPrint += 1;
            var pb = tr.Published;
            double phaseMs = double.NaN;
            if (pb.HasTempo)
            {
                double at = pb.NextBeatAfter(T0 + sec - pb.Period);
                int k = truth.BinarySearch(at); if (k < 0) k = ~k;
                int best = k >= truth.Count || (k > 0 && at - truth[k - 1] < truth[k] - at) ? k - 1 : k;
                phaseMs = (at - truth[best]) * 1000;
            }
            T.Info($"{sec,5:F1}s true {TrueBpm(s, song.Beats, sec),6:F1} tracker {(tr.PeriodSec > 0 ? 60 / tr.PeriodSec : 0),6:F1} shown {pb.Bpm,6:F1} {(pb.Locked ? "L" : "-")} off {phaseMs,6:F0} ms " +
                   $"tempoConf {tr.TempoConfidence:F2} phaseConf {tr.PhaseConfidence:F2} conf {tr.Confidence:F2} {tr.Lock}");
        });
        string aiInfo = assist is null ? "" : $" ai runs {assist.Runs} agreed {assist.Agreed} steered {assist.Steered}";
        assist?.Dispose();

        int total = 0, locked = 0, quietTotal = 0, quietLocked = 0, tempoSeen = 0, wrong = 0, octave = 0, unlocks = 0;
        int lastClass = 0;
        bool wasLocked = false;
        var counts = new Dictionary<string, int>();
        for (int i = 0; i < run.Frames.Count; i++)
        {
            double sec = run.Frames[i].T - T0;
            if (sec < MeasureFrom) continue;
            var b = run.Beats[i];
            bool quiet = sec >= QuietFrom && sec < QuietTo;
            total++;
            if (quiet) quietTotal++;
            if (wasLocked && !b.Locked) unlocks++;
            wasLocked = b.Locked;
            if (!b.Locked) continue;
            locked++;
            if (quiet) quietLocked++;
            // 音の小さいところと、そのあと 4 秒は、テンポの正しさを数えない（つかみ直している途中）
            if (sec >= QuietFrom && sec < QuietTo + 4) continue;
            double bpm = TrueBpm(s, song.Beats, sec);
            double r = b.Bpm / bpm;
            int cls = Math.Abs(r - 1) <= 0.03 ? 1 : Math.Abs(r - 0.5) <= 0.015 ? 2 : Math.Abs(r - 2) <= 0.06 ? 3 : Math.Abs(r - 0.25) <= 0.008 ? 4 : 9;
            string name = cls switch { 1 => "x1", 2 => "x1/2", 3 => "x2", 4 => "x1/4", _ => "wrong" };
            counts[name] = counts.GetValueOrDefault(name) + 1;
            tempoSeen++;
            bool ok = bpm > BeatAssist.HalveAboveBpm + 2 ? cls == 2
                : bpm > BeatAssist.HalveAboveBpm - 2 ? cls is 1 or 2
                : cls == 1 || (s.HalfOk && cls == 2) || (s.DoubleOk && cls == 3);
            if (!ok) wrong++;
            if (lastClass != 0 && cls != lastClass && cls is 1 or 2 or 3 && lastClass is 1 or 2 or 3) octave++;
            if (cls is 1 or 2 or 3) lastClass = cls;
        }

        // 光る拍（ロック中に拍の頭をまたいだ時刻）と、いちばん近い本当の拍
        var errs = new List<double>();
        int parity = -1, paritySwitches = 0;
        for (int i = 1; i < run.Frames.Count; i++)
        {
            var b = run.Beats[i];
            double t0 = run.Frames[i - 1].T, t1 = run.Frames[i].T;
            if (t1 - T0 < MeasureFrom || !b.Locked || !b.Crossed(t0, t1)) continue;
            double beat = b.NextBeatAfter(t0);
            int k = truth.BinarySearch(beat);
            if (k < 0) k = ~k;
            int best = k >= truth.Count || (k > 0 && beat - truth[k - 1] < truth[k] - beat) ? k - 1 : k;
            errs.Add((beat - truth[best]) * 1000);
            // 1 拍おきで光っているとき: 表（偶数）か裏（奇数）か。行き来した回数を数える
            double bpm = TrueBpm(s, song.Beats, beat - T0);
            if (Math.Abs(b.Bpm / bpm - 0.5) <= 0.015 && Math.Abs(errs[^1]) <= 80)
            {
                int p = best & 1;
                if (parity >= 0 && p != parity) paritySwitches++;
                parity = p;
            }
        }
        double Med(IEnumerable<double> xs) { var a = xs.OrderBy(x => x).ToArray(); return a.Length == 0 ? double.NaN : a[a.Length / 2]; }
        string shown = string.Join(" ", counts.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key}:{kv.Value * 100 / Math.Max(1, tempoSeen)}%")) + aiInfo;
        return new Result(s.Name, ai, total == 0 ? 0 : locked / (double)total, quietTotal == 0 ? 0 : quietLocked / (double)quietTotal,
            tempoSeen == 0 ? 0 : wrong / (double)tempoSeen, octave, errs.Count,
            errs.Count == 0 ? 0 : errs.Count(e => Math.Abs(e) <= 50) / (double)errs.Count, Med(errs.Select(Math.Abs)), paritySwitches, unlocks, shown);
    }

    public static string Format(Result r) =>
        $"{r.Name,-26} {r.Ai,-6} locked {r.Locked * 100,5:F1}% (quiet {r.LockedQuiet * 100,5:F1}%)  unlocks {r.Unlocks,2}  " +
        $"wrong tempo {r.WrongTempo * 100,5:F1}%  octave switches {r.OctaveSwitches,2}  flashes {r.Flashes,3}  on-beat {r.OnBeat * 100,5:F1}%  " +
        $"|err| {r.MedianAbsMs,5:F1} ms  parity switches {r.ParitySwitches,2}  [{r.Shown}]";
}

public static class BeatGenreTests
{
    /// <summary>ジャンル別に計測し、安定して追える曲と間引きの境目での回帰を検出する。</summary>
    public static void TestGenreBeatLock()
    {
        foreach (var spec in BeatGenre.Specs())
        {
            var song = BeatGenre.Make(spec);
            foreach (var ai in new[] { BeatGenre.Ai.Oracle, BeatGenre.Ai.Half, BeatGenre.Ai.None })
            {
                var result = BeatGenre.Run(song, ai);
                T.Info(BeatGenre.Format(result));
                if (spec.Name is "house 128" or "rock 120" or "2-step garage 132" or "off-beat kicks 100" or "reggaeton 95")
                    T.Check(result.Locked >= 0.95 && result.OnBeat >= 0.95 && result.WrongTempo <= 0.02,
                        $"{spec.Name} ({ai}): sustained lock, correct tempo and on-beat flashes");
                if (spec.Name is "fast rock 158 with a gap" or "punk 184")
                    T.Check(result.Locked >= 0.95 && result.OnBeat >= 0.95 && result.WrongTempo <= 0.02 && result.ParitySwitches == 0,
                        $"{spec.Name} ({ai}): keep the same alternate beats across the quiet passage");
                if (spec.Name.StartsWith("drum & bass") && ai != BeatGenre.Ai.None)
                    T.Check(result.Locked >= 0.95 && result.OnBeat >= 0.95 && result.ParitySwitches == 0,
                        $"{spec.Name} ({ai}): syncopated kicks do not pull the grid off the AI beats");
                if (spec.Name == "funk 105 syncopated" && ai != BeatGenre.Ai.None)
                    T.Check(result.Locked >= 0.55 && result.OnBeat >= 0.95 && result.WrongTempo <= 0.02,
                        $"{spec.Name} ({ai}): the kick spacing does not bring back the tempo the AI rejected");
                if (spec.Name == "trap 140 half-time" && ai != BeatGenre.Ai.None)
                    T.Check(result.Locked >= 0.95 && result.OnBeat >= 0.95 && result.OctaveSwitches <= 1 && result.WrongTempo <= 0.02,
                        $"{spec.Name} ({ai}): keep a consistent pulse near the halving threshold");
            }
        }
    }

    /// <summary>調査用: 環境変数 BEAT_GENRE_DIAG に曲の名前の一部（BEAT_GENRE_AI に Oracle / Half / None）を入れると、途中経過を出す</summary>
    public static void TestGenreDiag()
    {
        string? want = Environment.GetEnvironmentVariable("BEAT_GENRE_DIAG");
        if (string.IsNullOrEmpty(want)) { T.Skip("set BEAT_GENRE_DIAG"); return; }
        if (Environment.GetEnvironmentVariable("BEAT_TUNE") is { } tune) BeatTuneSweepTests.Apply(tune);
        var ai = Enum.TryParse<BeatGenre.Ai>(Environment.GetEnvironmentVariable("BEAT_GENRE_AI"), true, out var a) ? a : BeatGenre.Ai.Oracle;
        foreach (var spec in BeatGenre.Specs().Where(x => x.Name.Contains(want, StringComparison.OrdinalIgnoreCase)))
        {
            T.Info($"--- {spec.Name} ({ai})");
            T.Info(BeatGenre.Format(BeatGenre.Run(BeatGenre.Make(spec), ai, diag: true)));
        }
    }

    /// <summary>調査用: 環境変数 BEAT_GENRE_REAL=1 のとき、本物の拍の AI で同じ曲を測る</summary>
    public static void TestGenreBeatLockRealAi()
    {
        if (Environment.GetEnvironmentVariable("BEAT_GENRE_REAL") != "1") { T.Skip("set BEAT_GENRE_REAL=1"); return; }
        using var model = BeatThis.TryCreate(out var why);
        if (model is null) { T.Skip($"no beat AI model: {why}"); return; }
        foreach (var spec in BeatGenre.Specs())
            T.Info(BeatGenre.Format(BeatGenre.Run(BeatGenre.Make(spec), BeatGenre.Ai.Oracle, model)) + "  (real AI)");
    }

    public static void TestOffbeatWithoutKickClick()
    {
        var spec = BeatGenre.Specs().Single(s => s.Name == "off-beat kicks 100");
        var result = BeatGenre.Run(BeatGenre.Make(spec, kickClick: false), BeatGenre.Ai.Oracle);
        T.Info(BeatGenre.Format(result));
        T.Check(result.Locked >= 0.95 && result.OnBeat >= 0.95, "off-beat kicks without a click preserve the snare phase");
    }

    public static void TestHalfTimeAgreementNeedsTempoAndPhase()
    {
        foreach (var (bpm, offset, expectedSteers) in new[] { (139.9, 0.0, 0), (139.9, 0.5, 1), (135.0, 0.0, 1) })
        {
            const double now = 100;
            double period = 60 / bpm;
            var tracker = new BeatTracker(100);
            tracker.Process(1, 1, 1, true, true, now, 1);
            tracker.Steer(2 * period, now + offset * period);
            using var assist = new BeatAssist((_, _) => (new(), new()), 48000);
            for (int i = 0; i < 2; i++)
            {
                // ほとんど同じ音の結果が続けて届いても、食い違いは 1 回と数えるので、間（10 拍）をあける
                double end = now + 10 * i * period;
                var beats = Enumerable.Range(0, 41).Select(k => end - (40 - k) * period).ToList();
                assist.Deliver(new BeatAssist.Result(beats, new(), end, 0), assist.Generation);
                assist.Tick(end, tracker, true);
            }
            T.Check(assist.Steered == expectedSteers, $"{bpm} BPM, offset {offset}: {assist.Steered} corrections, expected {expectedSteers}");
        }
    }
}
