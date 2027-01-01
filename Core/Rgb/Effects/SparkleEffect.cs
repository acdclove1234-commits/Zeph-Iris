// ==================================================
// SparkleEffect.cs - 音楽連動の光り方「きらめき」 (拍で全体がふわっと明るくなり、スネアで光のかたまり、ハイハットで白い粒、
//                    ギターの音の出だしで色の帯が走る。テンポをつかむと、光を拍にそろえる)
// Dependencies: .NET 8 (MIT License)
// See CREDITS.txt for full license details.
// ==================================================

namespace ProFanController;

/// <summary>
/// 音楽連動の光り方「きらめき」: 暗めの下地の上で、どの音で光ったかが見て分かるように、音ごとに光り方を分ける。
///   下地（全体・パレットを BaseCycleSec（強さで 8〜40 秒）でゆっくり 1 周する色）: 0.08 + 0.15·中音（ゆっくり追う）+ 0.25·Wv·歌 + 0.18·Wp·パッド·呼吸(t)。粒が目立つように暗めにする
///   「滑らかさ」は光の消える時間（FadeScale）、「メリハリ」はドラム以外の光の大きさ（SustainScale）を変える。
///   キック（全体・下地の色）: Wk·KickAmp·exp(−Δt/KickTauSec) に、強さの設定と曲の盛り上がりの倍率（DrumIntensityShare・DrumSectionMin）をかける。
///                 太鼓の「カツッ」という高い音のないキック（ベースの音の出だしを取り違えたもの）は半分（KickClick）。
///                 強くした値（KickAmp など）を使うのは拍をつかんだ曲だけで、映画・ゲームの音は控えめな値（Free～）のまま（_music でなめらかに切り替える）。
///                 拍の間のキック（連打）は、全体の光を弱めて（OffBeatKick）、下地の色のかたまりを音ごとに場所を変えて光らせる（SpawnSpot）。
///   ベースの音（かたまり・下地の色）: ドラムの曲で、拍・キック・スネアと重ならない音の出だしごとに、小さめのかたまりを光らせる（BassNote・BassSpotAmp）
///   予測した拍（全体と粒）: ドラムの曲なら、キックが聞こえない拍でも PulseAmp で光り、粒を散らす（UpdateGrid。最後のキック・スネアから PulseDrumSec 秒まで。
///                 半分のテンポで数えている速い曲では、拍の真ん中も）。つかんでいない間は、キック・スネアが拍に乗っている証拠があるときだけ。
///   スネア（光のかたまり・反対側の色）: 続けて並んだ LED（ゾーンの SnareLength、強いほど長い）が、下地の色の反対側の色で光る（τ 0.18 秒）。
///                 場所はスネアのたびに変わる。ゾーン全体も少し明るくする（SnareLift。キックと同じ FlashLimiter で、合わせて 1 秒に 3 回まで）。
///                 テンポをつかんでいれば、拍の間の音には制限を使わせず、拍のキック・スネアのためにとっておく（AreaGain）。
///                 拍の間のスネアは、全体は OffBeatSnare・かたまりは OffBeatLump 倍
///                 最近 DrumContextSec 秒にキックか打楽器らしいハイハットがあったときだけ（歌・ギターの出だしをスネアと取り違えた出来事では光らせない）
///   ハイハット（粒・パレットから 1 個ずつ選んだ、白に近い色）: 離れた LED が 1〜(N/12) 個だけ光る（τ 0.09 秒、詰まった刻みでは短く。1 つの LED は 0.333 秒に 1 回まで）。ゾーン全体は光らせない。
///              キック・スネアと同じ時刻（HatVetoSec 以内）のハイハットも粒にする（拍でもきらきらする）が、ドラムの曲である手がかりには数えない
///              （キックのカチッという音を取り違えたものが多い。キックの出来事は 1 コマ遅れて届くことがあるので、HatWaitSec 待ってから決める）
///   ギター（帯・1/4 周ずらした色）: 音の出だし（Tonal の出来事。テンポをつかんでいるときだけ）ごとに、続けて並んだ LED が端から端へ
///              GtrSweepSec かけて順に光る（弦をなでるように。τ 0.26 秒）。ケースの中の場所を決めたゾーンでは、ケース全体を 1 つの波が流れる
///   急に鳴った大きな音（全体）: テンポをつかんでいないとき、すぐ前より HitFromDb 以上大きいキックの出来事（爆発・銃声）は、HitAmp まで光らせる
///   1 音ごと（全体と粒）: キック・スネアが NoteNoDrumSec 秒ない曲では、ギター・鍵盤らしい音の出だしごとに NoteAmp まで明るくし、粒を出す
/// かたまり・粒・帯は、下地の色と入れかえるように混ぜる（足すと白っぽくなり、どの色で光ったか分からない）。左右対称のゾーンでは、かたまりと帯を両側に出す。
/// 単色（Palettes.Solid）なら、どれも選んだ色で、明るさ・場所・動き（と粒の白さ）だけで分ける。
/// 4 個未満のゾーンは場所を使う光を出さない（スネアは全体を明るくする）。
/// 更新の遅いデバイス（メモリ・直接書き込むグラボ・OpenRGB を通すグラボ。1 秒に 4〜10 回しか送れない）は、拍に合わせて全体をふくらませる（UpdateSlow）:
///   下地に、拍のふくらみ（SwellAmp。τ SwellTauSec で戻る。SwellGapSec 以上あける = 1 秒に 2.9 回まで）を足す。拍は、テンポをつかんでいれば予測した拍、
///     つかんでいなければキック・スネア（ドラムがなければ強い立ち上がり）。ふくらみのコマは定期便を待たずに送る（c.SendNow）。
///   直接書き込むグラボ（c.DirectWrite）は、大きく速いふくらみ（DirectSwellAmp・τ DirectSwellTauSec）の上に、かたまり・粒・帯も出す
///     （1 秒に 10 回しか送れないので、粒は少し長く残す）
///   メモリは、ゾーン全体を 1 色で、スネアとハイハットで白へ寄せる（SlowSnareWhite・SlowHatWhite）
///   明るさを変えないグラボ（c.FixedBrightness）: 拍で白へ AccentWhite 寄せて AccentWhiteSec 保ち、一度に戻す（戻すコマは差が小さくても送る）。
///     色は拍のコマで一度に替える（StepColor。途中の色を何度も書かない）
///   ちかちかしやすいグラボ（SparkleStep）: 明るさは一定で、色だけを BeatDriver の色の切り替え（小節の頭のキック・曲の区切り）に合わせる
/// 毎コマの処理では new しない
/// </summary>
public sealed class SparkleEffect : IMusicEffect
{
    /// <summary>下地の明るさ（いちばん下・中音・歌・パッドの呼吸の分）と、中音の追従（秒。拍の間の刻みで光ったようには見えない速さ）</summary>
    public const float BodyLevel = 0.08f, MidBody = 0.15f, VocalBody = 0.25f * 0.8f, BreathBody = 0.18f;
    public const double MidUpSec = 0.25, MidDownSec = 0.6;
    /// <summary>下地の色がパレットを 1 周する秒数。強さ「控えめ」はゆっくり、「最大」は速い（どのデバイスも同じ時計なので、色がそろう）</summary>
    public static double BaseCycleSec(ResolvedMusic m) => m.Intensity switch
    {
        Intensities.Subtle => 40,
        Intensities.High => 12,
        Intensities.Intense => 8,
        _ => 20,
    };
    /// <summary>キックの明るさ・消える時定数（拍をつかんだ曲。つかんでいない間は Free～: 映画・ゲームの音は強くしない）と、キックのあと BeatDriver の拍の光を使う秒数</summary>
    public const float KickAmp = 1f, FreeKickAmp = 0.60f;
    public const double KickTauSec = 0.22, FreeKickTauSec = 0.18, KickBeatSec = 2.0;
    /// <summary>拍をつかんだ曲の強さと、つかんでいないときの強さを、なめらかに切り替える秒数</summary>
    public const double MusicUpSec = 0.3, MusicDownSec = 0.3;

    // ===== 予測した拍の光（キックを検出しそこねた拍・キックのない拍でも光る）
    /// <summary>
    /// 明るさ（キックの光に対する割合）と、半分のテンポでつかんだ速い曲の、拍の真ん中（本物の拍）での倍率。
    /// 録音 8 曲で、光る拍がテープ 74% → 81%・グラボ 71% → 77%・メモリ 66% → 75%（拍に乗った光の割合は −0.4〜+2 ポイントで、ほぼ同じ）
    /// </summary>
    public const float PulseAmp = 0.9f, HalfPulse = 0.9f;
    /// <summary>同じ拍にスネアが鳴ったときの、予測した拍の光の倍率（ゾーン全体が明るすぎて、スネアのかたまりが見えなくならないように）</summary>
    public const float PulseWithSnare = 0.25f;
    public const double SnareOnBeatSec = 0.08;
    /// <summary>
    /// 拍の並びが同じ間隔（ずれ GridTol 拍まで）で GridRunMin 拍続いたら、テンポをつかんだと決まる前・見失いかけている間も、予測した拍で光らせる。
    /// 録音 8 曲で、つかんでいない間の予測が本物の拍に乗った割合は、8 拍以上続いていれば 90%、4 拍続いていなければ 55%
    /// </summary>
    public const int GridRunMin = 6;
    /// <summary>最後のキック・スネアからこの秒数までは、予測した拍で光らせる（ハイハットだけの部分・ドラムのない部分では光らせない）</summary>
    public const double PulseDrumSec = 4;
    /// <summary>拍の時刻の音量が、いつもの拍の音量（_beatDb）より PulseQuietDb 以上小さければ光らせない（間の PulseQuietSpanDb で弱める。静かな間・銃声の合間）</summary>
    public const float PulseQuietDb = 22f, PulseQuietSpanDb = 8f;
    /// <summary>本物の太鼓らしさ（_drumLike）が、ベースの出だしのようなキック・声のようなスネアのたびに下がる割合</summary>
    public const float DrumLikeDecay = 0.8f;
    public const double GridTol = 0.04;
    /// <summary>
    /// つかんでいない間は、拍の上（GridOnPhase 拍以内）に来たキック・スネアの割合（GridFitFollow でならす）が GridFitMin 以上で、
    /// 拍に乗った最後のキック・スネアから GridDrumSec 秒以内のときだけ信用する（GridForgetSec 秒来なければ、割合を 0 に戻す。拍の真ん中の音は、真ん中も拍の曲でだけ数える。曲のあとの話し声・銃声・足音を、前の曲の拍で光らせない）
    /// </summary>
    public const float GridSnareMin = 0.3f;
    public const float GridFitMin = 0.5f, GridFitFollow = 0.25f;
    public const double GridOnPhase = 0.12, GridDrumSec = 2.4, GridForgetSec = 5;
    /// <summary>
    /// 拍の真ん中も光らせるか（HalfBeatMaxBpm 以下のテンポだけ。速い曲を半分のテンポで数えているときは、真ん中も本物の拍）。小節の中の位置（4 か所）ごとに、
    /// 真ん中にキック・スネアが来る割合（MidPosFollow でならす）が MidPosSure 以上（2 小節続けて来た位置）なら、拍と同じように光らせる。
    /// 全体の割合が MidShareMin 以上の曲では、MidPosMin 以上（すぐ前の小節で来た位置）でよい。
    /// ほかの位置は、全体の割合（MidShareFollow でならす）が MidShareMin 以上のときだけ、MidWeak 倍で弱く光らせる。
    /// 1 小節に 1 回だけ裏拍のキックが入る遅い曲は、4 拍子なら全体で 0.30、3 拍子なら全体で 0.38・位置で 0.51 までなので、音のない裏拍では光らない
    /// </summary>
    public const float MidPosSure = 0.55f, MidPosMin = 0.35f, MidPosFollow = 0.4f, MidShareMin = 0.39f, MidShareFollow = 0.12f, MidWeak = 0.4f;
    /// <summary>遅いデバイスで拍の真ん中も光らせるのは、半拍がふくらみの間隔よりこれ以上長いときだけ（拍の並びの細かい直しで、真ん中と拍が入れかわらないように）</summary>
    public const double HalfFitSec = 0.02;
    /// <summary>拍の光といっしょに出す粒の数（ゾーンの LED に対する割合）と明るさ</summary>
    public const float BeatGlitter = 0.06f, BeatGlitterAmp = 0.9f;

