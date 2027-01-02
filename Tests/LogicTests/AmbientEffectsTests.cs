// ==================================================
// AmbientEffectsTests.cs - 動きのある光り方（雷・波・さえずり・炎・オーロラ・流れ星・心拍・ムード）
// Dependencies: .NET 8 (MIT License)
// See CREDITS.txt for full license details.
// ==================================================

using ProFanController;

namespace LogicTests;

public static class AmbientEffectsTests
{
    private static LinColor[] Frame(string mode, double t, int n = 60, string color = "#0060FF", double speed = 1, string palette = Palettes.Rainbow, bool gamma = true)
    {
        var cfg = new RgbConfig { Gamma = gamma, Speed = speed, StaticColor = color, ModePalette = palette };
        var pos = Enumerable.Range(0, n).Select(i => n <= 1 ? 0 : i / (double)(n - 1)).ToArray();
        var dst = new LinColor[n];
        RgbEffects.FillLinear(mode, cfg, Rgb.Parse(color), t, null, pos, dst);
        return dst;
    }

    private static float Level(LinColor[] f) => f.Average(c => c.MaxChannel);

    /// <summary>どの光り方も、どの時刻でも、色は 0〜1 の範囲の数（NaN にならない）。動きがある</summary>
    public static void TestAllModesValidAndMoving()
    {
        foreach (var mode in RgbModes.Ambient)
        {
            bool ok = true;
            var levels = new List<float>();
            for (double t = 0; t < 30; t += 0.05)
            {
                var f = Frame(mode, t);
                foreach (var c in f)
                    if (!(float.IsFinite(c.R) && float.IsFinite(c.G) && float.IsFinite(c.B)) || c.R < 0 || c.G < 0 || c.B < 0 || c.MaxChannel > 1.0001f) ok = false;
                levels.Add(Level(f));
            }
            T.Check(ok, $"{mode}: every value finite and within 0–1");
            T.Check(levels.Max() - levels.Min() > 0.02f, $"{mode}: it moves ({levels.Min():F3}–{levels.Max():F3})");
            T.Check(RgbEffects.IsAnimated(mode) && RgbLightModes.IsAnimated(mode), $"{mode}: sent every frame");
            T.Check(RgbModes.Label(mode) != mode && RgbModes.IsKnown(mode), $"{mode}: has a label ({RgbModes.Label(mode)})");
        }
        T.Check(RgbModes.All.Distinct().Count() == RgbModes.All.Length, "no mode listed twice");
    }

    /// <summary>時刻だけで決まる: 同じ時刻なら同じ色。LED の数が違うデバイスでも、雷・流れ星は同じ瞬間に光る</summary>
    public static void TestDeterministicAcrossDevices()
    {
        foreach (var mode in RgbModes.Ambient)
            T.Check(Frame(mode, 12.34).SequenceEqual(Frame(mode, 12.34)), $"{mode}: same time, same colours");
        // 雷: 60 秒のうち、30 個のテープと 8 個のファンで、いちばん明るい瞬間が同じ
        double PeakT(int n)
        {
            double best = 0, bestT = 0;
            for (double t = 0; t < 60; t += 1 / 60.0)
            {
                float l = Frame(RgbModes.Lightning, t, n).Max(c => c.MaxChannel);
                if (l > best) { best = l; bestT = t; }
            }
            return bestT;
        }
        T.Check(Math.Abs(PeakT(30) - PeakT(8)) < 0.02, "lightning flashes at the same moment on every device");
    }

    /// <summary>雷: ほとんどは暗い空で、ときどき明るく光る（60 秒に何回か）</summary>
    public static void TestLightningMostlyDarkWithFlashes()
    {
        var levels = new List<float>();
        for (double t = 0; t < 60; t += 1 / 60.0) levels.Add(Frame(RgbModes.Lightning, t).Max(c => c.MaxChannel));
        var sorted = levels.OrderBy(x => x).ToList();
        float median = sorted[sorted.Count / 2], top = sorted[^1];
        int flashes = 0;
        for (int i = 1; i < levels.Count; i++) if (levels[i] > 0.4f && levels[i - 1] <= 0.4f) flashes++;
        T.Check(median < 0.08f, $"lightning sky is dark most of the time (median {median:F3})");
        T.Check(top > 0.6f, $"lightning flashes brightly (max {top:F2})");
        T.Check(flashes is >= 5 and <= 60, $"a handful of flashes per minute ({flashes} rises above 40%)");
    }

