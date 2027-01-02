// ==================================================
// AmbientEffects.cs - 音楽連動ではない、動きのある光り方 (雷・波・さえずり・炎・オーロラ・流れ星・心拍・ムード)
// Dependencies: .NET 8 (MIT License)
// See CREDITS.txt for full license details.
// ==================================================

namespace ProFanController;

/// <summary>
/// 雷・波などの光り方の 1 コマ分の色。どれも「時刻と LED の位置だけ」で決まる（状態を持たない）ので、
/// 1 秒間のコマ数が違うデバイスでも同じ動きになり、雷・流れ星などの乱数も時刻から作るので、
/// 全部のデバイスで同じ瞬間に光る。速さ（cfg.Speed）で動きの速さが変わる。
/// 色は 0〜1 の sRGB で作り、明るさを掛けてから光の量（LinColor）にする（呼吸と同じ。暗いところで段々にならない）
/// </summary>
public static class AmbientEffects
{
    /// <summary>この光り方を描けるか</summary>
    public static bool Handles(string mode) => Array.IndexOf(RgbModes.Ambient, mode) >= 0;

    public static void Fill(string mode, RgbConfig cfg, Rgb baseColor, double t, ReadOnlySpan<double> pos, Span<LinColor> dst, ReadOnlySpan<double> ledWidth = default)
    {
        int n = Math.Min(pos.Length, dst.Length);
        if (n == 0) return;
        bool gamma = cfg.Gamma;
        double speed = Math.Clamp(cfg.Speed, 0.1, 10);
        double ts = t * speed;
        var c = (R: baseColor.R / 255.0, G: baseColor.G / 255.0, B: baseColor.B / 255.0);
        // 1 個の LED の幅（位置 0〜1 での）。小さな光が LED の間に落ちて見えなくならないように
        double led = 1.0 / Math.Max(1, n - 1);
        static double Width(ReadOnlySpan<double> w, int i, double led) => i < w.Length && w[i] > 0 ? w[i] : led;
        switch (mode)
        {
            case RgbModes.Lightning:
                for (int i = 0; i < n; i++) dst[i] = Lightning(ts, pos[i], gamma);
                break;
            case RgbModes.Wave:
            {
                var sea = SeaOf(c);
                for (int i = 0; i < n; i++) { double w = i < ledWidth.Length ? ledWidth[i] : 0; dst[i] = Wave(ts, Shore(pos[i], w), w, sea, gamma); }
                break;
            }
            case RgbModes.Birdsong:
                for (int i = 0; i < n; i++) { double w = Width(ledWidth, i, led); dst[i] = Birdsong(t * BirdSpeed(speed, w), pos[i], w, gamma); }
                break;
            case RgbModes.Fire:
                for (int i = 0; i < n; i++) dst[i] = Fire(ts, pos[i], i, gamma);
                break;
            case RgbModes.Aurora:
                for (int i = 0; i < n; i++) dst[i] = Aurora(ts, pos[i], gamma);
                break;
            case RgbModes.Meteor:
                for (int i = 0; i < n; i++) dst[i] = Meteor(ts, pos[i], led, gamma);
                break;
            case RgbModes.Heartbeat:
                dst[..n].Fill(Heartbeat(ts, c, gamma));
                break;
            case RgbModes.Mood:
            {
                var pal = Palette(cfg, baseColor);
                for (int i = 0; i < n; i++) dst[i] = Mood(ts, pos[i], pal, gamma);
                break;
            }
        }
    }

    /// <summary>ムードの色の組み合わせ（「選んだ色」のパレットは、デバイス・ゾーンで選んだ色も使う）</summary>
    private static ColorPalette Palette(RgbConfig cfg, Rgb baseColor) =>
        ColorPalette.Get(cfg.ModePalette, Palettes.UsesStaticColor(cfg.ModePalette) ? HexOf(baseColor) : null);

