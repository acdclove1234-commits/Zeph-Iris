// ==================================================
// StyleMigrationTests.cs - 音楽連動の光り方を 1 つにしたことのテスト
//   (なくした光り方を選んでいた設定の読み替え: 全体・デバイス・ゾーン、プリセット。音に反応しない光り方になったムードの置き換え。
//    なくしたプリセット「映画・ゲーム」の置き換え。カードの並べ方)
// Dependencies: .NET 8 (MIT License)
// See CREDITS.txt for full license details.
// ==================================================

using ProFanController;

namespace LogicTests;

public static class StyleMigrationTests
{
    /// <summary>6.15.13 までに選べた、なくした光り方（ムードは音に反応しない光り方にもなるので、別に確かめる）</summary>
    private static readonly string[] Old =
        { "BeatHue", "Meter", "Spectrum", "Ripple", "Ensemble", "Role", "Pulse", "Strobe", "Chase", "Mix", "Energy", "Scroll" };

    /// <summary>光り方は 1 つだけ。古い名前は、読み替えるためにだけ知っている</summary>
    public static void TestOnlyOneStyle()
    {
        var names = typeof(MusicStyles).GetFields().Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToArray();
        T.Check(names.SequenceEqual(new[] { MusicStyles.Sparkle }), $"one music style is left ({string.Join(", ", names)})");
        foreach (var old in Old.Append("Mood")) T.Check(MusicStyles.IsRemoved(old) && MusicStyles.IsKnown(old), $"{old}: known as a removed style");
        T.Check(!MusicStyles.IsRemoved(MusicStyles.Sparkle) && MusicStyles.IsKnown(MusicStyles.Sparkle) && !MusicStyles.IsKnown("Bogus") && !MusicStyles.IsKnown(null),
            "Sparkle is not a removed style, other names are unknown");
        foreach (EffectVariant v in Enum.GetValues<EffectVariant>())
            T.Check(EffectCatalog.Create(v) is SparkleEffect, $"{v}: drawn by the one music effect");
    }

    /// <summary>
    /// 全体の光り方: どの古い名前・知らない名前も今の光り方になり（設定ファイルを読んだとき）、光り方のほかの設定は変わらない
    /// </summary>
    public static void TestGlobalStyleMigrates()
    {
        foreach (var old in Old.Append("NoSuchStyle").Append(MusicStyles.Sparkle))
        foreach (string mode in new[] { RgbModes.Music, RgbModes.Rainbow })
        {
            var cfg = AppConfig.FromJson("{ \"Rgb\": { \"Mode\": \"" + mode + "\", \"MusicStyle\": \"" + old
                + "\", \"Brightness\": 55, \"Sensitivity\": 1.5, \"Music\": { \"Palette\": \"Sunset\", \"Intensity\": \"High\", \"ReduceFlashing\": false, \"AudioDelayMs\": 120 } } }");
            var g = cfg.Rgb;
            T.Check(g.Mode == mode && g.MusicStyle == MusicStyles.Sparkle && g.Brightness == 55 && g.Sensitivity == 1.5
                && g.Music is { Palette: Palettes.Sunset, Intensity: Intensities.High, ReduceFlashing: false, AudioDelayMs: 120 },
                $"{mode}: saved global style {old} → Sparkle, everything else kept ({g.Mode}, {g.MusicStyle}, {g.Music.Palette}, {g.Music.Intensity})");
            T.Check(AppConfig.FromJson(cfg.ToJson()).ToJson() == cfg.ToJson(), $"{mode}, {old}: a second load changes nothing");
        }
    }