    /// <summary>波・心拍は「色」で選んだ色を使う。雷・炎などは決まった色</summary>
    public static void TestColourUse()
    {
        foreach (var mode in RgbModes.Ambient)
        {
            bool changes = !Frame(mode, 5, color: "#FF0000").SequenceEqual(Frame(mode, 5, color: "#00FF00"));
            T.Check(changes == RgbModes.UsesColor(mode), $"{mode}: uses the chosen colour = {RgbModes.UsesColor(mode)}");
            T.Check(RgbModes.UsesSpeed(mode), $"{mode}: shows the speed setting");
        }
    }

    /// <summary>
    /// 波: 沖（位置 0）はいつも濃い青〜海の色で、浜辺に近いほど水色、白い泡になる。浜辺の LED は、濃い青 → 水色 → 白の順に変わって、また青に戻る。
    /// 波は沖から浜辺へ進む
    /// </summary>
    public static void TestWaveRollsInFromDeepBlueToWhite()
    {
        // 0 = 濃い青、1 = 水色、2 = 白（sRGB のまま見る）
        static int Shade(LinColor c) => c.R > 0.75f ? 2 : c.G > 0.72f ? 1 : c.B < 0.55f && c.G < 0.35f ? 0 : -1;
        foreach (int n in new[] { 8, 10, 41 })
        {
            var frames = Enumerable.Range(0, 60 * 110).Select(i => Frame(RgbModes.Wave, i / 60.0, n, "#00B4FF", gamma: false)).ToList();   // 110 秒 = 波 20 回
            T.Check(frames.All(f => Shade(f[0]) is 0 or -1), $"{n} LEDs: no white or light blue out at sea");
            int shore = (int)Math.Round(0.9 * (n - 1)), white = 0, jumps = 0, last = -1;   // 波の途中から始まるので、はじめの色は数えない
            foreach (var f in frames)
            {
                int s = Shade(f[shore]);
                if (s < 0 || s == last) continue;
                if (last < 0) { last = s; continue; }
                if (Math.Abs(s - last) > 1) jumps++;   // 青から、水色を通らずに白くなった
                if (s == 2) white++;
                last = s;
            }
            double blue = frames.Average(f => f.Count(c => Shade(c) == 0) / (double)n), foam = frames.Average(f => f.Count(c => Shade(c) == 2) / (double)n);
            T.Check(white is >= 18 and <= 22 && jumps == 0, $"{n} LEDs: every wave turns white at the shore, always by way of light blue ({white} of 20, {jumps} jumps)");
            T.Check(blue > 0.35 && foam is > 0.03 and < 0.25, $"{n} LEDs: mostly deep blue, a little white foam ({blue:P0} deep blue, {foam:P0} white)");
            // いちばん明るい所が、沖から浜辺へ進む
            double PeakAt(double pos) { int i = (int)Math.Round(pos * (n - 1)); return Enumerable.Range(0, 330).MaxBy(k => frames[k + 330][i].G) / 60.0; }
            double near = PeakAt(0.9), mid = PeakAt(0.5);
            double lead = ((near - mid) % 5.5 + 5.5) % 5.5;
            T.Check(lead is > 0.3 and < 2.5, $"{n} LEDs: the crest reaches the middle before the shore ({lead:0.0} s earlier)");
        }
    }

    /// <summary>「色」で選べる色（画面の 8 色）と、入力欄で選べるほかの色</summary>
    private static readonly string[] SeaColors =
        { "#6A00FF", "#0040FF", "#00B4FF", "#00FF50", "#FFB000", "#FF0000", "#FF0080", "#FFFFFF", "#0000FF", "#FFFF00", "#00FFFF", "#FF00FF", "#80C0A0", "#200000", "#808080" };

