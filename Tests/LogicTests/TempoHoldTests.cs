// テンポの確かさ: 拍の AI が今の並びを確かめている間は、キックのない間奏でも確かさが下がらず、曲が止まれば外れるか。
// 曲の記憶に、表の拍と裏の拍が混ざらないか
using ProFanController;

namespace LogicTests;

public static class TempoHoldTests
{
    private const double Start = 1000;

    /// <summary>合成の曲を流す。ai(a, b) は、その間の拍の時刻（曲の頭からの秒）。返すのは時刻ごとのロックと確かさ</summary>
    private static List<(double T, bool Locked, double Conf)> Play(SignalGen g, Func<double, double, IEnumerable<double>>? ai)
    {
        var e = new AudioEngine(g.Fs);
        double now = 0;
        BeatAssist? assist = null;
        if (ai is not null)
        {
            assist = new BeatAssist((_, n) =>
            {
                double from = now - n / (double)BeatThis.SampleRate;
                return (ai(from, now).Select(t => t - from).ToList(), new List<double>());
            }, e.AnalysisRate) { Inline = true };
            e.Assist = assist;
        }
        var run = new List<(double, bool, double)>();
        new EngineRun(e, Start).Feed(g.Buf, before: s =>
        {
            now = s + 0.01;
            var b = e.Beat;
            run.Add((s, b.Locked, b.Confidence));
        });
        assist?.Dispose();
        return run;
    }

    /// <summary>120 BPM の曲の 20〜34 秒が、キックもスネアもない間奏（パッドと小さな 8 分のハイハット）</summary>
    private static SignalGen SongWithBreak()
    {
        var g = new SignalGen(48000, 50, seed: 71);
        g.DenseMix(120, 0, 20);
        g.PadChord(20, 34, new[] { 220.0, 277.2, 329.6 }, amp: 0.08);
        for (double t = 20; t < 33.9; t += 0.25) g.Hat(t, 0.05);
        g.DenseMix(120, 34, 50);
        return g;
    }

    public static void TestConfidenceHoldsThroughABreak()
    {
        var beats = Enumerable.Range(0, 100).Select(i => i * 0.5).ToList();
        var with = Play(SongWithBreak(), (a, b) => beats.Where(t => t >= a && t <= b));
        var without = Play(SongWithBreak(), null);
        double Low(List<(double T, bool Locked, double Conf)> r) => r.Where(x => x.T >= 12 && x.T < 49).Min(x => x.Locked ? x.Conf : 0);
        T.Info($"lowest confidence 12-49 s: {Low(with):F2} with the beat AI, {Low(without):F2} without");
        T.Check(Low(with) >= 0.85, $"the confidence stays high through a break without kicks ({Low(with):F2})");
        T.Check(Low(without) < 0.5, $"the break is hard enough to matter ({Low(without):F2} without the AI)");
    }

    /// <summary>曲が 20 秒で止まり、拍のない音だけになる: AI が拍を返さなくなれば、AI が確かめたばかりでも外れる</summary>
    public static void TestLockEndsWhenTheSongEnds()
    {
        var g = new SignalGen(48000, 44, seed: 72);
        g.DenseMix(120, 0, 20);
        var rnd = new Random(72);
        for (double t = 20.4; t < 43;)
        {
            // 話し声のように、長さも間もばらばらの声
            double len = 0.12 + 0.35 * rnd.NextDouble();
            g.VocalTone(t, t + len, new[] { 120 + 90 * rnd.NextDouble() }, len, amp: 0.2);
            t += len + 0.04 + 0.4 * rnd.NextDouble() * rnd.NextDouble();
        }
        var beats = Enumerable.Range(0, 40).Select(i => i * 0.5).ToList();
        var r = Play(g, (a, b) => beats.Where(t => t >= a && t <= b));
        double last = r.Where(x => x.Locked).Select(x => x.T).DefaultIfEmpty(0).Max();
        T.Info($"the song ends at 20 s, last locked at {last:F1} s");
        T.Check(r.Where(x => x.T > 12 && x.T < 19.5).All(x => x.Locked), "locked while the song plays");
        T.Check(last < 28, $"let go soon after the song ends ({last:F1} s)");
    }