    /// <summary>
    /// 全体で音楽連動の「流れる波」「ムード」を使っていた設定を読む。「ムード」は音に反応しない光り方になる。
    /// 色の組み合わせは、音楽連動で選んでいた色の組み合わせのまま。音楽連動でなかった（使っていなかった）なら、光り方は変えない
    /// </summary>
    public static void TestRemovedWaveAndStandaloneMoodMigration()
    {
        foreach (var (old, mode, style) in new[] { ("Mood", RgbModes.Mood, MusicStyles.Sparkle) })
        {
            var cfg = AppConfig.FromJson("{ \"Rgb\": { \"Mode\": \"Music\", \"MusicStyle\": \"" + old + "\", \"Speed\": 2.5, \"Music\": { \"Palette\": \"Neon\" } } }");
            T.Check(cfg.Rgb.Mode == mode, $"Music + {old} → the standalone {mode} mode ({cfg.Rgb.Mode})");
            T.Check(cfg.Rgb.ModePalette == Palettes.Neon, $"Music + {old}: the new mode keeps the music palette ({cfg.Rgb.ModePalette})");
            T.Check(cfg.Rgb.MusicStyle == style && cfg.Rgb.Music.Palette == Palettes.Neon && cfg.Rgb.Speed == 2.5,
                $"Music + {old}: the music style for later is {style}, palette and speed are kept ({cfg.Rgb.MusicStyle}, {cfg.Rgb.Music.Palette}, {cfg.Rgb.Speed})");
            T.Check(RgbEffects.IsAnimated(mode), $"{mode}: drawn every frame");
            // 保存し直して読んでも同じ（2 回目は何も変えない）
            var again = AppConfig.FromJson(cfg.ToJson());
            T.Check(again.Rgb.Mode == mode && again.Rgb.MusicStyle == style && again.Rgb.ModePalette == Palettes.Neon, $"{old}: a second load keeps the result");

            var other = AppConfig.FromJson("{ \"Rgb\": { \"Mode\": \"Rainbow\", \"MusicStyle\": \"" + old + "\", \"Music\": { \"Palette\": \"Neon\" } } }");
            T.Check(other.Rgb.Mode == RgbModes.Rainbow && other.Rgb.MusicStyle == style && other.Rgb.ModePalette == Palettes.Rainbow,
                $"Rainbow + unused {old}: the mode stays Rainbow, the style becomes {style}, the mode palette is the default ({other.Rgb.Mode}, {other.Rgb.MusicStyle}, {other.Rgb.ModePalette})");
        }
        var wave = AppConfig.FromJson("""{ "Rgb": { "Mode": "Wave", "Speed": 2.5, "StaticColor": "#36A04F", "DeviceSettings": [{ "Name": "strip", "LightMode": "Wave" }] } }""");
        T.Check(wave.Rgb.Mode == RgbModes.Wave && wave.Rgb.Speed == 2.5 && wave.Rgb.StaticColor == "#36A04F"
            && wave.Rgb.DeviceSettings.Single().LightMode == RgbModes.Wave && !RgbModes.All.Contains("FlowWave")
            && !RgbLightModes.Overrides.Contains("FlowWave"), "Wave keeps its speed, colour and device selection, FlowWave is absent from both menus");
        var chase = AppConfig.FromJson("{ \"Rgb\": { \"Mode\": \"Music\", \"MusicStyle\": \"Chase\" } }");
        T.Check(chase.Rgb.Mode == RgbModes.Music && chase.Rgb.MusicStyle == MusicStyles.Sparkle, $"Music + Chase → still music, Sparkle ({chase.Rgb.Mode}, {chase.Rgb.MusicStyle})");
        // 新しい光り方の名前も、そのまま読める。知らない色の組み合わせは「レインボー」
        var fresh = AppConfig.FromJson("{ \"Rgb\": { \"Mode\": \"FlowWave\", \"ModePalette\": \"Bogus\" } }");
        T.Check(fresh.Rgb.Mode == RgbModes.Temperature && fresh.Rgb.ModePalette == Palettes.Rainbow, $"FlowWave falls back to the default, unknown mode palette → Rainbow ({fresh.Rgb.ModePalette})");
        T.Check(new RgbConfig().ModePalette == Palettes.Rainbow, "the mode palette defaults to Rainbow");

        // 6.15.10 のプリセット「チル」（ムード・控えめ・オーシャン）: 光り方はムード（音に反応しない）、音楽連動の強さと色はそのまま
        var old615 = new RgbConfig { Mode = RgbModes.Music };
        MusicTuning.ApplyIntensity(old615.Music, Intensities.Subtle);
        old615.Music.Palette = Palettes.Ocean;
        old615.MusicStyle = "Mood";
        var app = new AppConfig { Rgb = old615 };
        app.Normalize();
        T.Check(app.Rgb.Mode == RgbModes.Mood && app.Rgb.ModePalette == Palettes.Ocean && app.Rgb.MusicStyle == MusicStyles.Sparkle
            && app.Rgb.Music.Intensity == Intensities.Subtle && app.Rgb.Music.Palette == Palettes.Ocean,
            $"6.15.10 Chill (Mood): standalone Mood in Ocean; the music side keeps its intensity and palette ({app.Rgb.Mode}, {app.Rgb.ModePalette}, {app.Rgb.MusicStyle}, {app.Rgb.Music.Intensity}, {app.Rgb.Music.Palette})");
    }