    // ===== スネア（光のかたまり）
    /// <summary>かたまりの長さ（ゾーンに対する割合。強さで 0.6〜1 倍。3 個以上）・明るさ・消える時定数・ゾーン全体を明るくする量</summary>
    public const float SnareLength = 0.22f, SnareAmp = 1f, SnareLift = 0.28f;
    public const double SnareTauSec = 0.18;
    /// <summary>かたまりの色あいを、下地の色から反対側の色へ切り替える混ぜ具合の範囲（Swap）</summary>
    public const float SwapFrom = 0.1f, SwapTo = 0.35f;
    /// <summary>テンポをつかんでいないときのスネアの光の倍率（声の子音をスネアと取り違えた光を、はっきり光らせない）・かたまりがゾーンの広い所になる LED の数（これ以下なら、点滅の制限をかたまりにも掛ける）</summary>
    public const float UnlockedSnare = 0.65f;
    public const int SmallLumpLeds = 10;
    /// <summary>そのような小さいゾーンでの、かたまりと粒の明るさの倍率（LED 1 個の割合が大きいので、強い点滅を 1 秒 3 回までにする）</summary>
    public const float SmallZoneSpots = 0.55f;

    // ===== 連続したリズム（拍の間のキック・スネア・ベース）
    /// <summary>
    /// 拍の間のキック・ベースの音は、ゾーン全体を光らせる代わりに、続けて並んだ LED のかたまりを、音ごとに場所を変えて光らせる（全体の光は 1 秒に 3 回までなので、
    /// 連打には足りない）。長いゾーンでは、デバイスの 4 分の 1（FlashGuard が点滅を数える区域）ほどの区切りごとに 1 つずつ出す。長さ（区切りに対する割合）・明るさ・消える時定数・次の場所までの進み（黄金比。続けて同じ所を光らせない）
    /// </summary>
    public const float SpotLength = 0.18f, KickSpotAmp = 0.8f, BassSpotAmp = 0.55f, SpotStep = 0.382f;
    public const double KickSpotTauSec = 0.14, BassSpotTauSec = 0.2;
    /// <summary>連打のかたまりで、ゾーン・4 分の 1 の平均が上がってよい量（FlashGuard.CountRise 0.2 より小さくする。連打が点滅の数を使うと、次の拍の光が弱められる）</summary>
    public const float SpotRise = 0.14f;
    /// <summary>拍の間のスネアの小さなかたまりの SpotRise（全体を明るくする量 OffBeatSnare がキックより大きいので、その分小さくする）</summary>
    public const float SnareSpotRise = 0.11f;
    /// <summary>かたまりを 1 つ出す区切りの、いちばん短い長さ（LED の数）。ゾーンがこれより短いときは、SpotRise もその分小さくする</summary>
    public const int SpotCellMin = 5;
    /// <summary>拍の間のスネアのかたまりの倍率（全体を明るくする量は OffBeatSnare）・全体の光がこれより弱められたキックに、かたまりを出す。点滅を抑えるときは、全体の光が SpotWholeFrom を超えた分だけ弱める（LooseKick で SpotWholeCut 引く）</summary>
    public const float OffBeatLump = 0.65f, SpotBelow = 0.7f, SpotWholeFrom = 0.2f, SpotWholeCut = 0.5f;
    /// <summary>
    /// ベースの音の出だしとみなす条件: 低音の包絡線（KickEnv）が BassRiseSec 秒のうちに BassRise 以上上がり、同じころ（BassOnsetSec 以内）に音の出だし（Onset の出来事）も届いた。
    /// 出来事の時刻ではなく届いたコマで比べる（読む時刻はデバイスの遅れの分だけ先なので、出来事は 0.05 秒以上前の時刻で届くことがある。BassMaxAgeSec より古いものは使わない）。
    /// 包絡線だけでは、伸ばした低い音の揺れでも上がる（合成音で、ベースの鳴っていない所の光が 1 秒に 0.6 回 → ほぼ 0 回）
    /// </summary>
    public const float BassRise = 0.2f;
    public const double BassRiseSec = 0.07, BassOnsetSec = 0.05, BassMaxAgeSec = 0.35;
    public const double BassGapSec = 0.1;

    // ===== ハイハット（粒）
    /// <summary>粒の明るさ・白へ寄せる割合（粒の色はパレットから 1 個ずつ選ぶ。下地の色との差が NearColor より小さければ HatWhiteNear まで寄せて見分けられるようにする）・消える時定数（更新の遅いデバイスでは長く。短いと 1 回の送りにしか出ない）</summary>
    public const float HatAmp = 0.9f, HatWhite = 0.4f, HatWhiteNear = 0.65f, NearColor = 0.12f;
    public const double HatTauSec = 0.09, SlowHatTauSec = 0.14;
    /// <summary>詰まった刻み（16 分音符など）では、次の粒と重ならないように、間隔のこの割合まで早く消す（下限 HatTauMinSec）</summary>
    public const double HatTauShare = 0.5, HatTauMinSec = 0.05;
    /// <summary>同じ LED に次の粒・かたまりを置けるまでの秒数（1 つの LED が光るのは 1 秒に 3 回まで）</summary>
    public const double ParticleGapSec = 0.333;
    /// <summary>粒の場所を選び直す回数（少し前に光った LED に当たったとき）</summary>
    private const int PickTries = 4;

    // ===== ギター（帯）
    /// <summary>帯の長さ（ゾーンに対する割合。3 個以上）・明るさ・色のずれ（パレットの 1/4 周）</summary>
    public const float GtrLength = 0.15f, GtrAmp = 0.45f, GtrHueShift = 0.25f;
    /// <summary>端から端へ走る秒数・次の帯までの秒数・同じ LED に次の帯を置けるまでの秒数・消える時定数（ふつう・更新の遅いデバイス）</summary>
    public const double GtrSweepSec = 0.06, GtrGapSec = 0.12, GtrLedGapSec = 0.333, GtrTauSec = 0.26, SlowGtrTauSec = 0.30;
    /// <summary>ケースの中の配置を使うとき: ケースの端から端まで流れる秒数と、次に流すまでの秒数</summary>
    public const double CaseSweepSec = 0.4, CaseGapSec = 0.5;
    /// <summary>歌っている間に帯を出す、ギター・鍵盤らしさ（GuitarKeys）の範囲と、その追従（秒）</summary>
    public const float GtrFrom = 0.06f, GtrSpan = 0.12f, GtrVoiceMin = 0.5f;
    public const double GtrUpSec = 0.02, GtrDownSec = 0.5;
    /// <summary>この秒数の間に音の出だしが 3 回来たら、つまびく演奏とみなす（歌らしい音でも帯を GtrVoiceMin の強さで出す）</summary>
    public const double GtrPickSec = 1.6;

    /// <summary>
    /// キック・スネアの光の大きさの倍率: 1 − DrumIntensityShare + DrumIntensityShare × FlashAmp（強さ「控えめ」0.83・「ふつう」0.89・「強め」0.96・「最大」1）
    /// × 曲の盛り上がり（EffectContext.SectionGain(DrumSectionMin)）
    /// </summary>
    public const float DrumIntensityShare = 0.25f, FreeIntensityShare = 0.4f, DrumSectionMin = 0.7f;
    /// <summary>
    /// キックの「カツッ」という高い音（PercHigh）の大きさを 0〜1 にする幅。高い音のないキック（ベースの音の出だしを取り違えたもの）は
    /// KickNoClickShare 倍の大きさ（6.15.10 と同じ）で光らせる
    /// </summary>
    public const float KickClickFrom = 0.03f, KickClickSpan = 0.09f, KickNoClickShare = 0.5f;
    /// <summary>
    /// 「激しい点滅を抑える」がオンでテンポをつかんでいるとき、拍の頭から ReservePhase 拍より離れた音で、次の拍の頭が FlashLimiter.MinGapSec より近いものは、
    /// 点滅の制限を使わず ReserveGain 倍で光らせる（次の拍のキック・スネアのために、制限をとっておく）。
    /// 拍の頭の音（ReserveAvg でならした音量）より ReserveLouderDb 以上大きい音（銃声・爆発など）は、これまでどおり制限にかける
    /// </summary>
    public const float ReserveGain = 0.45f, ReserveLouderDb = 3f, ReserveAvg = 0.25f;
    public const double ReservePhase = 0.2;
    /// <summary>
    /// テンポをつかんでいるとき、拍の頭から ReservePhase 拍より離れたキック・スネアの、ゾーン全体の光の倍率の上限（拍の光を目立たせる。連打は、かたまりで見せる）。
    /// 拍の頭の音より ReserveLouderDb 以上大きい音は弱めない。録音 8 曲の平均で、拍（±70 ms）に乗った光の割合 65% → 77%（光る拍は 72% → 67%）
    /// </summary>
    public const float OffBeatKick = 0.12f, OffBeatSnare = 0.25f;
    /// <summary>
    /// 次の拍までを数えても 1 秒に 3 回までに収まるとき（およそ 120 BPM までの曲の、1 拍おきまでの裏拍の音）は、拍の間のキック・スネアも、全体をこの倍率まで光らせる
    /// （前の光・次の拍から SyncApartSec 秒以上離れているときだけ）
    /// </summary>
    public const float SyncKick = 0.65f, SyncSnare = 0.65f;
    public const double SyncApartSec = 0.14;
    private const float SyncRejected = 0.3f;
    /// <summary>
    /// 拍の頭のキックがこの拍数の間なければ、キックは拍の間に入る曲（ドラムンベースなど。倍の遅さでつかんだ曲も）なので、拍の間のキックをあまり弱めない（LooseKick 倍）
    /// </summary>
    public const double OffBeatKickBeats = 4.2;
    public const float LooseKick = 0.4f;
    /// <summary>このテンポ（BPM）以下なら、拍と拍の真ん中の音を弱めない（HalfBeat。録音 8 曲で、光る拍が 67% → 72%、拍に乗った光は 77% のまま）</summary>
    public const double HalfBeatMaxBpm = 90;
    /// <summary>
    /// 急に鳴った大きな音（爆発・銃声。テンポをつかんでいないとき）: すぐ前（HitBeforeSec 秒）より HitFromDb 以上大きくなった音は、
    /// ドラムの曲でなくても・高い音がなくても、ゾーン全体を光らせる（HitFromDb + HitSpanDb で最大）。
    /// ドラムとしての光り方だけでは、静かな場面のあとの爆発が 0.24 しか明るくならなかった
    /// </summary>
    public const float HitFromDb = 12f, HitSpanDb = 8f, HitAmp = 0.95f;
    public const double HitBeforeSec = 0.25, HitTauSec = 0.25;
    /// <summary>更新の遅いデバイスで、急に鳴った大きな音のふくらみを大きくする割合</summary>
    public const float SlowHitBoost = 0.5f;
    /// <summary>
    /// 1 音ごとの光（全体）: キック・スネアが NoteNoDrumSec 秒ない曲（ベル・ピアノだけなど）では、音の出だし（Tonal）ごとに全体を少し明るくする。
    /// ギター・鍵盤らしさの分だけ光らせ、歌・話し声では光らせない
    /// </summary>
    public const float NoteAmp = 0.5f, NoteOnsetMin = 1.2f;
    /// <summary>この強さ（0〜1）以上の音だけ、粒も出す（声の出だしを楽器と取り違えた弱いものには出さない）</summary>
    public const float NoteGlitterMin = 0.35f;
    public const double NoteTauSec = 0.3, NoteNoDrumSec = 1.5, NoteGapSec = 0.2;
    /// <summary>キック・スネアからこの秒数以内のハイハットは、ドラムの曲である手がかりに数えない・それを決めるまで待つ秒数</summary>
    public const double HatVetoSec = 0.03, HatWaitSec = 0.02;
    /// <summary>スネアを光らせるのは、この秒数以内にキックか打楽器らしいハイハットがあったときだけ</summary>
    public const double DrumContextSec = 2.0;
    /// <summary>手がかりを 0〜1 にする幅</summary>
    public const float TextureFrom = 0.15f, TextureSpan = 0.45f, GuitarFrom = 0.12f, GuitarSpan = 0.3f;
    /// <summary>明るさの追従（秒。上がる・下がる）</summary>
    public const double VocalUpSec = 0.18, VocalDownSec = 0.8, PadUpSec = 0.6, PadDownSec = 1.2, HarmUpSec = 0.08, HarmDownSec = 0.3,
        ActiveUpSec = 0.03, ActiveDownSec = 0.6;
    /// <summary>パッドの呼吸の周期: 拍が分かれば 8 拍（MinBreathSec〜MaxBreathSec に収める）、分からなければ BreathSec。周期の変化をならす秒数</summary>
    public const double BreathBeats = 8, MinBreathSec = 3, MaxBreathSec = 6, BreathSec = 4, BreathFollowSec = 2;
    /// <summary>場所を使えない小さいゾーン（4 個未満）: スネアで全体を明るくする量・反対側の色を混ぜる割合</summary>
    public const float SmallSnareLift = 0.6f, SmallSnareMix = 0.7f;
    /// <summary>
    /// 更新の遅いデバイス: 下地の明るさ（いちばん下・盛り上がり・歌・ギター鍵盤・パッドの呼吸の分）と上限、追従（秒。上がる・下がる）。
    /// 6.15.10 までは下地 0.42〜0.78・ふくらみ 0.2 で、明るすぎて拍のふくらみがほとんど見えなかった（キックでの目で見た上がり幅 0.034 → 0.049）
    /// </summary>
    public const float SlowBase = 0.12f, SlowSectionShare = 0.24f, SlowVocalShare = 0.12f, SlowHarmShare = 0.08f, SlowPadShare = 0.06f, SlowBaseMax = 0.45f;
    public const double SlowUpSec = 0.6, SlowDownSec = 1.5;
    /// <summary>更新の遅いデバイス: 拍のふくらみの大きさ・戻る時定数（秒）・次のふくらみまで最低あける秒数</summary>
    public const float SwellAmp = 0.6f, FreeSwellAmp = 0.55f;
    public const double SwellTauSec = 0.25, SwellGapSec = 0.35;
    /// <summary>
    /// 直接書き込むグラボ（c.DirectWrite。明るさを変えてもちかちかしない）: 下地を低く・上限も低くして、拍のふくらみを大きく速くする。
    /// 以前のメモリと同じ値（下地 0.42〜0.78 にふくらみ 0.2）では、ふくらみが明るさの 12〜15% にしかならず、録音 11 曲でほとんど止まって見えた
    /// （キックでの明るさのふくらみ 0.09 → 0.21・目に見える変化 1 秒に 4.9 回 → 8.9 回。書き込みの回数は同じ）。
    /// 6.15.11 で下地 0.25〜0.55・ふくらみ 0.45 から、さらに下地を下げてふくらみを大きくした（キックでの目で見た上がり幅 0.23 → 0.33）。ふくらみの間は DirectSwellGapSec 以上、
    /// 「激しい点滅を抑える」がオンなら DirectLimitedGapSec 以上あける（ふくらみは強い点滅になるので、1 秒に 3 回まで）
    /// </summary>
    public const float DirectBase = 0.12f, DirectSectionShare = 0.15f, DirectBaseMax = 0.42f, DirectSwellAmp = 0.7f, FreeDirectSwellAmp = 0.65f;
    public const double DirectSwellTauSec = 0.20, DirectSwellGapSec = 0.30;
    /// <summary>
    /// 「激しい点滅を抑える」がオンのときの、直接書き込むグラボのふくらみの間（秒）: FlashLimiter.MinGapSec に 1 コマ（1/60 秒）を足す。
    /// 拍の時刻と、ふくらみを描き始めたコマの時刻の両方で、この間をあける（拍を読むのが遅れたコマ・コマの刻みのずれで、4 回目のふくらみが
    /// 1 秒の中に入って FlashGuard に抑えられないように）
    /// </summary>
    public const double DirectLimitedGapSec = FlashLimiter.MinGapSec + 1 / 60.0;
    /// <summary>テンポをつかんでいないとき: ドラムが AccentNoDrumSec 秒なければ、強さ AccentOnsetMin 以上の立ち上がりも拍の代わりにする</summary>
    public const float AccentOnsetMin = 1.5f;
    public const double AccentNoDrumSec = 1.5;
    /// <summary>更新の遅いデバイスで、ドラムのない曲の音の出だしのふくらみに掛ける割合</summary>
    public const float SlowNoteShare = 0.5f;
    /// <summary>これより弱いふくらみは出さない</summary>
    public const float MinAccent = 0.05f;
    /// <summary>直接書き込むグラボ: 拍と離れた本物のハイハットが、この秒数より前なら粒を出さない（DirectSparks）</summary>
    public const double SparkHatSec = 2.0;
    /// <summary>メモリ: スネア・ハイハット（高音をゆっくり追った値）で白へ寄せる割合と、スネアの分が消える時定数（秒）</summary>
    public const float SlowSnareWhite = 0.25f, SlowHatWhite = 0.12f;
    public const double SlowSnareTauSec = 0.2;
    /// <summary>明るさを変えないグラボ: 拍で白へ寄せる量と、保つ秒数・拍がないときに色を替えるまでの秒数</summary>
    public const float AccentWhite = 0.22f;
    public const double AccentWhiteSec = 0.18, FixedColorWaitSec = 2.0;
    /// <summary>明るさを変えないグラボ: パレットを 1 周する間に色を替える回数と、替える間隔の下限（秒）</summary>
    public const int FixedColorSteps = 8;
    public const double FixedColorMinSec = 2;
    /// <summary>静かな間（WakeQuietSec 以上）のあとの最初のキック（WakeNearSec 以内）は、キックの光を WakeKickAmp まで強くする（止まっているときの光より明るく見せる）</summary>
    public const float WakeKickAmp = 0.9f;
    public const double WakeQuietSec = 1.0, WakeNearSec = 0.15;