    // 色の文字列（#RRGGBB）は、色が変わったときだけ作る（毎コマ new しない）
    private sealed record HexMemo(Rgb Color, string Hex);
    private static HexMemo? _hexMemo;

    private static string HexOf(Rgb c)
    {
        var m = _hexMemo;
        if (m is not null && m.Color == c) return m.Hex;
        m = new HexMemo(c, c.Hex);
        _hexMemo = m;
        return m.Hex;
    }

    // ================================================================
    // 雷: 暗い嵐の空（紫がかった紺）に、ときどき白い稲光。1 回の雷は 2〜3 回またたき、落ちた場所から広がって消える

    /// <summary>雷が鳴るかを決める区切り（秒。速さ 1 のとき）。区切りごとに 3 割くらいの確率で落ちる</summary>
    public const double LightningSlotSec = 1.6;
    public const double LightningChance = 0.3;

    private static LinColor Lightning(double ts, double p, bool gamma)
    {
        // 空: ゆっくりうねる雲の明るさ
        double cloud = 0.20 + 0.07 * Math.Sin(2 * Math.PI * (p * 1.3 + ts * 0.05)) + 0.03 * Math.Sin(2 * Math.PI * (p * 3.1 - ts * 0.08));
        double r = 0.35 * cloud, g = 0.30 * cloud, b = 1.0 * cloud;
        double flash = 0;
        long slot = (long)Math.Floor(ts / LightningSlotSec);
        for (long s = slot - 1; s <= slot; s++)   // 前の区切りの雷が、まだ光っていることがある
        {
            if (Hash(s, 1) >= LightningChance) continue;
            double t0 = (s + 0.6 * Hash(s, 2)) * LightningSlotSec;
            double age = ts - t0;
            if (age < 0 || age > 1.2) continue;
            // またたき: 2〜3 回、だんだん弱く
            int flickers = Hash(s, 3) < 0.5 ? 2 : 3;
            double env = 0;
            for (int k = 0; k < flickers; k++)
            {
                double a = age - k * (0.07 + 0.05 * Hash(s, 10 + k));
                if (a >= 0) env = Math.Max(env, Math.Pow(0.7, k) * Math.Exp(-a / 0.09));
            }
            // 落ちた場所の近くほど明るく、空全体もうっすら明るくなる
            double center = Hash(s, 4), width = 0.25 + 0.5 * Hash(s, 5);
            double near = Math.Clamp(1 - Math.Abs(p - center) / width, 0, 1);
            flash = Math.Max(flash, env * (0.35 + 0.65 * near));
        }
        // 稲光は少し青みのある白
        r += 0.85 * flash;
        g += 0.90 * flash;
        b += 1.00 * flash;
        return Lin(r, g, b, gamma);
    }

    // ================================================================
    // 波: 沖の濃い青から、水色、白い泡へと色を変えながら、波が浜辺（位置 1）に寄せては返す

    /// <summary>次の波が来るまでの秒数（速さ 1 のとき）</summary>
    public const double WavePeriodSec = 5.5;
    /// <summary>1 つの波のうち、寄せている時間と、引いて消えるまでの時間（WavePeriodSec を 1 とする）</summary>
    private const double WaveIn = 0.62, WaveLife = 1.35;

    /// <summary>海の色（沖・ふつうの海・浅瀬）。選んだ色の、濃い色・その色・淡い色</summary>
    private readonly record struct Sea((double R, double G, double B) Deep, (double R, double G, double B) Mid, (double R, double G, double B) Shallow);

    /// <summary>沖・海・浅瀬の明るさ（OKLab の L）。どの色を選んでも同じにして、波の見え方（暗い沖から白い泡まで）をそろえる。元は水色の海の色</summary>
    public const float SeaDeepL = 0.252f, SeaMidL = 0.591f, SeaShallowL = 0.874f;