    /// <summary>
    /// デバイス・ゾーンで選んでいた音楽連動の「流れる波」「ムード」: 全体が音楽連動で、光り方を上書きしていなければ、そのデバイス・ゾーンの
    /// 光り方を音に反応しない「流れる波」「ムード」にする。ゾーンでほかの音楽の光り方を選んでいるデバイス・光り方を上書きしているもの・
    /// 全体が音楽連動でない設定では「自動」
    /// </summary>
    public static void TestDeviceAndZoneStandaloneMigration()
    {
        var cfg = AppConfig.FromJson("""
            { "Rgb": { "Mode": "Music", "MusicStyle": "BeatHue", "Music": { "Palette": "Sunset" }, "DeviceSettings": [
                { "Name": "A", "Effect": "Scroll" },
                { "Name": "B", "Effect": "Mood", "LightMode": "Static" },
                { "Name": "C", "Effect": "Scroll", "Zones": [ { "Name": "Z1", "Effect": "Meter" } ] },
                { "Name": "D", "Effect": "Auto", "Zones": [ { "Name": "Z1", "Effect": "Mood" }, { "Name": "Z2", "Effect": "Scroll", "LightMode": "Fire" } ] },
                { "Name": "E", "Effect": "Scroll", "Zones": [ { "Name": "Z1", "Effect": "Mood" }, { "Name": "Z2", "Effect": "Scroll" }, { "Name": "Z3", "Effect": "Device", "Reverse": true } ] },
                { "Name": "F", "Effect": "Chase", "Zones": [ { "Name": "Z1", "Effect": "Chase" } ] }
            ] } }
            """);
        var d = cfg.Rgb.DeviceSettings.ToDictionary(x => x.Name);
        T.Check(cfg.Rgb.Mode == RgbModes.Music && cfg.Rgb.MusicStyle == MusicStyles.Sparkle, "the global mode stays music");
        T.Check(d["A"].LightMode == "" && d["A"].Effect == EffectCatalog.Auto, $"device Scroll → Auto ({d["A"].LightMode}, {d["A"].Effect})");
        T.Check(d["B"].LightMode == RgbModes.Static && d["B"].Effect == EffectCatalog.Auto, $"device Mood under a Static override → Auto, Static kept ({d["B"].LightMode}, {d["B"].Effect})");
        T.Check(d["C"].LightMode == "" && d["C"].Effect == EffectCatalog.Auto && d["C"].ZoneFor("Z1") is null or { Effect: EffectCatalog.Auto, LightMode: "" },
            $"device Scroll with a music zone → both follow the global music ({d["C"].LightMode}, {d["C"].Effect})");
        var dz1 = d["D"].ZoneFor("Z1");
        var dz2 = d["D"].ZoneFor("Z2");
        T.Check(dz1 is { LightMode: RgbModes.Mood, Effect: RgbZoneSettings.SameAsDevice }, $"zone Mood → zone mode Mood ({dz1?.LightMode}, {dz1?.Effect})");
        T.Check(dz2 is { LightMode: RgbModes.Fire, Effect: EffectCatalog.Auto }, $"zone Scroll under a Fire override → Auto, Fire kept ({dz2?.LightMode}, {dz2?.Effect})");
        T.Check(d["E"].LightMode == "" && d["E"].ZoneFor("Z1")?.LightMode == RgbModes.Mood && d["E"].ZoneFor("Z2")?.Effect == EffectCatalog.Auto
            && d["E"].ZoneFor("Z3")?.Reverse == true,
            "device Scroll with Mood / Scroll / same-as-device zones → Auto; the Mood zone gets Mood; the Scroll zone simply follows the device");
        T.Check(d["F"].Effect == EffectCatalog.Auto && d["F"].ZoneFor("Z1") is null or { Effect: EffectCatalog.Auto, LightMode: "" } && d["F"].LightMode == "",
            "device and zone Chase → Auto (still music)");
        T.Check(cfg.Rgb.ModePalette == Palettes.Sunset, $"a device moved to a standalone mode keeps the music palette ({cfg.Rgb.ModePalette})");
        bool listed = cfg.Rgb.DeviceSettings.All(x => x.Effect == EffectCatalog.Auto && x.Zones.All(z => IsZoneValue(z.Effect))
            && RgbLightModes.Normalize(x.LightMode) == x.LightMode && x.Zones.All(z => RgbLightModes.Normalize(z.LightMode) == z.LightMode));
        T.Check(listed, "no removed style name is left, and every saved mode is one of the menu choices");
        var again = AppConfig.FromJson(cfg.ToJson());
        T.Check(again.ToJson() == cfg.ToJson(), "a second load changes nothing");

        // 全体が音楽連動でないとき（デバイスの音楽の光り方は使われていなかった）: 「自動」
        var off = AppConfig.FromJson("""
            { "Rgb": { "Mode": "Rainbow", "Music": { "Palette": "Sunset" }, "DeviceSettings": [
                { "Name": "A", "Effect": "Scroll", "Zones": [ { "Name": "Z1", "Effect": "Mood", "Reverse": true } ] } ] } }
            """);
        var a = off.Rgb.DeviceSettings.Single();
        T.Check(off.Rgb.Mode == RgbModes.Rainbow && a.LightMode == "" && a.Effect == EffectCatalog.Auto && a.ZoneFor("Z1")?.Effect == EffectCatalog.Auto
            && (a.ZoneFor("Z1")?.LightMode ?? "") == "" && off.Rgb.ModePalette == Palettes.Rainbow,
            "not in music mode: device and zone Scroll / Mood → Auto, no mode change");

        // 旧「流れる波」の移行後も、デバイスで選んだムードを保つ
        var both = AppConfig.FromJson("""
            { "Rgb": { "Mode": "Music", "MusicStyle": "Scroll", "DeviceSettings": [ { "Name": "GPU", "Effect": "Mood" }, { "Name": "RAM", "Effect": "Meter" } ] } }
            """);
        var bd = both.Rgb.DeviceSettings.ToDictionary(x => x.Name);
        T.Check(both.Rgb.Mode == RgbModes.Music && both.Rgb.MusicStyle == MusicStyles.Sparkle && bd["GPU"].LightMode == RgbModes.Mood && bd["RAM"].Effect == EffectCatalog.Auto && bd["RAM"].LightMode == "",
            "global Scroll + device Mood → global music, the device stays Mood; the other device follows the music");
    }