    private readonly bool _slow, _step;
    /// <summary>ゾーンの広い所が急に明るくなるもの（キック・スネア・1 音ごと）で共有する 1 秒 3 回まで</summary>
    private readonly FlashLimiter _area = new();
    // 「激しい点滅を抑える」がオフのときに、拍の間の音を全体で光らせてよいかを、オンのときと同じ数え方で決めるためだけのもの（光は弱めない）
    private readonly FlashLimiter _spare = new();
    private readonly AudioFrame _probe = new();
    private readonly double[] _drumT = new double[8];
    private int _drumHead;

    private double _kickT = double.NegativeInfinity, _snareT = double.NegativeInfinity, _lastHatT = double.NegativeInfinity, _confidentHatT = double.NegativeInfinity;
    private float _kickS, _snareS, _beatGain = 1f, _kickWake, _kickClick = 1f, _beatDb = float.NaN;
    private double _activeT = double.NegativeInfinity, _wakeT = double.NegativeInfinity;
    private double _kickOnT = double.NegativeInfinity, _hitT = double.NegativeInfinity, _noteT = double.NegativeInfinity;
    private float _hitS, _noteS;
    // 拍の並びが、直前まで同じ間隔で何拍続いたか・最後の拍・拍の真ん中の時刻、真ん中にキック・スネアが来る割合、このコマの予測した拍（NaN = なし）
    private int _gridRun;
    private double _gridT = double.NegativeInfinity, _midT = double.NegativeInfinity, _beatNow = double.NaN, _pulseT = double.NegativeInfinity;
    private readonly float[] _midPos = new float[4];
    private float _midShare, _midGain, _pulseS, _drumLike, _gridFit, _music, _pulseCut = 1f;
    private double _gridHitT = double.NegativeInfinity;
    private bool _midHit, _trust, _beatHalf;
    // 拍の間の音を全体で光らせた、最後の時刻（TakeSync）
    private double _syncT = double.NegativeInfinity;
    // このコマで、はっきり見えるかたまりを置いた（1 秒に 10 回しか送らないグラボで、定期便を待たずに送るため。ハイハットの粒は多すぎるので数えない）
    private bool _placed;
    private const float SendAmp = 0.3f;
    private double _gtrT = double.NegativeInfinity, _lumpT = double.NegativeInfinity;
    private double _caseT = double.NegativeInfinity, _tonalT = double.NegativeInfinity, _tonalT2 = double.NegativeInfinity;
    // なめらかにした楽器の大きさ
    private float _active, _vocal, _pad, _harm, _guitar, _mid, _slowI;
    private double _breath, _breathSec = BreathSec;
    // 拍の光（c.Fl）のいちばん明るかった値と、前のコマの値
    private float _flTop, _flLast;
    // ドラムの曲である手がかりに数えるか、まだ決めていないハイハット（HatWaitSec 待つ）
    private readonly double[] _hatT = new double[8], _hatSeen = new double[8];
    // 本物と分かってから粒を出すハイハットの、強さと倍率（0 = もう出した）
    private readonly float[] _hatStrength = new float[8], _hatHeld = new float[8];
    private int _hatCount;
    // LED ごとの粒・スネアのかたまり（_p）と、ギターの帯（_g。粒を消したり止めたりしないように別に覚える）
    private double[] _pT = Array.Empty<double>(), _gT = Array.Empty<double>(), _gOldT = Array.Empty<double>();
    private float[] _pAmp = Array.Empty<float>(), _gAmp = Array.Empty<float>(), _gOldAmp = Array.Empty<float>();
    private double[] _pTau = Array.Empty<double>();
    private byte[] _pKind = Array.Empty<byte>();
    /// <summary>いま描いているコマの時刻（粒は、出来事の時刻ではなく描き始めたコマから消えていく）</summary>
    private double _now;
    /// <summary>粒の種類（大きいほうを優先する）: ハイハットの粒・拍の間の小さなかたまり（キック・ベース・スネア）・スネアのかたまり</summary>
    private const byte HatKind = 0, SpotKind = 1, LumpKind = 2;
    private LinColor[] _pCol = Array.Empty<LinColor>();
    // 更新の遅いデバイス: 拍のふくらみ・白へ寄せる分・明るさを変えないグラボの色
    private double _accT = double.NegativeInfinity, _slowDrumT = double.NegativeInfinity, _slowSnareT = double.NegativeInfinity;
    /// <summary>最後にふくらみを描き始めたコマの時刻</summary>
    private double _accFrameT = double.NegativeInfinity;
    // 連続したリズム: 最後のかたまり・ベースの音の時刻、かたまりの場所、音の出だしの時刻と届いたコマ、低音の包絡線の最近 8 コマ（BassRiseSec の間の上がりを見る）
    private double _spotT = double.NegativeInfinity, _bassT = double.NegativeInfinity;
    private float _spotPos, _spotAt, _spotAmp;
    private float[] _spotLed = Array.Empty<float>();   // 連打のかたまりの明るさ（置く前に、区域の平均を確かめる）
    private double _spotDrawn = double.NegativeInfinity, _spotLit = double.NegativeInfinity;
    private double _onsetT = double.NegativeInfinity, _onsetSeen = double.NegativeInfinity;
    private readonly (double T, float V)[] _low = new (double, float)[8];
    private int _lowI;
    // その前の 2 つのふくらみのコマの時刻と、最後のふくらみが太鼓でない音か
    private double _accFrame2 = double.NegativeInfinity, _accFrame3 = double.NegativeInfinity;
    private bool _accNote;
    private float _accA, _treble;
    private bool _whiteOn;
    private double _fixedPos = double.NaN, _fixedWaitT = double.NaN;

    // ---- コマごとに Update が決めて、Render が使う値
    private float _body, _kickA, _snareA;
    private double _fade = 1;
    /// <summary>下地とキック・スネアのかたまり・ギターの帯の色</summary>
    private LinColor _cBase, _cSnare, _cGtr;
    private Lab _baseLab;

    public SparkleEffect(bool slow = false, bool step = false)
    {
        _slow = slow;
        _step = step;
    }


    /// <summary>下地の色（明るさを掛ける前）。遅いデバイスを、ほかのデバイスの色に合わせるときに使う</summary>
    public LinColor Ground => _cBase;

    /// <summary>キックとスネアで共有する点滅の制限（テスト用）</summary>
    public FlashLimiter AreaLimiter => _area;

    /// <summary>更新の遅いデバイス: 最後の拍のふくらみの時刻・下地の明るさ（テスト用）</summary>
    public (double AccentT, float Base) SlowState => (_accT, _slowI);

    /// <summary>最後にスネアのかたまり・ギターの帯・ハイハットの粒・連打のかたまり（拍の間のキックとベース）を出した時刻（テスト用）</summary>
    public (double Lump, double Band, double Hat, double Spot) Spawned => (_lumpT, _gtrT, _lastHatT, _spotT);

    /// <summary>最後に出したスネアのかたまりの強さ（テスト用）</summary>
    public float LumpAmp { get; private set; }
    /// <summary>最後のスネアのかたまりで、置こうとした LED の数と、実際に置けた数（テスト用。前の光が残っている LED には置けないことがある）</summary>
    public (int Wanted, int Placed) LumpLeds { get; private set; }
    /// <summary>LED j の、いま残っている連打のかたまりの明るさ（テスト用）</summary>
    internal float SpotLight(int j) => j < _pT.Length && _pKind[j] == SpotKind ? Decay(_now - _pT[j], _pAmp[j], _pTau[j] * _fade) : 0f;

