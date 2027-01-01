// ==================================================
// MusicRoleTests.cs - 音楽連動の「パーツごとの役割」「選んだ色だけ」と、音ごとに見分けやすくした「きらめき」のテスト
// Dependencies: .NET 8 (MIT License)
// See CREDITS.txt for full license details.
// ==================================================

using ProFanController;

namespace LogicTests;

public static class MusicRoleTests
{
    private static RgbDevice Board() => new(0, "ASRock B860", 34, RgbDevice.TypeMotherboard, new[] { 1, 8, 8, 8, 9 }, "HID: test")
    {
        ZoneNames = new[] { "RGB LED 1 Header", "Addressable Header 1", "Addressable Header 2", "Addressable Header 3", "PCB" },
    };

    private sealed class Run
    {
        public readonly DeviceRenderer R;
        public readonly RenderInput In = new();
        private readonly Rgb[] _out;
        private double _last = double.NaN;

        public Run(RgbDevice dev, ResolvedMusic m, RgbDeviceSettings ds)
        {
            R = new DeviceRenderer(dev);
            _out = new Rgb[dev.LedCount];
            In.Cfg = new RgbConfig { Mode = RgbModes.Music, Brightness = 100, Gamma = false, StaticColor = "#FF0000" };
            In.Music = m;
            In.Device = ds;
            In.Frame.GateOpen = true;
            In.Frame.Activity = 1;
        }

        public void Step(double t, params AudioEvent[] events)
        {
            In.T = In.TEval = In.Frame.T = t;
            In.TPrevEval = double.IsNaN(_last) ? t : _last;
            In.Dt = double.IsNaN(_last) ? 0 : t - _last;
            In.Events.Clear();
            In.Events.AddRange(events);
            R.Render(In, _out);
            _last = t;
        }

        /// <summary>LED [from, from+n) の明るさ（いちばん強い色の成分）の平均</summary>
        public float Avg(int from, int n)
        {
            var l = R.LastLight;
            float s = 0;
            for (int i = from; i < from + n; i++) s += l[i].MaxChannel;
            return s / n;
        }
    }

    public static void TestSolidPalette()
    {
        var p = ColorPalette.Get(Palettes.Solid, "#FF0000");
        bool same = true;
        var first = p.ScreenAt(0);
        for (double x = 0; x < 1; x += 0.05) same &= p.ScreenAt(x) == first;
        T.Check(same && first.R > 240 && first.G < 20 && first.B < 20, $"solid palette: every position is the chosen colour ({first})");
        T.Check(!ReferenceEquals(p, ColorPalette.Get(Palettes.Solid, "#00FF00")), "solid palette depends on the chosen colour");
        T.Check(Palettes.UsesStaticColor(Palettes.Solid) && Palettes.UsesStaticColor(Palettes.Mono) && !Palettes.UsesStaticColor(Palettes.Neon), "which palettes use the chosen colour");

        // 選んだ色だけ: ビートで色替えでも色は変わらない（明るさだけ）
        var m = ResolvedMusic.Default with { Palette = Palettes.Solid, MinBrightness = 0, TempoMode = TempoModes.Off };
        var r = new Run(new RgbDevice(5, "Strip", 10, 4, null, "HID: s"), m, new RgbDeviceSettings { Name = "Strip" });
        bool red = true;
        for (int i = 0; i < 20; i++)
        {
            double t = 1 + i * 0.25;
            r.Step(t, new AudioEvent(i + 1, AudioEventKind.Kick, t, 2f));
            var c = r.R.LastLight[0];
            if (c.MaxChannel > 0.05f) red &= c.R >= c.MaxChannel - 1e-4f && c.G < 0.1f * c.R && c.B < 0.1f * c.R;
        }
        T.Check(red, "beat-hue with the solid palette stays red on every beat");
    }

}