    /// <summary>
    /// 全体がムード（6.15.10 のプリセット「チル」など）で、デバイス・ゾーンでほかの音楽の光り方を選んでいた設定:
    /// 全体は音楽連動のままにして、その部分は音楽に反応したまま。ムードで光っていた部分には光り方の上書き「ムード」を付ける。
    /// 設定のないデバイス・ゾーンは、見つかったときに付ける（ApplyPendingMood）。2 回目の読み込みでは何も変えない。
    /// あとから一覧に出たデバイスにも付ける（最初の一覧で PendingMood を消した版は、あとのデバイスが「きらめき」になっていた）
    /// </summary>
    public static void TestGlobalMoodKeepsMusicOverrides()
    {
        var cfg = AppConfig.FromJson("""
            { "Rgb": { "Mode": "Music", "MusicStyle": "Mood", "Music": { "Palette": "Ocean" }, "DeviceSettings": [
                { "Name": "Strip", "Effect": "Spectrum" },
                { "Name": "RAM", "Effect": "Meter" },
                { "Name": "Board", "Effect": "Auto", "Zones": [ { "Name": "Header 1", "Effect": "BeatHue" }, { "Name": "Header 2", "Effect": "Device", "Reverse": true },
                    { "Name": "Header 3", "Effect": "Auto" }, { "Name": "Header 4", "Effect": "Mood" } ] },
                { "Name": "GPU", "Effect": "Mood" },
                { "Name": "Kbd", "Effect": "Auto", "LightMode": "Static" },
                { "Name": "Mouse", "Effect": "Mix" }
            ] } }
            """);
        var rgb = cfg.Rgb;
        var d = rgb.DeviceSettings.ToDictionary(x => x.Name);
        T.Check(rgb.Mode == RgbModes.Music && rgb.MusicStyle == MusicStyles.Sparkle && rgb.ModePalette == Palettes.Ocean,
            $"global Mood with music overrides: the global mode stays music (Sparkle for the rest), the Mood palette is the music palette ({rgb.Mode}, {rgb.MusicStyle}, {rgb.ModePalette})");
        T.Check(d["Strip"] is { Effect: EffectCatalog.Auto, LightMode: "" } && d["RAM"] is { Effect: EffectCatalog.Auto, LightMode: "" },
            "devices with another music style keep reacting to sound");
        T.Check(d["Mouse"] is { Effect: EffectCatalog.Auto, LightMode: "" }, $"device Mix still reacts to sound ({d["Mouse"].Effect})");
        T.Check(d["GPU"] is { LightMode: RgbModes.Mood, Effect: EffectCatalog.Auto }, $"device Mood → the Mood override ({d["GPU"].LightMode}, {d["GPU"].Effect})");
        T.Check(d["Kbd"] is { LightMode: RgbModes.Static }, "a device with a light override keeps it");
        var b = d["Board"];
        T.Check(b.LightMode == "" && b.ZoneFor("Header 1") is { Effect: EffectCatalog.Auto, LightMode: "" },
            $"device that followed the global Mood but has a BeatHue zone: no device override, that zone still reacts to sound ({b.LightMode})");
        T.Check(b.ZoneFor("Header 2") is { LightMode: RgbModes.Mood, Effect: RgbZoneSettings.SameAsDevice, Reverse: true }
            && b.ZoneFor("Header 3") is { LightMode: RgbModes.Mood } && b.ZoneFor("Header 4") is { LightMode: RgbModes.Mood, Effect: RgbZoneSettings.SameAsDevice },
            "its zones that showed Mood (same as device, Auto, Mood) get the Mood override");
        T.Check(rgb.PendingMood is { OtherDevices: true } pm && pm.ZonesOf.SequenceEqual(new[] { "Board" }),
            $"devices and zones without settings are left for later ({rgb.PendingMood?.OtherDevices}, {string.Join(",", rgb.PendingMood?.ZonesOf ?? new())})");
        string json = cfg.ToJson();
        var again = AppConfig.FromJson(json);
        T.Check(again.ToJson() == json && again.Rgb.PendingMood is { OtherDevices: true }, "a second load changes nothing and keeps the pending part");

        // 見つかったデバイス: 設定のないデバイスはムード。Board の設定のないゾーンもムード（ほかのゾーンはそのまま）
        var devices = new List<RgbDevice>
        {
            new(0, "Strip", 30, -1, new[] { 30 }) { ZoneNames = new[] { "Strip" } },
            new(1, "Board", 40, 0, new[] { 10, 10, 10, 10, 10 }) { ZoneNames = new[] { "Header 1", "Header 2", "Header 3", "Header 4", "Header 5" } },
            new(2, "Case fans", 24),
        };
        T.Check(AppConfig.ApplyPendingMood(rgb, devices) && rgb.PendingMood is { } kept && kept.Done.Count == 3,
            "applied, and the pending part is kept for devices listed later (the listed ones are done)");
        var after = rgb.DeviceSettings.ToDictionary(x => x.Name);
        T.Check(after["Case fans"].LightMode == RgbModes.Mood, "a device without settings (it followed the global Mood) gets the Mood override");
        T.Check(after["Board"].ZoneFor("Header 5") is { LightMode: RgbModes.Mood } && after["Board"].ZoneFor("Header 1") is { Effect: EffectCatalog.Auto, LightMode: "" },
            "Board: the zone without settings gets Mood, the zone that reacts to sound is left alone");
        T.Check(after["Strip"] is { Effect: EffectCatalog.Auto, LightMode: "" } && after["Strip"].Zones.Count == 0, "Strip is left alone");
        var plan = RgbLightPlan.Build(after["Board"], 50, new[] { 10, 10, 10, 10, 10 }, k => after["Board"].ZoneFor(new[] { "Header 1", "Header 2", "Header 3", "Header 4", "Header 5" }[k]));
        T.Check(plan.Segments.Count == 1 && plan.Segments[0] is { Start: 10, Length: 40, Mode: RgbModes.Mood } && !plan.CoversAll,
            $"Board draws Mood on Header 2-5 and music on Header 1 ({string.Join(" ", plan.Segments.Select(s => $"{s.Start}+{s.Length}:{s.Mode}"))})");
        T.Check(!AppConfig.ApplyPendingMood(rgb, devices), "nothing to do the second time");
        // OpenRGB があとで見つけたデバイス（探している途中だった・あとで差した）も、設定がなければムード
        var later = new List<RgbDevice>(devices) { new(3, "RAM 2", 8) };
        T.Check(AppConfig.ApplyPendingMood(rgb, later, 60) && rgb.DeviceSettings.Single(x => x.Name == "RAM 2").LightMode == RgbModes.Mood,
            "a device listed later without settings also gets the Mood override");
        // ユーザーが戻した設定は、もう変えない
        rgb.DeviceSettings.Single(x => x.Name == "Case fans").LightMode = "";
        T.Check(!AppConfig.ApplyPendingMood(rgb, later, 120) && rgb.DeviceSettings.Single(x => x.Name == "Case fans").LightMode == "",
            "a device already done is not changed again");
        T.Check(AppConfig.ApplyPendingMood(rgb, later, AppConfig.PendingMoodGraceSec) && rgb.PendingMood is null,
            "after the devices have been listed for a while, the pending part is gone");

        // 移行のあとで音楽連動をやめていたら、何も付けない
        var other = AppConfig.FromJson(json);
        other.Rgb.Mode = RgbModes.Rainbow;
        int before = other.Rgb.DeviceSettings.Count;
        T.Check(AppConfig.ApplyPendingMood(other.Rgb, devices) && other.Rgb.PendingMood is null && other.Rgb.DeviceSettings.Count == before
            && other.Rgb.DeviceSettings.Single(x => x.Name == "Board").ZoneFor("Header 5") is null,
            "after leaving music mode, nothing is added");
        var none = AppConfig.FromJson(json);
        T.Check(!AppConfig.ApplyPendingMood(none.Rgb, Array.Empty<RgbDevice>()) && none.Rgb.PendingMood is not null, "no devices yet → kept for later");
    }