    public void Reset(EffectContext c)
    {
        _area.Reset();
        _spare.Reset();
        Array.Fill(_drumT, double.NegativeInfinity);
        _drumHead = 0;
        _kickT = _snareT = _lastHatT = _confidentHatT = double.NegativeInfinity;
        _kickS = _snareS = _kickWake = 0;
        _kickClick = 1f;
        _beatDb = float.NaN;
        _activeT = c.T;
        _wakeT = double.NegativeInfinity;
        _beatGain = 1f;
        _hatCount = 0;
        _kickOnT = _hitT = _noteT = double.NegativeInfinity;
        _hitS = _noteS = 0;
        _gridRun = 0;
        _gridT = _midT = _pulseT = double.NegativeInfinity;
        _beatNow = double.NaN;
        Array.Clear(_midPos);
        _midShare = _midGain = _pulseS = _drumLike = _gridFit = _music = 0;
        _pulseCut = 1f;
        _gridHitT = double.NegativeInfinity;
        _midHit = _trust = _beatHalf = false;
        _gtrT = _lumpT = double.NegativeInfinity;
        _caseT = _tonalT = _tonalT2 = double.NegativeInfinity;
        _active = _vocal = _pad = _harm = _guitar = _mid = _slowI = 0;
        _flTop = _flLast = 0;
        _breath = 0;
        _breathSec = BreathSec;
        _accT = _slowDrumT = _slowSnareT = _accFrameT = _accFrame2 = _accFrame3 = double.NegativeInfinity;
        _accNote = false;
        _spotT = _bassT = double.NegativeInfinity;
        _spotPos = _spotAt = 0;
        _spotLit = _syncT = double.NegativeInfinity;
        _onsetT = _onsetSeen = double.NegativeInfinity;
        Array.Fill(_low, (double.NegativeInfinity, 0f));
        _accA = _treble = 0;
        _whiteOn = false;
        _fixedPos = _fixedWaitT = double.NaN;
        int n = c.LedCount;
        if (_pT.Length != n)
        {
            _pT = new double[n];
            _pAmp = new float[n];
            _pTau = new double[n];
            _pKind = new byte[n];
            _pCol = new LinColor[n];
            _gT = new double[n];
            _gAmp = new float[n];
            _gOldT = new double[n];
            _gOldAmp = new float[n];
        }
        Array.Fill(_pT, double.NegativeInfinity);
        Array.Fill(_gT, double.NegativeInfinity);
        Array.Fill(_gOldT, double.NegativeInfinity);
        Array.Clear(_pAmp);
        Array.Clear(_gAmp);
        Array.Clear(_gOldAmp);
        Array.Clear(_pKind);
        Array.Fill(_pTau, HatTauSec);
    }

    private bool SlowMode(EffectContext c) => _slow || _step || c.SlowDevice;

    /// <summary>
    /// キック・スネアの点滅の制限の倍率。テンポをつかんでいるとき、拍の間の音で次の拍の頭が近いものは、制限を使わずに ReserveGain 倍にする
    /// （拍の間の音が制限を先に使うと、次の拍のキック・スネアが弱められ、そのあともずっと拍の間だけが強く光ることがあった）
    /// </summary>
    private float AreaGain(EffectContext c, double t, float db)
    {
        if (_trust && c.Beat.HasTempo)
        {
            double ph = c.Beat.Phase(t);
            if (Math.Min(ph, 1 - ph) <= ReservePhase) NoteBeatLoudness(c, t);
            else if (_area.Enabled && !HalfBeat(c, ph) && c.Beat.NextBeatAfter(t) - t < FlashLimiter.MinGapSec && !(c.LoudDbAt(t) >= _beatDb + ReserveLouderDb)) return ReserveGain;
        }
        return Limit(c, t, db);
    }

    /// <summary>
    /// 点滅の制限の倍率。拍の間の音を全体で光らせた（TakeSync）すぐあとに、拍の数え方が半拍ずれ直すと、4 回目の光が 1 秒の中に入ることがある。
    /// ふだんの弱め方（0.35 倍）では強い点滅に数えられるので、そのときだけさらに弱める
    /// </summary>
    private float Limit(EffectContext c, double t, float db)
    {
        double gap = BeatGap(c, t);
        if (!_area.Enabled) { _spare.Decide(t, db, null, gap); return 1f; }
        float gain = _area.Decide(t, db, null, gap);
        return gain < 1f && Math.Abs(t - _syncT) < 3 * FlashLimiter.MinGapSec ? gain * SyncRejected : gain;
    }

    /// <summary>
    /// 時刻 t の拍の間の音（db）を、次の拍の光を弱めずに、全体で光らせられるか（FlashLimiter.Fits）。光らせられるなら、点滅の数に入れる。
    /// 「激しい点滅を抑える」がオフのときも、拍を目立たせるために、同じ数え方で決める（_spare）
    /// </summary>
    private bool TakeSync(EffectContext c, double t, float db)
    {
        if (!_trust || !c.Beat.HasTempo) return false;
        double ph = c.Beat.Phase(t), p = c.Period, next = c.Beat.NextBeatAfter(t);
        if (Math.Min(ph, 1 - ph) <= ReservePhase || HalfBeat(c, ph)) return false;
        // 半分のテンポでつかんだ速い曲では、拍の真ん中も本物の拍: その光も弱めないように、半分の間隔で数える
        if (60 / p <= HalfBeatMaxBpm && (_midGain > 0 || _midShare >= MidShareMin))
        {
            p /= 2;
            if (next - p > t) next -= p;
        }
        var limiter = _area.Enabled ? _area : _spare;
        return limiter.Fits(t, next, p, SyncApartSec) && limiter.Decide(t, db, null, SyncApartSec) >= 1f;
    }

    /// <summary>テンポをつかんでいるとき、拍の頭のキック・スネアの音量をならして覚える（拍の間の音を弱めるかの判断に使う）</summary>
    private void NoteBeatLoudness(EffectContext c, double t)
    {
        if (!_trust || !c.Beat.HasTempo) return;
        double ph = c.Beat.Phase(t);
        float loud = c.LoudDbAt(t);
        if (Math.Min(ph, 1 - ph) <= ReservePhase && !float.IsNaN(loud)) _beatDb = float.IsNaN(_beatDb) ? loud : _beatDb + ReserveAvg * (loud - _beatDb);
    }

    /// <summary>点滅の制限の最小間隔。半分のテンポでつかんだ速い曲の拍（拍の頭と真ん中）は、少し前後にずれても弱めない（1 秒に 3 回までは変わらない）</summary>
    private double BeatGap(EffectContext c, double t)
    {
        if (!_trust || !c.Beat.HasTempo) return FlashLimiter.MinGapSec;
        double ph = c.Beat.Phase(t);
        if (Math.Min(ph, 1 - ph) <= ReservePhase / 2 && Math.Abs(t - _syncT) < FlashLimiter.MinGapSec) return SyncApartSec / 2;
        if (60 / c.Period > HalfBeatMaxBpm) return FlashLimiter.MinGapSec;
        return Math.Min(ph, 1 - ph) <= ReservePhase / 2 || HalfBeat(c, ph) ? FlashLimiter.EvenGapSec : FlashLimiter.MinGapSec;
    }

    /// <summary>テンポをつかんでいるとき、拍の頭から離れた音の光の倍率の上限（拍の音よりはっきり大きい音・拍の音量がまだ分からないときは弱めない）</summary>
    private float OffBeatGain(EffectContext c, double t, float beatDb, float gain)
    {
        if (!_trust || !c.Beat.HasTempo) return 1f;
        double ph = c.Beat.Phase(t);
        return Math.Min(ph, 1 - ph) <= ReservePhase || HalfBeat(c, ph) || !(c.LoudDbAt(t) < beatDb + ReserveLouderDb) ? 1f : gain;
    }

    /// <summary>
    /// 拍と拍のちょうど真ん中か（遅いテンポのときだけ）。速い曲（140 BPM 以上）は半分のテンポでつかむので、そこは本物の拍になる。
    /// 両方光らせても 1 秒に 3 回を超えないことは、FlashLimiter が確かめる（BeatGap）
    /// </summary>
    private static bool HalfBeat(EffectContext c, double ph) =>
        60 / c.Period <= HalfBeatMaxBpm && Math.Abs(ph - 0.5) <= ReservePhase / 2;

    /// <summary>キックの光の、拍の頭から離れているときの倍率。拍の頭にキックのない曲（OffBeatKickBeats）では弱めない</summary>
    private float KickGain(EffectContext c, double t)
    {
        if (!_trust || !c.Beat.HasTempo) return 1f;
        double ph = c.Beat.Phase(t);
        if (Math.Min(ph, 1 - ph) <= ReservePhase) { _kickOnT = t; return 1f; }
        return t - _kickOnT < OffBeatKickBeats * c.Period ? OffBeatGain(c, t, _beatDb, OffBeatKick) : OffBeatGain(c, t, _beatDb, LooseKick);
    }

    /// <summary>
    /// 予測した拍で光らせているとき、時刻 t のキックに、予測の拍（と、キックがいつもある真ん中）のふくらみがあるか。なければ、かたまりで見せる。
    /// 拍の少し前のキックは、拍と同じ時刻（MergeSec より近い）でなければ、ふくらみがまだ来ないので含めない（拍のすぐあとは、ふくらみからの間隔で見る）
    /// </summary>
    private bool GridSwells(EffectContext c, double t, bool halfFits)
    {
        double ph = c.Beat.Phase(t);
        return ph <= ReservePhase || (1 - ph) * c.Period < FlashLimiter.MergeSec || halfFits && _midGain > 0 && HalfBeat(c, ph);
    }

    /// <summary>出来事（時刻 t・音量 db）が、すぐ前より急に大きくなった音か（0〜1。テンポをつかんでいるとき・分からないときは 0）</summary>
    private static float SuddenHit(EffectContext c, double t, float db)
    {
        if (float.IsNaN(db) || c.Features is not { } ring) return 0f;
        float before = ring.MaxLoudDb(t - HitBeforeSec, t - 0.03);
        return float.IsNaN(before) ? 0f : Span01(db - before, HitFromDb, HitSpanDb);
    }

    /// <summary>a〜a + span を 0〜1 にする</summary>
    private static float Span01(float x, float from, float span) => Math.Clamp((x - from) / span, 0f, 1f);

    /// <summary>「滑らかさ」で、光が消えるまでの時間に掛ける倍率（「ふつう」の 220 ms で 1。60〜600 ms で 0.6〜1.6）</summary>
    public static double FadeScale(ResolvedMusic m) => Math.Clamp(Math.Sqrt(m.SmoothnessMs / 220), 0.6, 1.6);

    /// <summary>「メリハリ」で、ドラム以外の光（下地・ベース・流れる光）に掛ける倍率（「ふつう」の 55% で 1。0% で 1.33、100% で 0.73）</summary>
    public static float SustainScale(ResolvedMusic m) => 1f - 0.6f * (float)(m.Punch - 0.55);

    public void Update(EffectContext c)
    {
        if (_step)
        {
            _cBase = c.ColorAt(0);
            _body = 1f;
            return;
        }
        var f = c.Frame;
        float dt = c.Dt;
        _fade = FadeScale(c.Music);
        _area.Enabled = c.Music.ReduceFlashing;
        double pos = c.T / BaseCycleSec(c.Music);
        _baseLab = c.PalLabAt(pos);
        _cBase = OkLab.ToLed(_baseLab, c.Gamma);
        _cSnare = c.PalAt(pos + 0.5);
        _cGtr = c.PalAt(pos + GtrHueShift);

        _now = c.T;

        bool active = f.Activity > 0.3f;
        // 音が止まっていた・静かな場面だった（WakeQuietSec 以上）あとで、音が戻ったコマ
        bool heard = active && c.Presence >= PresenceMeter.QuietValue;
        if (heard && c.T - _activeT >= WakeQuietSec)
        {
            _wakeT = c.T;
            // キックの出来事が、音が戻ったと分かるより 1〜2 コマ先に届いたとき
            if (c.T >= _kickT && c.T - _kickT < WakeNearSec) _kickWake = WakeKickAmp;
        }
        if (heard || c.T < _activeT) _activeT = c.T;
        _active = EffectContext.Follow(_active, active ? 1f : 0f, dt, ActiveUpSec, ActiveDownSec);
        _vocal = EffectContext.Follow(_vocal, Span01(f.Vocal, TextureFrom, TextureSpan), dt, VocalUpSec, VocalDownSec);
        _pad = EffectContext.Follow(_pad, Span01(f.Pad, TextureFrom, TextureSpan), dt, PadUpSec, PadDownSec);
        _mid = EffectContext.Follow(_mid, Math.Clamp(f.MidE, 0, 1), dt, MidUpSec, MidDownSec);

        // パッドの呼吸（周期は拍から。周期が変わっても位相は続けて進める）
        double breathTarget = c.HasTempo && c.Period > 0 ? Math.Clamp(BreathBeats * c.Period, MinBreathSec, MaxBreathSec) : BreathSec;
        _breathSec += (breathTarget - _breathSec) * (1 - EffectContext.Decay(dt, BreathFollowSec));
        _breath += dt / _breathSec;
        if (_breath >= 1) _breath -= Math.Floor(_breath);
        float breath = 0.5f + 0.5f * (float)Math.Sin(2 * Math.PI * _breath);

        _guitar = EffectContext.Follow(_guitar, f.GuitarKeys, dt, GtrUpSec, GtrDownSec);
        UpdateGrid(c);
        _music = EffectContext.Follow(_music, _trust || c.SongLocked ? 1f : 0f, dt, MusicUpSec, MusicDownSec);
        if (SlowMode(c)) UpdateSlow(c, breath);
        else UpdateFast(c, breath);
    }