    /// <summary>波: どの色を選んでも、その色の海になり、明るさの変わり方（波の光り方）は水色の海と同じ</summary>
    public static void TestWaveLooksTheSameInEveryColor()
    {
        const int n = 10;
        List<LinColor[]> Sea(string colour) => Enumerable.Range(0, 400).Select(i => Frame(RgbModes.Wave, i / 15.0, n, colour, gamma: false)).ToList();
        static float L(LinColor c) => OkLab.FromEncoded(c.R, c.G, c.B).L;
        var blue = Sea("#00B4FF").SelectMany(f => f).Select(L).ToList();
        foreach (string colour in SeaColors)
        {
            var px = Sea(colour).SelectMany(f => f).ToList();
            var want = OkLab.FromRgb(Rgb.Parse(colour));
            // 明るさ: どの LED・どの時刻でも、水色の海とほぼ同じ。濃い青や紫は、選んだ色を白っぽくしないので、その色のいちばん明るいところまで
            double dim = Math.Max(0, AmbientEffects.SeaMidL - want.L * (colour == "#200000" || colour == "#808080" ? 10 : 1));
            double worst = px.Select((c, i) => (double)Math.Abs(L(c) - blue[i])).Max();
            T.Check(px.All(c => float.IsFinite(c.R) && float.IsFinite(c.G) && float.IsFinite(c.B) && c.MaxChannel <= 1.0001f) && worst < 0.06 + dim, $"{colour}: as bright as the light blue sea at every moment (off by {worst:0.000} at most)");
            // 色合い: 泡になる前の海は、選んだ色の色合い（灰色・白なら無彩色）
            var sea = px.Select(c => OkLab.FromEncoded(c.R, c.G, c.B)).Where(c => c.L is > 0.40f and < 0.62f).ToList();
            if (want.Chroma < 0.02f) T.Check(sea.Count > 50 && sea.All(c => c.Chroma < 0.02f), $"{colour}: a sea without colour");
            else
            {
                double off = sea.Average(c => Math.Abs(Math.IEEERemainder(c.Hue - want.Hue, 2 * Math.PI))) * 180 / Math.PI;
                // 青の仲間は、沖を深い青、浅瀬を水色に寄せるので、そのぶんずれる（それでも青の範囲）
                T.Check(sea.Count > 50 && off < (want.Hue is > -3.0f and < -1.5f || colour == "#00FFFF" ? 25 : 5), $"{colour}: the sea has the chosen hue (off by {off:0} degrees on average)");
            }
        }
        // 選ぶ色が違えば、海の色も違う（紫を選んでも青い海になる、ということがない）
        var mids = SeaColors.Take(8).Select(c => OkLab.FromEncoded(Frame(RgbModes.Wave, 2, n, c, gamma: false)[1] is var x ? x.R : 0, x.G, x.B)).ToList();
        double near = Enumerable.Range(0, 8).SelectMany(a => Enumerable.Range(a + 1, 7 - a).Select(b => Math.Sqrt(Math.Pow(mids[a].L - mids[b].L, 2) + Math.Pow(mids[a].A - mids[b].A, 2) + Math.Pow(mids[a].B - mids[b].B, 2)))).Min();
        T.Check(near > 0.03, $"the eight colours on the screen give eight different seas (closest pair {near:0.000})");
    }

    /// <summary>波: 水色の海は、沖が深い青、浅瀬が水色のまま（青の仲間だけの色の寄せ方が消えていないか）</summary>
    public static void TestLightBlueSeaKeepsItsLook()
    {
        var px = Enumerable.Range(0, 1200).SelectMany(i => Frame(RgbModes.Wave, i / 15.0, 20, "#00B4FF", gamma: false)).Select(c => OkLab.FromEncoded(c.R, c.G, c.B)).ToList();
        foreach (var (name, hex) in new[] { ("deep blue out at sea", "#001B57"), ("the sea", "#0087BF"), ("light blue in the shallows", "#66EBFF"), ("white foam", "#F2FFFF") })
        {
            var want = OkLab.FromRgb(Rgb.Parse(hex));
            double near = px.Min(c => Math.Sqrt(Math.Pow(c.L - want.L, 2) + Math.Pow(c.A - want.A, 2) + Math.Pow(c.B - want.B, 2)));
            T.Check(near < 0.035, $"{name} ({hex}) is there (closest colour {near:0.000} away)");
        }
    }