    /// <summary>
    /// 全体がムードで、ほかの音楽の光り方を選んだ部分がない: 全体をムードにする（デバイス・ゾーンのムードは全体と同じなので、上書きにしない）
    /// </summary>
    public static void TestPendingMoodIsDroppedAfterAnotherStyle()
    {
        // 6.15.13 が残した移行の続き: 全体の光り方をそのあと選び直していたら、設定のないデバイスをムードにしない
        foreach (var (style, keep) in new[] { ("Sparkle", true), ("BeatHue", false) })
        {
            var cfg = AppConfig.FromJson($$"""{ "Rgb": { "Mode": "Music", "MusicStyle": "{{style}}", "PendingMood": { "OtherDevices": true, "MusicStyle": "Sparkle" } } }""");
            string json = cfg.ToJson();
            T.Check(cfg.Rgb.PendingMood is { MusicStyle: null } p && p.OtherDevices == keep && AppConfig.FromJson(json).ToJson() == json,
                $"pending Mood with the global style {style}: other devices {(keep ? "still" : "no longer")} become Mood, and a second load changes nothing");
        }
    }

    public static void TestGlobalMoodWithoutMusicOverrides()
    {
        var cfg = AppConfig.FromJson("""
            { "Rgb": { "Mode": "Music", "MusicStyle": "Mood", "Music": { "Palette": "Sunset" }, "DeviceSettings": [
                { "Name": "GPU", "Effect": "Mood" },
                { "Name": "Board", "Effect": "Auto", "Zones": [ { "Name": "Header 1", "Effect": "Mood" }, { "Name": "Header 2", "Effect": "Meter", "LightMode": "Fire" } ] },
                { "Name": "Kbd", "Effect": "Spectrum", "LightMode": "Static" }
            ] } }
            """);
        var d = cfg.Rgb.DeviceSettings.ToDictionary(x => x.Name);
        T.Check(cfg.Rgb.Mode == RgbModes.Mood && cfg.Rgb.ModePalette == Palettes.Sunset && cfg.Rgb.PendingMood is null,
            $"no other music part: the global mode becomes Mood in the music palette, nothing pending ({cfg.Rgb.Mode}, {cfg.Rgb.ModePalette})");
        T.Check(d["GPU"] is { LightMode: "", Effect: EffectCatalog.Auto } && d["Board"].LightMode == "" && d["Board"].ZoneFor("Header 1") is { LightMode: "", Effect: EffectCatalog.Auto },
            "device and zone Mood simply follow the global Mood");
        T.Check(d["Board"].ZoneFor("Header 2") is { LightMode: RgbModes.Fire } && d["Kbd"].LightMode == RgbModes.Static,
            "music styles under a light override were not used, the overrides are kept");
        T.Check(AppConfig.FromJson(cfg.ToJson()).ToJson() == cfg.ToJson(), "a second load changes nothing");
    }