    /// <summary>
    /// 拍の並びが信用できるか（_trust: テンポをつかんでいるか、同じ間隔で GridRunMin 拍続いた）と、このコマで光らせる予測した拍（_beatNow。なければ NaN）を決める。
    /// 半分のテンポでつかんだ速い曲（真ん中にもキック・スネアが来る）は、拍の真ん中でも光らせる（_beatHalf）
    /// </summary>
    private void UpdateGrid(EffectContext c)
    {
        _beatNow = double.NaN;
        _beatHalf = false;
        if (!c.HasTempo || c.GridStale || !(c.Period > 0))
        {
            _gridRun = 0;
            _midShare = _gridFit = 0;
            Array.Clear(_midPos);
            _trust = c.Locked;
            ForgetLoudness();
            return;
        }
        double p = c.Period;
        bool slowTempo = 60 / p <= HalfBeatMaxBpm;
        foreach (var e in c.Events)
        {
            if (e.Kind != AudioEventKind.Kick && !(e.Kind == AudioEventKind.Snare && SnareConfidence(c, e.T) >= GridSnareMin)) continue;
            double ph = c.Beat.Phase(e.T);
            bool half = HalfBeat(c, ph), on = Math.Min(ph, 1 - ph) <= GridOnPhase;
            if (half)
            {
                _midHit = true;
                // 真ん中も拍の曲だけ、拍に乗った音に数える（ほかの曲では、合っているともずれているとも数えない）
                if (!(_midShare >= MidShareMin)) continue;
                on = true;
            }
            _gridFit += GridFitFollow * ((on ? 1f : 0f) - _gridFit);
            if (on) _gridHitT = e.T;
        }
        if (c.BeatCrossed)
        {
            _gridRun = Math.Abs(c.BeatCrossT - _gridT - p) < GridTol * p ? _gridRun + 1 : 0;
            _gridT = c.BeatCrossT;
            float hit = _midHit ? 1f : 0f;
            ref float last = ref _midPos[(int)((c.BeatIndex - 1) & 3)];
            last = slowTempo ? last + MidPosFollow * (hit - last) : 0f;
            _midShare = slowTempo ? _midShare + MidShareFollow * (hit - _midShare) : 0f;
            _midHit = false;
            _beatNow = c.BeatCrossT;
        }
        if (!c.Locked && c.T - _gridHitT >= GridForgetSec) _gridFit = 0;
        _trust = c.Locked || _gridRun >= GridRunMin && _gridFit >= GridFitMin && c.T - _gridHitT < GridDrumSec;
        float pos = _midPos[(int)(c.BeatIndex & 3)];
        bool often = _midShare >= MidShareMin;
        _midGain = !slowTempo ? 0f : pos >= MidPosSure || often && pos >= MidPosMin ? 1f : often ? MidWeak : 0f;
        if (_midGain > 0 && double.IsNaN(_beatNow))
        {
            double mid = c.Beat.NextBeatAfter(c.T) - p / 2;
            if (mid <= c.T && mid > c.TPrev && mid - _midT > 0.5 * p) { _midT = _beatNow = mid; _beatHalf = true; }
        }
    }

    /// <summary>テンポが分からなくなった・曲が変わったとき: 前の曲の拍の音量とくらべない（大きな曲のあとの静かな曲で、拍の光が弱くなる）</summary>
    private void ForgetLoudness()
    {
        _beatDb = float.NaN;
        _kickOnT = double.NegativeInfinity;
    }

    /// <summary>予測した拍（_beatNow）に、いつもの拍のような音があるか（0〜1。分からなければ 1）</summary>
    private float BeatPresence(EffectContext c)
    {
        float db = c.LoudDbAt(_beatNow);
        return float.IsNaN(db) || float.IsNaN(_beatDb) ? 1f : Span01(db, _beatDb - PulseQuietDb, PulseQuietSpanDb);
    }

    private void UpdateFast(EffectContext c, float breath)
    {
        var f = c.Frame;
        var ev = c.Events;
        // 強さの設定と曲の盛り上がりで、キック・スネアの光の大きさを変える（静かな間のあとの最初のキックは変えない）
        float share = Mix(FreeIntensityShare, DrumIntensityShare), drum = (1 - share + share * (float)c.Music.FlashAmp) * c.SectionGain(DrumSectionMin);
        // 拍をまだつかめない間は、声の子音まで強いドラムとして光らせない
        bool musical = c.HasTempo && _trust || c.SongLocked, tiny = TinyQuarters(c);
        for (int i = 0; i < ev.Count; i++)
        {
            var e = ev[i];
            if (e.Kind is not (AudioEventKind.Kick or AudioEventKind.Snare)) continue;
            // テンポをつかんでいないとき: 大きな音のすぐあとの小さな音は弱く光る。前の光よりはっきり大きい音は、点滅の制限で弱めない（FlashLimiter）
            float db = c.EventDb(e.T);
            float s = Math.Clamp(0.55f + 0.25f * e.Strength, 0, 1) * c.RelAt(db);
            if (e.Kind == AudioEventKind.Kick)
            {
                // 急に鳴った大きな音（爆発・銃声）。低い「ドン」のある音（キックの出来事）だけ（話し声の出だしは、スネアの出来事になることがある）
                bool sync = TakeSync(c, e.T, db);
                if (sync) _syncT = e.T;
                float hit = SuddenHit(c, e.T, db), area = sync ? 1f : AreaGain(c, e.T, db);
                if (hit > 0)
                {
                    float hs = c.RelAt(db) * hit * area;
                    if (e.T - _hitT > FlashLimiter.MergeSec || e.T < _hitT || hs > _hitS) { _hitT = e.T; _hitS = hs; }
                }
                _kickT = e.T;
                // Limit でさらに弱めたキックには、拍の光（BeatDriver）も重ねない。次に弱めないキックが来たら戻す
                if (area < FlashLimiter.RejectedGain) _beatGain = area;
                else if (area >= 1f && _beatGain < FlashLimiter.RejectedGain) _beatGain = 1f;
                // 高い音のないキック（ベースの音の出だしなど）は小さく光らせる
                _kickClick = KickClick(c, e.T);
                _drumLike = Math.Max(_kickClick, DrumLikeDecay * _drumLike);
                float whole = Math.Min(area, sync ? Math.Max(SyncKick, KickGain(c, e.T)) : KickGain(c, e.T)), click = KickNoClickShare + (1 - KickNoClickShare) * _kickClick;
                _kickS = click * s * whole;
                // 全体の光を弱めた連打は、場所を変えながら一部だけを光らせる
                // （全体の光もあまり弱めないとき（LooseKick）は、足すと強い点滅に数えられるので、その分かたまりを弱める）
                float spot = whole >= SpotBelow ? 0f : c.Music.ReduceFlashing ? 1 - SpotWholeCut * Span01(whole, SpotWholeFrom, LooseKick - SpotWholeFrom) : 1f;
                if (musical && spot > 0 && !tiny) SpawnSpot(c, e.T, KickSpotAmp * drum * click * s * spot, KickSpotTauSec);
                _kickWake = Math.Abs(e.T - _wakeT) < WakeNearSec ? WakeKickAmp : 0f;
                RememberDrum(e.T);
            }
            else
            {
                float g = SnareConfidence(c, e.T);
                if (g < 0.05f) continue;
                RememberDrum(e.T);
                _snareT = e.T;
                _drumLike = Math.Max(g, DrumLikeDecay * _drumLike);
                bool sync = TakeSync(c, e.T, db);
                if (sync) _syncT = e.T;
                float off = OffBeatGain(c, e.T, _beatDb, sync ? SyncSnare : OffBeatSnare);
                float area = sync ? 1f : AreaGain(c, e.T, db);
                _snareS = g * s * Math.Min(area, off);
                SpawnSnare(c, e.T, e.Strength, drum * g * s * (tiny ? off : Math.Max(off, OffBeatLump)) * (musical ? 1f : UnlockedSnare), area, off < OffBeatLump && !tiny);
            }
        }
        if (BassNote(c, Math.Max(_kickT, _snareT)) && musical && !tiny) SpawnSpot(c, _onsetT, BassSpotAmp * drum * c.LoudRel(c.T), BassSpotTauSec);
        UpdateHats(c);
        // ドラムのない曲: 音の出だしごとに全体を少し明るくして、粒を出す（点滅の制限はキック・スネアと同じもの）。ドラムの曲では、ギターの帯
        double lastDrum = Math.Max(_kickT, _snareT);
        for (int i = 0; i < ev.Count; i++)
        {
            var e = ev[i];
            if (e.Kind != AudioEventKind.Tonal) continue;
            if (c.Locked || c.SongLocked) SpawnGuitar(c, e.T, e.Strength);
            if (e.Strength < NoteOnsetMin || e.T - lastDrum < NoteNoDrumSec || e.T - _noteT < NoteGapSec && e.T >= _noteT) continue;
            float voice = Span01(Math.Max(f.Vocal, _vocal), TextureFrom, TextureSpan);
            float ns = Math.Clamp(0.6f + 0.25f * (e.Strength - 1), 0.6f, 1f) * (1 - voice) * Span01(f.GuitarKeys, GuitarFrom, 0.1f) * c.LoudRel(e.T);
            if (ns < 0.05f) continue;
            _noteT = e.T;
            _noteS = ns * _area.Decide(e.T, c.EventDb(e.T));
            if (ns >= NoteGlitterMin) SpawnHat(c, e.T, 1.5f, ns);
        }
        // 予測した拍の光も、キック・スネアと同じ点滅の制限にかける（キックの曲で、キックを検出しそこねた拍でも光る）
        // （キックがしばらくなくて拍の光を出さないときは、制限を使わない。音の出だしの光が弱くなるため）
        if (c.Trigger && c.TriggerT - _kickT < KickBeatSec) _beatGain = Limit(c, c.TriggerT, c.EventDb(c.TriggerT));

        // 拍の並びが信用できる間は、ドラムの曲なら、どの拍でも光る（キックが聞こえた拍は、その光と明るいほう）
        if (!double.IsNaN(_beatNow) && _trust && f.RmsDb > BeatDriver.SilenceDb && _beatNow - lastDrum < PulseDrumSec)
        {
            float area = Limit(c, _beatNow, c.EventDb(_beatNow));
            _pulseS = BeatPresence(c) * c.LoudRel(_beatNow) * PulseAmp * (_beatHalf ? HalfPulse * _midGain : 1f) * _drumLike * area;
            _pulseT = _beatNow;
            _pulseCut = 1f;
            if (area >= 1f) SpawnGlitter(c, _beatNow, BeatGlitterAmp * drum * _pulseS);
        }

        double kickTau = Mix((float)FreeKickTauSec, (float)KickTauSec) * _fade;
        // 拍の光（BeatDriver）の消える速さにも「滑らかさ」を掛ける
        if (c.FlPeak > _flLast + 0.02f || c.FlPeak <= 1e-4f) _flTop = c.FlPeak;
        _flLast = c.Fl;
        float beat = _flTop > 1e-4f ? _flTop * (float)Math.Pow(Math.Clamp(c.Fl / _flTop, 0, 1), 1 / _fade) : 0f;
        float beatFl = Math.Max(beat, c.FlPeak * (float)Math.Exp(-Math.Max(0, c.T - c.FlPeakT) / kickTau));
        float kickBeat = c.T - _kickT < KickBeatSec ? beatFl * _beatGain * (KickNoClickShare + (1 - KickNoClickShare) * _kickClick) : 0f;
        float kickEv = _kickS * (float)Math.Exp(-Math.Max(0, c.T - _kickT) / kickTau);
        if (Math.Abs(_snareT - _pulseT) < SnareOnBeatSec) _pulseCut = Math.Min(_pulseCut, 1 - (1 - PulseWithSnare) * Math.Min(1f, _snareS));
        float pulse = _pulseS * _pulseCut;
        float kick = Math.Max(Math.Max(kickEv, kickBeat), pulse * (float)Math.Exp(-Math.Max(0, c.T - _pulseT) / kickTau));
        float snare = _snareS * (float)Math.Exp(-Math.Max(0, c.T - _snareT) / (SnareTauSec * _fade));
        float note = _noteS * (float)Math.Exp(-Math.Max(0, c.T - _noteT) / (NoteTauSec * _fade));
        float hitEv = _hitS * (float)Math.Exp(-Math.Max(0, c.T - _hitT) / (HitTauSec * Math.Max(1, _fade)));

        float body = _active * SustainScale(c.Music) * (BodyLevel + MidBody * c.Section * _mid + VocalBody * _vocal + BreathBody * _pad * breath);
        _body = Screen(body, NoteAmp * note);
        _kickA = Math.Max(Math.Min(1f, drum * Mix(FreeKickAmp, KickAmp) * kick), Math.Max(_kickWake * kickEv, HitAmp * hitEv));
        _snareA = Math.Min(1f, drum * (musical ? 1f : UnlockedSnare) * snare);
    }