    /// <summary>
    /// 選んだ色の海。色合いと鮮やかさだけを使い、明るさは波の側で決める（黄や白でも沖は暗く、濃い青や紫でも浅瀬は明るい）。
    /// 青の仲間（色相 150〜245）だけは、実際の海のように、沖を深い青、浅瀬を水色に寄せる
    /// </summary>
    private static Sea SeaOf((double R, double G, double B) c)
    {
        var (h, s, _) = ToHsv(c);
        double blue = 0.85 * Math.Clamp((45 - Math.Abs(h - 198)) / 25, 0, 1);
        var mid = Hsv(h, s, 1);
        return new Sea(
            WithLightness(Hsv(h + (225 - h) * blue, s, 1), SeaDeepL),
            WithLightness(mid, Math.Min(SeaMidL, OkLab.FromEncoded(mid.R, mid.G, mid.B).L)),   // 青や紫は、白を混ぜずに選んだ色のまま
            WithLightness(Hsv(h + (186 - h) * blue, s * 0.60, 1), SeaShallowL));
    }

    /// <summary>色合いを変えずに、明るさ（OKLab の L）を target にする。暗くするときは光の量を減らし、明るくするときは白を混ぜる</summary>
    private static (double R, double G, double B) WithLightness((double R, double G, double B) c, float target)
    {
        var lab = OkLab.FromEncoded(c.R, c.G, c.B);
        float k = target / lab.L;
        lab = k <= 1 ? new Lab(lab.L * k, lab.A * k, lab.B * k) : Lab.Lerp(lab, Lab.White, (target - lab.L) / (1 - lab.L));
        OkLab.ToEncoded(lab, out float r, out float g, out float b);
        return (r, g, b);
    }

    /// <summary>
    /// 波での位置。LED の少ない場所（間隔 width が広い）では、いちばん浜辺側の LED でも位置 1 に遠く、白い泡が届かないので、
    /// そこが浜辺（0.86）になるように広げる。LED が 1 個なら、その 1 個を浜辺にする
    /// </summary>
    private static double Shore(double p, double width)
    {
        const double at = 0.86;
        double last = 1 - width;
        return width <= 0 || last >= at ? p : last < 0.01 ? at : p * at / last;
    }

    private static LinColor Wave(double ts, double p, double led, in Sea sea, bool gamma)
    {
        // 波の高さ（0〜1）だけを決めて、高さを色にする（沖 → 海 → 浅瀬 → 白い泡）。どの LED も、必ずこの順に色が変わる
        double calm = 0.04 + 0.03 * Math.Sin(2 * Math.PI * (p * 0.8 - ts * 0.11)) + 0.10 * p;
        double low = 1 - calm;
        double x = ts / WavePeriodSec + 0.26;   // 時刻 0 の絵で止めるデバイス（グラボ）にも、寄せている波が写る。LED が 1 個でも、白い泡ではなく選んだ色になる時刻
        long n = (long)Math.Floor(x);
        for (long s = n - 1; s <= n; s++) low *= 1 - Swell(s, x - s, p, led);   // 前の波が引いているところへ、次の波が来る
        double level = 1 - low;
        var (r, g, b) =
            level < 0.35 ? Mix(sea.Deep, sea.Mid, level / 0.35) :
            level < 0.62 ? Mix(sea.Mid, sea.Shallow, (level - 0.35) / 0.27) :
            Mix(sea.Shallow, (0.95, 1.0, 1.0), Math.Min(1, (level - 0.62) / 0.26));
        return Lin(r, g, b, gamma);
    }