    /// <summary>
    /// デバイスがムードで、ゾーンでほかの音楽の光り方を選んでいた（全体は音楽連動）: そのゾーンは音楽のまま、デバイスと同じだったゾーン・
    /// 設定のないゾーンはムードのまま
    /// </summary>
    public static void TestDeviceMoodWithMusicZone()
    {
        var cfg = AppConfig.FromJson("""
            { "Rgb": { "Mode": "Music", "MusicStyle": "Ripple", "Music": { "Palette": "Neon" }, "DeviceSettings": [
                { "Name": "Case fans", "Effect": "Mood", "Zones": [ { "Name": "Z1", "Effect": "BeatHue" }, { "Name": "Z2", "Effect": "Device" }, { "Name": "Z4", "Effect": "Auto" } ] }
            ] } }
            """);
        var rgb = cfg.Rgb;
        var c = rgb.DeviceSettings.Single();
        T.Check(rgb.Mode == RgbModes.Music && rgb.MusicStyle == MusicStyles.Sparkle && rgb.ModePalette == Palettes.Neon, "the global mode stays music, the Mood palette is the music palette");
        T.Check(c.LightMode == "" && c.Effect == EffectCatalog.Auto && c.ZoneFor("Z1") is { Effect: EffectCatalog.Auto, LightMode: "" },
            "the device has a zone that reacts to sound: no device override, the zone still reacts to sound");
        T.Check(c.ZoneFor("Z2") is { LightMode: RgbModes.Mood, Effect: RgbZoneSettings.SameAsDevice }, $"the zone that was same as the device keeps Mood ({c.ZoneFor("Z2")?.LightMode})");
        T.Check(c.ZoneFor("Z4") is { Effect: EffectCatalog.Auto, LightMode: "" }, "the zone on Auto followed the global music and still does");
        T.Check(rgb.PendingMood is { OtherDevices: false } p && p.ZonesOf.SequenceEqual(new[] { "Case fans" }), "zones without settings are left for later, other devices are not");
        string json = cfg.ToJson();
        T.Check(AppConfig.FromJson(json).ToJson() == json, "a second load changes nothing");
        var devices = new List<RgbDevice>
        {
            new(0, "Case fans", 40, -1, new[] { 10, 10, 10, 10 }) { ZoneNames = new[] { "Z1", "Z2", "Z3", "Z4" } },
            new(1, "Strip", 20),
        };
        T.Check(AppConfig.ApplyPendingMood(rgb, devices), "applied");
        T.Check(c.ZoneFor("Z3") is { LightMode: RgbModes.Mood } && !rgb.DeviceSettings.Exists(x => x.Name == "Strip"),
            "the unsaved zone Z3 (it followed the device Mood) gets Mood; a device without settings follows the global music");
        var plan = RgbLightPlan.Build(c, 40, new[] { 10, 10, 10, 10 }, k => c.ZoneFor(new[] { "Z1", "Z2", "Z3", "Z4" }[k]));
        T.Check(plan.Segments.Count == 1 && plan.Segments[0] is { Start: 10, Length: 20, Mode: RgbModes.Mood },
            $"Z2 and Z3 draw Mood, Z1 and Z4 react to music ({string.Join(" ", plan.Segments.Select(s => $"{s.Start}+{s.Length}:{s.Mode}"))})");
    }

    /// <summary>ファンごとに分けたゾーンの、1 台だけ別の音楽の光り方: ほかのファンだけムードにする（設定のないファンの分は作る）</summary>
    public static void TestMoodMigrationSplitFans()
    {
        var cfg = AppConfig.FromJson("""
            { "Rgb": { "Mode": "Music", "MusicStyle": "Mood", "DeviceSettings": [
                { "Name": "Hub", "Zones": [ { "Name": "Channel 1", "Fans": 3 }, { "Name": "Channel 1 #2", "Effect": "Meter" } ] }
            ] } }
            """);
        var h = cfg.Rgb.DeviceSettings.Single();
        var ch = h.ZoneFor("Channel 1");
        T.Check(cfg.Rgb.Mode == RgbModes.Music && h.LightMode == "" && ch is { LightMode: "", Fans: 3 }, "music is kept for fan 2, the channel itself has no override");
        T.Check(h.ZoneFor("Channel 1 #1") is { LightMode: RgbModes.Mood } && h.ZoneFor("Channel 1 #3") is { LightMode: RgbModes.Mood }
            && h.ZoneFor("Channel 1 #2") is { Effect: EffectCatalog.Auto, LightMode: "" }, "fans 1 and 3 get Mood, fan 2 still reacts to sound");
        var merged = RgbZoneSplit.Merge(h.ZoneFor("Channel 1 #2"), ch, "Channel 1 #2");
        T.Check(merged.LightMode == "", "fan 2 still reacts to sound after merging with its channel");
        T.Check(AppConfig.FromJson(cfg.ToJson()).ToJson() == cfg.ToJson(), "a second load changes nothing");
    }

    /// <summary>6.15.10 のショートカット「music:Mood」: 音に反応しないムードにして、色の組み合わせは音楽連動のもの（6.15.10 と同じ色）</summary>
    public static void TestLegacyMoodCommandKeepsPalette()
    {
        var rgb = new RgbConfig { Mode = RgbModes.Rainbow };
        rgb.Music.Palette = Palettes.Ocean;
        AppConfig.SelectStandaloneStyle(rgb, RgbModes.Mood);
        T.Check(rgb.Mode == RgbModes.Mood && rgb.ModePalette == Palettes.Ocean, $"music:Mood → Mood in the music palette ({rgb.Mode}, {rgb.ModePalette})");
    }