    /// <summary>
    /// スネアの出来事が、ドラムの曲の中の本物のスネアか（0〜1）。最近 DrumContextSec 秒にキックか、打楽器らしいハイハットがあったときだけ
    /// （歌・ギターだけの部分で、音の出だしをスネアと取り違えた出来事では光らせない）
    /// </summary>
    private float SnareConfidence(EffectContext c, double t) => t - Math.Max(_kickT, _confidentHatT) < DrumContextSec ? DrumConfidence(c, t) : 0f;

    /// <summary>
    /// ハイハットを粒にする。ドラムの曲である手がかり（SnareConfidence）に数えるかは、HatWaitSec 待ってから決める: キックと同じ時刻のハイハットは、
    /// キックのカチッという音を取り違えたものが多く、キックの出来事はハイハットより 1 コマ遅れて届くことがある
    /// </summary>
    private void UpdateHats(EffectContext c)
    {
        var ev = c.Events;
        var (hatGain, hatGap) = MusicTuning.HatResponse(c.Music);
        for (int i = 0; i < ev.Count; i++)
        {
            var e = ev[i];
            if (e.Kind != AudioEventKind.Hat) continue;
            float g = DrumConfidence(c, e.T);
            if (g < 0.05f) continue;
            int wait = -1;
            if (g >= 0.5f && _hatCount < _hatT.Length)
            {
                wait = _hatCount++;
                _hatT[wait] = e.T;
                _hatSeen[wait] = c.T;
                _hatHeld[wait] = 0;
            }
            if (e.T - _lastHatT < hatGap && e.T >= _lastHatT) continue;
            double hatStep = e.T > _lastHatT ? e.T - _lastHatT : 1;
            _lastHatT = e.T;
            if (!DirectSparks(c))
            {
                // キックの音の取り違えでないと分かってから粒を出す（1 小節に 1 回だけのハイハット・シンバルも光るように）
                if (wait >= 0) { _hatStrength[wait] = e.Strength; _hatHeld[wait] = hatGain * g; }
                continue;
            }
            SpawnHat(c, e.T, e.Strength, hatGain * g, hatStep);
        }
        for (int k = 0; k < _hatCount;)
        {
            double ht = _hatT[k];
            // 届いたコマからも待つ（音はデバイスの遅れの分だけ遅れて届くので、時刻だけで比べると、次のコマで届くキック・スネアを待たずに決めてしまう）
            if (c.T < Math.Max(ht, _hatSeen[k]) + HatWaitSec && c.T > ht - 0.25) { k++; continue; }
            float held = _hatHeld[k], strength = _hatStrength[k];
            _hatCount--;
            _hatT[k] = _hatT[_hatCount];
            _hatSeen[k] = _hatSeen[_hatCount];
            _hatHeld[k] = _hatHeld[_hatCount];
            _hatStrength[k] = _hatStrength[_hatCount];
            if (!(c.T >= ht) || NearDrum(ht)) continue;
            _confidentHatT = Math.Max(_confidentHatT, ht);
            if (held > 0) SpawnHat(c, ht, strength, held);
        }
    }

    /// <summary>
    /// 粒を出してよいか。直接書き込むグラボは、ゾーンが 1 色なら 1 回の書き込みで一度に塗れるが、粒が 1 つでもあると LED を 1 個ずつ書く（約 35 ミリ秒）。
    /// ハイハットのない曲（キックのカチッという音をハイハットと取り違えただけの曲）では粒を出さず、拍の光をゾーン全体で同時に光らせる
    /// </summary>
    private bool DirectSparks(EffectContext c) => !c.DirectWrite || c.T - _confidentHatT < SparkHatSec;

    /// <summary>かたまり・粒がゾーンの広い所になる、小さいゾーンか（長いゾーンを分けた 1 つは、まわりに同じものが並ぶので含めない）</summary>
    private static bool Tight(in LedSegment s) => !s.Tile && s.Count <= SmallLumpLeds;

    /// <summary>ハイハット: 離れた LED を 1〜(N/12) 個（4 個未満のゾーンには出さない）</summary>
    private void SpawnHat(EffectContext c, double t0, float strength, float gain, double step = 1)
    {
        // 強いハイハット（オープン・シンバル）ほど明るく、弱い刻みは控えめに
        float amp = Math.Min(1f, HatAmp * gain * c.SectionGain(0.6f) * (0.6f + 0.4f * Math.Clamp((strength - 1f) / 2f, 0f, 1f)));
        if (amp < 1e-3f) return;
        double tau = c.SlowDevice ? SlowHatTauSec : Math.Clamp(HatTauShare * step, HatTauMinSec, HatTauSec);
        for (int k = 0; k < c.SegmentCount; k++)
        {
            var s = c.Segments[k];
            if (s.Count < 4) continue;
            int n = Math.Clamp((int)MathF.Round(0.03f * s.Count * strength * gain), 1, Math.Max(1, s.Count / 12));
            for (int q = 0; q < n; q++)
                for (int tryNo = 0; tryNo < PickTries; tryNo++)
                    if (SetParticle(s.Start + c.Rng.NextInt(s.Count), t0, Tight(s) ? SmallZoneSpots * amp : amp, tau, HatKind, HatColor(c))) break;
        }
    }

    /// <summary>拍の光といっしょに、粒を散らす（4 個未満のゾーンには出さない。左右対称のゾーンでは左右の同じ場所）</summary>
    private void SpawnGlitter(EffectContext c, double t0, float amp)
    {
        if (amp < 0.1f) return;
        double tau = c.SlowDevice ? SlowHatTauSec : HatTauSec;
        for (int k = 0; k < c.SegmentCount; k++)
        {
            var s = c.Segments[k];
            if (s.Count < 4) continue;
            int half = s.Mirror ? s.Count / 2 : s.Count;
            float a = Math.Min(1f, Tight(s) ? SmallZoneSpots * amp : amp);
            for (int q = Math.Max(1, (int)MathF.Round(BeatGlitter * half)); q > 0; q--)
                for (int tryNo = 0; tryNo < PickTries; tryNo++)
                {
                    int j = c.Rng.NextInt(half);
                    var col = HatColor(c);
                    if (!SetParticle(s.Start + j, t0, a, tau, HatKind, col)) continue;
                    if (s.Mirror) SetParticle(s.Start + s.Count - 1 - j, t0, a, tau, HatKind, col);
                    break;
                }
        }
    }

    /// <summary>粒の色: パレットの中から 1 個ずつ選び、白へ寄せる</summary>
    private LinColor HatColor(EffectContext c)
    {
        var lab = c.PalLabAt(c.Rng.NextFloat());
        float dl = lab.L - _baseLab.L, da = lab.A - _baseLab.A, db = lab.B - _baseLab.B;
        bool near = dl * dl + da * da + db * db < NearColor * NearColor;
        return OkLab.ToLed(Lab.Lerp(lab, Lab.White, near ? HatWhiteNear : HatWhite), c.Gamma);
    }

    /// <summary>スネア: 続けて並んだ LED のかたまりを、反対側の色で。両端は少し暗くして、光の塊に見えるようにする</summary>
    private void SpawnSnare(EffectContext c, double t0, float strength, float amp, float area, bool small)
    {
        // ほぼ同時の 2 つの出来事は同じ 1 回
        if (amp < 0.02f || t0 - _lumpT < FlashLimiter.MergeSec && t0 >= _lumpT) return;
        _lumpT = t0;
        LumpAmp = amp;
        amp = Math.Min(1f, SnareAmp * amp);
        // 拍の間のスネアは、連打のキックと同じ小さなかたまりに分ける（次の拍の光のために、点滅の数を使わない）
        if (small) { NextSpot(c, t0, amp, SnareTauSec, _cSnare, SnareSpotRise); return; }
        float scale = Math.Clamp(0.6f + 0.2f * strength, 0.6f, 1f);
        int wanted = 0, placed = 0;
        for (int k = 0; k < c.SegmentCount; k++)
        {
            var s = c.Segments[k];
            if (s.Count < 4) continue;
            int half = s.Mirror ? s.Count / 2 : s.Count;
            int len = Math.Clamp((int)MathF.Round(SnareLength * half * scale), Math.Min(3, half / 2), half);
            int start = Place(c, s, half, len);
            for (int q = 0; q < len; q++)
            {
                float edge = len <= 2 ? 1f : 1f - 0.5f * MathF.Abs(2f * q / (len - 1) - 1f);
                int j = (start + q) % half;
                float a = amp * edge * (Tight(s) ? SmallZoneSpots * Math.Min(1f, area) : 1f);
                wanted++;
                if (SetParticle(s.Start + j, t0, a, SnareTauSec, LumpKind, _cSnare)) placed++;
                if (s.Mirror) SetParticle(s.Start + s.Count - 1 - j, t0, a, SnareTauSec, LumpKind, _cSnare);
            }
        }
        LumpLeds = (wanted, placed);
    }

    /// <summary>
    /// 連打（拍の間のキック・ベースの音）: 続けて並んだ LED のかたまりを、下地の色で光らせる。場所は音ごとに SpotStep ずつ進める。
    /// ほぼ同時の 2 つの出来事（キックとベースなど）は同じ 1 回
    /// </summary>
    private void SpawnSpot(EffectContext c, double t0, float amp, double tau)
    {
        if (amp < 0.05f) return;
        if (Math.Abs(t0 - _spotT) < FlashLimiter.MergeSec)
        {
            // キックの出来事は、同じ音のベースの光より 1〜2 コマ遅れて届くことがある: 場所はそのままで、強いほうの明るさにする
            if (amp > _spotAmp)
            {
                LayOutSpot(c, _spotAt, amp, SpotRise);
                for (int j = 0; j < _pT.Length; j++)
                    if (_pKind[j] == SpotKind && _pT[j] == _spotDrawn) _pAmp[j] = Math.Max(_pAmp[j], _spotLed[j]);
                _spotAmp = amp;
            }
            return;
        }
        _spotT = t0;
        _spotDrawn = Math.Max(t0, _now);
        _spotAmp = amp;
        NextSpot(c, t0, amp, tau, _cBase, SpotRise);
        _spotAt = _spotPos;
    }

    /// <summary>
    /// 4 分の 1（LED が 8 個以上なら、FlashGuard が点滅を数える区域）が SpotCellMin 個より少ない、小さいデバイスか。そこでは LED 1 個でも平均が大きく動き、連打のかたまりを
    /// 足すと次の拍の光が弱められるので、拍の間の音は全体の弱い光だけにする（スネアは、弱いふつうのかたまりも）
    /// </summary>
    private bool TinyQuarters(EffectContext c) => c.Music.ReduceFlashing && _pT.Length / 4 < SpotCellMin;

    /// <summary>
    /// 小さなかたまりを、次の場所に出す。前のかたまりから FlashGuard が上がりを見る時間（0.1 秒）たっていないとき（キックのすぐあとのスネアなど）は、
    /// 別の場所に出すと 2 つ分の上がりになるので、同じ場所を新しい色で光らせ直す
    /// </summary>
    private void NextSpot(EffectContext c, double t0, float amp, double tau, LinColor color, float rise)
    {
        double t = Math.Max(t0, _now);
        bool again = t - _spotLit is >= 0 and < FlashGuard.RiseWindowSec;
        if (!again) _spotPos = (_spotPos + SpotStep) % 1f;
        LayOutSpot(c, _spotPos, amp, rise);
        for (int j = 0; j < _spotLed.Length; j++)
        {
            float a = _spotLed[j];
            if (a <= 0) continue;
            if (again && _pKind[j] == SpotKind && _pT[j] == _spotLit)
            {
                _pAmp[j] = Math.Max(a, Decay(t - _pT[j], _pAmp[j], _pTau[j] * _fade));
                (_pT[j], _pTau[j], _pCol[j]) = (t, tau, color);
            }
            else SetParticle(j, t0, a, tau, SpotKind, color);
        }
        _spotLit = t;
    }