    /// <summary>波: デバイスだけ違う色を選ぶと、そのデバイスだけその色の海になる。止め絵にするグラボも、LED が 1 個でも選んだ色になる</summary>
    public static void TestWaveColorPerDeviceAndOnStillGpu()
    {
        static Lab Mean(Rgb[] o) { var l = o.Select(OkLab.FromRgb).ToList(); return new Lab(l.Average(c => c.L), l.Average(c => c.A), l.Average(c => c.B)); }
        static double HueOff(Lab a, string hex) => Math.Abs(Math.IEEERemainder(a.Hue - OkLab.FromRgb(Rgb.Parse(hex)).Hue, 2 * Math.PI)) * 180 / Math.PI;
        var cfg = new RgbConfig { Mode = RgbModes.Wave, Gamma = false, StaticColor = "#00B4FF" };
        var red = new RgbDeviceSettings { Name = "Red", LightMode = RgbModes.Wave, LightColor = "#FF0000" };
        foreach (var (name, hex) in new[] { ("Red", "#FF0000"), ("Other", "#00B4FF") })
        {
            var o = new Rgb[10];
            new DeviceRenderer(new RgbDevice(0, name, 10, 5, new[] { 10 }, "HID: x") { ZoneNames = new[] { "Strip" } }).Render(new RenderInput { Cfg = cfg, Device = name == "Red" ? red : new RgbDeviceSettings { Name = name }, T = 2, TEval = 2 }, o);
            T.Check(HueOff(Mean(o), hex) < 25, $"{name}: its sea is {hex} (off by {HueOff(Mean(o), hex):0} degrees)");
        }
        foreach (int n in new[] { 1, 2, 3, 6 })
            foreach (string hex in new[] { "#6A00FF", "#00FF50", "#FF0000" })
            {
                var o = new Rgb[n];
                var still = new RgbConfig { Mode = RgbModes.Wave, Gamma = false, StaticColor = hex };
                new DeviceRenderer(new RgbDevice(0, "GPU", n, RgbDevice.TypeGpu, new[] { n }, "I2C: x") { ZoneNames = new[] { "GPU" } }).Render(new RenderInput { Cfg = still, T = 7, TEval = 7 }, o);
                var m = Mean(o);
                T.Check(m.Chroma > 0.08f && HueOff(m, hex) < 15, $"still GPU with {n} LEDs shows {hex} (chroma {m.Chroma:0.00}, off by {HueOff(m, hex):0} degrees)");
            }
    }

    /// <summary>波: どの色でも、強い点滅は 1 秒に 3 回まで（LED の少ない場所でも）</summary>
    public static void TestWaveColorsStayWithinThreeFlashes()
    {
        foreach (string colour in SeaColors)
        {
            var most = new List<int>();
            foreach (int n in new[] { 1, 2, 4, 8, 10 })
            foreach (double speed in new[] { 6.5, 10 })
            {
                var r = new DeviceRenderer(new RgbDevice(0, "Small", n, 5, new[] { n }, "HID: x") { ZoneNames = new[] { "Logo" } });
                var cfg = new RgbConfig { Mode = RgbModes.Wave, Gamma = true, Speed = speed, StaticColor = colour };
                var fr = new List<SparkleFrame>();
                for (int i = 0; i < 60 * 40; i++)
                {
                    var o = new Rgb[n];
                    r.Render(new RenderInput { Cfg = cfg, T = i / 60.0, TEval = i / 60.0 }, o);
                    fr.Add(new SparkleFrame(i / 60.0, Array.Empty<LinColor>(), o));
                }
                most.Add(SparkleRun.MaxPerSecond(SparkleRun.StrongFlashes(fr, 0, n)));
            }
            T.Check(most.Max() <= FlashGuard.MaxPerSecond, $"{colour} waves: at most 3 strong flashes a second (1, 2, 4, 8, 10 LEDs at speeds 6.5 and 10: {string.Join(", ", most)})");
        }
    }

