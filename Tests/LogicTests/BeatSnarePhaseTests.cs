// キックが裏拍に多いシンコペーションの曲: スネアが拍の上にあれば、キックだけで半拍ずらさない
// （BeatTracker.CheckSide の SideMidVeto と、BeatAssist の PhaseByKicks / KeepTrackerPhase の中音の確かめ）
using ProFanController;

namespace LogicTests;

public static class BeatSnarePhaseTests
{
    private const double Period = 0.545; // 110 BPM

    /// <summary>
    /// 0〜14 秒: スネアとハイハットが拍の上だけ（拍にロックする）。14 秒〜: 強いキックが毎拍の裏（+ 半拍）に、弱いキックが拍の上に入り、ハイハットは 8 分。
    /// スネアは拍の上のまま。低音は裏拍のほうがずっと強いが、本当の拍はスネアの位置（実際の曲の形）
    /// </summary>
    private static SignalGen Groove(double seconds)
    {
        var g = new SignalGen(48000, seconds);
        for (double t = 0.5; t + Period < seconds - 0.5; t += Period)
        {
            g.Snare(t, 0.45);
            g.Hat(t, 0.12);
            if (t >= 14)
            {
                // 打つ音（クリック）のないキック: 中音に音を足さない（実際の曲のキックの中音は、スネアよりずっと小さい）
                g.Kick(t, 0.25, click: false);
                g.Kick(t + 0.5 * Period, 0.9, click: false);
                g.Hat(t + 0.5 * Period, 0.12);
            }
        }
        return g;
    }

    /// <summary>ロック中に光った拍のうち、拍（0.5 + k × 周期）から ± 40 ms 以内の割合と、半拍 ± 40 ms 以内の割合</summary>
    private static (int Beats, double On, double Off) Score(EngineRun run, double from, double to)
    {
        int n = 0, on = 0, off = 0;
        for (int i = 1; i < run.Frames.Count; i++)
        {
            var b = run.Beats[i];
            double t0 = run.Frames[i - 1].T, t1 = run.Frames[i].T;
            if (t1 - run.T0 < from || t1 - run.T0 >= to || !b.Locked || !b.Crossed(t0, t1)) continue;
            double x = (b.NextBeatAfter(t0) - run.T0 - 0.5) / Period;
            double d = (x - Math.Round(x)) * Period;
            double h = (x + 0.5 - Math.Round(x + 0.5)) * Period;
            n++;
            if (Math.Abs(d) <= 0.04) on++;
            else if (Math.Abs(h) <= 0.04) off++;
        }
        return (n, n > 0 ? on / (double)n : 0, n > 0 ? off / (double)n : 0);
    }

    private static (EngineRun Run, int Shifts) RunTracker(double midVeto)
    {
        var saved = BeatTracker.Tune.SideMidVeto;
        BeatTracker.Tune.SideMidVeto = midVeto;
        try
        {
            var e = new AudioEngine(48000) { Settings = MusicTuning.EngineSettings(new RgbConfig { Mode = RgbModes.Music }) };
            int shifts = 0;
            e.Tracker.DiagLog = m => { if (m.StartsWith("side:", StringComparison.Ordinal)) shifts++; };
            return (new EngineRun(e).Feed(Groove(60).Buf), shifts);
        }
        finally { BeatTracker.Tune.SideMidVeto = saved; }
    }

    public static void TestSnareKeepsTheTrackerOnTheBeat()
    {
        var (with, shiftsWith) = RunTracker(BeatTracker.Tune.SideMidVeto);
        var (without, shiftsWithout) = RunTracker(0);
        var a = Score(with, 15, 60);
        var b = Score(without, 15, 60);
        T.Info($"syncopated kicks, snare on the beat: with the snare check {a.On * 100:F0}% on the beat / {a.Off * 100:F0}% off ({a.Beats} beats, {shiftsWith} half-beat shifts); " +
               $"without {b.On * 100:F0}% / {b.Off * 100:F0}% ({b.Beats} beats, {shiftsWithout} shifts)");
        T.Check(a.Beats >= 40 && a.On >= 0.8, $"with the snare check the beats stay on the snare's beat ({a.On * 100:F0}%)");
        T.Check(shiftsWith == 0, $"no half-beat shift toward the off-beat kicks ({shiftsWith})");
    }

    /// <summary>
    /// 拍の AI の位置を、キックが半拍後ろにあるからとずらすのは、スネアが今の位置になければ（キックしか手がかりがなければ）だけ。
    /// mid = スネアの立ち上がり（拍の上 / 半拍後ろ / なし）
    /// </summary>
    public static void TestAiBeatIsNotShiftedWhenTheSnareIsOnIt()
    {
        using var bt = BeatThis.TryCreate(out string? err);
        T.Check(bt is not null, $"model loads ({err ?? "ok"})");
        if (bt is null) return;
        const double t1 = 1000;
        foreach (var snare in new[] { "on", "off", "none" })
        {
            using var a = new BeatAssist(bt, 48000);
            var tr = new BeatTracker(100);
            // キック: 拍の半拍後ろに強く、拍の上に弱く（120 BPM の AI の拍 = t1 - 20 + k × 0.5）
            for (int k = 0; k <= 1500; k++)
            {
                double t = t1 - 15 + k * 0.01;
                double ph = (t - (t1 - 20)) / 0.5;
                double frac = ph - Math.Floor(ph);
                bool onBeat = frac < 0.011 || frac > 0.989, halfBeat = Math.Abs(frac - 0.5) < 0.011;
                double low = halfBeat ? 6 : onBeat ? 2 : 0;
                double mid = snare switch { "on" => onBeat ? 3 : 0, "off" => halfBeat ? 3 : 0, _ => 0 };
                a.Tick(t, tr, gateOpen: false, 0, low, mid);
            }
            a.Deliver(new BeatAssist.Result(Enumerable.Range(0, 40).Select(i => t1 - 20 + i * 0.5).ToList(),
                Enumerable.Range(0, 10).Select(i => t1 - 20 + i * 2.0).ToList(), t1, 0.5), a.Generation);
            a.Tick(t1 + 0.001, tr, gateOpen: false);
            double x = (tr.GridLastBeatT - (t1 - 20)) / 0.5;
            double off = Math.Abs(x - Math.Round(x));
            if (snare == "on") T.Check(a.Steered == 1 && off < 0.1, $"snare on the AI's beat: kept on the AI's beat although the kicks are half a beat later (phase {off:F2} beats)");
            else T.Check(a.Steered == 1 && off > 0.4, $"snare {snare}: the off-beat kicks still shift the AI's beat by half a beat (phase {off:F2} beats)");
        }
    }
}