    /// <summary>
    /// 小さなかたまりの明るさを _spotLed に入れる（pos = 区切りの中の場所。0〜1）。ゾーンも、デバイスの 4 分の 1（点滅を抑えるときに FlashGuard が数える区域）も、
    /// 平均の明るさが rise より上がらないようにする。区切りと 4 分の 1 の境目はそろわないことがあるので、置いたあとの平均で確かめる
    /// </summary>
    private void LayOutSpot(EffectContext c, float pos, float amp, float rise)
    {
        int n = _pT.Length;
        if (_spotLed.Length != n) _spotLed = new float[n];
        Array.Clear(_spotLed);
        for (int k = 0; k < c.SegmentCount; k++)
        {
            var s = c.Segments[k];
            if (s.Count < 4) continue;
            int half = s.Mirror ? s.Count / 2 : s.Count, unit = Math.Max(SpotCellMin, n / 4), cells = (half + unit - 1) / unit;
            float cell = half / (float)cells;
            int len = Math.Max(1, (int)MathF.Round(SpotLength * cell));
            float a = Math.Min(Math.Min(1f, amp), rise * Math.Min(1f, s.Count / (float)SpotCellMin) * cell / len);
            for (int i = 0; i < cells * len; i++)
            {
                int j = Math.Min((int)(i / len * cell + pos * (cell - len + 1)) + i % len, half - 1);
                if (s.Start + j < n) _spotLed[s.Start + j] = a;
                if (s.Mirror && s.Start + s.Count - 1 - j < n) _spotLed[s.Start + s.Count - 1 - j] = a;
            }
        }
        if (!c.Music.ReduceFlashing || n < FlashGuard.QuarterMinLeds) return;
        for (int q = 0; q < 4; q++)
        {
            var part = _spotLed.AsSpan(q * n / 4, (q + 1) * n / 4 - q * n / 4);
            float sum = 0;
            foreach (float a in part) sum += a;
            float most = rise * part.Length;
            if (sum > most) foreach (ref float a in part) a *= most / sum;
        }
    }

    /// <summary>
    /// このコマで、ベースの音が始まったか（キック・スネアと同じ時刻・拍の光と同じ時刻の音は、その光に任せる）。
    /// 最後のキック・スネア（lastDrum）から PulseDrumSec 秒までだけ（ドラムのない部分では、歌・パッドの低い音をベースと取り違えることがある）
    /// </summary>
    private bool BassNote(EffectContext c, double lastDrum)
    {
        float v = c.Frame.KickEnv;
        float min = v;
        foreach (var (t, x) in _low)
            if (c.T - t is >= 0 and <= BassRiseSec) min = Math.Min(min, x);
        _low[_lowI] = (c.T, v);
        _lowI = (_lowI + 1) % _low.Length;
        var ev = c.Events;
        for (int i = 0; i < ev.Count; i++)
            if (ev[i].Kind == AudioEventKind.Onset && c.T - ev[i].T < BassMaxAgeSec) (_onsetT, _onsetSeen) = (ev[i].T, c.T);
        if (v - min < BassRise || Math.Abs(c.T - _onsetSeen) > BassOnsetSec || c.T - _bassT < BassGapSec && c.T >= _bassT) return false;
        _bassT = c.T;
        if (!(_onsetT - lastDrum < PulseDrumSec)) return false;
        foreach (double d in _drumT)
            if (Math.Abs(d - _onsetT) < FlashLimiter.MergeSec) return false;
        if (!_trust || !c.Beat.HasTempo) return true;
        double ph = c.Beat.Phase(_onsetT);
        return Math.Min(ph, 1 - ph) * c.Period >= FlashLimiter.MergeSec;
    }

    /// <summary>かたまり・帯の始まりの LED。輪でなければ、端で切れて反対の端に出ないように選ぶ</summary>
    private static int Place(EffectContext c, in LedSegment s, int half, int len) => c.Rng.NextInt(s.Ring && !s.Mirror ? half : half - len + 1);

    /// <summary>ギター: 続けて並んだ LED を、端から端へ GtrSweepSec かけて順に光らせる。向きはゾーンの向き（ケースの中の場所を決めたゾーンは、ケース全体で光が流れる向き）</summary>
    private void SpawnGuitar(EffectContext c, double t0, float strength)
    {
        // 1 つの音が 2 回の出来事に分かれて届いたもの（GtrGapSec 以内）は、数えない
        bool fresh = t0 - _tonalT >= GtrGapSec || t0 < _tonalT, picked = fresh && t0 - _tonalT2 is >= 0 and < GtrPickSec;
        if (fresh) (_tonalT2, _tonalT) = (_tonalT, t0);
        if (t0 - _gtrT < GtrGapSec && t0 >= _gtrT) return;
        // 歌の出だしも Tonal の出来事になる。澄んだギターの単音（アルペジオ）は歌と見分けられないことが多いので、
        // 歌らしい音でも、出だしが続けて来ているとき（つまびく演奏）は弱い帯を出す
        float like = Math.Max(Span01(_guitar, GtrFrom, GtrSpan), 1 - Span01(Math.Max(_vocal, c.Frame.Vocal), TextureFrom, TextureSpan));
        if (picked) like = Math.Max(like, GtrVoiceMin);
        if (like < 0.2f) return;
        _gtrT = t0;
        float g = Math.Clamp(0.5f + 0.25f * (strength - 1.2f), 0.5f, 1f) * like;
        float amp = Math.Min(1f, GtrAmp * c.SectionGain(0.6f) * g * SustainScale(c.Music));
        bool sweepCase = t0 - _caseT >= CaseGapSec || t0 < _caseT;
        if (sweepCase) _caseT = t0;
        for (int k = 0; k < c.SegmentCount; k++)
        {
            var s = c.Segments[k];
            if (s.Count < 4) continue;
            int half = s.Mirror ? s.Count / 2 : s.Count;
            if (s.Placed)
            {
                // ケースの中の場所を決めたゾーン: ケース全体を、光が流れる向きに 1 つの波が通る（どのデバイスも同じ出来事の時刻から始まるので、つながって見える）
                if (sweepCase) for (int j = s.Start; j < s.Start + s.Count; j++) SetBand(j, t0 + CaseSweepSec * c.P[j], amp);
                continue;
            }
            int len = Math.Clamp((int)MathF.Round(GtrLength * half * (0.7f + 0.3f * g)), Math.Min(3, half / 2), half);
            int start = Place(c, s, half, len);
            for (int q = 0; q < len; q++)
            {
                // 並びの向き（「逆向き」なら終わりから）。左右対称なら中央から両端へ
                int qq = s.Mirror || s.Reverse ? len - 1 - q : q;
                float edge = len <= 2 ? 1f : 1f - 0.4f * MathF.Abs(2f * qq / (len - 1) - 1f);
                int j = (start + qq) % half;
                double at = t0 + GtrSweepSec * q / Math.Max(1, len - 1);
                SetBand(s.Start + j, at, amp * edge);
                if (s.Mirror) SetBand(s.Start + s.Count - 1 - j, at, amp * edge);
            }
        }
    }

    private void SetBand(int j, double t0, float amp)
    {
        if (j < 0 || j >= _gT.Length || t0 - _gT[j] < GtrLedGapSec && t0 >= _gT[j]) return;
        // 次の帯は少し先の時刻に始まることがある（端から端へ流れるぶん）。前の帯の残りの光は、そのまま消えていくまで描く
        (_gOldT[j], _gOldAmp[j]) = (_gT[j], _gAmp[j]);
        _gT[j] = t0;
        _gAmp[j] = amp;
    }

    /// <summary>LED j に、時刻 t0 に光る粒（かたまりの一部）を置く。同じ LED には ParticleGapSec より詰めて置かない（置かなければ false）。kind の大きいもの（スネアのかたまり → 連打のかたまり → ハイハットの粒）を優先する</summary>
    private bool SetParticle(int j, double t0, float amp, double tau, byte kind, LinColor color)
    {
        if (j < 0 || j >= _pT.Length) return false;
        // 出来事は、読む時刻より 0.02〜0.08 秒前の時刻で届く（検出の時間と、デバイスの遅れの分）。その時刻から消していくと、短い粒は描いたときに半分ほど消えている
        t0 = Math.Max(t0, _now);
        if (kind < _pKind[j] && Math.Abs(t0 - _pT[j]) < ParticleGapSec) return false;
        if (t0 - _pT[j] < ParticleGapSec && t0 >= _pT[j] && kind <= _pKind[j]) return false;
        if (amp >= SendAmp && kind != HatKind) _placed = true;
        _pT[j] = t0;
        _pAmp[j] = amp;
        _pTau[j] = tau;
        _pKind[j] = kind;
        _pCol[j] = color;
        return true;
    }