    /// <summary>1 つの波の高さ。age = その波が生まれてからの時間（WavePeriodSec を 1 とする）</summary>
    private static double Swell(long wave, double age, double p, double led)
    {
        if (age <= 0 || age >= WaveLife) return 0;
        double reach = 0.88 + 0.17 * Hash(wave, 61);   // どこまで寄せるか（波ごとに少し違う）
        double front, height;
        if (age < WaveIn)
        {
            // 沖から浜辺へ。浜辺に近づくほど遅く・高く（白く）なる
            double q = age / WaveIn;
            front = -0.25 + (reach + 0.25) * (1 - Math.Pow(1 - q, 1.7));
            height = Ease(age / 0.15) * (0.24 + 0.74 * Ease((front - 0.20) / 0.75));
        }
        else
        {
            // 引き波: 泡が沖へ戻りながら、水色、海の色へ薄れていく
            double q = (age - WaveIn) / (WaveLife - WaveIn);
            front = reach - 0.6 * Ease(q);
            height = 0.98 * Math.Pow(1 - Ease(q), 1.5);
        }
        double d = p - front, width = d > 0 ? Math.Max(0.11, 0.7 * led) : 0.24;   // 波の前は切り立ち、後ろはなだらか（LED が少ないと、1 個ずつぱっと点くので前もなだらかに）
        return height * Math.Exp(-(d * d) / (2 * width * width));
    }

    // ================================================================
    // さえずり: やわらかい若葉色の上を、小鳥のような光が「ちちっ」と 2〜4 回、となりの枝へ跳ねて移る

    /// <summary>小鳥が来るかを決める区切り（秒。速さ 1 のとき）と確率</summary>
    public const double BirdSlotSec = 1.0;
    public const double BirdChance = 0.85;
    // 1 回跳ねる時間（秒）・来るときと去るときの時間（秒）
    private const double BirdHopMin = 0.26, BirdHopMax = 0.34, BirdInSec = 0.20, BirdOutSec = 0.35;
    /// <summary>森の小鳥の色: オオルリの青・キビタキの黄・コマドリのオレンジ・シジュウカラの白（若葉色の上で見えるよう、濃いめにする）</summary>
    private static readonly (double R, double G, double B)[] BirdColors =
    {
        (0.08, 0.40, 1.0), (1.0, 0.78, 0.08), (1.0, 0.38, 0.05), (1.0, 1.0, 0.92),
    };

    /// <summary>
    /// さえずりの時間の進み方。1 倍より速くしたときは、控えめに速くする（10 倍で 2.6 倍）。
    /// そのまま速くすると、1 回の光が 1 コマより短くなって、かえって見えなくなる。
    /// LED の少ない場所（間隔 width が広い）では、小鳥 1 羽で全体が光るので、強い点滅が 1 秒に 3 回を超えないように、もっと控えめにする
    /// </summary>
    public static double BirdSpeed(double speed, double width = 0) => speed <= 1 ? speed : 1 + (speed - 1) * (0.18 - 0.15 * Few(width));

    /// <summary>LED の少なさ（0 = 10 個以上、1 = 7 個以下）</summary>
    private static double Few(double width) => Math.Clamp((width - 0.10) / 0.04, 0, 1);

    /// <summary>s 番目の区切りに来る小鳥の種類。続いた 4 区切りで 4 種類が 1 回ずつ（順番は組ごとに変える）。1 羽ずつ抽選すると、同じ色が長く出ないことがある</summary>
    public static int BirdKind(long s) => (int)(((long)(Hash(s >> 2, 26) * 4) + (s & 3) * (Hash(s >> 2, 29) < 0.5 ? 1 : 3)) & 3);

