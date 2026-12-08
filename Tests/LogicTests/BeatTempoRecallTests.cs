// 拍の AI と記憶が選んだテンポを、合成した拍の時刻と立ち上がりで確かめる。
using ProFanController;

namespace LogicTests;

public static class BeatTempoRecallTests
{
    public static void TestFastCombAfterAiCorrection()
    {
        foreach (double bpm in new[] { 143.0, 160.0 })
        {
            double fast = 60 / bpm;
            var tracker = new BeatTracker(100);
            using var assist = new BeatAssist((_, _) => (new(), new()), 48000);
            int nextAnalysis = 1200;
            int wrongTempo = 0, wrongPhase = 0, trackerOff = 0, unlocked = 0, observations = 0;
            for (int i = 0; i <= 6500; i++)
            {
                double t = i / 100.0;
                bool pulse = i == (int)Math.Round(Math.Round(t / fast) * fast * 100);
                double peak = pulse ? (i < 1800 ? 1 : 0.09) : 0;
                tracker.Process(peak, peak, peak, pulse, true, t, 1);
                if (i == 1200) tracker.Steer(fast, Math.Floor(t / fast) * fast);
                int agreedBefore = assist.Agreed;
                if (i == nextAnalysis)
                {
                    var beats = Enumerable.Range(0, 1 + (int)(t / fast)).Where(k => k * fast >= t - BeatAssist.WindowSec).ToList();
                    assist.Deliver(new BeatAssist.Result(beats.Select(k => k * fast).ToList(),
                        beats.Where(k => k % 4 == 0).Select(k => k * fast).ToList(), t, 0), assist.Generation);
                }
                assist.Tick(t, tracker, true, peak, peak);
                if (i == nextAnalysis)
                    nextAnalysis += (int)(100 * (assist.Agreed > agreedBefore ? BeatAssist.SlowEverySec : BeatAssist.FastEverySec));
                if (i < 1810) continue;
                var grid = tracker.Published;
                observations++;
                // 光るのはロック中だけ。18 秒で音が急に小さくなると、音が止まったとみなして一度外れることがある
                if (!grid.Locked) { unlocked++; continue; }
                if (Math.Abs(grid.Period / (2 * fast) - 1) > BeatAssist.PeriodTol) wrongTempo++;
                double phase = grid.LastBeatT / (2 * fast);
                if (Math.Abs(phase - Math.Round(phase)) * 2 * fast > 0.050) wrongPhase++;
                // 追跡は倍速のまま数える（半分のテンポと倍速の間を行き来しない）
                if (Math.Abs(tracker.PeriodSec / fast - 1) > BeatAssist.PeriodTol) trackerOff++;
            }
            T.Check(wrongTempo == 0, $"{bpm} BPM: the published grid stays at half tempo ({wrongTempo}/{observations} wrong frames)");
            T.Check(wrongPhase == 0, $"{bpm} BPM: flashes follow the selected alternate beats ({wrongPhase} off-phase frames)");
            T.Check(trackerOff == 0 && assist.Steered <= 1, $"{bpm} BPM: the tracker keeps counting the fast beat without being steered back and forth ({assist.Steered} steers, {trackerOff} frames off)");
            T.Check(unlocked < 0.15 * observations, $"{bpm} BPM: the lock holds through the quiet part ({unlocked}/{observations} unlocked frames)");

            // 確認の期限内でも、曲が止まれば消える。そのあと別のテンポの曲もつかめる。
            for (int i = 6501; i < 7100; i++)
                tracker.Process(0, 0, 0, false, false, i / 100.0, 1);
            T.Check(!tracker.Published.Locked, $"{bpm} BPM: silence releases the confirmed lock");
            for (int i = 7100; i < 9000; i++)
            {
                bool pulse = (i - 7100) % 60 == 0;
                double peak = pulse ? 1 : 0;
                tracker.Process(peak, peak, peak, pulse, true, i / 100.0, 2);
            }
            T.Check(tracker.Published.Locked && Math.Abs(tracker.PeriodSec - 0.6) < 0.01
                && Math.Abs(tracker.Published.Period - 0.3) < 0.01, "the next 100 BPM song follows the user's double-speed setting");
        }
    }