    /// <summary>AI の拍は 20 ミリ秒刻み: 長い窓でも番号がずれず、1 本の並びとして読める</summary>
    public static void TestLongQuantizedGridFits()
    {
        foreach (double bpm in new[] { 97.3, 114, 128.5, 140.6, 157 })
        {
            double p = 60 / bpm;
            var b = Enumerable.Range(0, 40).Select(i => Math.Round((0.31 + i * p) / 0.02) * 0.02).ToList();
            var g = SongMemory.FitGrid(b);
            T.Check(g is { } q && Math.Abs(q.Period / p - 1) < 0.002, $"{bpm} BPM: {(g is { } h ? (60 / h.Period).ToString("F2") : "no grid")}");
        }
    }

    /// <summary>窓ごとに AI が表と裏を入れ替えても、覚える拍は片方だけ</summary>
    public static void TestMemoryKeepsOneSide()
    {
        const double p = 0.42;
        var list = new List<double>();
        for (int w = 0; w < 8; w++)
        {
            double from = w * 15, half = w % 2 == 1 ? p / 2 : 0;
            var add = Enumerable.Range(0, 400).Select(i => i * p + half).Where(t => t >= from && t < from + 16.5).ToList();
            SongMemory.Fill(list, add, SongMemory.SideShift(list, add));
        }
        var gaps = list.Zip(list.Skip(1), (a, b) => b - a).ToList();
        T.Info($"{list.Count} beats, gaps {gaps.Min():F3}-{gaps.Max():F3} s (beat {p:F3} s)");
        T.Check(gaps.Min() > 0.9 * p && gaps.Max() < 1.1 * p, "every gap is one beat");
        // もう 1 回、半拍ずれた拍で聴いても増えない
        int before = list.Count;
        var again = list.Select(t => t + p / 2).ToList();
        SongMemory.Fill(list, again, SongMemory.SideShift(list, again));
        T.Check(Math.Abs(list.Count - before) <= 1, $"a second play on the other side adds nothing ({before} -> {list.Count})");
    }

    /// <summary>前の版で覚えた、一部だけ倍のテンポになっている曲は使わない。そろっている曲・少し抜けのある曲は使う</summary>
    public static void TestMixedRecordIsNotUsed()
    {
        var clean = Enumerable.Range(0, 300).Select(i => (float)(i * 0.6)).ToList();
        var holes = clean.Where((_, i) => i % 17 != 0 && i is < 100 or > 120).ToList();
        var mixed = clean.Concat(Enumerable.Range(80, 60).Select(i => (float)(i * 0.6 + 0.3))).OrderBy(x => x).ToList();
        var mostly = clean.Concat(Enumerable.Range(40, 200).Select(i => (float)(i * 0.6 + 0.3))).OrderBy(x => x).ToList();
        T.Check(SongMemory.Consistent(clean), "a clean record is used");
        T.Check(SongMemory.Consistent(holes), "a record with holes is used");
        T.Check(!SongMemory.Consistent(mixed), "a record with a doubled part is not used");
        T.Check(!SongMemory.Consistent(mostly), "a record that is mostly doubled is not used");
    }

    // ---- 覚えた曲 ----

    /// <summary>話し声のように、長さも間もばらばらの声</summary>
    private static void Voice(SignalGen g, double from, double to, int seed)
    {
        var rnd = new Random(seed);
        for (double t = from; t < to;)
        {
            double len = 0.12 + 0.35 * rnd.NextDouble();
            g.VocalTone(t, t + len, new[] { 120 + 90 * rnd.NextDouble() }, len, amp: 0.2);
            t += len + 0.04 + 0.4 * rnd.NextDouble() * rnd.NextDouble();
        }
    }