    /// <summary>デバイス・ゾーンでムードを選んでいれば、全体が音楽連動でも色の組み合わせを選べる。「選んだ色」の系統なら色も選べる</summary>
    public static void TestMoodOverridePaletteVisible()
    {
        var rgb = new RgbConfig { Mode = RgbModes.Music };
        T.Check(!RgbLightModes.UsesModePalette(rgb), "no Mood anywhere → no Mood palette");
        rgb.DeviceSettings.Add(new RgbDeviceSettings { Name = "GPU", LightMode = RgbModes.Mood });
        T.Check(RgbLightModes.UsesModePalette(rgb), "a device on Mood → the Mood palette can be chosen");
        rgb.DeviceSettings[0] = new RgbDeviceSettings { Name = "Board", Zones = new() { new RgbZoneSettings { Name = "Header 1", LightMode = RgbModes.Mood } } };
        T.Check(RgbLightModes.UsesModePalette(rgb), "a zone on Mood → the Mood palette can be chosen");
        T.Check(RgbLightModes.UsesModePalette(new RgbConfig { Mode = RgbModes.Mood }), "global Mood → the Mood palette");
        T.Check(RgbLightModes.UsesColor(RgbModes.Mood, Palettes.Solid) && RgbLightModes.UsesColor(RgbModes.Mood, Palettes.Mono)
            && !RgbLightModes.UsesColor(RgbModes.Mood, Palettes.Ocean) && RgbLightModes.UsesColor(RgbModes.Static, Palettes.Ocean) && !RgbLightModes.UsesColor(RgbModes.Fire, Palettes.Solid),
            "a Mood override uses its own colour only with the Solid / Mono palettes");
    }

    /// <summary>
    /// なくしたプリセット（チル・パーティー・「映画・ゲーム」など、強さと色の組み合わせ）: 読み込んでも、強さ・色・反応のしかたの値はそのまま。
    /// プリセットの名前は、保存し直すと残らない
    /// </summary>
    public static void TestRemovedPresetsKeepTheirValues()
    {
        foreach (string preset in new[] { "Chill", "Party", "Custom", "Cinema", "NoSuchPreset" })
        foreach (string style in Old.Append("Sparkle"))
        {
            var cfg = AppConfig.FromJson("{ \"Rgb\": { \"Mode\": \"Music\", \"MusicStyle\": \"" + style + "\", \"Music\": { \"Preset\": \"" + preset
                + "\", \"Intensity\": \"Subtle\", \"Palette\": \"Fire\", \"ReactionMs\": 40, \"SmoothnessMs\": 500, \"Punch\": 31, \"MinBrightness\": 40, \"GainDb\": 3, \"AudioDelayMs\": 120 } } }");
            var m = cfg.Rgb.Music;
            T.Check(cfg.Rgb.MusicStyle == MusicStyles.Sparkle && m.Intensity == Intensities.Subtle && m.Palette == Palettes.Fire
                && m.Punch == 31 && m.MinBrightness == 40 && m.ReactionMs == 40 && m.SmoothnessMs == 500 && m.GainDb == 3 && m.AudioDelayMs == 120,
                $"saved {preset} ({style}): intensity, palette and tuning values are kept ({m.Intensity}, {m.Palette}, {m.Punch}%, {m.MinBrightness}%)");
            T.Check(!cfg.ToJson().Contains("\"Preset\""), $"saved {preset} ({style}): saving again does not write the preset back");
        }
    }

    private static bool IsZoneValue(string? effect) => effect is EffectCatalog.Auto or RgbZoneSettings.SameAsDevice;

    /// <summary>
    /// デバイス・ゾーンの光り方（上書きしていないとき）: 選べる光り方がなくなったので、どの名前も「自動」（全体に合わせる）か「デバイスと同じ」になる。
    /// 向き・明るさなど、ほかの設定は残る。描くときも、保存したままの古い名前は何も変えない
    /// </summary>
    public static void TestDeviceAndZoneStylesMigrate()
    {
        foreach (var old in Old.Append("Bogus").Append("Sparkle").Append("Auto").Append(""))
        foreach (string mode in new[] { RgbModes.Music, RgbModes.Static })
        {
            var cfg = AppConfig.FromJson("{ \"Rgb\": { \"Mode\": \"" + mode + "\", \"DeviceSettings\": [ { \"Name\": \"Strip\", \"Level\": 70, \"Effect\": \"" + old
                + "\", \"Zones\": [ { \"Name\": \"Header 1\", \"Effect\": \"" + old + "\", \"Reverse\": true } ] } ] } }");
            var d = cfg.Rgb.DeviceSettings.Single();
            var z = d.ZoneFor("Header 1");
            T.Check(d is { Effect: EffectCatalog.Auto, Level: 70, LightMode: "" } && z is { Reverse: true, LightMode: "" } && IsZoneValue(z.Effect),
                $"{mode}: device and zone style '{old}' → follow the global light, other settings kept ({d.Effect}, {z?.Effect})");
            T.Check(cfg.Rgb.Mode == mode && AppConfig.FromJson(cfg.ToJson()).ToJson() == cfg.ToJson(), $"{mode}, '{old}': a second load changes nothing");
        }
    }