    private static LinColor Birdsong(double ts, double p, double led, bool gamma)
    {
        // 木漏れ日のような、ゆっくり揺れる若葉色
        double leaf = 0.21 + 0.07 * Math.Sin(2 * Math.PI * (p * 1.5 + ts * 0.10));
        var c = (R: 0.30 * leaf, G: 1.0 * leaf, B: 0.40 * leaf);
        long slot = (long)Math.Floor(ts / BirdSlotSec);
        double width = Math.Max(0.055, led), few = Few(led), dip = 0.25 * (1 - few);   // 少ない場所では、跳ねるたびの明るさの揺れをなくし、ゆっくり移る
        for (long s = slot - 3; s <= slot; s++)   // いちばん長い小鳥は 2.2 区切りぶん続く
        {
            if (Hash(s, 21) >= BirdChance) continue;
            double age = ts - (s + 0.5 * Hash(s, 22)) * BirdSlotSec;
            int hops = 2 + (int)(Hash(s, 24) * 3);   // 2〜4 回
            double hop = BirdHopMin + (BirdHopMax - BirdHopMin) * Hash(s, 25), stay = (hops + 1) * hop;
            if (age <= 0 || age >= stay) continue;
            int k = Math.Min((int)(age / hop), hops);
            double f = age / hop - k;
            // 跳ねはじめの 45% で次の枝へ移り、着いたところで明るくなる
            double step = (0.15 + 0.10 * Hash(s, 27)) * (Hash(s, 28) < 0.5 ? 1 : -1);
            double at = Fold(Hash(s, 23) + step * (k == 0 ? 0 : k - 1 + Ease(f / (0.45 + 0.55 * few))));
            double pulse = Math.Sin(Math.PI * f);
            double k1 = Ease(age / BirdInSec) * Ease((stay - age) / BirdOutSec) * (1 - dip + dip * pulse * pulse);
            double d = p - at;
            c = Mix(c, BirdColors[BirdKind(s)], k1 * Math.Exp(-(d * d) / (2 * width * width)));
        }
        return Lin(c.R, c.G, c.B, gamma);
    }

    // ================================================================
    // 炎: 赤〜橙〜黄が、LED ごとにゆらゆらと揺らめく（下ほど熱い）

    private static LinColor Fire(double ts, double p, int i, bool gamma)
    {
        // 揺らめき: LED ごとの、なめらかにつないだ乱数（速い揺れ ＋ ゆっくりした揺れ）
        double fast = Smooth2(p * 7, ts * 2.8, 31), slow = Smooth2(p * 3, ts * 0.7, 32);
        double heat = Math.Clamp(0.25 + 0.55 * fast * (0.6 + 0.4 * slow) + 0.25 * (1 - p), 0, 1);
        // 熱さ → 色: 暗い赤 → 赤 → 橙 → 黄
        double r = Math.Clamp(heat * 1.6, 0, 1);
        double g = Math.Clamp((heat - 0.35) * 1.3, 0, 1) * 0.8;
        double b = Math.Clamp((heat - 0.85) * 2.0, 0, 1) * 0.4;
        double k = 0.35 + 0.65 * heat;
        return Lin(r * k, g * k, b * k, gamma);
    }

    // ================================================================
    // オーロラ: 緑・水色・紫の光の帯が、夜空をゆっくり流れてうねる

    private static LinColor Aurora(double ts, double p, bool gamma)
    {
        double hue = 145 + 45 * Math.Sin(2 * Math.PI * (p * 0.8 + ts * 0.07)) + 50 * Math.Sin(2 * Math.PI * (p * 0.3 - ts * 0.04) + 1.1);
        double band = 0.5 + 0.5 * Math.Sin(2 * Math.PI * (p * 2.2 - ts * 0.12) + 1.2 * Math.Sin(2 * Math.PI * (ts * 0.05 + p * 0.5)));
        double k = 0.14 + 0.86 * band * band;
        var (r, g, b) = Hsv(hue, 0.85, k);
        return Lin(r, g, b, gamma);
    }

    // ================================================================
    // 流れ星: 暗い夜空を、ときどき光が尾を引いて流れる（向きはそのたびに変わる）

    public const double MeteorSlotSec = 2.4;
    public const double MeteorChance = 0.7;
    /// <summary>流れ星が端から端まで流れる秒数（速さ 1 のとき）</summary>
    public const double MeteorTravelSec = 0.9;