    /// <summary>曲を覚えてから、もう一度 g を流す（stopAt 秒で、曲名の見張りが「止まった」と知らせる）。返すのは時刻ごとのロックと、最後の拍の時刻・周期</summary>
    private static List<(double T, bool Locked, double Last, double Period)> Recall(SignalGen first, SignalGen g,
        Func<double, double, IEnumerable<double>> aiFirst, Func<double, double, IEnumerable<double>> ai, double stopAt, out int recalled)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"zeph-hold-{Guid.NewGuid():N}");
        var run = new List<(double, bool, double, double)>();
        try
        {
            string key = SongMemory.KeyOf("synthetic");
            SongMemory One(SignalGen s, Func<double, double, IEnumerable<double>> beats, bool keep)
            {
                var e = new AudioEngine(s.Fs);
                double now = 0;
                var mem = new SongMemory(dir);
                using var assist = new BeatAssist((_, n) =>
                {
                    double from = now - n / (double)BeatThis.SampleRate;
                    return (beats(from, now).Select(t => t - from).ToList(), new List<double>());
                }, e.AnalysisRate) { Inline = true, Memory = mem };
                e.Assist = assist;
                mem.BeginSong(key);
                bool stopped = false;
                new EngineRun(e, Start).Feed(s.Buf, before: t =>
                {
                    now = t + 0.01;
                    if (keep && !stopped && t >= stopAt) { stopped = true; mem.BeginSong(null); }
                    var b = e.Beat;
                    if (keep) run.Add((t, b.Locked, b.LastBeatT - Start, b.Period));
                });
                if (!keep) mem.EndSong();
                return mem;
            }
            One(first, aiFirst, false);
            recalled = One(g, ai, true).Recalled;
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        return run;
    }

    /// <summary>覚えた曲の途中で止めて、話し声になる: 覚えた拍は時計だけで進むので、それで保ち続けない（止まったと知らされても、知らされなくても）</summary>
    public static void TestRememberedSongLetsGoWhenItStops()
    {
        SignalGen Song(double sec) { var s = new SignalGen(48000, sec, seed: 73); s.DenseMix(120, 0, sec); return s; }
        var all = Enumerable.Range(0, 200).Select(i => i * 0.5).ToList();
        foreach (bool told in new[] { true, false })
        {
            var g = new SignalGen(48000, 60, seed: 73);
            g.DenseMix(120, 0, 30);
            Voice(g, 30.4, 59, 74);
            var r = Recall(Song(70), g, (a, b) => all.Where(t => t >= a && t <= b), (a, b) => all.Where(t => t < 30 && t >= a && t <= b), told ? 31 : 1e9, out int recalled);
            double last = r.Where(x => x.Locked).Select(x => x.T).DefaultIfEmpty(0).Max();
            T.Info($"remembered song stops at 30 s ({(told ? "the title watcher says so" : "nobody says so")}): recalled {recalled}, last locked at {last:F1} s");
            T.Check(recalled == 1 && r.Where(x => x.T > 12 && x.T < 29.5).All(x => x.Locked), "locked while the remembered song plays");
            T.Check(last < 42, $"let go soon after the remembered song stops ({last:F1} s)");
        }
    }

    /// <summary>覚えた曲の途中へ飛ぶ: 覚えた拍の位置は合わなくなるので、鳴っている音の拍に合わせる</summary>
    public static void TestSeekInsideARememberedSong()
    {
        var song = new SignalGen(48000, 80, seed: 75);
        song.DenseMix(120, 0, 80);
        // 20 秒のところで、拍の位置が 0.15 秒ずれた所へ飛ぶ
        var g = new SignalGen(48000, 60, seed: 75);
        g.DenseMix(120, 0, 20);
        g.DenseMix(120, 20.15, 60);
        var all = Enumerable.Range(0, 200).Select(i => i * 0.5).ToList();
        var sought = all.Where(t => t < 20).Concat(all.Select(t => 20.15 + t)).ToList();
        var r = Recall(song, g, (a, b) => all.Where(t => t >= a && t <= b), (a, b) => sought.Where(t => t >= a && t <= b), 1e9, out int recalled);
        double On(double a, double b)
        {
            var x = r.Where(v => v.T >= a && v.T < b).ToList();
            return x.Count(v => v.Locked && Math.Abs((v.Last - 20.15) / 0.5 - Math.Round((v.Last - 20.15) / 0.5)) * 0.5 < 0.05) / (double)x.Count;
        }
        T.Info($"seek at 20 s: recalled {recalled}, on the new beat 24-32 s {On(24, 32):P0}, 32-59 s {On(32, 59):P0}");
        T.Check(recalled == 1 && On(32, 59) > 0.95, $"follows the music after the seek, not the remembered position ({On(32, 59):P0})");
    }

    /// <summary>曲の途中で 120 → 126 BPM になる（曲名は変わらない）: 前のテンポに留まらない</summary>
    public static void TestSmallTempoChangeIsFollowed()
    {
        var g = new SignalGen(48000, 60, seed: 76);
        g.DenseMix(120, 0, 30);
        g.DenseMix(126, 30, 60);
        double p2 = 60 / 126.0;
        var beats = Enumerable.Range(0, 60).Select(i => i * 0.5).Concat(Enumerable.Range(0, 64).Select(i => 30 + i * p2)).ToList();
        var e = new AudioEngine(g.Fs);
        double now = 0, followed = double.NaN;
        using var assist = new BeatAssist((_, n) =>
        {
            double from = now - n / (double)BeatThis.SampleRate;
            return (beats.Where(t => t >= from && t <= now).Select(t => t - from).ToList(), new List<double>());
        }, e.AnalysisRate) { Inline = true };
        e.Assist = assist;
        int late = 0, seen = 0;
        new EngineRun(e, Start).Feed(g.Buf, before: s =>
        {
            now = s + 0.01;
            var b = e.Beat;
            bool ok = b.Locked && Math.Abs(b.Period / p2 - 1) < 0.015;
            if (s > 30 && ok && double.IsNaN(followed)) followed = s;
            if (s < 40 || s > 59) return;
            seen++;
            double u = (b.LastBeatT - Start - 30) / p2;
            if (!ok || Math.Abs(u - Math.Round(u)) * p2 > 0.05) late++;
        });
        T.Info($"120 -> 126 BPM at 30 s: new tempo from {followed:F1} s, off 40-59 s {late / (double)seen:P0}");
        T.Check(followed < 40 && late < 0.05 * seen, $"the new tempo is followed ({followed:F1} s, off {late / (double)seen:P0})");
    }

    /// <summary>AI がところどころで拍の間の音を 1 つ余計に数えても、テンポが変わったとはみなさず、間奏を保つ</summary>
    public static void TestExtraBeatsAreNotATempoChange()
    {
        var beats = Enumerable.Range(0, 100).Select(i => i * 0.5).Concat(new[] { 20.25, 23.75, 27.25, 30.75, 34.25 }).OrderBy(x => x).ToList();
        var r = Play(SongWithBreak(), (a, b) => beats.Where(t => t >= a && t <= b));
        double low = r.Where(x => x.T >= 12 && x.T < 49).Min(x => x.Locked ? x.Conf : 0);
        T.Check(low >= 0.85, $"an extra beat now and then does not end the hold ({low:F2})");
    }

    /// <summary>140 BPM より速い曲で、AI がいつも裏拍を拍と言う: 覚えた並びを 1 拍おきにしても、キックの上の追跡を裏へ動かさない</summary>
    public static void TestFastRecallStaysOnTheKicks()
    {
        const double p = 60 / 160.0;
        SignalGen Song() { var s = new SignalGen(48000, 60, seed: 78); for (int k = 0; k * p < 59; k++) { s.Kick(k * p); s.Hat(k * p + p / 2, 0.1); } return s; }
        var off = Enumerable.Range(0, 300).Select(i => (i + 0.5) * p).ToList();
        IEnumerable<double> Ai(double a, double b) => off.Where(t => t >= a && t <= b);
        var r = Recall(Song(), Song(), Ai, Ai, 1e9, out int recalled).Where(x => x.T is > 15 and < 58).ToList();
        double on = r.Count(x => x.Locked && Math.Abs(x.Last / p - Math.Round(x.Last / p)) * p < 0.05) / (double)r.Count;
        T.Info($"160 BPM, off-beat AI: recalled {recalled}, on the kicks 15-58 s {on:P0}");
        T.Check(recalled == 1 && on > 0.95, $"the remembered off-beats do not move the lock ({on:P0})");
    }

    /// <summary>AI の拍が完全にそろっていれば（sure）、くし形のフィルターが迷っていても、2 回で確かめられた並びとして保つ</summary>
    public static void TestSureAiBeatsProveTheGrid()
    {
        foreach (bool sure in new[] { true, false })
        {
            var tracker = new BeatTracker(100);
            var rnd = new Random(77);
            bool held = false;
            for (int i = 0; i < 2500; i++)
            {
                double t = i / 100.0;
                // 低い音が、ばらばらの時刻に鳴る（くし形のフィルターには、一定のテンポが聞こえない）
                bool hit = rnd.NextDouble() < 0.04;
                double x = hit ? 0.5 + 0.5 * rnd.NextDouble() : 0;
                tracker.Process(x, x, 0, hit, true, t, 1);
                if (i == 1000) tracker.Steer(0.5, t, tempoUntil: t + 8, sure: sure);
                if (i is 1150 or 1400 or 1900) tracker.AiConfirmed(t + 17, periodSec: 0.5, sure: sure);
                if (i == 2400) held = tracker.Lock != BeatLock.Unlocked && tracker.Published.Confidence >= 0.85;
            }
            T.Check(held == sure, sure ? "even AI beats keep the confidence up" : "ordinary AI results alone do not");
        }
    }

    /// <summary>曲が変わったあと、最初に AI に頼むのは、新しい曲の拍が足りてから（早すぎる結果は捨てられ、合わせるのが遅れる）</summary>
    public static void TestFirstRequestAfterASongChangeIsUsable()
    {
        var times = new List<double>();
        double now = 0;
        using var assist = new BeatAssist((_, _) => { times.Add(now); return (new(), new()); }, 48000) { Inline = true };
        var tracker = new BeatTracker(100);
        var chunk = new float[480];
        for (int i = 0; i < 4000; i++)
        {
            now = i / 100.0;
            assist.Push(chunk, now);
            tracker.Process(0, 0, 0, false, true, now, 1);
            if (i == 2000) assist.SongChanged(now);
            assist.Tick(now, tracker, true);
        }
        double first = times.First(t => t >= 20);
        T.Info($"requests: {string.Join(" ", times.Select(t => t.ToString("F1")))}");
        T.Check(first >= 27.9 && first < 28.3, $"the first request after the change at 20 s comes at {first:F1} s");
    }

    /// <summary>規則的に 8 拍に 1 つ抜けた曲・途中で 130 → 80 BPM になる曲も使う。倍のテンポで数えた窓は、そろった拍の間に入らない</summary>
    public static void TestConsistentRecordsAreKept()
    {
        var holes = Enumerable.Range(0, 300).Where(i => i % 8 != 3).Select(i => (float)(i * 0.5)).ToList();
        T.Check(SongMemory.Consistent(holes), "one beat missing in every eight is used");
        var change = Enumerable.Range(0, 120).Select(i => (float)(i * 60 / 130.0)).ToList();
        change.AddRange(Enumerable.Range(1, 80).Select(i => (float)(change[119] + i * 0.75)));
        T.Check(SongMemory.Consistent(change), "a change from 130 to 80 BPM is used");
        var clean = Enumerable.Range(0, 200).Select(i => i * 0.6).ToList();
        int n = clean.Count;
        SongMemory.Fill(clean, Enumerable.Range(0, 60).Select(i => 30 + i * 0.3).ToList(), 0);
        T.Check(clean.Count == n, $"a window counted at double tempo adds nothing ({n} -> {clean.Count})");
        clean.RemoveRange(100, 2);
        SongMemory.Fill(clean, Enumerable.Range(0, 200).Select(i => i * 0.6).ToList(), 0);
        T.Check(clean.Count == n, $"a hole of two beats is filled ({clean.Count} of {n})");
    }

    /// <summary>表と裏の混じった記録: 途中から流したときは手を付けず、頭から流したときに拍だけ覚え直す</summary>
    public static void TestMixedRecordIsRelearnedFromTheStart()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"zeph-mixed-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(dir);
            var rng = new Random(6);
            var pattern = Enumerable.Range(0, 1700).Select(_ => (float)rng.NextDouble()).ToArray();
            string key = SongMemory.KeyOf("synthetic"), path = Path.Combine(dir, key + ".json");
            var mixed = Enumerable.Range(0, 100).Select(i => i * 0.6).Concat(Enumerable.Range(20, 50).Select(i => i * 0.6 + 0.3)).OrderBy(x => x).Select(x => (float)x).ToList();
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new SongRecord
            {
                Key = key, Beats = mixed, Plays = 2, LengthSec = 60, Clock = SongMemory.ClockVersion,
                Envelope = pattern.Take(1500).Select(v => (byte)(v * 255)).ToArray(),
            }));
            foreach (bool fromStart in new[] { false, true })
            {
                var mem = new SongMemory(dir);
                mem.BeginSong(key, null);
                bool used = false;
                for (int i = 0; i <= 6000; i++)
                {
                    int f = i / 2 + (fromStart ? 0 : 400);
                    mem.Tick(100 + i * 0.01, f < pattern.Length ? pattern[f] : 0, true);
                    used |= mem.Aligned;
                }
                var beats = Enumerable.Range(0, 98).Select(i => 100.2 + i * 0.6).ToList();
                mem.AddBeats(beats, beats.Where((_, i) => i % 4 == 0));
                mem.EndSong();
                var saved = System.Text.Json.JsonSerializer.Deserialize<SongRecord>(File.ReadAllText(path))!;
                T.Check(!used && mem.Recalled == 0, "the mixed beats are not used");
                if (!fromStart) T.Check(saved.Beats.SequenceEqual(mixed) && saved.Plays == 2, "a play from the middle leaves the record alone");
                else T.Check(saved.Beats.Count == 98 && SongMemory.Consistent(saved.Beats) && Math.Abs(saved.Beats[0] - 0.2) < 0.03, $"a play from the start replaces the beats ({saved.Beats.Count}, first {saved.Beats[0]:F2})");
            }
            // 覚えた始まりのほうが違っていた（前に途中から聴いて覚えた）: 曲の頭から流れたと分かっていれば、始まりごと覚え直す
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new SongRecord
            {
                Key = key, Beats = mixed, Plays = 2, LengthSec = 60, Clock = SongMemory.ClockVersion,
                Envelope = Enumerable.Range(0, 1500).Select(_ => (byte)rng.Next(256)).ToArray(),
            }));
            var late = new SongMemory(dir);
            late.BeginSong(key, null, fromStart: true);
            for (int i = 0; i <= 6000; i++) late.Tick(100 + i * 0.01, i / 2 < pattern.Length ? pattern[i / 2] : 0, true);
            late.AddBeats(Enumerable.Range(0, 98).Select(i => 100.2 + i * 0.6), Array.Empty<double>());
            late.EndSong();
            var again = System.Text.Json.JsonSerializer.Deserialize<SongRecord>(File.ReadAllText(path))!;
            T.Check(again.Beats.Count == 98 && again.Plays == 1, $"a record with a wrong beginning is replaced after a song change ({again.Beats.Count} beats)");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }
}