    /// <summary>
    /// さえずり: 色のついた光が、となりの枝へ跳ねて移るのが見える。速さを上げても、書き込みの遅いグラボ（1 秒に 10 回）でも見える
    /// （速さに合わせて 1 回の光まで短くすると、速さ 6.5 では 1 コマより短くなって、ほとんど見えなかった）
    /// </summary>
    public static void TestBirdsHopVisibly()
    {
        foreach (int n in new[] { 8, 10, 41 })
        foreach (double speed in new[] { 1, 2.5, 6.5, 10 })
        foreach (int fps in new[] { 60, 10 })
        {
            // 1 つの LED に長くとどまるほど、跳ねる回数は少ない。光が短すぎる（1 秒に 12 回より多い）のも、見えないのと同じ
            int seen = 0, moves = 0, lastAt = -1, frames = 40 * fps;
            for (int i = 0; i < frames; i++)
            {
                // 若葉色は緑がいちばん強い。赤か青が強い LED が、小鳥の光
                var f = Frame(RgbModes.Birdsong, i / (double)fps, n, speed: speed, gamma: false);
                int at = Enumerable.Range(0, n).MaxBy(k => Math.Max(f[k].R, f[k].B));
                if (Math.Max(f[at].R, f[at].B) < 0.45f) { lastAt = -1; continue; }
                seen++;
                if (lastAt >= 0 && at != lastAt) moves++;
                lastAt = at;
            }
            double share = seen / (double)frames, perSec = moves / 40.0;
            T.Check(share is > 0.45 and < 0.97 && perSec > 0.8 && (n > 10 || perSec < 12), $"{n} LEDs, speed {speed}, {fps} frames/s: birds are seen {share:P0} of the time and hop {perSec:0.0} times a second");
        }
    }

    /// <summary>さえずり: どの 4 区切りの組でも、4 種類の小鳥（青・黄・オレンジ・白）が 1 回ずつ来る。来る順番は組によって違う</summary>
    public static void TestBirdKindsTakeTurns()
    {
        var orders = Enumerable.Range(-2, 500).Select(g => string.Concat(Enumerable.Range(0, 4).Select(i => AmbientEffects.BirdKind(g * 4L + i)))).ToList();
        T.Check(orders.All(o => string.Concat(o.Order()) == "0123"), "every group of four has each bird once");
        T.Check(orders.Distinct().Count() == 8, $"the order changes ({orders.Distinct().Count()} different orders)");
        // 実際に 4 色とも見える（1 分間、10 個の LED）
        var seen = new HashSet<string>();
        for (int i = 0; i < 60 * 60; i++)
            foreach (var c in Frame(RgbModes.Birdsong, i / 60.0, 10, gamma: false))
                if (c.B > 0.8f && c.R < 0.35f) seen.Add("blue");
                else if (c.R > 0.8f && c.B > 0.7f) seen.Add("white");
                else if (c.R > 0.8f && c.B < 0.3f) seen.Add(c.G > 0.65f ? "yellow" : c.G < 0.48f ? "orange" : "");
        T.Check(new[] { "blue", "white", "yellow", "orange" }.All(seen.Contains), $"blue, yellow, orange and white birds all appear within a minute ({string.Join(", ", seen.Where(x => x != ""))})");
    }

    /// <summary>波・さえずりは、どの速さでも強い点滅（0.1 秒に 0.2 以上の上がり）が 1 秒に 3 回まで（WCAG 2.3.1。ファン 1 個分の 8〜16 個でも）</summary>
    public static void TestWaveAndBirdsongStayWithinThreeFlashes()
    {
        var dev = new RgbDevice(0, "Board", 109, 0, new[] { 100, 9 }, "HID: x") { ZoneNames = new[] { "Addressable Header 1", "PCB" }, LooseZones = new[] { true, false } };
        foreach (string mode in new[] { RgbModes.Wave, RgbModes.Birdsong })
        foreach (double speed in new[] { 1, 2.5, 6.5, 10 })
        {
            var r = new DeviceRenderer(dev);
            var cfg = new RgbConfig { Mode = mode, Gamma = true, Speed = speed, StaticColor = "#00B4FF" };
            var fr = new List<SparkleFrame>();
            for (int i = 0; i < 60 * 60; i++)
            {
                var o = new Rgb[109];
                r.Render(new RenderInput { Cfg = cfg, T = i / 60.0, TEval = i / 60.0 }, o);
                fr.Add(new SparkleFrame(i / 60.0, Array.Empty<LinColor>(), o));
            }
            var most = new[] { (0, 8), (0, 10), (0, 12), (0, 16), (0, 100), (100, 109) }.Select(z => SparkleRun.MaxPerSecond(SparkleRun.StrongFlashes(fr, z.Item1, z.Item2))).ToList();
            T.Check(most.Max() <= FlashGuard.MaxPerSecond, $"{mode} at speed {speed}: at most 3 strong flashes a second (first 8, 10, 12, 16, 100 LEDs and the board: {string.Join(", ", most)})");
        }
    }