    private static LinColor Meteor(double ts, double p, double led, bool gamma)
    {
        // 夜空: ごく暗い紺に、星がうっすらまたたく
        // 星: LED ごとに決まった位置の星が、ゆっくり明るくなって消える（ぱっと点いたり消えたりしない）
        int star = (int)(p * 997) + 41;
        double twinkle = Hash(star, 40) > 0.85 ? 0.10 * Math.Pow(0.5 + 0.5 * Math.Sin(2 * Math.PI * (ts * (0.15 + 0.2 * Hash(star, 42)) + Hash(star, 43))), 2) : 0;
        double r = 0.01 + twinkle, g = 0.012 + twinkle, b = 0.04 + twinkle;
        long slot = (long)Math.Floor(ts / MeteorSlotSec);
        for (long s = slot - 1; s <= slot; s++)
        {
            if (Hash(s, 51) >= MeteorChance) continue;
            double t0 = (s + 0.5 * Hash(s, 52)) * MeteorSlotSec;
            double u = (ts - t0) / MeteorTravelSec;   // 0 → 1 で端から端へ
            if (u < 0 || u > 1.6) continue;
            bool forward = Hash(s, 53) < 0.5;
            double head = -0.1 + 1.2 * u;
            double x = forward ? p : 1 - p;
            double behind = head - x;   // 頭より後ろ（尾）なら正
            double tail = 0.35;
            double k = 0;
            if (behind >= -Math.Max(0.02, led) && behind < 0) k = 1;                       // 頭
            else if (behind >= 0 && behind < tail) k = Math.Pow(1 - behind / tail, 1.3);   // 尾
            k *= Math.Clamp(1.6 - u, 0, 1);   // 最後はふっと消える
            r += 0.85 * k;
            g += 0.90 * k;
            b += 1.00 * k;
        }
        return Lin(r, g, b, gamma);
    }

    // ================================================================
    // 心拍: 選んだ色が「ドクン、ドクン」と 2 回ずつ脈打つ（速さ 1 で 1 分に 60 回）

    private static LinColor Heartbeat(double ts, (double R, double G, double B) c, bool gamma)
    {
        double ph = ts - Math.Floor(ts);
        double lub = Math.Exp(-Math.Pow(ph / 0.07, 2));
        double dub = 0.65 * Math.Exp(-Math.Pow((ph - 0.26) / 0.08, 2));
        double lub2 = Math.Exp(-Math.Pow((ph - 1) / 0.07, 2));   // 次の拍の頭（境目でつながるように）
        double k = 0.22 + 0.78 * Math.Max(Math.Max(lub, dub), lub2);
        return Lin(c.R * k, c.G * k, c.B * k, gamma);
    }

    // ================================================================
    // ムード: パレットの色に、ゆっくり移り変わる。1 色にしばらくとどまってから、次の色へなめらかに移る。
    // LED の並びで色を少しだけずらし、明るさもゆっくり少しだけ揺れる（点滅しない）。
    // 音楽連動だった「ムード」の、小節ごとに次の色へ移る見た目を、時刻だけで作る

    /// <summary>1 色ごとの時間（秒。速さ 1 のとき。次の色へ移る時間を含む）</summary>
    public const double MoodStepSec = 8;
    /// <summary>そのうち次の色へ移っている時間の割合</summary>
    public const double MoodFadeShare = 0.4;
    /// <summary>明るさの揺れの範囲（いちばん暗いとき・いちばん明るいとき）と周期（秒）</summary>
    public const double MoodLow = 0.6, MoodHigh = 0.85, MoodSwellSec = 14;