    public static void TestHalfPublishFollowsTempoFactor()
    {
        // 拍の AI が 1 拍おきを選んだあとも、テンポの倍率（2 倍・半分）は光らせている 1 拍おきの並びに掛かる
        const double fast = 60 / 160.0;
        var tracker = new BeatTracker(100);
        int i = 0;
        void Run(int until, double factor, Action<BeatState>? check = null)
        {
            for (; i < until; i++)
            {
                double t = i / 100.0;
                bool pulse = i == (int)Math.Round(Math.Round(t / fast) * fast * 100);
                double peak = pulse ? 1 : 0;
                tracker.Process(peak, peak, peak, pulse, true, t, factor);
                if (i == 1200) tracker.Steer(fast, Math.Floor(t / fast) * fast);
                if (check is not null && i % 10 == 0 && tracker.Published.Locked) check(tracker.Published);
            }
        }
        Run(1500, 1);
        T.Check(tracker.Published.Locked && Math.Abs(tracker.PeriodSec / fast - 1) < BeatAssist.PeriodTol, "160 BPM: the tracker locks on the fast beat");
        // 偶数番目の速い拍（0, 2·fast, 4·fast …）を選ぶ
        tracker.PublishHalf(Math.Floor(15.0 / (2 * fast)) * 2 * fast);

        foreach (var (factor, mult, label) in new[] { (1.0, 2, "x1 flashes every other beat"), (2.0, 1, "x2 flashes every fast beat"), (0.5, 4, "x0.5 flashes every fourth beat") })
        {
            int wrongTempo = 0, wrongPhase = 0, seen = 0;
            Run(i + 300, factor);
            Run(i + 600, factor, g =>
            {
                seen++;
                if (Math.Abs(g.Period / (mult * fast) - 1) > BeatAssist.PeriodTol) wrongTempo++;
                // 2 倍は速い拍のどれか、それ以外は選んだ偶数番目の拍に乗る
                double step = mult == 1 ? fast : 2 * fast;
                double phase = g.LastBeatT / step;
                if (Math.Abs(phase - Math.Round(phase)) * step > 0.050) wrongPhase++;
            });
            T.Check(seen > 0 && wrongTempo == 0 && wrongPhase == 0, $"160 BPM: {label} ({wrongTempo} wrong tempo, {wrongPhase} off-phase of {seen})");
        }
    }

    public static void TestRememberedGridNeedsRecentOnsets()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"zeph-recall-{Guid.NewGuid():N}");
        try
        {
            var memory = new SongMemory(dir);
            string key = SongMemory.KeyOf("synthetic");
            double Intro(int frame) => (frame / 2 * 37 % 97) / 97.0;
            memory.BeginSong(key);
            for (int i = 0; i <= 6000; i++) memory.Tick(100 + i / 100.0, i < 350 ? Intro(i) : 0, true);
            var beats = Enumerable.Range(0, 160).Select(k => 100 + k * 0.375).ToList();
            memory.AddBeats(beats, beats.Where((_, k) => k % 4 == 0));
            memory.EndSong();

            memory.BeginSong(key);
            using var assist = new BeatAssist((_, _) => (new(), new()), 48000) { Memory = memory };
            var tracker = new BeatTracker(100);
            for (int i = 0; i < 2000; i++)
            {
                double rel = i / 100.0;
                bool pulse = Math.Abs(rel - Math.Round(rel / 0.75) * 0.75) < 0.005;
                // 曲頭を認識させたあと無音。15 秒から覚えた拍で再び音が鳴る。
                double onset = i < 350 ? Intro(i) : i >= 1500 && pulse ? 1 : 0;
                tracker.Process(0, 0, 0, pulse && i >= 1500, true, 100 + rel, 1);
                assist.Tick(100 + rel, tracker, true, onset, onset);
                if (i == 1499)
                    T.Check(memory.Aligned && assist.Steered == 0, $"no remembered beats imposed during silence (aligned {memory.Aligned}, steers {assist.Steered})");
            }
            T.Check(assist.Steered > 0 && Math.Abs(tracker.PeriodSec - 0.75) < 0.01, "current onsets allow recall at 80 BPM");
            // 51 番目（奇数側）の直後でも、保存した小節の頭にそろう偶数側を残す。
            var grid = memory.GridAt(119.2 + memory.OffsetSec, lightingTempo: true);
            double phase = grid is { } g ? (g.BeatT - 100 - memory.OffsetSec) / 0.75 : double.NaN;
            T.Check(Math.Abs(phase - Math.Round(phase)) < 0.01, "recall retains the saved downbeat parity");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }

    public static void TestSparseGridIsIgnored()
    {
        var beats = new[] { 0.0, 0.5, 1, 1.5, 2, 5, 5.5, 6, 6.5, 7 };
        T.Check(SongMemory.FitGrid(beats) is null, "a long hole in a regular grid prevents recall");
        T.Check(BeatAssist.EstimateGrid(beats, Array.Empty<double>(), 10) is null, "the same hole prevents live AI steering");
    }
}