    /// <summary>
    /// 更新の遅いデバイス: 下地の明るさ + 拍のふくらみ（明るさを変えないグラボは白へ寄せる）。結果は _body（明るさ）と _cBase（色）。
    /// 直接書き込むグラボは、かたまり・粒・帯も出す
    /// </summary>
    private void UpdateSlow(EffectContext c, float breath)
    {
        var f = c.Frame;
        float dt = c.Dt;
        var ev = c.Events;
        _harm = EffectContext.Follow(_harm, Span01(f.GuitarKeys, GuitarFrom, GuitarSpan), dt, HarmUpSec, HarmDownSec);
        _kickA = _snareA = 0;
        bool direct = c.DirectWrite && !c.FixedBrightness;
        _placed = false;
        bool locked = _trust || c.SongLocked;
        double accT = double.NaN;
        float accS = 0;
        bool accNote = false;
        // 予測した拍で光らせるか（ドラムが続いているときだけ。ドラムが止まったら、テンポをつかんでいても出来事で光らせる: 速いデバイスと同じ）
        bool gridDrives = _trust && c.T - _slowDrumT < PulseDrumSec;
        float presence = double.IsNaN(_beatNow) ? 0f : BeatPresence(c);
        bool limited = direct && c.Music.ReduceFlashing;
        double gap = !direct ? SwellGapSec : limited ? DirectLimitedGapSec : DirectSwellGapSec;
        // 拍と真ん中の両方は光れない速さなら、真ん中では光らせない（真ん中が先に光ると、次の本物の拍が間隔の制限で消え、裏拍だけで光り続ける）
        bool halfFits = c.Period / 2 >= gap + HalfFitSec;
        if (!double.IsNaN(_beatNow) && gridDrives && (!_beatHalf || halfFits && presence > 0.5f))
        {
            accT = _beatNow;
            accS = (_beatHalf ? HalfPulse * _midGain : 1f) * c.LoudRel(_beatNow) * presence * (KickNoClickShare + (1 - KickNoClickShare) * _drumLike);
        }
        float share = Mix(FreeIntensityShare, DrumIntensityShare), drum = (1 - share + share * (float)c.Music.FlashAmp) * c.SectionGain(DrumSectionMin);
        for (int i = 0; i < ev.Count; i++)
        {
            var e = ev[i];
            bool kick = e.Kind == AudioEventKind.Kick;
            if (kick)
            {
                _kickT = Math.Max(_kickT, e.T);
                float click = KickClick(c, e.T);
                _drumLike = Math.Max(click, DrumLikeDecay * _drumLike);
                RememberDrum(e.T);
                // 拍の間のキック・間隔の制限でふくらませられないキック（連打）。メモリは全体で 1 色なので、拍だけにする（小さなふくらみを足すと、拍が見えにくくなった）
                if (direct && locked && (KickGain(c, e.T) < SpotBelow || gridDrives && !GridSwells(c, e.T, halfFits) || e.T - _accT >= FlashLimiter.MergeSec && e.T - _accT < gap))
                    SpawnSpot(c, e.T, KickSpotAmp * drum * (KickNoClickShare + (1 - KickNoClickShare) * click) * Math.Clamp(0.55f + 0.25f * e.Strength, 0, 1) * c.RelAt(c.EventDb(e.T)), KickSpotTauSec);
                NoteBeatLoudness(c, e.T);
            }
            // スネアは、ドラムの曲の中のものだけ（速いデバイスと同じ）
            float g = e.Kind == AudioEventKind.Snare ? SnareConfidence(c, e.T) : 0f;
            bool snare = g >= 0.05f;
            if (snare)
            {
                RememberDrum(e.T);
                _drumLike = Math.Max(g, DrumLikeDecay * _drumLike);
                NoteBeatLoudness(c, e.T);
                float off = OffBeatGain(c, e.T, _beatDb, OffBeatSnare);
                // 小さいゾーンでは、かたまりもゾーン全体の光と同じなので、ふくらみのすぐあとは弱める
                double since = e.T - _accT;
                float area = c.Music.ReduceFlashing && since > FlashLimiter.MergeSec && since < DirectLimitedGapSec ? ReserveGain : 1f;
                if (direct) SpawnSnare(c, e.T, e.Strength, drum * g * Math.Max(off, OffBeatLump) * Math.Clamp(0.55f + 0.25f * e.Strength, 0, 1) * c.RelAt(c.EventDb(e.T)) * (locked ? 1f : UnlockedSnare), area, off < OffBeatLump);
                else if (off >= 1f) _slowSnareT = Math.Max(_slowSnareT, e.T);
            }
            if (direct && locked && e.Kind == AudioEventKind.Tonal) SpawnGuitar(c, e.T, e.Strength);
            if (kick || snare) _slowDrumT = Math.Max(_slowDrumT, e.T);
            float hit = kick ? SuddenHit(c, e.T, c.EventDb(e.T)) : 0f;
            // 急に鳴った大きな音（爆発・銃声）は、つかんでいない間なら、拍を待たずに光らせる
            if (gridDrives && !(hit > 0)) continue;
            // 拍の代わり: キック・スネア（ドラムがなければ強い立ち上がり）
            bool use = kick || snare || (e.Kind == AudioEventKind.Onset && e.Strength >= AccentOnsetMin && e.T - _slowDrumT > AccentNoDrumSec);
            // 高い音がなく、ドラムの曲とも分かっていない「キック」（ピアノの低い音など）も、太鼓でない音として扱う
            bool note = !snare && !(kick && Math.Max(hit, _drumLike) >= 0.5f);
            // 同じコマに両方あれば、太鼓でない音より太鼓
            if (use && (double.IsNaN(accT) || (accNote == note ? e.T < accT : accNote)))
            {
                accT = e.T;
                accNote = note;
                accS = Math.Clamp(0.6f + 0.25f * (e.Strength - 1), 0.6f, 1f) * (snare ? 0.8f : 1f) * c.LoudRel(e.T);
                // 太鼓でない音（ピアノの低い音・歌の出だしなど）は、速いデバイスと同じように控えめにする（歌では光らせない）。ドラムが入ったときの光を目立たせる
                // 高い音のないキックでも、すぐ前にスネアなどがあれば弱めない（_drumLike は、出来事ごとに DrumLikeDecay 倍）
                if (kick) accS *= Math.Max(hit, KickNoClickShare + (1 - KickNoClickShare) * Math.Min(1, _drumLike / DrumLikeDecay));
                else if (!snare) accS *= SlowNoteShare * (1 - Span01(Math.Max(f.Vocal, _vocal), TextureFrom, TextureSpan));
                // 急に鳴った大きな音（爆発・銃声）は、拍のふくらみより大きく
                if (kick) accS *= 1 + SlowHitBoost * hit;
            }
        }
        if (direct && BassNote(c, _slowDrumT) && locked) SpawnSpot(c, _onsetT, BassSpotAmp * drum * c.LoudRel(c.T), BassSpotTauSec);
        if (direct) UpdateHats(c);
        if (direct && _placed) c.SendNow = true;
        bool accent = false;
        // 太鼓でない音の控えめなふくらみのすぐあとの太鼓は、間隔を待たない（歌・ピアノの出だしの直後の、最初のキックが光らなくなるため）。
        // 光った時刻で 3 つ前のふくらみから 1 秒たっていることを、その次のふくらみでも確かめるので、どの 1 秒にも 3 回まで
        bool over = _accNote && !accNote && accT > _accT;
        bool room = c.T - _accFrame3 >= 3 * FlashLimiter.MinGapSec || c.T < _accFrameT;
        // ほとんど見えないふくらみ（歌の出だしなど）には、間隔を使わせない
        if (!double.IsNaN(accT) && accS >= MinAccent
            && (over ? room : (accT - _accT >= gap || accT < _accT - 1) && (!limited || (c.T - _accFrameT >= gap && room) || c.T < _accFrameT))
            && (_active > 0.5f || f.Activity > 0.3f))
        {
            (_accFrame3, _accFrame2) = c.T < _accFrameT ? (double.NegativeInfinity, double.NegativeInfinity) : (_accFrame2, _accFrameT);
            _accNote = accNote;
            _accT = accT;
            _accFrameT = c.T;
            _accA = accS;
            accent = true;
            if (direct && accT == _beatNow && DirectSparks(c)) SpawnGlitter(c, accT, BeatGlitterAmp * presence * drum * accS);
            // ふくらみ（白へ寄せた色）は、次の定期便を待たずに送る。明るさを変えないグラボは、差が小さくても送る
            c.SendNow = true;
            if (c.FixedBrightness) c.SendEvenIfSmall = true;
        }
        float env = double.IsFinite(_accT) ? _accA * (float)Math.Exp(-Math.Max(0, c.T - _accT) / ((direct ? DirectSwellTauSec : SwellTauSec) * _fade)) : 0f;

        // 下地の明るさ（盛り上がり・歌・ギター鍵盤・パッドの呼吸）と、拍のふくらみ
        float target = _active * ((direct ? DirectBase : SlowBase) + (direct ? DirectSectionShare : SlowSectionShare) * c.Section
            + SlowVocalShare * _vocal + SlowHarmShare * _harm + SlowPadShare * _pad * breath);
        float slowTarget = Math.Clamp(target, 0, direct ? DirectBaseMax : SlowBaseMax);
        if (c.T - _wakeT < WakeNearSec && c.T >= _wakeT) _slowI = Math.Max(_slowI, slowTarget);
        _slowI = EffectContext.Follow(_slowI, slowTarget, dt, SlowUpSec, SlowDownSec);
        _body = Math.Clamp(_slowI * SustainScale(c.Music) + (direct ? Mix(FreeDirectSwellAmp, DirectSwellAmp) : Mix(FreeSwellAmp, SwellAmp)) * env * _active, 0, 1);

        if (c.FixedBrightness) UpdateFixed(c, accent);
        else if (!direct)
        {
            // メモリ: スネアとハイハット（高音）で白へ寄せる
            _treble = EffectContext.Follow(_treble, Math.Clamp(f.TrebleE, 0f, 1f), dt, 0.3, 0.6);
            float snareW = c.T >= _slowSnareT ? (float)Math.Exp(-(c.T - _slowSnareT) / (SlowSnareTauSec * _fade)) : 0f;
            float white = _active * (SlowHatWhite * _treble + SlowSnareWhite * snareW);
            if (white > 1e-3f) _cBase = OkLab.ToLed(Lab.Lerp(_baseLab, Lab.White, Math.Min(0.4f, white)), c.Gamma);
        }
    }

    /// <summary>
    /// 明るさを変えないグラボの色: ほかのデバイスの下地の色（1 周を FixedColorSteps までに分けたもの）へ、拍のコマで一度に替える（途中の色を何度も送らない。拍がなければ FixedColorWaitSec 待って替える）
    /// </summary>
    private void StepColor(EffectContext c, bool accent)
    {
        double cycle = BaseCycleSec(c.Music), step = Math.Max(cycle / FixedColorSteps, FixedColorMinSec);
        double target = Math.Floor(c.T / step) * step / cycle;
        if (double.IsNaN(_fixedPos)) _fixedPos = target;
        if (target == _fixedPos) _fixedWaitT = double.NaN;
        else
        {
            if (double.IsNaN(_fixedWaitT) || c.T < _fixedWaitT) _fixedWaitT = c.T;
            if (accent || c.T - _fixedWaitT >= FixedColorWaitSec) { _fixedPos = target; _fixedWaitT = double.NaN; }
        }
    }

    /// <summary>明るさを変えないグラボ: 拍で白へ寄せ、AccentWhiteSec たったら一度に戻す（戻すコマは、差が小さくても送る）</summary>
    private void UpdateFixed(EffectContext c, bool accent)
    {
        StepColor(c, accent);
        var lab = c.PalLabAt(_fixedPos);
        if (c.T - _accT < AccentWhiteSec && c.T >= _accT && _active > 0.5f)
        {
            lab = Lab.Lerp(lab, Lab.White, AccentWhite * _accA);
            _whiteOn = true;
        }
        else if (_whiteOn)
        {
            _whiteOn = false;
            c.SendEvenIfSmall = true;
        }
        _body = 1f;
        _cBase = OkLab.ToLed(lab, c.Gamma);
    }

    /// <summary>キック・スネアの出来事から HatVetoSec 以内か</summary>
    private bool NearDrum(double t)
    {
        foreach (double d in _drumT)
            if (Math.Abs(d - t) < HatVetoSec) return true;
        return false;
    }

    private void RememberDrum(double t)
    {
        _drumT[_drumHead] = t;
        _drumHead = (_drumHead + 1) % _drumT.Length;
    }

    /// <summary>キックの出来事に、太鼓を叩いた「カツッ」という高い音があるか（0〜1。ベースの音の出だしにはない。分析結果の記録がなければ 1）</summary>
    private float KickClick(EffectContext c, double t)
    {
        if (c.Features is not { } ring) return 1f;
        float perc = 0;
        bool any = false;
        for (int k = 0; k < 4; k++)
        {
            if (!ring.Sample(t + 0.002 + 0.008 * k, _probe)) continue;
            any = true;
            perc = Math.Max(perc, _probe.PercHigh);
        }
        return any ? Span01(perc, KickClickFrom, KickClickSpan) : 1f;
    }

    /// <summary>スネア・ハイハットの出来事が本当に打楽器の音か（0〜1）</summary>
    private float DrumConfidence(EffectContext c, double t)
    {
        if (c.Features is not { } ring) return 1f;
        float diff = float.NegativeInfinity, perc = 0;
        for (int k = 0; k < 3; k++)
        {
            if (!ring.Sample(t + 0.002 + 0.005 * k, _probe)) continue;
            diff = Math.Max(diff, _probe.PercHigh - _probe.HarmHigh);
            perc = Math.Max(perc, _probe.PercHigh);
        }
        if (float.IsNegativeInfinity(diff)) return 1f;
        return Span01(diff, -0.35f, 0.3f) * Span01(perc, 0.02f, 0.08f);
    }

    /// <summary>つかんでいないときの値 free と、拍をつかんだ曲の値 music の間（_music）</summary>
    private float Mix(float free, float music) => free + (music - free) * _music;

    /// <summary>
    /// 反対側の色へ入れかえる: いちばん強い成分は x と y を a で混ぜたときと同じ（点滅の量は変わらない）で、色あいだけを早めに切り替える。
    /// そのまま混ぜると、反対の色どうしが打ち消し合い、かたまりの端・消える途中・小さいゾーンで白や灰色ににごる
    /// </summary>
    private static LinColor Swap(LinColor x, LinColor y, float a)
    {
        var mix = LinColor.Lerp(x, y, a);
        float s = Math.Clamp((a - SwapFrom) / (SwapTo - SwapFrom), 0f, 1f);
        var hue = LinColor.Lerp(x, y, s * s * (3 - 2 * s));
        float top = MathF.Max(hue.R, MathF.Max(hue.G, hue.B));
        return top > 1e-5f ? hue * (MathF.Max(mix.R, MathF.Max(mix.G, mix.B)) / top) : mix;
    }

    /// <summary>1 − (1 − a)(1 − b)</summary>
    private static float Screen(float a, float b) => 1 - (1 - a) * (1 - b);

    /// <summary>始まってから age 秒の光の強さ（始まる前・消えたあとは 0）</summary>
    private static float Decay(double age, float amp, double tau) => age >= 0 && age < tau * 8 ? amp * (float)Math.Exp(-age / tau) : 0f;

    public void Render(EffectContext c, in LedSegment s, LinColor[] dst)
    {
        int end = s.Start + s.Count;
        bool slow = SlowMode(c), spots = s.Count >= 4 && !_step && (!slow || c.DirectWrite && !c.FixedBrightness);
        float level = Screen(_body, _kickA);
        // スネアは全体も少し明るくする（場所を使えない小さいゾーンでは大きめに、反対側の色を混ぜる）
        level = Screen(level, (spots ? SnareLift : SmallSnareLift) * _snareA);
        var ground = _cBase;
        if (!spots && _snareA > 1e-3f) ground = Swap(_cBase, _cSnare, SmallSnareMix * _snareA);
        ground = (ground * c.Ilin(level)).FitToOne();
        if (!spots)
        {
            for (int j = s.Start; j < end; j++) dst[j] = ground;
            return;
        }
        double t = c.T, gtrTau = (c.SlowDevice ? SlowGtrTauSec : GtrTauSec) * _fade;
        for (int j = s.Start; j < end; j++)
        {
            var x = ground;
            float band = Math.Max(Decay(t - _gT[j], _gAmp[j], gtrTau), Decay(t - _gOldT[j], _gOldAmp[j], gtrTau));
            if (band > 0) x = LinColor.Lerp(x, _cGtr, band);
            double age = t - _pT[j], tau = _pTau[j] * (_pKind[j] != HatKind ? _fade : 1);
            if (age >= 0 && age < tau * 8)
            {
                float a = _pAmp[j] * (float)Math.Exp(-age / tau);
                x = _pKind[j] != HatKind ? Swap(x, _pCol[j], a) : LinColor.Lerp(x, _pCol[j], a);
            }
            dst[j] = x.FitToOne();
        }
    }
}
