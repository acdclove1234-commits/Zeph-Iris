// ==================================================
// RealSongTests.cs - 手元の実際の録音で、拍の合い方と光り方が前より悪くなっていないかを確かめる
//   録音はリポジトリに入れない。環境変数 REAL_SONGS に録音のフォルダー（下のフォルダーも探す .wav）を指定したときだけ動く。
//     REAL_SONGS_UPDATE=1          いまの数字を、新しい基準（baseline.json）にする（数字の揺れも測るので、ふだんの 4 倍かかる）
//     REAL_SONGS_UPDATE=reference  物差しの拍（reference.json）から作り直し、基準も新しくする
//   出力は番号と数字だけ（ファイルの名前は出さない）
// Dependencies: .NET 8 (MIT License)
// See CREDITS.txt for full license details.
// ==================================================

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using ProFanController;

namespace LogicTests;

public static class RealSongTests
{
    /// <summary>曲の途中から聴き始めた場合も測る（始める秒。1 回だけでは、つかむ時刻の偶然で数字が大きく動くため、平均を見る）</summary>
    private static readonly double[] Starts = { 0, 1.3, 3.1, 20 };
    /// <summary>光り方を測る始めの秒（時間がかかるので少なめ）</summary>
    private static readonly double[] LightStarts = { 0, 3.1 };
    /// <summary>
    /// 基準を作るときだけ測る「問題のない違い」（始まりのずれ・音の大きさ）。これでも動く分は、悪くなったとはみなさない。
    /// 曲によって、ほとんど動かないものと、つかむ時刻の偶然で 10 ポイント以上動くものがあるので、許す幅は曲ごとに決める
    /// </summary>
    private static readonly (double Shift, float Gain)[] Harmless = { (0.06, 0.97f), (0.21, 1.03f), (0.35, 1f) };
    /// <summary>許す幅 = 最低の幅 + 揺れ × これ（少ない回数で測った揺れは、本当の揺れより小さめに出る）</summary>
    private const double SpreadShare = 1.5;
    private static readonly string[] Devices = { "strip", "pny", "dram" };
    /// <summary>物差しの拍から、これ以内なら「拍の上」（秒）</summary>
    private const double OnBeat = 0.07;
    /// <summary>始めの、まだつかめない時間（秒）は測らない</summary>
    private const double Skip = 8;
    private const int Workers = 5;

    /// <summary>物差しの拍。Clear は、2 つの方法（立ち上がりから後で決めた拍と、拍の AI に全体を聴かせた拍）が合っている拍だけ true（合わない拍は採点しない）</summary>
    public sealed record Reference(string Hash, double Bpm, double[] Beats, bool[] Clear);

    /// <summary>1 曲分の数字（Starts と、1 回目・2 回目の再生の平均）。良い向きは Better を見る</summary>
    public sealed record Numbers(Dictionary<string, double> V);

    /// <summary>基準: 曲ごとの数字と、問題のない違いで動いた量（曲ごと・全曲の平均）。Reference は、測るのに使った物差しの印（違う物差しで測った数字とは比べない）</summary>
    public sealed record Baseline(string Reference, Dictionary<string, Numbers> Songs, Dictionary<string, Numbers> Spread, Numbers AllSpread);

    /// <summary>数字の名前・説明・大きいほど良いか（null = どちらへ動いても確かめる）・最低でも許す幅（1 曲ごと・全曲の平均）</summary>
    private sealed record Metric(string Name, string Text, bool? Higher, double Song, double All);

    private static readonly Metric[] Metrics =
    {
        new("good", "拍に合っていた時間 %", true, 2, 1),
        new("lock", "拍をつかんでいた時間 %", true, 2, 1),
        new("conf", "テンポの確かさ %", true, 2, 1),
        new("jumps", "テンポや拍の位置が飛んだ回数（1 分あたり）", false, 1, 0.5),
        new("strip", "光った拍 %（ファンの LED）", true, 3, 1.5),
        new("pny", "光った拍 %（直接書き込むグラボ）", true, 3, 1.5),
        new("dram", "光った拍 %（メモリ）", true, 3, 1.5),
        new("stripUp", "拍の光の強さ（ファンの LED）", true, 3, 1.5),
        new("pnyUp", "拍の光の強さ（直接書き込むグラボ）", true, 3, 1.5),
        new("dramUp", "拍の光の強さ（メモリ）", true, 3, 1.5),
        new("stray", "拍とも拍の間とも関係なく光った割合 %（ファンの LED）", false, 2, 1),
        new("off", "拍以外の光が占める割合 %（強さで重み付け、ファンの LED）", false, 3, 1.5),
        new("rate", "1 秒あたりに光った回数（ファンの LED）", null, 0.2, 0.1),
    };

