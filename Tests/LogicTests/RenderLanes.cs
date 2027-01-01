// ==================================================
// RenderLanes.cs - 1 回の分析で、いくつものデバイス・設定（レーン）を描くテストの道具（FlashGuardTests・MusicFlickerTests で使う）
// Dependencies: .NET 8 (MIT License)
// See CREDITS.txt for full license details.
// ==================================================

using ProFanController;

namespace LogicTests;

internal static class RenderLanes
{
    private const double Fps = 60;
    private const double T0 = 1000.0;

    /// <summary>コマごとに呼ぶ（レーンの番号, 曲の頭からの秒, 描いたデバイス, 送った値, 光の量）</summary>
    internal delegate void FrameSink(int lane, double t, DeviceRenderer r, Rgb[] output, ReadOnlySpan<LinColor> light);

    /// <summary>描くレーン 1 本（デバイス・設定。latency はデバイスの遅れ（秒。TEval = T + latency））</summary>
    internal sealed record LaneSpec(string Label, RgbDevice Dev, ResolvedMusic Music, double Latency = 0);

    internal static RgbDevice StripDev() => new(0, "Strip", 24, 4, null, "HID: x");

    internal static RgbConfig Cfg() => new() { Mode = RgbModes.Music, Brightness = 100, Gamma = true, StaticColor = "#6A00FF" };

    /// <summary>
    /// 本物の分析（AudioEngine）に曲を 10 ミリ秒ずつ流し、60 コマ／秒で全部のレーンを描く（ModeSyncBench と同じ順序）。
    /// 返すのはレーンごとの、送った値（0〜255）全部の FNV-1a
    /// </summary>
    internal static ulong[] Render(float[] mono, int fs, IReadOnlyList<LaneSpec> specs, FrameSink? frame = null)
    {
        var engine = new AudioEngine(fs) { Settings = MusicTuning.EngineSettings(new RgbConfig { Mode = RgbModes.Music }) };
        int nl = specs.Count;
        var r = new DeviceRenderer[nl];
        var inp = new RenderInput[nl];
        var outs = new Rgb[nl][];
        var cursors = new long[nl];
        var hash = new ulong[nl];
        for (int i = 0; i < nl; i++)
        {
            r[i] = new DeviceRenderer(specs[i].Dev);
            inp[i] = new RenderInput { Cfg = Cfg(), Music = specs[i].Music, Device = new RgbDeviceSettings { Name = specs[i].Dev.Name } };
            outs[i] = new Rgb[specs[i].Dev.LedCount];
            hash[i] = 14695981039346656037UL;
        }
        int chunk = fs / 100;
        double next = T0, last = double.NaN;
        for (int pos = 0; pos < mono.Length; pos += chunk)
        {
            int n = Math.Min(chunk, mono.Length - pos);
            engine.Push(mono.AsSpan(pos, n), T0 + pos / (double)fs);
            double tAudio = T0 + (pos + n) / (double)fs;
            while (next <= tAudio)
            {
                double t = next;
                for (int i = 0; i < nl; i++)
                {
                    var input = inp[i];
                    double lat = specs[i].Latency;
                    input.T = t;
                    input.TEval = t + lat;
                    input.TPrevEval = double.IsNaN(last) ? t + lat : last + lat;
                    input.Dt = double.IsNaN(last) ? 1 / Fps : t - last;
                    input.Beat = engine.Beat;
                    input.Features = engine.Features;
                    engine.Features.Sample(t + lat, input.Frame);
                    input.Events.Clear();
                    engine.Events.Read(ref cursors[i], t + lat, input.Events);
                    r[i].Render(input, outs[i]);
                    ulong h = hash[i];
                    foreach (var o in outs[i])
                    {
                        h = (h ^ o.R) * 1099511628211UL;
                        h = (h ^ o.G) * 1099511628211UL;
                        h = (h ^ o.B) * 1099511628211UL;
                    }
                    hash[i] = h;
                    frame?.Invoke(i, t - T0, r[i], outs[i], r[i].LastLight);
                }
                last = t;
                next += 1 / Fps;
            }
        }
        return hash;
    }
}