    /// <summary>LED の少ない場所（1〜12 個）: 波は濃い青から白い泡まで変わり、小鳥の光は LED の間に落ちず、どちらも強い点滅は 1 秒に 3 回まで</summary>
    public static void TestWaveAndBirdsongOnFewLeds()
    {
        // 大きな端子（100 個）と小さなゾーンが同じデバイスにあるとき・小さなゾーンだけのデバイス
        foreach (bool withHeader in new[] { true, false })
        foreach (int n in new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 12 })
        {
            int start = withHeader ? 100 : 0;
            var dev = withHeader
                ? new RgbDevice(0, "Board", 100 + n, 0, new[] { 100, n }, "HID: x") { ZoneNames = new[] { "Addressable Header 1", "PCB" }, LooseZones = new[] { true, false } }
                : new RgbDevice(0, "Small", n, 5, new[] { n }, "HID: x") { ZoneNames = new[] { "Logo" } };
            string where = withHeader ? $"{n} LEDs beside a header" : $"{n} LEDs";
            foreach (string mode in new[] { RgbModes.Wave, RgbModes.Birdsong })
            {
                var worst = new List<int>();
                foreach (double speed in new[] { 1, 2.5, 6.5, 10 })
                {
                    var r = new DeviceRenderer(dev);
                    var cfg = new RgbConfig { Mode = mode, Gamma = true, Speed = speed, StaticColor = "#00B4FF" };
                    var fr = new List<SparkleFrame>();
                    for (int i = 0; i < 60 * 60; i++)
                    {
                        var o = new Rgb[dev.LedCount];
                        r.Render(new RenderInput { Cfg = cfg, T = i / 60.0, TEval = i / 60.0 }, o);
                        fr.Add(new SparkleFrame(i / 60.0, Array.Empty<LinColor>(), o[start..]));
                    }
                    worst.Add(SparkleRun.MaxPerSecond(SparkleRun.StrongFlashes(fr, 0, n)));
                    if (speed != 1) continue;
                    if (mode == RgbModes.Wave)
                        T.Check(fr.Max(f => f.Out.Max(c => c.R)) > 180 && fr.Min(f => f.Out[^1].G) < 60, $"{where}: the wave goes from deep blue to white foam");
                    else
                    {
                        double share = fr.Average(f => f.Out.Any(c => Math.Max(c.R, c.B) >= 60) ? 1.0 : 0);
                        T.Check(share is > 0.55 and < 0.97, $"{where}: birds are seen {share:P0} of the time");
                    }
                }
                T.Check(worst.Max() <= FlashGuard.MaxPerSecond, $"{where}, {mode}: at most 3 strong flashes a second (speeds 1, 2.5, 6.5, 10: {string.Join(", ", worst)})");
            }
        }
    }

    /// <summary>心拍: 速さ 1 で 1 秒に 1 回、速さ 2 で 0.5 秒に 1 回「ドクン」</summary>
    public static void TestHeartbeatFollowsSpeed()
    {
        int Beats(double speed)
        {
            int beats = 0;
            float prev = 0;
            for (double t = 0; t < 10; t += 1 / 120.0)
            {
                float l = Level(Frame(RgbModes.Heartbeat, t, 4, "#FF0000", speed));
                if (l > 0.8f && prev <= 0.8f) beats++;
                prev = l;
            }
            return beats;
        }
        int one = Beats(1), two = Beats(2);
        T.Check(one is >= 9 and <= 11, $"speed 1: about 10 beats in 10 s ({one})");
        T.Check(two is >= 19 and <= 21, $"speed 2: about 20 beats in 10 s ({two})");
    }

    /// <summary>グラボ（書き込みを減らすデバイス）は止まった絵にする。「虹・呼吸も動かす」なら動かす</summary>
    public static void TestGpuStaysStill()
    {
        var gpu = new RgbDevice(1, "NVIDIA GeForce RTX 5070 Ti", 6, RgbDevice.TypeGpu, new[] { 1, 1, 1, 1, 1, 1 }, "I2C: x");
        Rgb[] Render(string mode, double t, bool animate)
        {
            var r = new DeviceRenderer(gpu);
            var input = new RenderInput
            {
                Cfg = new RgbConfig { Mode = mode, Brightness = 100, Gamma = true, StaticColor = "#0060FF" },
                Device = new RgbDeviceSettings { Name = gpu.Name, AnimateOnGpu = animate }, T = t, TEval = t,
            };
            var o = new Rgb[6];
            r.Render(input, o);
            return o;
        }
        foreach (var mode in new[] { RgbModes.Wave, RgbModes.Aurora, RgbModes.Fire, RgbModes.Mood })
        {
            T.Check(Render(mode, 1, false).SequenceEqual(Render(mode, 7.3, false)), $"{mode}: still on a GPU");
            T.Check(!Render(mode, 1, true).SequenceEqual(Render(mode, 7.3, true)), $"{mode}: moves on a GPU with \"animate\" on");
        }
    }

    /// <summary>デバイス・ゾーンごとの光り方にも選べる（例: キーボードだけ流れ星）</summary>
    public static void TestUsableAsDeviceOverride()
    {
        foreach (var mode in RgbModes.Ambient)
            T.Check(RgbLightModes.Normalize(mode) == mode, $"{mode}: allowed per device / zone");
    }

    // ================================================================
    // ムード（音に反応しない光り方）

    /// <summary>色相（度）。色がほとんどないときは NaN</summary>
    private static double Hue(LinColor c)
    {
        double r = c.R, g = c.G, b = c.B, max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        if (max <= 1e-4 || max - min < 0.15 * max) return double.NaN;
        double h = max == r ? (g - b) / (max - min) : max == g ? 2 + (b - r) / (max - min) : 4 + (r - g) / (max - min);
        return (h * 60 + 360) % 360;
    }

    private static double HueGap(double a, double b) { double d = Math.Abs(a - b) % 360; return d > 180 ? 360 - d : d; }

    /// <summary>LED の並びでの色相の広がり（2 つの LED の色相のいちばん大きい差。度）</summary>
    private static double HueSpread(LinColor[] f)
    {
        var hues = f.Select(Hue).Where(h => !double.IsNaN(h)).ToList();
        double worst = 0;
        foreach (var a in hues) foreach (var b in hues) worst = Math.Max(worst, HueGap(a, b));
        return worst;
    }

    /// <summary>
    /// 30 秒間の見た目の特徴: 明るさのむら（LED の並びで、いちばん暗い LED がいちばん明るい LED よりどれだけ暗いか。0〜1）・
    /// 色相の広がり（LED の並び）・時間での色相の動き（真ん中の LED の、30 秒間の色相の範囲）
    /// </summary>
    private static (double Contrast, double Spread, double HueTravel) Look(string mode, string palette = Palettes.Rainbow)
    {
        double contrast = 0, spread = 0;
        var mid = new List<double>();
        int frames = 0;
        for (double t = 0; t < 30; t += 0.25)
        {
            var f = Frame(mode, t, 60, palette: palette, gamma: false);
            float max = f.Max(c => c.MaxChannel), min = f.Min(c => c.MaxChannel);
            contrast += max > 1e-4f ? 1 - min / max : 0;
            spread += HueSpread(f);
            double h = Hue(f[30]);
            if (!double.IsNaN(h)) mid.Add(h);
            frames++;
        }
        double travel = 0;
        foreach (var a in mid) foreach (var b in mid) travel = Math.Max(travel, HueGap(a, b));
        return (contrast / frames, spread / frames, travel);
    }

    /// <summary>
    /// ムードは、ほかの光り方とはっきり違って見える（見た目の特徴で比べる。パレット「レインボー」）:
    ///   ムード: ほぼ 1 色でむらがない（色相の広がり 60° 以下・むら 0.35 以下。レインボーは 150° 以上、オーロラはむらが大きい）・
    ///     時間で色が移り変わる（30 秒で 90° 以上。呼吸は色が変わらない）
    /// </summary>
    public static void TestStandaloneModesLookDistinct()
    {
        var look = new[] { RgbModes.Mood, RgbModes.Rainbow, RgbModes.Wave, RgbModes.Aurora, RgbModes.Breathing, RgbModes.Meteor }
            .ToDictionary(m => m, m => Look(m));
        foreach (var (m, l) in look) T.Info($"{m,-10} contrast {l.Contrast:F2}  hue spread {l.Spread:F0}°  hue travel {l.HueTravel:F0}°");
        var mood = look[RgbModes.Mood];
        T.Check(mood.Spread <= 60 && look[RgbModes.Rainbow].Spread >= 150, $"Mood is almost one colour along the LEDs, Rainbow is not ({mood.Spread:F0}° / {look[RgbModes.Rainbow].Spread:F0}°)");
        T.Check(mood.Contrast <= 0.35 && look[RgbModes.Aurora].Contrast >= 0.5, $"Mood is even, Aurora has bright bands ({mood.Contrast:F2} / {look[RgbModes.Aurora].Contrast:F2})");
        T.Check(mood.HueTravel >= 90 && look[RgbModes.Breathing].HueTravel < 5, $"Mood drifts through the palette, Breathing keeps its colour ({mood.HueTravel:F0}° / {look[RgbModes.Breathing].HueTravel:F0}°)");
    }

    /// <summary>
    /// ムードは音に反応しない: 音楽の音（大きな低音・キック）があってもなくても、描く色はまったく同じ。
    /// 60 コマ／秒で、1 コマの色の変化が小さい（ちらつかない）
    /// </summary>
    public static void TestStandaloneModesIgnoreSoundAndDoNotFlicker()
    {
        var dev = new RgbDevice(3, "Strip", 30, 4, null, "HID: x");
        foreach (var mode in new[] { RgbModes.Mood })
        {
            var quiet = new DeviceRenderer(dev);
            var loud = new DeviceRenderer(dev);
            var cfg = new RgbConfig { Mode = mode, Brightness = 100, Gamma = true, ModePalette = Palettes.Neon };
            var a = new Rgb[30];
            var b = new Rgb[30];
            var prev = new Rgb[30];
            bool same = true;
            int worstStep = 0;
            for (int k = 0; k < 60 * 20; k++)
            {
                double t = 5 + k / 60.0;
                var qi = new RenderInput { Cfg = cfg, T = t, TEval = t, Dt = 1 / 60.0 };
                var li = new RenderInput { Cfg = cfg, T = t, TEval = t, Dt = 1 / 60.0, Music = MusicTuning.Resolve(cfg) };
                li.Frame.GateOpen = true;
                li.Frame.Activity = 1;
                li.Frame.BassE = li.Frame.MidE = li.Frame.TrebleE = k % 30 < 3 ? 1f : 0.2f;
                li.Frame.LoudVU = k % 30 < 3 ? 1f : 0.3f;
                if (k % 30 == 0) li.Events.Add(new AudioEvent(k + 1, AudioEventKind.Kick, t, 3f));
                quiet.Render(qi, a);
                loud.Render(li, b);
                same &= a.SequenceEqual(b);
                if (k > 60)
                    for (int i = 0; i < 30; i++)
                        worstStep = Math.Max(worstStep, Math.Max(Math.Abs(a[i].R - prev[i].R), Math.Max(Math.Abs(a[i].G - prev[i].G), Math.Abs(a[i].B - prev[i].B))));
                Array.Copy(a, prev, 30);
            }
            T.Check(same, $"{mode}: the same colours with or without music (it does not react to sound)");
            T.Check(worstStep <= 24, $"{mode}: no sudden jumps between frames at 60 fps (largest step {worstStep} of 255)");
        }
    }

    /// <summary>ムードは「色の組み合わせ」の色で光る。「選んだ色だけ」なら、その色だけ</summary>
    public static void TestStandaloneModesUseTheModePalette()
    {
        foreach (var mode in new[] { RgbModes.Mood })
        {
            T.Check(!Frame(mode, 5, palette: Palettes.Ocean).SequenceEqual(Frame(mode, 5, palette: Palettes.Fire)), $"{mode}: a different palette gives different colours");
            // 選んだ色だけ: どの LED も、選んだ色（赤）
            bool red = true;
            for (double t = 0; t < 20; t += 0.5)
                foreach (var c in Frame(mode, t, 30, "#FF0000", palette: Palettes.Solid, gamma: false))
                    if (c.MaxChannel > 0.02f && !(c.R > 0 && c.G <= c.R * 0.02f && c.B <= c.R * 0.02f)) red = false;
            T.Check(red, $"{mode}: the Solid palette shows only the chosen colour");
            T.Check(!Frame(mode, 5, color: "#FF0000", palette: Palettes.Mono).SequenceEqual(Frame(mode, 5, color: "#00FF00", palette: Palettes.Mono)),
                $"{mode}: the Mono palette follows the chosen colour");
        }
    }
}