    /// <summary>
    /// 音に反応しない光り方「ムード」: 全体・デバイス・ゾーン・タスクトレイ（RgbModes.All）で選べ、名前があり、
    /// 速さと色の組み合わせを使い、「色」は使わない（色の組み合わせが「選んだ色」のときだけ、その色を使う）
    /// </summary>
    public static void TestStandaloneModesAreListed()
    {
        foreach (var mode in new[] { RgbModes.Mood })
        {
            T.Check(RgbModes.IsKnown(mode) && RgbModes.All.Contains(mode) && RgbLightModes.Overrides.Contains(mode) && RgbLightModes.Normalize(mode) == mode,
                $"{mode}: selectable globally, per device and per zone");
            T.Check(RgbModes.Label(mode) != mode && RgbModes.UsesSpeed(mode) && RgbModes.UsesPalette(mode) && !RgbModes.UsesColor(mode),
                $"{mode}: has a label ({RgbModes.Label(mode)}), uses speed and the mode palette, not the plain colour");
            T.Check(RgbEffects.IsAnimated(mode) && RgbLightModes.IsAnimated(mode), $"{mode}: drawn every frame, also as a device override");
        }
        T.Check(RgbModes.All[^1] == RgbModes.Music && RgbModes.All.Distinct().Count() == RgbModes.All.Length, "Music stays the last mode in the menu, no mode twice");
        T.Check(MusicStyles.StandaloneMode("Scroll") is null && MusicStyles.StandaloneMode("Mood") == RgbModes.Mood
            && MusicStyles.StandaloneMode("Chase") is null && MusicStyles.StandaloneMode(MusicStyles.Sparkle) is null, "StandaloneMode");
    }

    /// <summary>行が欠けないカードの並べ方（AdaptiveWrapPanel の CompleteRows）: 割り切れる列の数を選び、なければ行ごとの枚数をそろえる</summary>
    public static void TestCompleteRowColumns()
    {
        // 10 枚: 入る列の数 → 選ぶ列の数（並べ方の決まりそのもの）
        int[] want = { 1, 2, 2, 2, 5, 5, 5, 5, 5, 10, 10 };
        var got = Enumerable.Range(1, 11).Select(fit => CardGrid.BalancedColumns(10, fit)).ToArray();
        T.Check(got.SequenceEqual(want), $"10 cards: columns for 1..11 fitting columns = {string.Join(" ", got)}");
        T.Check(CardGrid.BalancedColumns(7, 4) == 4 && CardGrid.BalancedColumns(7, 3) == 3 && CardGrid.BalancedColumns(12, 5) == 4
            && CardGrid.BalancedColumns(9, 4) == 3 && CardGrid.BalancedColumns(0, 3) == 1, "other counts: 7 → 4 (4 + 3), 12 → 4 × 3, 9 → 3 × 3");
        var (c3, _) = CardGrid.Layout(1100, 10, 208, double.PositiveInfinity, completeRows: false);
        T.Check(c3 == 5, $"without CompleteRows the old rule still applies ({c3} columns)");
        var (c4, s4) = CardGrid.Layout(100, 10, 208, double.PositiveInfinity, completeRows: true);
        T.Check(c4 == 1 && s4 <= 100, $"narrower than one card: 1 column, no overflow ({s4:F0})");

        // 7 枚（ItemMinWidth 176）: 7 列入れば 1 行、4〜6 列なら 4 列で 4 + 3、3 列なら 3 + 2 + 2、2 列しか入らなければ 1 列。カードは幅いっぱい
        const int n = 7;
        foreach (var (width, cols, rows) in new[] { (1300.0, 7, "7"), (1231.0, 4, "4 3"), (900.0, 4, "4 3"), (704.0, 4, "4 3"), (703.0, 3, "3 2 2"), (400.0, 1, "1 1 1 1 1 1 1") })
        {
            var (c, slot) = CardGrid.Layout(width, n, 176, double.PositiveInfinity, completeRows: true);
            string sizes = string.Join(" ", CardGrid.RowSizes(n, c, true));
            T.Check(c == cols && sizes == rows && Math.Abs(slot * c - width) < 1e-6, $"{width} px: {cols} columns, rows {rows} filling the width ({c} × {slot:F0}, rows {sizes})");
        }

        // 行ごとの枚数: 割り切れないときも、行の数は増やさず、各行の差は 1 枚まで（多い行が上）。CompleteRows でなければ左から詰める
        T.Check(CardGrid.RowSizes(7, 3, true).SequenceEqual(new[] { 3, 2, 2 }) && CardGrid.RowSizes(13, 5, true).SequenceEqual(new[] { 5, 4, 4 })
            && CardGrid.RowSizes(10, 5, true).SequenceEqual(new[] { 5, 5 }) && CardGrid.RowSizes(7, 3, false).SequenceEqual(new[] { 3, 3, 1 }),
            "row sizes: 7 in 3 columns → 3 2 2, 13 in 5 → 5 4 4, 10 in 5 → 5 5; without CompleteRows 7 in 3 → 3 3 1");
        bool rowsOk = true, widthOk = true;
        string firstBad = "";
        for (int count = 1; count <= 40; count++)
        for (int fit = 1; fit <= count; fit++)
        {
            int cols = CardGrid.BalancedColumns(count, fit);
            var sizes = CardGrid.RowSizes(count, cols, true);
            bool ok = sizes.Sum() == count && sizes.Max() <= cols && sizes.Max() - sizes.Min() <= 1
                && (count % cols == 0 || sizes.Length == (count + fit - 1) / fit);   // 割り切れないときは、入る列の数で並べたときと同じ行の数
            if (!ok && rowsOk) firstBad = $"{count} cards, {fit} fit → {cols} columns: {string.Join(" ", sizes)}";
            rowsOk &= ok;
            // カードの幅は、入る列の数で等分した幅の 2 倍まで（列は入る数の半分までしか減らさない）
            widthOk &= cols * 2 >= fit && cols <= fit;
        }
        T.Check(rowsOk, $"for 1..40 cards, every row differs by at most one card and the row count does not grow without a divisor {firstBad}");
        T.Check(widthOk, "for 1..40 cards, a card is at most twice as wide as the fitting width");
    }
}