    private static LinColor Mood(double ts, double p, ColorPalette pal, bool gamma)
    {
        double u = ts / MoodStepSec;
        double step = Math.Floor(u);
        double g = Math.Clamp((u - step - (1 - MoodFadeShare)) / MoodFadeShare, 0, 1);
        g = g * g * (3 - 2 * g);
        double x = (step + g) * pal.Step + 0.12 * (p - 0.5) + 0.04 * Math.Sin(2 * Math.PI * ts / 20);
        double swell = 0.5 - 0.5 * Math.Cos(2 * Math.PI * (ts / MoodSwellSec - 0.3 * p));
        double level = MoodLow + (MoodHigh - MoodLow) * swell;
        return pal.At(x, gamma) * OutputStage.Lin((float)level, gamma);
    }

    // ================================================================

    private static LinColor Lin(double r, double g, double b, bool gamma)
        => new(OutputStage.Lin((float)Math.Clamp(r, 0, 1), gamma), OutputStage.Lin((float)Math.Clamp(g, 0, 1), gamma), OutputStage.Lin((float)Math.Clamp(b, 0, 1), gamma));

    /// <summary>整数 2 つから 0〜1 の乱数（同じ値なら毎回同じ。全デバイスで同じ雷・流れ星になる）</summary>
    public static double Hash(long a, int b)
    {
        ulong x = unchecked((ulong)a * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)b * 0xC2B2AE3D27D4EB4FUL);
        x ^= x >> 31;
        x *= 0xBF58476D1CE4E5B9UL;
        x ^= x >> 27;
        x *= 0x94D049BB133111EBUL;
        x ^= x >> 31;
        return (x >> 11) * (1.0 / (1UL << 53));
    }

    /// <summary>時間でなめらかにつないだ乱数（0〜1）。x の整数ごとに乱数を決め、間をなめらかにつなぐ</summary>
    private static double Smooth(double x, int lane, int salt)
    {
        long i = (long)Math.Floor(x);
        double f = x - i;
        f = f * f * (3 - 2 * f);
        double a = Hash(i, lane * 131 + salt), b = Hash(i + 1, lane * 131 + salt);
        return a + (b - a) * f;
    }

    /// <summary>位置と時間の両方でなめらかにつないだ乱数（0〜1）。炎の揺らめきが LED ごとにばらばらの砂嵐にならないように</summary>
    private static double Smooth2(double x, double y, int salt)
    {
        long xi = (long)Math.Floor(x), yi = (long)Math.Floor(y);
        double fx = x - xi, fy = y - yi;
        fx = fx * fx * (3 - 2 * fx);
        fy = fy * fy * (3 - 2 * fy);
        double V(long a, long b) => Hash(a * 73856093 ^ b * 19349663, salt);
        double top = V(xi, yi) + (V(xi + 1, yi) - V(xi, yi)) * fx;
        double bottom = V(xi, yi + 1) + (V(xi + 1, yi + 1) - V(xi, yi + 1)) * fx;
        return top + (bottom - top) * fy;
    }

    private static (double R, double G, double B) Mix((double R, double G, double B) a, (double R, double G, double B) b, double k) =>
        (a.R + (b.R - a.R) * k, a.G + (b.G - a.G) * k, a.B + (b.B - a.B) * k);

    /// <summary>0 → 1 をなめらかに（はじめと終わりはゆっくり）</summary>
    private static double Ease(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }

    /// <summary>0〜1 からはみ出した位置を、端で折り返す</summary>
    private static double Fold(double x)
    {
        x = Math.Abs(x) % 2;
        return x > 1 ? 2 - x : x;
    }

    private static (double H, double S, double V) ToHsv((double R, double G, double B) c)
    {
        double max = Math.Max(c.R, Math.Max(c.G, c.B)), d = max - Math.Min(c.R, Math.Min(c.G, c.B));
        if (d <= 0) return (0, 0, max);
        double h = max == c.R ? (c.G - c.B) / d : max == c.G ? 2 + (c.B - c.R) / d : 4 + (c.R - c.G) / d;
        return ((h * 60 + 360) % 360, d / max, max);
    }

    private static (double R, double G, double B) Hsv(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return (r + m, g + m, b + m);
    }
}