    private sealed record Song(string Id, string Hash, float[] Mid, float[] Side, int Fs)
    {
        public double Seconds => Mid.Length / (double)Fs;
    }

    public static void TestRealSongsAreNotWorse()
    {
        string? dir = Environment.GetEnvironmentVariable("REAL_SONGS");
        if (string.IsNullOrEmpty(dir)) { T.Skip("set REAL_SONGS to a folder of recordings"); return; }
        string update = Environment.GetEnvironmentVariable("REAL_SONGS_UPDATE") ?? "";
        // 「0」や打ち間違いで、いまの（悪くなっているかもしれない）数字を基準にしてしまわないように
        if (update is not ("" or "1" or "reference")) { T.Check(false, "REAL_SONGS_UPDATE must be empty, 1 or reference"); return; }
        string refPath = Path.Combine(dir, "reference.json"), basePath = Path.Combine(dir, "baseline.json");
        var files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.wav", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal).ToList() : new();
        // フォルダーを指定したのに録音や基準がないときは、飛ばさずに失敗にする（確かめたと思いこまないように）
        T.Check(files.Count > 0, $"recordings found ({files.Count})");
        if (files.Count == 0) return;
        var songs = new List<Song>();
        foreach (var f in files)
        {
            string id = $"{songs.Count + 1:00}";
            try
            {
                var (mid, side, fs) = SyncRegressionBenchTests.ReadWavStereo(f);
                songs.Add(new Song(id, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))[..16], mid, side, fs));
            }
            // 例外の文にはファイルの名前（曲名のことがある）が入るので、出さない
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { T.Check(false, $"recording {id} cannot be read ({ex.GetType().Name})"); return; }
        }

        var refs = update == "reference" ? null : Load<Dictionary<string, Reference>>(refPath);
        if (refs is null)
        {
            if (update.Length == 0) { T.Check(false, "reference.json is missing (run once with REAL_SONGS_UPDATE=reference)"); return; }
            refs = MakeReferences(songs);
            Save(refPath, refs);
        }
        bool same = songs.Count == refs.Count && songs.All(s => refs.TryGetValue(s.Id, out var r) && r.Hash == s.Hash);
        T.Check(same, "the recordings are the ones the reference was made from");
        if (!same) return;
        foreach (var s in songs)
        {
            var r = refs[s.Id];
            int from = Array.FindIndex(r.Beats, b => b > Skip);
            T.Info($"{s.Id} {s.Seconds:F0} s, {r.Bpm:F0} BPM, clear beats {100.0 * r.Clear.Skip(from).Count(x => x) / Math.Max(1, r.Beats.Length - from):F0}%");
        }

        var now = Measure(songs, refs, 0, 1);
        string refMark = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(refs)))[..16];
        var old = Load<Baseline>(basePath);
        // 数字の種類や録音が変わったあとの古い基準は、比べられないので使わない
        bool Has(Dictionary<string, Numbers>? d) => d is not null && d.Count == songs.Count && songs.All(s => d.TryGetValue(s.Id, out var n) && HasAll(n));
        if (old is not null && !(old.Reference == refMark && Has(old.Songs) && Has(old.Spread) && HasAll(old.AllSpread))) old = null;
        foreach (var s in songs) T.Info($"{s.Id}  " + Line(now[s.Id], old?.Songs.GetValueOrDefault(s.Id)));
        T.Info("all " + Line(Mean(now.Values), old is null ? null : Mean(old.Songs.Values)));
        if (update.Length > 0)
        {
            var others = Harmless.Select(h => Measure(songs, refs, h.Shift, h.Gain)).ToList();
            Numbers Spread(Numbers a, IEnumerable<Numbers> bs) => new(Metrics.ToDictionary(m => m.Name, m => Math.Round(bs.Max(b => Math.Abs(b.V[m.Name] - a.V[m.Name])), 3)));
            var b = new Baseline(refMark, now, songs.ToDictionary(s => s.Id, s => Spread(now[s.Id], others.Select(o => o[s.Id]))), Spread(Mean(now.Values), others.Select(o => Mean(o.Values))));
            foreach (var s in songs) T.Info($"{s.Id} ± " + Line(b.Spread[s.Id], null));
            T.Info("all± " + Line(b.AllSpread, null));
            Save(basePath, b);
            T.Info("baseline.json updated");
            return;
        }
        T.Check(old is not null, "baseline.json fits the reference, the recordings and the numbers (if not, run once with REAL_SONGS_UPDATE=1 on the version to compare with)");
        if (old is not null) Compare(now, old);
    }

    private static bool HasAll(Numbers? n) => n?.V is not null && Metrics.All(m => n.V.ContainsKey(m.Name));

    private static void Compare(Dictionary<string, Numbers> now, Baseline b)
    {
        var old = b.Songs;
        Numbers an = Mean(now.Values), ao = Mean(old.Values);
        bool better = false;
        foreach (var m in Metrics)
        {
            double Loss(Numbers a, Numbers b)
            {
                double d = b.V[m.Name] - a.V[m.Name];
                return m.Higher switch { true => d, false => -d, null => Math.Abs(d) };
            }
            double Room(string k) => m.Song + SpreadShare * b.Spread[k].V[m.Name];
            double all = m.All + SpreadShare * b.AllSpread.V[m.Name];
            var bad = now.Keys.Where(k => Loss(now[k], old[k]) > Room(k)).Select(k => $"{k}: {old[k].V[m.Name]:F1} → {now[k].V[m.Name]:F1}（許す幅 {Room(k):F1}）").ToList();
            T.Check(bad.Count == 0, $"{m.Text}: 1 曲ごと" + (bad.Count == 0 ? "" : (m.Higher is null ? " 変わった曲 " : " 悪くなった曲 ") + string.Join("、", bad)));
            T.Check(Loss(an, ao) <= all, $"{m.Text}: 全曲の平均 {ao.V[m.Name]:F1} → {an.V[m.Name]:F1}（許す幅 {all:F1}）");
            better |= Loss(an, ao) < -all;
        }
        if (better) T.Info("良くなった数字がある。意図した変更なら、REAL_SONGS_UPDATE=1 で基準を新しくする（古い基準のままだと、あとで悪くなっても気づきにくい）");
    }

    private static string Line(Numbers n, Numbers? old) => string.Join("  ", Metrics.Select(m =>
        $"{m.Name} {n.V[m.Name],5:F1}" + (old is null ? "" : $"({n.V[m.Name] - old.V[m.Name]:+0.0;-0.0;0.0})")));

    private static Numbers Mean(IEnumerable<Numbers> ns)
    {
        var l = ns.ToList();
        return new(Metrics.ToDictionary(m => m.Name, m => l.Average(x => x.V[m.Name])));
    }

    // ==================================================
    // 測る
    // ==================================================

    private static Dictionary<string, Numbers> Measure(List<Song> songs, Dictionary<string, Reference> refs, double shift, float gain)
    {
        var parts = new ConcurrentBag<(string Id, Dictionary<string, double> V)>();
        if (gain != 1) songs = songs.Select(s => s with { Mid = s.Mid.Select(v => v * gain).ToArray(), Side = s.Side.Select(v => v * gain).ToArray() }).ToList();
        var jobs = songs.SelectMany(s => Starts.Select(from => (Action<BeatThis>)(m => { foreach (var v in Listen(s, refs[s.Id], from + shift, m)) parts.Add((s.Id, v)); }))
            .Concat(LightStarts.Select(from => (Action<BeatThis>)(m => parts.Add((s.Id, Light(s, refs[s.Id], from + shift, m))))))).ToList();
        RunAll(jobs);
        return songs.ToDictionary(s => s.Id, s => new Numbers(Metrics.ToDictionary(m => m.Name, m => Math.Round(parts.Where(p => p.Id == s.Id && p.V.ContainsKey(m.Name)).Average(p => p.V[m.Name]), 3))));
    }

    /// <summary>仕事を Workers 個ずつ並べて流す（拍の AI は、並びごとに 1 つ作る）。どれかが例外なら、終わってから投げる</summary>
    private static void RunAll(List<Action<BeatThis>> jobs)
    {
        var q = new ConcurrentQueue<Action<BeatThis>>(jobs);
        var errors = new ConcurrentQueue<Exception>();
        var ts = Enumerable.Range(0, Math.Min(Workers, jobs.Count)).Select(_ => new Thread(() =>
        {
            try
            {
                using var model = BeatThis.TryCreate(out string? error) ?? throw new InvalidOperationException("beat AI: " + error);
                while (errors.IsEmpty && q.TryDequeue(out var job)) job(model);
            }
            catch (Exception ex) { errors.Enqueue(ex); }
        })).ToList();
        ts.ForEach(t => t.Start());
        ts.ForEach(t => t.Join());
        if (!errors.IsEmpty) throw new AggregateException(errors);
    }

    /// <summary>曲の from 秒から 2 回続けて聴く（2 回目は、覚えた拍を使う）</summary>
    private static List<Dictionary<string, double>> Listen(Song s, Reference r, double from, BeatThis model)
    {
        const double T0 = 1000;
        int a = (int)(from * s.Fs), chunk = s.Fs / 100;
        var cfg = new RgbConfig { Mode = RgbModes.Music };
        MusicTuning.ApplyIntensity(cfg.Music, Intensities.High);
        string dir = Path.Combine(Path.GetTempPath(), "zeph_real_" + Guid.NewGuid().ToString("N"));
        var res = new List<Dictionary<string, double>>();
        try
        {
            for (int play = 1; play <= 2; play++)
            {
                var e = new AudioEngine(s.Fs) { Settings = MusicTuning.EngineSettings(cfg) };
                var mem = new SongMemory(dir);
                using var assist = new BeatAssist(model, s.Fs) { Inline = true, Memory = mem };
                e.Assist = assist;
                mem.BeginSong("song", null);
                e.NewSong(0);
                int n = 0, locked = 0, jumps = 0, clear = 0, good = 0, next = 0;
                double conf = 0;
                BeatState? prev = null;
                for (int pos = a; pos + chunk <= s.Mid.Length; pos += chunk)
                {
                    double t = (pos - a) / (double)s.Fs, now = t + 0.01;
                    e.Push(s.Mid.AsSpan(pos, chunk), s.Side.Length >= pos + chunk ? s.Side.AsSpan(pos, chunk) : default, T0 + t);
                    var b = e.Beat;
                    if (t > Skip)
                    {
                        n++;
                        if (b.Locked) { locked++; conf += b.Confidence; }
                        if (prev is { HasTempo: true } p && b.HasTempo && !ReferenceEquals(p, b))
                        {
                            double d = Math.Abs(p.Phase(T0 + now) - b.Phase(T0 + now));
                            if (Math.Abs(b.Period / p.Period - 1) > 0.04 || Math.Min(d, 1 - d) > 0.3) jumps++;
                        }
                    }
                    prev = b;
                    for (; next < r.Beats.Length && r.Beats[next] < from + now; next++)
                    {
                        if (r.Beats[next] - from <= Skip || !r.Clear[next]) continue;
                        clear++;
                        if (b.Locked && b.HasTempo && OnGrid(b, T0 + r.Beats[next] - from, 60 / r.Bpm)) good++;
                    }
                }
                mem.EndSong();
                res.Add(new() { ["good"] = 100.0 * good / Math.Max(1, clear), ["lock"] = 100.0 * locked / n, ["conf"] = 100 * conf / n, ["jumps"] = jumps * 6000.0 / n });
            }
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        return res;
    }

    /// <summary>物差しの拍 t が、アプリの拍の並びの上にあるか（テンポも合っていること。速い曲では 1 拍おきの並びでもよい）</summary>
    private static bool OnGrid(BeatState b, double t, double refPeriod)
    {
        double ratio = b.Period / refPeriod;
        bool every = Math.Abs(ratio - 1) < 0.06, other = Math.Abs(ratio - 2) < 0.12;
        if (!every && !other) return false;
        double unit = every ? b.Period : b.Period / 2, x = (t - b.LastBeatT) / unit;
        return Math.Abs(x - Math.Round(x)) * unit <= OnBeat;
    }

    private static Dictionary<string, double> Light(Song s, Reference r, double from, BeatThis model)
    {
        var res = new Dictionary<string, double>();
        int a = (int)(from * s.Fs);
        var beats = r.Beats.Where((b, i) => r.Clear[i] && b > from + Skip && b < s.Seconds - 1).ToList();
        foreach (var (dev, raw) in BeatFlashBenchTests.FlashTimes(s.Mid[a..], s.Side.Length > a ? s.Side[a..] : s.Side, s.Fs, Devices, Intensities.High, model))
        {
            var fl = raw.Select(f => f.T + from).ToList();
            res[dev] = 100.0 * beats.Count(b => fl.Any(f => Math.Abs(f - b) <= OnBeat)) / Math.Max(1, beats.Count);
            // 拍で光ったときに明るくなった量（全部の LED の平均。100 = 真っ暗から最大まで）
            res[dev + "Up"] = 100 * raw.Where(f => beats.Any(b => Math.Abs(f.T + from - b) <= OnBeat)).Select(f => f.Amp).DefaultIfEmpty(0).Average();
            if (dev != "strip") continue;
            res["rate"] = fl.Count / (s.Seconds - from - Skip);
            // 前後の拍がどちらも確かな所だけで、拍に乗らなかった光（off）と、そのうち半拍・4 分の 1 拍からも離れた光（stray）を数える。
            // 速い曲では AI が 1 拍おきに数えることがあるので、両どなりがはっきりしている拍も確かとみなす
            bool Sure(int i) => r.Clear[i] || (i > 0 && i + 1 < r.Clear.Length && r.Clear[i - 1] && r.Clear[i + 1]);
            int all = 0, stray = 0;
            double amp = 0, off = 0;
            foreach (var (ft, fa) in raw)
            {
                double f = ft + from;
                int i = Array.FindLastIndex(r.Beats, b => b <= f);
                if (i < 0 || i + 1 >= r.Beats.Length || !Sure(i) || !Sure(i + 1)) continue;
                double p = r.Beats[i + 1] - r.Beats[i], x = (f - r.Beats[i]) / p;
                all++;
                amp += fa;
                if (Math.Min(x, 1 - x) * p <= OnBeat) continue;
                off += fa;
                if (Math.Abs(x * 4 - Math.Round(x * 4)) / 4 * p > 0.04) stray++;
            }
            res["stray"] = 100.0 * stray / Math.Max(1, all);
            res["off"] = 100 * off / Math.Max(1e-9, amp);
        }
        return res;
    }

    // ==================================================
    // 物差しの拍
    // ==================================================

    private static Dictionary<string, Reference> MakeReferences(List<Song> songs)
    {
        var d = new ConcurrentDictionary<string, Reference>();
        RunAll(songs.Select(s => (Action<BeatThis>)(m => d[s.Id] = MakeReference(s, m))).ToList());
        return d.OrderBy(x => x.Key, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Value);
    }

    private static Reference MakeReference(Song s, BeatThis model)
    {
        var e = new AudioEngine(s.Fs) { Settings = MusicTuning.EngineSettings(new RgbConfig { Mode = RgbModes.Music }) };
        var hops = new List<(double T, double Odf)>();
        e.Onsets.DiagHop = (t, _, bn) => hops.Add((t, (1.0 * bn[0] + 0.8 * bn[1] + 0.35 * bn[2] + 0.15 * bn[3]) / 2.3));
        var run = new EngineRun(e).Feed(s.Mid);
        var beats = BeatReference.Track(hops, out double bpm).Select(t => t - run.T0).ToArray();
        // 拍の AI: 20 秒の窓を 10 秒ずつずらし、窓の端の 5 秒は使わない
        var ai = new List<double>();
        const double Win = 20, Hop = 10, Edge = 5;
        for (double st = 0; st + Win <= s.Seconds + 0.01; st += Hop)
        {
            var seg = s.Mid.AsSpan((int)(st * s.Fs), Math.Min((int)(Win * s.Fs), s.Mid.Length - (int)(st * s.Fs)));
            var o = new List<float>();
            new AiResampler(s.Fs, 22050).Push(seg, z => { foreach (float v in z) o.Add(v); });
            bool last = st + Hop + Win > s.Seconds + 0.01;
            ai.AddRange(model.Analyze(o.ToArray()).Beats.Where(b => (st == 0 || b >= Edge) && (last || b < Win - Edge)).Select(b => b + st));
        }
        var clear = beats.Select(b => ai.Any(x => Math.Abs(x - b) <= 0.06)).ToArray();
        return new(s.Hash, Math.Round(bpm, 2), beats.Select(b => Math.Round(b, 4)).ToArray(), clear);
    }

    private static TValue? Load<TValue>(string path) where TValue : class => File.Exists(path) ? JsonSerializer.Deserialize<TValue>(File.ReadAllText(path)) : null;

    /// <summary>前のファイルは .old に残す</summary>
    private static void Save<TValue>(string path, TValue v)
    {
        if (File.Exists(path)) File.Copy(path, path + ".old", true);
        File.WriteAllText(path, JsonSerializer.Serialize(v, new JsonSerializerOptions { WriteIndented = true }));
    }
}
