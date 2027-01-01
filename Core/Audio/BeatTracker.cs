// ==================================================
// BeatTracker.cs - テンポとビートの位置の追跡 (立ち上がりの強さの周期からテンポを求め、ビートの位置を予測して
//                  毎拍ずれを直す。確かさ・ロックの状態・小節の頭・盛り上がり（ドロップ）の判定も行う)
// Dependencies: .NET 8 (MIT License)
// See CREDITS.txt for full license details.
// ==================================================

namespace ProFanController;

/// <summary>2・4 拍目だけに強いスネアがある場合も、毎拍のキックのクリック音と比較する。</summary>
internal struct BeatAccents
{
    private double _even, _odd, _offEven, _offOdd;
    private int _count;

    public void Add(double peak, double offPeak)
    {
        if ((_count++ & 1) == 0)
        {
            _even += peak;
            _offEven += offPeak;
        }
        else
        {
            _odd += peak;
            _offOdd += offPeak;
        }
    }

    public readonly bool HasBackbeat(double offTotal)
    {
        // 少なくとも各側 3 拍。強い側は弱い側の 3 倍以上で、裏の平均に近いこと。
        if (_count < 6) return false;
        double even = _even / ((_count + 1) / 2);
        double odd = _odd / (_count / 2);
        double strong = Math.Max(even, odd);
        return strong > 3 * Math.Min(even, odd) && strong > 0.8 * offTotal / _count
            && Math.Min(_offEven, _offOdd) > 0.3 * offTotal;
    }
}

/// <summary>テンポの追跡の状態</summary>
public enum BeatLock
{
    /// <summary>テンポをつかんでいない（キックの検出だけで光らせる）</summary>
    Unlocked,
    /// <summary>確かさが下がってきたが、短い間奏などの間はビートの予測を続けている</summary>
    Coasting,
    /// <summary>テンポとビートの位置をつかんでいる（予測したビートで光らせてよい）</summary>
    Locked,
}

/// <summary>
/// テンポとビートの追跡。分析 1 回（約 10.7 ミリ秒）を「1 コマ」として数える。
///
/// テンポ（0.256 秒ごと。立ち上がりの強さの記録が 2.6 秒以上たまってから）:
///   1. 直近 6.4 秒の立ち上がりの強さから、なだらかな変化（移動平均）を引いて、尖った部分だけにする
///   2. 自己相関（ずらして重ねたときの一致度）を FFT で求める
///   3. 69〜181 BPM の各周期 τ について、τ・2τ・3τ・4τ の一致度を足す（くし形のフィルター）
///   4. 120 BPM を中心にした「ありがちさ」を掛け、前回からテンポが急に変わりにくいように滑らかにつなぐ
///   5. 1/20 コマ単位まで細かく求め、倍・半分のテンポの取り違えを低音の強さで確かめる
/// ビートの位置:
///   テンポが決まったら、直近 4.5 秒で立ち上がりがいちばんそろう位置を探して、次のビートを予測する。
///   予測したビートの前後（周期の ±15%）で実際の立ち上がりの山を探し、ずれの 30% を位置に、4% を周期に反映する
/// 確かさとロック:
///   直近 8 拍のずれの大きさと、ビートの位置の立ち上がりが平均よりどれだけ強いかから確かさを求め、
///   0.55 以上が 4 拍続いたらロック、0.30 未満が 4 拍続くか、2 秒間低音の立ち上がりがなければ解除する。
///   ロックした直後に確かさが下がったとき・予測した拍に音のない拍が続いて低音も消えたとき（曲が終わって話し声になった）も、すぐ解除する
/// 取り込みスレッドからだけ使う。結果は変更しない BeatState（Published）として丸ごと差し替える
/// </summary>
public sealed class BeatTracker
{
    /// <summary>
    /// 拍の確かさの決め方の値（実際の曲で合わせるため、テストから変えられるようにしてある。アプリの中では変えない）
    /// </summary>
    internal static class Tune
    {
        /// <summary>
        /// 低音の立ち上がりがこの秒数ないとロックを外す。2 秒だと、キックが少し抜けるだけ（ほかの楽器は拍を刻んでいる）でロックが外れ、
        /// テンポは合っているのに位置を取り直せないまま 20 秒以上光らないことがあった
        /// （新しい実際の 29 曲で、拍に合っている時間 75% → 81%、ロックの切り替わり 1.5 → 0.7 回／分。合成音のテストは変わらない）
        /// </summary>
        internal static double NoOnsetUnlockSec = 4.0;
        /// <summary>
        /// ロックできないまま、別のテンポを試すまでの時間（秒）。4.5 秒だと、付点・シャッフルの曲で正しいテンポを
        /// ロックする前に外してしまい、候補を渡り歩いて 1 分以上つかめないことがあった（実際の 12 曲で、つかむまで平均 26.6 → 13.7 秒）
        /// </summary>
        internal static double StuckSec = 7;
        /// <summary>
        /// 裏拍への張りつきの確かめ（CheckSide）: 拍の並びから半拍ずらした位置の、低音の立ち上がりが SideLowRatio 倍以上、
        /// 全体の立ち上がりが SideOdfRatio 倍以上のときを数え（当てはまらなければ 1 つ減らす）、SideConfirmSec 分たまったら半拍ずらす
        /// （SideLowRatio = 0 なら確かめない）。見るのは直近 SideWindowSec 秒。
        /// 実際の曲（裏拍に 40 秒以上張りついた 2 曲を含む 7 曲）で、裏拍にいた時間 12% → 5%、ほかの曲は変わらない値
        /// </summary>
        internal static double SideLowRatio = 1.25, SideOdfRatio = 1.05, SideConfirmSec = 4, SideWindowSec = 8;
        /// <summary>
        /// CheckSide: 今の拍の位置の中音（スネアの帯）が、半拍ずらした位置のこの倍以上強ければ、ずらさない（0 = 見ない）。
        /// キックが裏拍に多いシンコペーションの曲で、正しい拍から裏拍へずらしていた（スネアは拍の上にある）
        /// </summary>
        internal static double SideMidVeto = 1.15;
        /// <summary>「ありがちな」テンポの中心（秒。0.5 = 120 BPM）</summary>
        internal static double PriorCentreSec = 0.5;
        /// <summary>「ありがちさ」の幅（オクターブ）。中心より速い側だけ別に決められる（1 = 遅い側と同じ）</summary>
        internal static double PriorFastWidthOct = 1;
        /// <summary>このテンポ（BPM）より速くつかんでいるときは、半分のテンポにする判定を FastOctaveDownRatio に緩める</summary>
        internal static double FastOctaveDownBpm = 150;
        /// <summary>速いテンポのときの「1 拍おきの低音の強さの比」のしきい値（OctaveDownRatio と同じなら緩めない）</summary>
        internal static double FastOctaveDownRatio = OctaveDownRatioDefault;
        /// <summary>
        /// このテンポ（BPM）以上でロックしていて、テンポの判定が LockedHalveSec 秒続けて「ちょうど半分」と言うなら、ロック中でも半分にする（0 = しない）。
        /// 倍か半分か音だけでは決めきれない曲で、遅いほうを選ぶ（半分なら光るのは全部拍の上。倍だと半分が拍の間で光り、せわしなく感じる）。
        /// 実際の曲 31 曲で、倍のテンポでつかんでいる時間が 9.9% → 4.5%、拍の間で光る割合が 13.0% → 10.4%。
        /// 代わりに本当に速い曲（150〜160 BPM）がときどき 1 拍おきに光る（半分 0.3% → 4.0%。光るのは拍の上のまま）
        /// </summary>
        internal static double LockedHalveBpm = 140;
        internal static double LockedHalveSec = 2;
        /// <summary>予測からこれより離れた山は、その拍の音ではないとみなす（秒）</summary>
        internal static double OutlierSec = 0.035;
        /// <summary>音のあった拍の割合: これ以下で 0、これ以上で満点</summary>
        internal static double HitShareZero = 0.4, HitShareFull = 0.74;
        /// <summary>時刻のずれ（音のあった拍の二乗平均、ミリ秒）: これ以下で満点、これ以上で 0</summary>
        internal static double ErrFullMs = 15, ErrZeroMs = 50;
        /// <summary>拍の位置の音の多さ（直近 2 拍の平均の何倍か）: これ以下で 0、これ以上で満点</summary>
        internal static double RatioZero = 0.8, RatioFull = 1.2;
        /// <summary>この確かさ以上が LockBeats 拍続いたらロック</summary>
        internal static double LockConf = 0.55;
        internal static int LockBeats = 4;
        /// <summary>
        /// ロックする前に、いちばん新しい 2 拍のどちらかに、これまでの拍のふだんの音（立ち上がり・低音の山の中央値）のこの割合以上の音があること（0 = 見ない）。
        /// ニュースのジングルが終わったあと、シンバルの余韻の小さな山を拍とみなしてロックし、話し声の上で拍の見当で光っていた
        /// </summary>
        internal static double LockStillRatio = 0.5;
        /// <summary>
        /// 自分でロックした直後の ProbationBeats 拍は、確かさが ProbationConf 未満になったらすぐにロックを外す（0 = しない）。
        /// 大声の言い合いが偶然そろって一度ロックすると、そのあと 2〜8 秒ほど拍の見当で光っていた（0.45 以上にすると、少しばらつく足音を追えなくなる）
        /// </summary>
        internal static double ProbationBeats = 8, ProbationConf = 0.30;
        /// <summary>
        /// ロック中に、予測した拍に音のない拍が MissUnlockBeats 拍続き、低音の立ち上がりも MissUnlockLowBeats 拍（短くても MissUnlockMinSec 秒）ないなら、
        /// すぐにロックを外す（0 = しない）。曲が終わって話し声だけになっても、前の曲の拍で 3〜4 秒光っていた。
        /// 音のない拍の近くの音が、いつも拍から同じくらいずれている（キックの抜けた間奏の、拍のすぐあとのハイハットなど）ときは、
        /// MissUnlockSlowSec 秒まで待つ（1.5 秒ほどの間奏は、今までどおり拍の予測を続ける）
        /// </summary>
        internal static int MissUnlockBeats = 2;
        internal static double MissUnlockLowBeats = 2, MissUnlockMinSec = 1.0, MissUnlockSlowSec = 2.0;
        /// <summary>拍の上の山が、これまでの音のあった拍の山（中央値）のこの割合より小さければ、音のない拍として数える（0 = 見ない）</summary>
        internal static double MissPeakRatio = 0.15;
        /// <summary>
        /// 音のない拍が続いたとき、低音の立ち上がりがあっても、拍の前後の低音の山がこれまでの拍の低音（中央値）のこの割合より小さい拍が
        /// MissUnlockMinSec 秒分（短くても MissUnlockBeats 拍）続いたら、低音が拍から消えたとみなして外す（0 = 見ない）。曲が止まって話し声になると、声の低い音で外せなかった
        /// </summary>
        internal static double LowGoneRatio = 0.35;
        /// <summary>
        /// くし形のフィルターのテンポの確かさがこれ以上で、今の拍の並びと同じテンポ（倍・半分を含む）を言っていて、
        /// 低音の立ち上がりが今の拍の上にそろっている間は、曲が続いているとみなして、確かさが下がってもロックを外さない（0 = 見ない）。
        /// シンコペーションの多い曲で拍の位置を取り直したときに確かさが下がり、曲の途中で 4 秒ほどロックが外れていた
        /// </summary>
        internal static double SteadyTempoConf = 0.5;
        /// <summary>くし形のフィルターで、周期の何倍の自己相関を足すか</summary>
        internal static int[] CombMultiples = { 1, 2, 3, 4 };
        /// <summary>拍の位置の取り直しで、ちょうど半拍ずれた位置へ移るのに必要な、そろい方の比（今の位置の何倍か）</summary>
        /// <remarks>
        /// 2 倍だと、裏拍に張りついたあと表に戻りにくかった。新しい実際の 29 曲で 1.05〜1.25 は同じ結果になり、
        /// いちばん控えめな 1.25 にした（光が拍の上 83% → 87%、裏拍 15% → 12%、一度もつかめない曲 1 → 0。切り替わりの回数は変わらない）
        /// </remarks>
        internal static double HalfShiftRatio = 1.25;
        /// <summary>付点 8 分の刻みの疑い: 4/3 倍の周期のくし形の値が、今の周期のこの倍以上なら疑う（0 = 疑わない）。疑うときの「音の多さ」の基準</summary>
        internal static double DottedSuspectRatio = 0.6, SuspectRatioZero = 1.0, SuspectRatioFull = 1.5;
        /// <summary>
        /// テンポの記憶: 覚えたテンポの近くを選びやすくする強さ（くし形の値を最大 1 + MemBoost 倍。0 = 覚えない）・薄れる時間（秒）・
        /// 覚えるのに必要な、ロック中で確かさ MemConf 以上の拍の数・行き詰まってもテンポを捨てない記憶の重みの下限
        /// </summary>
        internal static double MemBoost = 3, MemFadeSec = 60, MemConf = 0.6, MemKeepMin = 0.3;
        internal static int MemMinBeats = 8;
        /// <summary>曲が変わった（ForgetTempoMemory）あと、ロックが一度外れるまで、テンポを覚え直さない時間の上限（秒）</summary>
        internal static double MemHoldSec = 20;
        /// <summary>
        /// 曲が変わったと知らされたとき（SongChanged）、前の曲の拍の並びを確かめ直す（拍の並びを「前の曲のもの」とし、合わなければロックを外して探し直す。
        /// false = テンポの記憶を忘れるだけ）
        /// </summary>
        internal static bool SongReverify = true;
        /// <summary>
        /// 曲の始まりが分からないとき（SongChanged に時刻が渡されない）、探し直すときに残す立ち上がりの記録の長さ（秒）。
        /// 始まりが分かれば、そこから後だけを残す（前の曲の周期で、新しい曲のテンポを決めない）
        /// </summary>
        internal static double SongKeepSec = 1.0;
        /// <summary>探し直すときに残す立ち上がりの記録の、いちばん短い長さ（秒。新しい曲の始まりの直後でも、これだけは残す。無音なら害はなく、テンポを早く求め始められる）</summary>
        internal static double SongMinKeepSec = 1.0;
        /// <summary>
        /// 曲が変わったと知らされたとき、ロック中の拍の並びがそのまま新しい曲にも合うかを確かめる拍の数（0 = 確かめずにすぐ探し直す）。
        /// 続けて SongCheckBeats 拍、予測した拍の SongCheckErrSec 秒以内に音があれば、ロックも拍の並びもそのまま使う
        /// （曲がつながったアルバム・DJ ミックス・同じ曲で曲名だけ変わったとき）。1 拍でも外れたら、ロックを外して探し直す
        /// </summary>
        internal static int SongCheckBeats = 3;
        internal static double SongCheckErrSec = 0.020;
        /// <summary>前の曲の変わり目からこの秒数たっていなければ、続けて知らされても探し直さない（曲名がちらついても、テンポを求められなくならない）</summary>
        internal static double SongMinGapSec = 4;
        /// <summary>曲の始まりよりこの秒数以上あとにロックしていれば、もう新しい曲の拍の並び（知らせが遅れて届いた）。確かめない</summary>
        internal static double SongFreshSec = 1.0;
        /// <summary>曲が変わったと知らされたとき、テンポの記録（ビタビ）を一様に戻す割合（0 = そのまま、1 = 全部忘れる）</summary>
        internal static double SongPostMix = 0.5;
        /// <summary>前の曲の拍の並びとみなす時間の上限（秒。その前に、新しい曲で拍の位置を取り直すかロックすれば終わる）</summary>
        internal static double StaleMaxSec = 8;
        /// <summary>予測した拍の並びのずれの見分け: 離れた音がこの回数続いて、同じ向き・ばらつき OffsetSpreadSec 秒以内なら、ずれとして直す（0 = しない）</summary>
        internal static int OffsetRun = 3;
        internal static double OffsetSpreadSec = 0.03;
        /// <summary>拍の AI（または覚えた曲）が今の並びを確かめている間の、確かさの下限（0 = なし）。キックが拍の上にない曲・間奏では、並びは合っているのに
        /// 確かさだけが下がり、予測の光が弱まって、遅れて届く出来事の光に入れ替わっていた</summary>
        internal static double AiConfFloor = 0.9;
        /// <summary>AI・覚えた曲で合わせた（Steer）あと、次の確認までロックを保つ秒数（0 = しない。合わせてはすぐ外すことを繰り返していた）</summary>
        internal static double SteerHoldSec = 8;
        /// <summary>_music がこれ以上なら、AI が確かめているテンポから、くし形のフィルターの言うテンポへ乗り換えない</summary>
        internal static double MusicMin = 0.45;
        /// <summary>_music がこれ以上で、AI が 2 回続けて同じ並びを見たら、キックが拍の上になくても確かめられた並びとする</summary>
        internal static double MusicProven = 0.6;
        /// <summary>AI が確かめている間、周期を AI の周期からこの割合までしか離さない（0 = 決めない。間奏の雑音に引かれて 143 → 146 BPM に流れていた）</summary>
        internal static double AnchorSpread = 0.005;
        /// <summary>1 拍おきに光らせているとき、もう一方の拍だと続けて何回言われたら入れ替えるか</summary>
        internal static int PubHalfFlips = 5;
    }

    // ===== テンポ
    /// <summary>立ち上がりの強さを覚えておく長さ（秒。48 kHz で 600 コマ）</summary>
    private const double HistorySec = 6.4;
    /// <summary>テンポを求め始めるのに必要な記録の長さ（秒）</summary>
    private const double MinHistorySec = 2.6;
    /// <summary>テンポを求め直す間隔（秒。48 kHz で 24 コマ）</summary>
    private const double UpdateSec = 0.256;
    /// <summary>移動平均の幅（秒。48 kHz で 15 コマ）</summary>
    private const double MovingAverageSec = 15 * 512 / 48000.0;
    /// <summary>自己相関で、最低限重なっている長さ（秒。60 コマ）</summary>
    private const double MinOverlapSec = 60 * 512 / 48000.0;
    /// <summary>追いかけるテンポの範囲（BPM。周期 0.864〜0.331 秒）</summary>
    public const double MinBpm = 69.4;
    public const double MaxBpm = 181.5;
    /// <summary>「ありがちなテンポ」の中心（秒。120 BPM）。幅は 1 オクターブ</summary>
    // ありがちなテンポの中心は Tune.PriorCentreSec
    /// <summary>前回のテンポからの変わりにくさ（対数の幅）</summary>
    private const double TransitionSigma = 0.05;
    /// <summary>周期を細かく求めるときの刻み（コマ）</summary>
    private const double SubFrameStep = 0.05;
    /// <summary>倍・半分の判定に使う長さ（秒）</summary>
    private const double OctaveWindowSec = 5.0;
    /// <summary>1 拍おきの低音の強さの比がこれ未満なら、本当のテンポは半分（周期が倍）</summary>
    private const double OctaveDownRatio = OctaveDownRatioDefault;
    internal const double OctaveDownRatioDefault = 0.35;
    /// <summary>
    /// 拍と拍のちょうど中間の低音の強さが、拍の位置の強さのこの割合以上なら、本当のテンポは倍（周期が半分）。
    /// （仕様書 A7 の判定は「半分にする」向きだけなので、キックが毎拍鳴る 174 BPM が 87 BPM になるのを防ぐために足した）
    /// </summary>
    private const double OctaveUpRatio = 0.75;
    /// <summary>倍のテンポにするには、拍の中間のうちこの割合以上で、拍の位置の平均の OctaveUpHitLevel 倍以上の低音が必要</summary>
    private const double OctaveUpHitShare = 0.7;
    private const double OctaveUpHitLevel = 0.4;
    /// <summary>「今のテンポに近い」とみなす差（対数の比。±6%）</summary>
    private const double CloseLogRatio = 0.06;
    /// <summary>ロック中に無視するテンポの差（対数の比。±2%）</summary>
    private const double DeadbandLogRatio = 0.02;
    /// <summary>近いテンポの候補に寄せる割合（1 回あたり）</summary>
    private const double FollowGain = 0.25;
    /// <summary>違うテンポに切り替えるのに必要な、同じ候補が続く回数</summary>
    private const int ConfirmUpdates = 3;

    // ===== ビートの位置
    /// <summary>ビートの位置を探すときに見る長さ（秒）</summary>
    private const double AcquireWindowSec = 4.5;
    /// <summary>ビートの位置を探すとき、1 拍古くなるごとに掛ける重み（新しい拍ほど重く見る）</summary>
    private const double AcquireDecay = 0.85;
    /// <summary>今の位置よりこの倍率以上そろう位置があれば取り直す</summary>
    private const double ReacquireRatio = 1.3;
    /// <summary>実際の山を探す範囲（周期に対する割合）</summary>
    private const double WindowFraction = 0.15;
    /// <summary>山を探す範囲の最小（秒。48 kHz で 3 コマ）</summary>
    private const double MinWindowSec = 3 * 512 / 48000.0;
    /// <summary>見つけたずれのうち、次のビートの位置に反映する割合（比例）</summary>
    private const double PhaseGain = 0.30;
    /// <summary>見つけたずれのうち、周期に反映する割合（積分）</summary>
    private const double PeriodGain = 0.04;
    /// <summary>ビートの位置の基準になる立ち上がりの強さの下限（ふだんの値は 1 前後）</summary>
    private const double BaseFloor = 0.05;
    /// <summary>確かさの計算に使う直近の拍の数</summary>
    private const int HistLen = 8;
    /// <summary>音楽が鳴っているのに、今のテンポでこの秒数ロックできなければ、別のテンポを試す</summary>
    private static double StuckSec => Tune.StuckSec;
    /// <summary>試して合わなかったテンポに掛ける重み（くし形のフィルターの結果に掛ける）と、抑える幅（対数の比。±4%）</summary>
    private const double VetoFloor = 0.15;
    private const double VetoLogWidth = 0.04;
    /// <summary>抑えたテンポが元に戻るまでの時間（秒。曲が変わったときに、また選べるように）</summary>
    private const double VetoRecoverSec = 20.0;
    /// <summary>予測からこの秒数より離れた山は、その拍の音とみなさない（ずれた音・別の音）</summary>
    private static double OutlierSec => Tune.OutlierSec;
    /// <summary>そのような山で位置を直すときの強さ（ふつうの何倍か）</summary>
    private const double OutlierGain = 0.25;
    /// <summary>直近の拍のうち、音のあった拍の割合がこれ以下なら確かさ 0、HitShareFull 以上なら満点（その間は比例）</summary>
    private static double HitShareZero => Tune.HitShareZero;
    private static double HitShareFull => Tune.HitShareFull;

    // ===== 確かさとロック
    /// <summary>この確かさ以上が LockBeats 拍続いたらロック</summary>
    private static double LockConf => Tune.LockConf;
    /// <summary>この確かさ未満が LockBeats 拍続いたらロックを外す</summary>
    private const double UnlockConf = 0.30;
    /// <summary>
    /// 確かさが UnlockConf 未満のまま、この秒数（短くても LockBeats 拍）たったらロックを外す。
    /// 曲が止まって足音や銃声だけが続くと、拍の位置の取り直しのたびに数が 0 に戻り、前の曲の拍で光り続けていた
    /// </summary>
    private const double CoastMaxSec = 2.0;
    private static int LockBeats => Tune.LockBeats;
    /// <summary>低音の立ち上がりがこの秒数ないとロックを外す</summary>
    private static double NoOnsetUnlockSec => Tune.NoOnsetUnlockSec;
    /// <summary>無音のときに、ロックを外すまでの秒数（低音の立ち上がりがない時間）</summary>
    private const double NoOnsetSilentUnlockSec = 2.0;
    /// <summary>無音がこの秒数続いたらテンポの更新を止める</summary>
    private const double FreezeSec = 0.5;
    /// <summary>無音がこの秒数続いたらビートの位置を忘れる</summary>
    private const double SilenceResetSec = 4.0;
    /// <summary>無音の間、予測したビートのたびに確かさに掛ける値</summary>
    private const double SilentBeatDecay = 0.8;

    // ===== 公開する値
    /// <summary>位置の修正を、公開する値にはこの時定数（秒）でなめらかに反映する（光の拍がカクッと飛ばないように）</summary>
    private const double GlideSec = 0.080;
    /// <summary>
    /// 立ち上がりの強さの山（コマの最後の音の時刻）から、本当に鳴った時刻までの差（秒）。
    /// A7 の試作値は 15 ミリ秒。テスト TestTempoLoops で合成音のキックの時刻と比べて確かめている
    /// </summary>
    public const double BeatLatencySec = 0.015;
    /// <summary>小節の頭の判定で、4 拍ごとの記録に掛ける減衰</summary>
    private const double DownbeatDecay = 0.9;
    /// <summary>いちばん強い拍が 2 番目よりこの割合以上強いときだけ、小節の頭を決める</summary>
    private const double DownbeatClear = 0.3;

    private readonly double _f;      // 1 秒あたりのコマ数
    private readonly int _len;       // 記録の長さ（コマ）
    private readonly int _minFrames, _updateEvery, _maHalf, _minOverlap;
    private readonly int _tauMin, _tauMax, _m, _maxLagCap, _acfN, _minW;
    private readonly int _freezeFrames, _silenceFrames, _noOnsetFrames, _noOnsetSilentFrames;
    private readonly double _glideDecay;

    private readonly double[] _odf, _low, _acc, _mid;
    private long _n = -1;
    private int _count;
    private int _sinceUpdate;

    // テンポの計算用（最初に確保して使い回す）
    private readonly Fft _acfFft;
    private readonly double[] _x, _cum, _acfRe, _acfIm, _acf, _r, _obs, _post, _tmp, _prior, _trans, _phaseScore, _span;
    private double _tempoConf;
    /// <summary>今のテンポが、付点 8 分の刻みかもしれない（4/3 倍の周期も強い）</summary>
    private bool _dottedSuspect;
    // テンポの記憶（覚えた周期・最後にしっかりロックしていた時刻・続けて確かさの高かった拍の数）
    private double _memPeriod, _memAtSec;
    private int _memBeats;
    // 曲が変わったあと、テンポを覚え直さない（ロックが一度外れるか、この時刻まで）
    private bool _memHold;
    private double _memHoldUntil;
    // 確かさの低い拍が続いてロックを外したあと、覚えたテンポと違うテンポが続いたら忘れる（見張っているか・その候補の周期・続いた回数）
    private bool _memWatch;
    private double _memRival;
    private int _memRivalCount;
    // くし形の結果から選んだ周期（テンポの記憶の重みを掛ける前。コマ。なければ 0）
    private double _rawTau;
    // 拍の並びが前の曲のもの（曲が変わったと知らされてから、新しい曲で拍の位置を取り直すかロックするまで。長くても _staleUntil まで）
    private bool _stale;
    private double _staleUntil;
    // 曲が変わったあと、ロック中の拍の並びが新しい曲にも合うかを確かめている（合った拍の数）。新しい曲の始まりのコマ・最後に知らされた時刻
    private bool _check;
    private int _checkHits;
    private long _songStartN;
    private double _songT = double.NegativeInfinity;
    // 最後にロックした（ロックが外れていた状態から・外からの拍の並びで）時刻
    private double _lockSinceT = double.NegativeInfinity;
    // 直近の離れた音のずれ（コマ。予測した拍の並びがずれているかを見分ける）
    private readonly double[] _offErr = new double[6];
    private int _offHead, _offCount;
    private double _period;                 // 周期（コマ。0 = まだない）
    private double _candidate;
    private int _candidateCount;
    // ロック中に、テンポの判定が「今の半分」と言い続けている回数
    private int _halfRun;
    // ロック中に、「半拍ずらした位置のほうが拍らしい」が続いている回数（CheckSide）
    private int _sideRun;
    private double _sideMidLevel;
    /// <summary>調べる用: true なら CheckSide のたびに比べた値を DiagLog に出す</summary>
    internal static bool SideDiag { get; set; }
    // 試して合わなかったテンポを抑える重み（1 = 抑えない）
    private readonly double[] _veto;
    private readonly int _stuckLimit;
    private readonly double _vetoRecover;
    private int _stuckFrames;

    // ビートの位置
    private bool _hasGrid;
    private double _nextBeat;               // 次のビートの位置（コマ。小数）
    private long _nextIdx = 1;              // 次のビートが何拍目か
    private readonly double[] _pendPos = new double[8];
    private readonly long[] _pendIdx = new long[8];
    private int _pendCount;
    private readonly double[] _errHist = new double[HistLen];
    private readonly double[] _ratioHist = new double[HistLen];
    private readonly bool[] _hitHist = new bool[HistLen];
    // 拍ごとの、予測の前後の立ち上がりと低音のいちばん大きな値（ロックする前に、今も拍に音があるかを見る）
    private readonly double[] _peakHist = new double[HistLen];
    private readonly double[] _lowHist = new double[HistLen];
    private int _histCount, _histHead;
    private double _phaseConf, _conf;
    private BeatLock _lock;
    private int _goodBeats, _badBeats;
    // 自分でロックした直後（確かさが下がったらすぐ外す）・ロックしてから確かめた拍の数
    private bool _probation;
    private int _probationBeats;
    // 予測した拍に音のない拍が続いた数・それでロックを外したあと、まだ低音の立ち上がりがない
    private int _missRun, _lowGoneRun;
    // 音のない拍の近くの音のずれ（コマ）・その拍に近くの音があったか・ずれがばらばらだったか
    private double _missE;
    private bool _missSound, _missScattered;
    private bool _missReleased;
    private double _okConfT;                // 確かさが UnlockConf 以上だった最後の時刻（ロックを外すまでの時間を数える）
    private long _lastLowOnset;
    // 低音の立ち上がりがあったか（コマごと。覚えたテンポを忘れる前に、新しいテンポの拍の上の低音を確かめる）
    private readonly bool[] _lowOn;
    private int _closedFrames;
    private bool _silenceDone;
    private readonly double[] _sdb = new double[4];
    private int _sdbCount;
    private int _downbeat;
    private double _glide;                  // 公開する位置の、なめらかに戻す途中のずれ（秒）
    private double _tNow;
    private BeatState _published = BeatState.None;

    /// <param name="frameRate">1 秒あたりのコマ数（サンプリング周波数 / 512。48 kHz で 93.75）</param>
    public BeatTracker(double frameRate)
    {
        _f = frameRate;
        _len = (int)Math.Round(HistorySec * frameRate);
        _minFrames = (int)Math.Round(MinHistorySec * frameRate);
        _updateEvery = Math.Max(1, (int)Math.Round(UpdateSec * frameRate));
        _maHalf = Math.Max(1, (int)Math.Round(MovingAverageSec * frameRate) / 2);
        _minOverlap = (int)Math.Round(MinOverlapSec * frameRate);
        _tauMin = (int)Math.Round(60 * frameRate / MaxBpm);
        _tauMax = (int)Math.Round(60 * frameRate / MinBpm);
        _m = _tauMax - _tauMin + 1;
        _maxLagCap = 4 * _tauMax + 4;
        _acfN = 1;
        while (_acfN < _len + _maxLagCap + 1) _acfN <<= 1;
        _minW = Math.Max(2, (int)Math.Round(MinWindowSec * frameRate));
        _freezeFrames = (int)Math.Round(FreezeSec * frameRate);
        _silenceFrames = (int)Math.Round(SilenceResetSec * frameRate);
        _noOnsetFrames = (int)Math.Round(NoOnsetUnlockSec * frameRate);
        _noOnsetSilentFrames = (int)Math.Round(NoOnsetSilentUnlockSec * frameRate);
        _glideDecay = Math.Exp(-1 / (frameRate * GlideSec));

        _odf = new double[_len];
        _low = new double[_len];
        _mid = new double[_len];
        _acc = new double[_len];
        _lowOn = new bool[_len];
        _acfFft = new Fft(_acfN);
        _x = new double[_len];
        _cum = new double[_len + 1];
        _acfRe = new double[_acfN];
        _acfIm = new double[_acfN];
        _acf = new double[_maxLagCap + 2];
        _r = new double[_m];
        _obs = new double[_m];
        _post = new double[_m];
        _tmp = new double[_m];
        _prior = new double[_m];
        _veto = new double[_m];
        _stuckLimit = (int)Math.Round(StuckSec * frameRate);
        _vetoRecover = UpdateSec / VetoRecoverSec;
        _trans = new double[_m * _m];
        _phaseScore = new double[_tauMax * 2 + 4];
        _span = new double[_len];

        // 「ありがちさ」: 120 BPM（0.5 秒）を中心に、対数で 1 オクターブの幅
        for (int j = 0; j < _m; j++)
        {
            double tau = _tauMin + j;
            double oct = Math.Log2(tau / (Tune.PriorCentreSec * frameRate));
            // oct < 0 は周期が短い（速い）側
            if (oct < 0) oct /= Tune.PriorFastWidthOct;
            _prior[j] = Math.Exp(-0.5 * oct * oct);
        }
        // テンポの移り変わりやすさ: 近いテンポほど移りやすい。
        // どの行も同じ数で割る（行ごとに合計を 1 にすると、範囲の端のテンポ（181・69 BPM）は片側にしか隣がないぶん
        // 「その場にとどまる」重みが約 2 倍になり、一度そこに入ると抜け出せなくなるため）
        double rowMax = 0;
        for (int i = 0; i < _m; i++)
        {
            double sum = 0;
            for (int j = 0; j < _m; j++)
            {
                double d = Math.Log((_tauMin + j) / (double)(_tauMin + i)) / TransitionSigma;
                double a = Math.Exp(-0.5 * d * d) + 1e-3;
                _trans[i * _m + j] = a;
                sum += a;
            }
            rowMax = Math.Max(rowMax, sum);
        }
        for (int k = 0; k < _trans.Length; k++) _trans[k] /= rowMax;
        Reset();
    }

    /// <summary>公開しているテンポとビートの位置（テンポの倍率を反映したもの）</summary>
    public BeatState Published => _published;
    /// <summary>ロックの状態（曲が変わったあと、拍の並びが新しい曲にも合うかを確かめている間は Unlocked）</summary>
    public BeatLock Lock => _check ? BeatLock.Unlocked : _lock;
    /// <summary>拍の並びが前の曲のもの（曲が変わったと知らされたあと、まだ新しい曲で拍の位置を取り直していない・合うか確かめている）</summary>
    public bool GridStale => _stale;
    /// <summary>確かさ（0〜1）= ビートの位置の確かさ × (0.5 + 0.5 × テンポの確かさ)</summary>
    public double Confidence => _conf;
    public double TempoConfidence => _tempoConf;
    public double PhaseConfidence => _phaseConf;
    /// <summary>テンポの倍率を掛ける前の周期（秒。まだなければ 0）</summary>
    public double PeriodSec => _period > 0 ? _period / _f : 0;

    /// <summary>テンポの倍率を掛ける前の、いちばん最近の拍の時刻（音の時刻。拍の並びがなければ NaN）</summary>
    public double GridLastBeatT => _hasGrid && _period > 0 ? _tNow - (_n - (_nextBeat - _period)) / _f - BeatLatencySec : double.NaN;

    /// <summary>外から拍の並びを入れた回数（調査用）</summary>
    public int SteerCount { get; private set; }

    /// <summary>この時刻（音の時刻）までは、拍の AI が今の並びを確かめている（確かさが下がってもロックを外さない。音が止まれば外す）</summary>
    private double _aiHoldUntil = double.NegativeInfinity;
    // AI が乗り換えさせる前のテンポ（AI の確かめが続く間は、くし形のフィルターがそのテンポに戻そうとしても戻らない）
    private double _rejectedPeriod;
    /// <summary>
    /// 拍の AI（または覚えた曲）が今の並びと同じ拍を見ていると知らせる。untilT（音の時刻）まで、確かさが下がってもロックを外さない
    /// （シンコペーションの曲は、キックが拍の上にないので確かさが下がり、AI が合っていると言っていても外していた）
    /// </summary>
    /// <param name="externalTempo">false なら、ロックを延ばすだけで、倍速の候補を今の周期として扱う期限（_externalTempoUntil）は延ばさない
    /// （覚えた曲の 1 拍おきの並びで確かめたとき。追跡は倍速のまま数えて、光らせ方だけ 1 拍おきにしている）</param>
    /// <param name="periodSec">確かめた並びの周期（秒。倍・半分でもよい）。0 なら、前に知らされた周期のまま</param>
    /// <param name="sure">AI の拍が、長い窓の全体でほぼ完全にそろっている（話し声ではまずない）: くし形のフィルターが迷っていても、確かめられた回数に数える</param>
    public void AiConfirmed(double untilT, bool externalTempo = true, double periodSec = 0, bool sure = false)
    {
        if (Lock == BeatLock.Unlocked) return;
        if (periodSec > 0)
        {
            double a = periodSec * _f;
            foreach (double q in new[] { a, a / 2, 2 * a }) if (Math.Abs(q / _period - 1) < BeatAssist.PeriodTol) { _anchorPeriod = q; break; }
            SetPeriodKeepLast(NearAnchor(_period));
        }
        _aiHoldUntil = Math.Max(_aiHoldUntil, untilT);
        _aiSure |= sure;
        if ((HearsMusicWell || sure) && _tNow - _aiSeenT >= 3)
        {
            _aiSeenT = _tNow;
            if (++_aiSeen >= 2) _proven = true;
        }
        if (_proven) _conf = Math.Max(_conf, Tune.AiConfFloor);
        if (!externalTempo) return;
        _externalTempoUntil = untilT;
        _externalPeriod = _period;
    }
    // AI の拍の並びの周期（コマ）。AI が確かめている間は、間奏の雑音に引かれて周期がここから離れないようにする
    private double _anchorPeriod;
    private double NearAnchor(double period) =>
        Tune.AnchorSpread > 0 && _anchorPeriod > 0 && AiStrong() && Math.Abs(_period / _anchorPeriod - 1) < 0.06
            ? Math.Clamp(period, _anchorPeriod * (1 - Tune.AnchorSpread), _anchorPeriod * (1 + Tune.AnchorSpread)) : period;

    private bool AiHolding() => _lock != BeatLock.Unlocked && _tNow < _aiHoldUntil;

    /// <summary>
    /// この並びは、AI の言葉だけでなく、実際の音でも確かめられたか（ロック中に、音から求めた確かさが LockConf 以上の拍が ProvenBeats 拍続いたか、
    /// くし形のフィルターが一定のテンポを聞き続けている間か、AI の拍がほぼ完全にそろっている間に、AI が 2 回同じ並びを見た）。
    /// 話し声や足音でも AI はそろった拍を返すことがあるので、間奏の間も強く保つ（AiStrong）のは、確かめられた並びだけ
    /// </summary>
    private bool _proven;
    private bool _aiLetGo;    // 保つのをやめた直後（AiEnded）: 次の拍も確かさが低ければ外す
    private bool _aiSure;     // この並びで、AI の拍がほぼ完全にそろっていた（AiConfirmed・Steer の sure）
    private int _aiSeen;      // 今のロックで、AI が同じ並びを見た回数（MusicProven に届いているときか、AI の拍がほぼ完全にそろっているときだけ数える）
    private double _aiSeenT;
    private double _music;    // テンポの確かさの、MusicSec 秒の平均
    private const double MusicSec = 4;
    /// <summary>くし形のフィルターが、この数秒、一定のテンポを聞いているか（話し声ではすぐ false になる。曲でも静かな間奏では false になる）</summary>
    internal bool HearsMusic => _music >= Tune.MusicMin;
    /// <summary>HearsMusic よりはっきり、一定のテンポを聞いているか（曲が続いているとみてよい）</summary>
    internal bool HearsMusicWell => _music >= Tune.MusicProven;
    private int _provenRun;
    private double _provenPeriod, _provenBeatT = double.NegativeInfinity;   // 確かめられた並びの周期（コマ）と、最後の拍の時刻（音の時刻）
    private const int ProvenBeats = 8;
    /// <summary>ロックが外れたあと、確かめられた並びを覚えておく長さ（秒）</summary>
    private const double ProvenKeepSec = 60;
    /// <summary>AI が確かめていて、実際の音でも一度は確かめられた並び</summary>
    private bool AiStrong() => _proven && AiHolding();
    /// <summary>ロック中の並びが、もう確かめられているか（_proven）</summary>
    internal bool Proven => _proven;

    /// <summary>外から入れた並び（Steer）が、前に確かめられた並びの続きか</summary>
    private bool ContinuesProven(double period, double beatT)
    {
        if (!(_provenPeriod > 0) || _tNow - _provenBeatT > ProvenKeepSec || OctaveDistance(period, _provenPeriod) > 0.01) return false;
        double u = (beatT - _provenBeatT) * _f / Math.Min(period, _provenPeriod);
        return Math.Abs(u - Math.Round(u)) < 0.2;
    }

    /// <summary>
    /// AI が確かめている並びなのに、音の裏付けがない（拍の上に音がない・低音が止まった・確かさが低い拍が続いた）。休符・間奏か、曲が終わったのかは
    /// まだ分からないので、すぐには外さず、AI に今の音をすぐ調べてもらい、裏付けが戻るまで続けて見張る（BeatAssist.CheckDoubt）
    /// </summary>
    internal bool InDoubt { get; private set; }
    private int _rawBad;   // 音だけから求めた確かさが UnlockConf より低い拍が続いた数

    /// <summary>AI が、もうこの並びの拍を聞いていない: 確かさが下がってもロックを保つのをやめる（いつもどおりの決まりで外れる）</summary>
    internal void AiEnded()
    {
        _aiHoldUntil = double.NegativeInfinity;
        InDoubt = false;
        // 保っている間に裏付けのない拍をもう数えているので、次の拍も確かさが低ければすぐ外す
        _aiLetGo = _rawBad >= LockBeats;
        // もう一度確かめられるまで、AI の言葉だけでは強く保たない
        _proven = _aiSure = false;
        _provenRun = _aiSeen = 0;
        _provenPeriod = 0;
    }

    /// <summary>AI の拍の間隔が、今の周期からはっきり離れた（曲の途中でテンポが変わった）: 周期を前の並びに留めるのをやめる</summary>
    internal void TempoMoved() => _anchorPeriod = 0;

    /// <summary>AI が確かめた並びのことをすべて忘れる（曲が変わった・音が止まった・最初から）</summary>
    private void ForgetAi()
    {
        AiEnded();
        _aiLetGo = false;
        _provenBeatT = double.NegativeInfinity;
        _anchorPeriod = 0;
        _pubHalfOther = 0;
    }

    private void UpdateDoubt()
    {
        double raw = RawConf;
        _provenRun = _lock != BeatLock.Unlocked && raw >= LockConf ? _provenRun + 1 : 0;
        if (_lock == BeatLock.Unlocked) { _proven = _aiSure = false; _aiSeen = 0; }
        else if (_provenRun >= ProvenBeats) _proven = true;
        if (_proven && (raw >= LockConf || AiHolding()))
        {
            _provenPeriod = _period;
            _provenBeatT = GridLastBeatT;
        }
        _rawBad = raw < UnlockConf ? _rawBad + 1 : 0;
        InDoubt = AiStrong() && ((Tune.MissUnlockBeats > 0 && _missRun >= Tune.MissUnlockBeats) || _rawBad >= LockBeats || _n - _lastLowOnset > _noOnsetFrames);
    }

    /// <summary>音だけから求めた確かさ（AI が確かめている間の下限を掛ける前）</summary>
    private double RawConf => _phaseConf * (0.5 + 0.5 * _tempoConf);

    /// <summary>くし形のフィルターが、周期 periodSec（秒）と同じテンポ（倍・半分を含む）を、はっきり聞いているか</summary>
    internal bool HearsTempo(double periodSec, double minConf) =>
        _tempoConf >= minConf && _rawTau > 0 && periodSec > 0 && OctaveDistance(_rawTau, periodSec * _f) < CloseLogRatio;

    // 外から選んだ周期（コマ）と、次の確認までの期限。周期の選択だけではロックを延長しない。
    private double _externalPeriod, _externalTempoUntil;

    // 拍の AI・覚えた曲の 1 拍おきの並びが、追跡の拍（倍速）の上にあった: 光らせる並びだけ 1 拍おきにする。
    // 追跡は倍速のまま数える（半分にすると、くし形のフィルターが倍速を言い続けて、合わせ直しと乗り換えを繰り返していた）。
    // _pubHalfAnchor はその並びの拍の 1 つの時刻、_pubHalfPeriod はそのときの追跡の周期（コマ）
    private double _pubHalfAnchor = double.NaN, _pubHalfPeriod;
    private bool PubHalfActive() => !double.IsNaN(_pubHalfAnchor) && _pubHalfPeriod > 0 && Math.Abs(_period / _pubHalfPeriod - 1) <= BeatAssist.PeriodTol;

    /// <summary>
    /// 拍の AI（または覚えた曲）の 1 拍おきの並びが、今の並び（倍速）の拍の上にあると知らせる。
    /// 公開する拍の並び（光らせ方）を、その並びと同じ 1 拍おきにする。beatT はその並びの拍の 1 つの時刻（音の時刻）
    /// </summary>
    public void PublishHalf(double beatT)
    {
        if (_lock == BeatLock.Unlocked || !double.IsFinite(beatT) || _period <= 0) return;
        // もう 1 拍おきに光らせていて、もう一方の拍だと言われたら、続けて PubHalfFlips 回言われるまで動かさない（光る拍が何度も入れ替わらないように）
        if (PubHalfActive() && Math.Abs(HalfWrap((beatT - _pubHalfAnchor) * _f / (2 * _period))) > 0.25)
        {
            if (++_pubHalfOther < Tune.PubHalfFlips) return;
        }
        _pubHalfOther = 0;
        _pubHalfAnchor = beatT;
        _pubHalfPeriod = _period;
    }
    private int _pubHalfOther;
    private static double HalfWrap(double x) => x - Math.Round(x);

    /// <summary>
    /// 外から分かった拍の並び（拍の AI・覚えた曲）に合わせる。周期は秒、beatT はその並びの拍の 1 つの時刻（音の時刻）。
    /// 拍の番号は今の並びから引き継ぎ、すぐにロックする。そのあとはいつもどおり、立ち上がりに合わせて少しずつ直していく
    /// </summary>
    /// <param name="probation">true なら、自分でロックしたときと同じように、直後の ProbationBeats 拍は確かさが下がったらすぐ外す
    /// （ロックを外したあとの音だけで決めた並び。話し声でも AI はそろった拍を返すことがある）</param>
    public void Steer(double periodSec, double beatT, bool probation = false, double tempoUntil = double.NegativeInfinity, bool sure = false)
    {
        if (!(periodSec > 0) || !double.IsFinite(periodSec) || !double.IsFinite(beatT)) return;
        // 範囲の外のテンポは、倍・半分にして範囲に入れる（範囲の端で切ると、どのテンポとも合わない値になっていた）
        double period = periodSec * _f;
        while (period > _tauMax * 1.1) period /= 2;
        while (period < _tauMin * 0.9) period *= 2;
        period = Math.Clamp(period, _tauMin * 0.9, _tauMax * 1.1);
        // 公開する時刻は「コマの時刻 − BeatLatencySec」なので、その逆でコマの位置にする
        double pos = _n + (beatT + BeatLatencySec - _tNow) * _f;
        double next = pos;
        while (next <= _n) next += period;
        while (next - period > _n) next -= period;
        if (_hasGrid && _period > 0) _nextIdx += (long)Math.Round((next - _nextBeat) / period);
        DiagLog?.Invoke($"steer t {_tNow:F2} period {60 / periodSec:F1} (was {(_period > 0 ? 60 * _f / _period : 0):F1})");
        _rejectedPeriod = _period > 0 && Math.Abs(Math.Log(period / _period)) >= CloseLogRatio ? _period : 0;
        _period = _anchorPeriod = period;
        _externalPeriod = period;
        _externalTempoUntil = tempoUntil;
        _pubHalfAnchor = double.NaN;
        _sideMidLevel = 0;
        _sideRun = 0;
        // 一定のテンポが聞こえているか、AI の拍がほぼ完全にそろっている間（話し声ではない）に合わせたときは、次の確認まで保つ
        // （シンコペーションの曲では、キックが拍の上にないので、合わせてもすぐ外れて、合わせ直しを繰り返していた）。
        // ロック中に合わせ直すのは AI が 2 回続けて同じ並びを見たときなので、それだけで確かめられた並びとする
        _aiSure = sure && !probation;
        bool music = !probation && (HearsMusicWell || sure);
        _proven = !probation && (ContinuesProven(period, beatT) || (music && _lock != BeatLock.Unlocked));
        _provenRun = 0;
        _aiSeen = music ? 1 : 0;
        _aiSeenT = _tNow;
        _aiHoldUntil = (_proven || music) && Tune.SteerHoldSec > 0 ? _tNow + Tune.SteerHoldSec : double.NegativeInfinity;
        _candidateCount = _halfRun = 0;
        _nextBeat = next;
        _hasGrid = true;
        _glide = 0;
        _pendCount = 0;
        ClearHist();
        _lock = BeatLock.Locked;
        _goodBeats = LockBeats;
        _badBeats = 0;
        _okConfT = _tNow;
        // 拍の AI・覚えた曲で合わせたロックは、ふつうどおりに見る（probation のときだけ、ロックした直後を見張る）
        _probation = probation && Tune.ProbationBeats > 0;
        _probationBeats = 0;
        _stuckFrames = 0;
        _stale = _check = false;
        _lockSinceT = _tNow;
        SteerCount++;
    }
    /// <summary>くし形のフィルターの結果（テスト・調査用。添え字 j が周期 TauMin + j コマ）</summary>
    internal double[] CombScores => _r;
    internal int TauMin => _tauMin;
    /// <summary>最後にくし形のフィルターが選んだ周期（コマ）と、倍・半分の直し（−1 = 周期を倍、1 = 半分、0 = なし。調査用）</summary>
    internal double DiagCombTau { get; private set; }
    internal int DiagOctave { get; private set; }
    internal Action<string>? DiagLog { get; set; }
    /// <summary>調査用: 確かさの 3 つの部分（時刻のずれ・拍の位置の音の多さ・音のあった拍の割合。それぞれ 0〜1）</summary>
    internal Action<double, double, double>? DiagConf { get; set; }
    internal double FrameRate => _f;
    /// <summary>小節の頭の拍の番号の余り（0〜3。倍率を掛ける前）</summary>
    public int Downbeat => _downbeat;

    public void Reset()
    {
        _externalTempoUntil = double.NegativeInfinity;
        _pubHalfAnchor = double.NaN;
        _rejectedPeriod = 0;
        _sideMidLevel = 0;
        Array.Clear(_odf);
        Array.Clear(_low);
        Array.Clear(_acc);
        _n = -1;
        _count = 0;
        _sinceUpdate = 0;
        for (int j = 0; j < _m; j++) _post[j] = 1.0 / _m;
        Array.Fill(_veto, 1.0);
        _stuckFrames = 0;
        _tempoConf = 0;
        _period = 0;
        _candidate = 0;
        _candidateCount = 0;
        _halfRun = 0;
        _sideRun = 0;
        _hasGrid = false;
        _nextBeat = 0;
        _nextIdx = 1;
        _pendCount = 0;
        ClearHist();
        _phaseConf = _conf = 0;
        _lock = BeatLock.Unlocked;
        _goodBeats = _badBeats = 0;
        _probation = _missReleased = false;
        ForgetAi();
        _music = 0;
        _lastLowOnset = long.MinValue / 4;
        Array.Clear(_lowOn);
        _closedFrames = 0;
        _silenceDone = false;
        Array.Clear(_sdb);
        _sdbCount = 0;
        _downbeat = 0;
        _glide = 0;
        _tNow = 0;
        _published = BeatState.None;
        // 覚えているテンポも忘れる（取り込み直し・テンポの倍率の変更。以前は無音 4 秒の SilenceReset だけが消していた）
        _memPeriod = _memAtSec = 0;
        _memBeats = 0;
        _memHold = false;
        _memHoldUntil = 0;
        _memWatch = false;
        _memRivalCount = 0;
        _stale = _check = false;
        _staleUntil = 0;
        _checkHits = 0;
        _songStartN = 0;
        _songT = _lockSinceT = double.NegativeInfinity;
    }

    /// <summary>
    /// 曲が変わった: 覚えているテンポ（前の曲のテンポ・その倍・半分に寄せる重み）だけを忘れる。拍の並びとロックはそのまま（SongChanged が最初に呼ぶ）。
    /// 曲の間に無音のない再生（続けて流れるプレイリスト）では SilenceReset が起きないので、前の曲のテンポに 1〜2 分引っぱられていた
    /// 曲が変わった合図は少し遅れて届き、そのときはまだ前の曲の拍の並びでロックしていることが多い。そのまま 8 拍ロックが続くと、
    /// 前の曲のテンポをまた覚えてしまうので、ロックが一度外れるまで（長くても MemHoldSec 秒）は覚え直さない
    /// </summary>
    public void ForgetTempoMemory()
    {
        _memPeriod = 0;
        _memBeats = 0;
        _memHold = true;
        _memHoldUntil = _tNow + Tune.MemHoldSec;
    }

    /// <summary>
    /// 曲が変わった（曲名の見張りで分かったとき。AudioEngine.NewSong）: 覚えているテンポを忘れ（ForgetTempoMemory）、
    /// 前の曲の拍の並びを確かめ直す。曲の間に無音のない再生では、知らせが届いたときもまだ前の曲の拍の並びでロックしていることが多く、
    /// そのまま光ると 2 秒ほど前の曲の拍で光っていた（ロック中は、くし形のフィルターが別のテンポを言っても乗り換えない）。
    ///   ・ロック中なら、拍の並びを「前の曲のもの」（GridStale）とし、続く SongCheckBeats 拍で、予測した拍に音があるかを確かめる。
    ///     その間はロックしていないことにする（拍の見当では光らず、キックで光る）。
    ///     全部の拍に音があれば、ロックも拍の並びもそのまま（曲がつながったアルバム・DJ ミックスなど、拍が続いている）。
    ///     1 拍でも外れたら探し直す（Restart）
    ///   ・ロックしていなければ、すぐ探し直す
    ///   ・知らせが遅れて届き、もう新しい曲でロックし直していれば（曲の始まりから SongFreshSec 秒以上あと）、確かめない
    ///   ・前の知らせから SongMinGapSec 秒たっていなければ、テンポの記憶を忘れるだけ（曲名がちらついても、テンポを求められなくならない）
    /// </summary>
    /// <param name="startT">新しい曲が始まった時刻（音の時刻。分からなければ NaN = 今から SongKeepSec 秒前）。探し直すとき、これより後の立ち上がりだけを残す</param>
    public void SongChanged(double startT = double.NaN)
    {
        _externalTempoUntil = double.NegativeInfinity;
        ForgetAi();
        _pubHalfAnchor = double.NaN;
        _rejectedPeriod = 0;
        _sideMidLevel = 0;
        _sideRun = 0;
        ForgetTempoMemory();
        if (!Tune.SongReverify) return;
        bool again = _tNow - _songT < Tune.SongMinGapSec;
        _songT = _tNow;
        if (again)
        {
            DiagLog?.Invoke($"song changed t {_tNow:F2}: again within {Tune.SongMinGapSec:F0} s, keep the current check");
            return;
        }
        double t0 = double.IsFinite(startT) ? Math.Min(startT, _tNow) : _tNow - Math.Max(0, Tune.SongKeepSec);
        _songStartN = _n - (long)Math.Round((_tNow - t0) * _f);
        if (_hasGrid && _lock != BeatLock.Unlocked && _lockSinceT >= t0 + Tune.SongFreshSec)
        {
            DiagLog?.Invoke($"song changed t {_tNow:F2}: locked {_tNow - _lockSinceT:F1} s ago, already on the new song");
            return;
        }
        if (_hasGrid && _lock != BeatLock.Unlocked && Tune.SongCheckBeats > 0)
        {
            _check = true;
            _checkHits = 0;
            _stale = true;
            _staleUntil = _tNow + Tune.StaleMaxSec;
            DiagLog?.Invoke($"song changed t {_tNow:F2}: check the grid on the next {Tune.SongCheckBeats} beats");
            return;
        }
        Restart();
    }

    /// <summary>曲が変わったと知らされたあと、新しい曲の始まりが分かった（無音の間に知らされ、音が出始めた。t = 音の時刻）: 探し直すときは、これより後を残す</summary>
    public void SongStartsAt(double t)
    {
        if (!Tune.SongReverify || _tNow - _songT >= Tune.SongMinGapSec) return;
        _songStartN = _n - (long)Math.Round((_tNow - Math.Min(t, _tNow)) * _f);
    }

    /// <summary>
    /// 曲が変わったあと、前の曲の拍の並びが合わなかった（またはロックしていなかった）: 探し直す。
    /// ロックを外し、確かさの記録を消し、立ち上がりの記録は新しい曲の始まり（_songStartN）から後だけ残す。テンポの記録も SongPostMix だけ一様に戻す。
    /// 拍の並びは「前の曲のもの」のまま（GridStale）。新しい曲で拍の位置を取り直す・ロックする・拍の AI で合わせる・StaleMaxSec 秒たつ、のどれかで終わる。
    /// 小節の頭の数え方（_downbeat）は、新しい曲の拍で決め直すまで今のまま（どちらにしても新しい曲とは関係がない）
    /// </summary>
    private void Restart()
    {
        _check = false;
        _count = (int)Math.Clamp(Math.Max(_n - _songStartN, Math.Round(Tune.SongMinKeepSec * _f)), 0, _count);
        double mix = Math.Clamp(Tune.SongPostMix, 0, 1);
        if (mix > 0) for (int j = 0; j < _m; j++) _post[j] = (1 - mix) * _post[j] + mix / _m;
        Array.Fill(_veto, 1.0);
        _candidateCount = 0;
        _halfRun = 0;
        _sideRun = 0;
        _stuckFrames = 0;
        ClearHist();
        _phaseConf = _conf = 0;
        _lock = BeatLock.Unlocked;
        _goodBeats = _badBeats = 0;
        Array.Clear(_sdb);
        _sdbCount = 0;
        _stale = _hasGrid;
        _staleUntil = _tNow + Tune.StaleMaxSec;
        DiagLog?.Invoke($"song changed t {_tNow:F2}: re-verify the grid (keep {_count / _f:F2} s)");
    }

    /// <summary>
    /// 1 コマ分を処理する。
    /// </summary>
    /// <param name="odf">立ち上がりの強さ（OnsetDetector.Odf。反応しない間は 0）</param>
    /// <param name="low">低音の立ち上がりの強さ（OnsetDetector.Low）</param>
    /// <param name="accent">キックの強さ（キックの包絡線の振幅。小節の頭の判定に使う）</param>
    /// <param name="lowOnset">このコマでキックか低い中音の立ち上がりを検出した</param>
    /// <param name="gateOpen">音が鳴っている</param>
    /// <param name="tHop">このコマのいちばん新しい音の時刻（AudioClock の秒）</param>
    /// <param name="tempoFactor">テンポの倍率（0.5 / 1 / 2）</param>
    /// <param name="mid">中音（スネアの帯）の立ち上がりの強さ（OnsetDetector.Mid。拍が表か裏かを確かめるのに使う）</param>
    public void Process(double odf, double low, double accent, bool lowOnset, bool gateOpen, double tHop, double tempoFactor, double mid = 0)
    {
        _n++;
        _tNow = tHop;
        int slot = (int)(_n % _len);
        _odf[slot] = double.IsFinite(odf) ? odf : 0;
        _low[slot] = double.IsFinite(low) ? low : 0;
        _mid[slot] = double.IsFinite(mid) ? mid : 0;
        _acc[slot] = double.IsFinite(accent) ? accent : 0;
        if (_count < _len) _count++;
        if (lowOnset)
        {
            _lastLowOnset = _n;
            _missReleased = false;
        }
        _lowOn[slot] = lowOnset;

        // 無音: 0.5 秒でテンポの更新を止め、4 秒でビートの位置を忘れる（テンポは半分だけ覚えておく）
        if (gateOpen)
        {
            _closedFrames = 0;
            _silenceDone = false;
        }
        else
        {
            _closedFrames++;
            if (!_silenceDone && _closedFrames >= _silenceFrames) SilenceReset();
        }

        if (++_sinceUpdate >= _updateEvery)
        {
            _sinceUpdate = 0;
            if (_count >= _minFrames && _closedFrames < _freezeFrames) UpdateTempo();
        }

        if (_hasGrid && _period > 0)
        {
            // 予測したビートの位置を過ぎたら「確かめ待ち」に入れ、次のビートへ進む
            while (_n >= _nextBeat)
            {
                AddPending(_nextBeat, _nextIdx);
                _nextBeat += _period;
                _nextIdx++;
            }
            int w = Window();
            for (int i = 0; i < _pendCount;)
            {
                if (_n >= _pendPos[i] + w)
                {
                    double pos = _pendPos[i];
                    long idx = _pendIdx[i];
                    RemovePending(i);
                    Verify(pos, idx, w, gateOpen);
                }
                else i++;
            }
        }

        // 音楽が鳴っているのに、今のテンポでロックできないまま StuckSec 続いたら、そのテンポをしばらく抑えて別の候補を試す
        // （音のない拍が続いてロックを外したあとは、次の低音の立ち上がりまで数えない。曲が終わる前の低音を、まだ鳴っていると数えていた）
        if (_hasGrid && _lock == BeatLock.Unlocked && gateOpen && _n - _lastLowOnset <= _noOnsetFrames && !_missReleased)
        {
            if (++_stuckFrames >= _stuckLimit) VetoCurrentTempo();
        }
        else if (_lock != BeatLock.Unlocked) _stuckFrames = 0;

        // 低音の立ち上がりがしばらくなければロックを外す。無音なら 2 秒（曲が止まったのに光り続けないように）、
        // 音楽は鳴っていてキックだけが抜けているなら NoOnsetUnlockSec（ほかの楽器が拍を刻んでいる間は、拍の並びを保つ）。
        // 拍の AI が確かめている間は、音が鳴っていれば外さない（キックのない間奏のたびに外れていた）
        if (_lock != BeatLock.Unlocked && _n - _lastLowOnset > (gateOpen ? _noOnsetFrames : _noOnsetSilentFrames)
            && !(gateOpen && AiStrong()))
        {
            DiagLog?.Invoke($"unlock: no low onset for {(_n - _lastLowOnset) / _f:F1} s, gate {gateOpen} (t {_tNow:F2})");
            _lock = BeatLock.Unlocked;
            _goodBeats = 0;
        }

        _music += ((gateOpen ? _tempoConf : 0) - _music) / (MusicSec * _f);

        // 確かめている間にロックが外れた（音が止まったなど）: 探し直す
        if (_check && _lock == BeatLock.Unlocked) Restart();
        if (_lock == BeatLock.Unlocked) _aiHoldUntil = double.NegativeInfinity;
        if (_stale && (_tNow >= _staleUntil || !_hasGrid)) _stale = _check = false;
        _glide *= _glideDecay;
        if (Math.Abs(_glide) < 1e-7) _glide = 0;
        Publish(tempoFactor);
    }

    // ================================================================
    // テンポ

    private void UpdateTempo()
    {
        RecoverVeto();
        double tf = EstimateTempo();
        WatchMemory();
        if (tf <= 0) return;
        // AI・覚えた曲が選んだ遅い拍にいる間、同じ拍を倍速で数えた候補からもテンポの揺れを追える。
        if (_tNow < _externalTempoUntil && Tune.LockedHalveBpm > 0 && 120 * _f / _externalPeriod > Tune.LockedHalveBpm
            && Math.Abs(_period / _externalPeriod - 1) < BeatAssist.PeriodTol
            && Math.Abs(2 * tf / _externalPeriod - 1) < BeatAssist.PeriodTol)
            tf *= 2;
        if (_period > 0 && Math.Abs(Math.Log(tf / _period)) < CloseLogRatio)
        {
            // 今のテンポに近い: 少しずつ寄せる（ロック中は 2% 以内の差を無視して、細かく揺れないようにする）
            if (_phaseConf < 0.5 || Math.Abs(Math.Log(tf / _period)) > DeadbandLogRatio)
            {
                SetPeriodKeepLast(NearAnchor(_period + FollowGain * (tf - _period)));
            }
            _candidateCount = 0;
            _halfRun = 0;
        }
        else if (_lock == BeatLock.Locked && _phaseConf >= 0.5)
        {
            // ロック中で、今の拍の並びが実際の音とよく合っている: 別のテンポの候補には乗り換えない
            // （くし形のフィルターは拍でない繰り返し（3 連の刻みなど）も拾うので。本当に曲のテンポが変われば、
            //   拍が合わなくなって確かさが下がり、ロックが外れてから乗り換える）
            _candidateCount = 0;
            // ただし速いテンポで、判定がちょうど半分と言い続けるときは半分にする（倍のテンポの 8 分音符の並びは
            // 音とよく合うので、ロックが外れるのを待つといつまでも倍のまま）
            // AI が 1 拍おきを選んで、もう 1 拍おきに光らせている間は、数えるのは倍のままにする
            bool half = Tune.LockedHalveBpm > 0 && !PubHalfActive() && 60 * _f / _period >= Tune.LockedHalveBpm && 2 * _period <= _tauMax * 1.03
                        && Math.Abs(Math.Log(tf / (2 * _period))) < CloseLogRatio;
            _halfRun = half ? _halfRun + 1 : 0;
            if (half && _halfRun * UpdateSec >= Tune.LockedHalveSec)
            {
                DiagLog?.Invoke($"locked: halve {60 * _f / _period:F1} -> {60 * _f / tf:F1} BPM");
                _halfRun = 0;
                HalveKeepGrid(tf);
                _stuckFrames = 0;
                return;
            }
        }
        else if (_rejectedPeriod > 0 && _tNow < _externalTempoUntil && _lock != BeatLock.Unlocked
                 && Math.Abs(_period / _externalPeriod - 1) < BeatAssist.PeriodTol
                 && Math.Abs(Math.Log(tf / _rejectedPeriod)) < CloseLogRatio)
        {
            // AI が乗り換えさせたテンポのまま確かめが続く間は、AI が退けたテンポには戻らない
            // （シンコペーションのキックの間隔が別のテンポに見える曲で、くし形のフィルターがすぐ元に戻していた）
            _candidateCount = 0;
            _halfRun = 0;
        }
        else if ((AiStrong() || (AiHolding() && (HearsMusic || _aiSure))) && _tNow < _externalTempoUntil && Math.Abs(_period / _externalPeriod - 1) < BeatAssist.PeriodTol)
        {
            // AI が今のテンポを確かめている間は、くし形のフィルターが別のテンポを言っても乗り換えない
            _candidateCount = 0;
            _halfRun = 0;
        }
        else
        {
            _halfRun = 0;
            // 今のテンポと違う: 同じ候補（±6%）が 3 回続いたら切り替える
            if (_candidateCount > 0 && Math.Abs(Math.Log(tf / _candidate)) < CloseLogRatio)
            {
                _candidateCount++;
                _candidate = tf;
            }
            else
            {
                _candidate = tf;
                _candidateCount = 1;
            }
            if (_candidateCount >= ConfirmUpdates)
            {
                _candidateCount = 0;
                // AI・覚えた曲が確かめたロックの猶予（AiConfirmed）は残す（消すと、テンポの揺れる曲で乗り換えのたびにロックが外れていた）
                _externalTempoUntil = double.NegativeInfinity;
                // 倍・半分でない別のテンポ: 前の並びで確かめたことは、新しい並びには当てはまらない
                if (_period > 0 && OctaveDistance(tf, _period) > BeatAssist.PeriodTol)
                {
                    _proven = _aiSure = false;
                    _provenRun = _aiSeen = 0;
                    _anchorPeriod = 0;
                }
                _period = tf;
                AcquirePhase(allowGlide: false);
                _stuckFrames = 0;
                return;
            }
        }

        if (_period <= 0) return;
        bool keepSide = false;
        // AI が確かめている間は、表か裏かも AI の側（BeatAssist.PhaseByKicks）で決める（両方で決めると、半拍ずつ行き来する）
        if (_hasGrid && _lock != BeatLock.Unlocked && !AiStrong() && CheckSide(out keepSide)) return;
        if (!_hasGrid)
        {
            AcquirePhase(allowGlide: false);
        }
        else if (_phaseConf < 0.5)
        {
            // 位置に自信がないときは、もっとそろう位置があれば取り直す
            int p = PhaseScores(_period);
            int best = 0;
            for (int i = 1; i < p; i++) if (_phaseScore[i] > _phaseScore[best]) best = i;
            double last = _nextBeat - _period;
            double phi = _n - last;
            phi -= Math.Floor(phi / _period) * _period;
            int cur = (int)Math.Round(phi) % p;
            // ちょうど半拍ずれた位置（裏拍）への取り直しは、より強い根拠があるときだけ（ベースや刻みが裏拍で強くなる区間で、
            // 裏拍へすべってそのまま居続けないように）
            double d = Math.Abs(best - cur) / (double)p;
            d = Math.Min(d, 1 - d);
            if (d >= 0.35 && keepSide) return;
            double need = d >= 0.35 ? Math.Max(ReacquireRatio, Tune.HalfShiftRatio) : ReacquireRatio;
            // 拍の AI が確かめた並びのうちは、大きく取り直さない（シンコペーションのキックに引かれて、AI の拍から外れていた）
            if (AiHolding() && d >= 0.2) return;
            if (_phaseScore[best] > need * Math.Max(1e-9, _phaseScore[cur])) AcquirePhase(allowGlide: true);
        }
    }

    /// <summary>
    /// ロック中: 拍の並びが裏拍（ちょうど半拍ずれた位置）に張りついていないか確かめ、張りついていれば半拍ずらす（ずらしたら true）。
    /// ハイハット・コードが裏拍で強い部分では、全体の立ち上がりの合い方だけを見ると、裏拍に乗ったまま確かさも高いまま居続ける
    /// （実際の曲で 40 秒以上）。キック（低音の立ち上がり）は拍に乗ることが多いので、直近 SideWindowSec 秒で
    /// 半拍ずらした位置の低音が SideLowRatio 倍以上、全体も SideOdfRatio 倍以上強いときを数え、SideConfirmSec 分たまったら半拍ずらす。
    /// テンポと拍の番号はそのまま
    /// </summary>
    private bool CheckSide(out bool keepSide)
    {
        keepSide = false;
        if (Tune.SideLowRatio <= 0) { _sideRun = 0; return false; }
        int window = (int)Math.Min(_count - 2, Math.Round(Tune.SideWindowSec * _f));
        int beats = (int)(window / _period);
        if (beats < 6) { _sideRun = 0; return false; }
        double last = _nextBeat - _period;
        while (last > _n - 1) last -= _period;
        double lowOn = 0, lowOff = 0, odfOn = 0, odfOff = 0, midOn = 0, midOff = 0;
        var accents = new BeatAccents();
        for (int k = 0; k < beats; k++)
        {
            double pos = last - k * _period;
            long i = (long)Math.Round(pos), j = (long)Math.Round(pos - 0.5 * _period);
            lowOn += Math.Max(LowAt(i - 1), Math.Max(LowAt(i), LowAt(i + 1)));
            lowOff += Math.Max(LowAt(j - 1), Math.Max(LowAt(j), LowAt(j + 1)));
            odfOn += Math.Max(OdfAt(i - 1), Math.Max(OdfAt(i), OdfAt(i + 1)));
            odfOff += Math.Max(OdfAt(j - 1), Math.Max(OdfAt(j), OdfAt(j + 1)));
            double mid = MidPeak(i);
            midOn += mid;
            double offMid = MidPeak(j);
            midOff += offMid;
            accents.Add(mid, offMid);
        }
        // 間奏でドラムが弱まり、伴奏だけが裏に残るときは、半拍移動の根拠を持ち越さない。
        double level = (midOn + midOff) / beats;
        if (_closedFrames == 0)
            _sideMidLevel = _sideMidLevel == 0 ? level : _sideMidLevel + UpdateSec / 24 * (level - _sideMidLevel);
        keepSide = Tune.SideMidVeto > 0 && lowOff > 2 * lowOn && accents.HasBackbeat(midOff);
        if (level < 0.4 * _sideMidLevel)
        {
            _sideRun = 0;
            return false;
        }
        bool midVeto = Tune.SideMidVeto > 0 && midOn > Tune.SideMidVeto * midOff;
        bool off = !keepSide && !midVeto && lowOff >= Tune.SideLowRatio * Math.Max(1e-9, lowOn)
                   && odfOff >= Tune.SideOdfRatio * Math.Max(1e-9, odfOn);
        if (SideDiag) DiagLog?.Invoke($"sidecheck t {_tNow:F1} low ×{lowOff / Math.Max(1e-9, lowOn):F2} all ×{odfOff / Math.Max(1e-9, odfOn):F2} run {_sideRun}");
        // 比べた値は曲の中で上下するので、続いた回数ではなく「当てはまった回数 − 当てはまらなかった回数」をためる
        // （拍に乗っているときは低音が 0.9 倍以下で当てはまらないので、たまらない）
        _sideRun = off ? _sideRun + 1 : Math.Max(0, _sideRun - 1);
        if (_sideRun * UpdateSec < Tune.SideConfirmSec) return false;
        _sideRun = 0;
        double next = _nextBeat - 0.5 * _period;
        if (next <= _n) next += _period;
        DiagLog?.Invoke($"side: shift half a beat t {_tNow:F2} (low ×{lowOff / Math.Max(1e-9, lowOn):F2}, all ×{odfOff / Math.Max(1e-9, odfOn):F2})");
        _nextBeat = next;
        _glide = 0;
        _pendCount = 0;
        ClearHist();
        Array.Clear(_sdb);
        _sdbCount = 0;
        return true;
    }

    /// <summary>テンポの候補を求める（周期。コマ単位の小数）。求められなければ 0</summary>
    private double EstimateTempo()
    {
        _rawTau = 0;
        int len = _count;
        long oldest = _n - len + 1;
        for (int t = 0; t < len; t++) _x[t] = _odf[(int)((oldest + t) % _len)];

        // 1. 移動平均を引いて、尖った部分だけにする
        _cum[0] = 0;
        for (int t = 0; t < len; t++) _cum[t + 1] = _cum[t] + _x[t];
        for (int t = 0; t < len; t++)
        {
            int a = Math.Max(0, t - _maHalf), b = Math.Min(len - 1, t + _maHalf);
            double ma = (_cum[b + 1] - _cum[a]) / (b - a + 1);
            double o = _x[t] - ma;
            _acfRe[t] = o > 0 ? o : 0;
            _acfIm[t] = 0;
        }
        for (int t = len; t < _acfN; t++)
        {
            _acfRe[t] = 0;
            _acfIm[t] = 0;
        }

        // 2. 自己相関を FFT で: |FFT(o)|² をもう一度 FFT すると、ずらして重ねた積の合計になる（0 を足して長さを 2 倍以上にしてあるので、端が回り込まない）
        _acfFft.Forward(_acfRe, _acfIm);
        for (int i = 0; i < _acfN; i++)
        {
            _acfRe[i] = _acfRe[i] * _acfRe[i] + _acfIm[i] * _acfIm[i];
            _acfIm[i] = 0;
        }
        _acfFft.Forward(_acfRe, _acfIm);
        int maxLag = Math.Min(_maxLagCap, len - _minOverlap);
        if (maxLag < 2 * _tauMax + 1) return 0;
        for (int tau = 0; tau <= maxLag; tau++) _acf[tau] = _acfRe[tau] / _acfN / (len - tau);
        double a0 = _acf[0];
        if (a0 <= 1e-12)
        {
            _tempoConf = 0;
            return 0;
        }
        for (int tau = 0; tau <= maxLag; tau++) _acf[tau] /= a0;

        // 3. くし形のフィルター: τ・2τ・3τ・4τ の付近（±(p−1)）の平均を足す（記録が短くて届かない分は、届いた分から見積もる）
        double sumR = 0, sumR2 = 0;
        for (int j = 0; j < _m; j++)
        {
            int tau = _tauMin + j;
            double acc = 0;
            int terms = 0;
            foreach (int p in Tune.CombMultiples)
            {
                int c = p * tau;
                int pw = Math.Min(p - 1, 3);
                if (c + pw > maxLag) break;
                double s = 0;
                for (int v = -pw; v <= pw; v++) s += _acf[c + v];
                acc += s / (2 * pw + 1);
                terms++;
            }
            double r = terms > 0 ? acc * Tune.CombMultiples.Length / terms : 0;
            if (r < 0) r = 0;
            _r[j] = r;
            sumR += r;
            sumR2 += r * r;
        }

        // 4. ありがちさを掛け、前回の結果から滑らかにつなぐ（最大値をつなぐ: ビタビの 1 段分）
        double obsSum = 0;
        for (int j = 0; j < _m; j++)
        {
            _obs[j] = _r[j] * _prior[j] * _veto[j];
            obsSum += _obs[j];
        }
        if (obsSum <= 1e-12)
        {
            _tempoConf = 0;
            return 0;
        }
        for (int j = 0; j < _m; j++) _obs[j] /= obsSum;
        int jRaw = 0;
        for (int j = 1; j < _m; j++) if (_obs[j] > _obs[jRaw]) jRaw = j;
        _rawTau = _tauMin + jRaw;
        ApplyTempoMemory();
        double postSum = 0;
        for (int j = 0; j < _m; j++)
        {
            double best = 0;
            for (int i = 0; i < _m; i++)
            {
                double v = _post[i] * _trans[i * _m + j];
                if (v > best) best = v;
            }
            _tmp[j] = best * _obs[j];
            postSum += _tmp[j];
        }
        if (postSum <= 1e-300)
        {
            for (int j = 0; j < _m; j++) _post[j] = _obs[j];
        }
        else
        {
            for (int j = 0; j < _m; j++) _post[j] = _tmp[j] / postSum;
        }
        int jStar = 0;
        for (int j = 1; j < _m; j++) if (_post[j] > _post[jStar]) jStar = j;
        int tauStar = _tauMin + jStar;

        // 5. 1/20 コマ単位で細かく: τ*±1 の範囲で Σ acf(p·t) がいちばん大きい t
        int pMax = 0;
        for (int p = 1; p <= 4; p++) if (p * (tauStar + 1) <= maxLag - 1) pMax = p;
        double tf = tauStar, bestScore = double.NegativeInfinity;
        for (int s = 0; s <= (int)Math.Round(2 / SubFrameStep); s++)
        {
            double t = tauStar - 1 + s * SubFrameStep;
            double score = 0;
            for (int p = 1; p <= pMax; p++) score += SmallStats.Lerp(_acf, p * t, maxLag + 1);
            if (score > bestScore)
            {
                bestScore = score;
                tf = t;
            }
        }

        // 6. 倍・半分のテンポの取り違えを、低音の立ち上がりの強さで確かめる
        DiagCombTau = tf;
        DiagOctave = 0;
        if (OctaveDown(tf)) { tf *= 2; DiagOctave = -1; }
        else if (OctaveUp(tf)) { tf /= 2; DiagOctave = 1; }
        // 試して合わなかったテンポ（抑えているテンポ）には、倍・半分の直しで戻さない
        if (DiagOctave != 0 && VetoAt(tf) < 0.5) { tf = DiagCombTau; DiagOctave = 0; }

        // 7. テンポの確かさ: 周期での一致度と、くし形の結果の飛び抜け具合（z スコア）
        double meanR = sumR / _m;
        double std = Math.Sqrt(Math.Max(0, sumR2 / _m - meanR * meanR));
        // 倍・半分のテンポは同じ拍の並びなので、そのどれかの飛び抜け具合で見る（倍のテンポに乗り換えた直後に、
        // 半分のテンポのほうが高いから「テンポが不確か」として、ロックが遅れたり外れたりしないように）
        double rFam = _r[jStar];
        int jHalfTempo = 2 * tauStar - _tauMin, jDoubleTempo = (int)Math.Round(tauStar / 2.0) - _tauMin;
        if (jHalfTempo < _m) rFam = Math.Max(rFam, _r[jHalfTempo]);
        if (jDoubleTempo >= 0) rFam = Math.Max(rFam, _r[jDoubleTempo]);
        double z = std > 1e-12 ? (rFam - meanR) / std : 0;
        double ac = SmallStats.Lerp(_acf, tf, maxLag + 1);
        if (2 * tf <= maxLag) ac = Math.Max(ac, SmallStats.Lerp(_acf, 2 * tf, maxLag + 1));
        _tempoConf = Math.Clamp((ac - 0.05) / 0.20, 0, 1) * Math.Clamp((z - 1.5) / 1.5, 0, 1);

        // 付点 8 分の刻み（本当のテンポの 4/3 倍）の疑い: 今の周期の 4/3 倍（遅いテンポ）にもはっきりした周期があるか。
        // 疑わしいときは、拍の確かさの「拍の位置の音の多さ」を厳しくする（シンコペーションの強い曲で、刻みにロックしないように）
        if (_period > 0 && Tune.DottedSuspectRatio > 0)
        {
            int jCur = (int)Math.Round(_period) - _tauMin, jSlow = (int)Math.Round(_period * 4 / 3) - _tauMin;
            _dottedSuspect = jCur >= 0 && jCur < _m && jSlow >= 0 && jSlow < _m && _r[jSlow] >= Tune.DottedSuspectRatio * Math.Max(_r[jCur], 1e-9);
        }
        else _dottedSuspect = false;
        return tf;
    }

    /// <summary>周期 tau の拍の位置のうち、低音の立ち上がりがいちばんそろう位置（新しい端から何コマ前か）</summary>
    private int BestLowPhase(double tau, out int beats)
    {
        int p = Math.Max(1, (int)Math.Ceiling(tau));
        int window = (int)Math.Min(_count, Math.Round(OctaveWindowSec * _f));
        beats = Math.Max(1, (int)(window / tau));
        int best = 0;
        double bestS = double.NegativeInfinity;
        for (int phi = 0; phi < p; phi++)
        {
            double s = 0;
            for (int k = 0; k < beats; k++) s += LowAt(_n - phi - (long)Math.Round(k * tau));
            if (s > bestS)
            {
                bestS = s;
                best = phi;
            }
        }
        return best;
    }

    /// <summary>仕様 A7: 1 拍おきの低音の強さが大きく違えば、本当の周期は 2 倍</summary>
    private bool OctaveDown(double tau)
    {
        if (2 * tau > _tauMax) return false;
        int phi = BestLowPhase(tau, out int beats);
        double even = 0, odd = 0;
        int ne = 0, no = 0;
        for (int k = 0; k < beats; k++)
        {
            long i = _n - phi - (long)Math.Round(k * tau);
            double v = Math.Max(LowAt(i - 1), Math.Max(LowAt(i), LowAt(i + 1)));
            if ((k & 1) == 0) { even += v; ne++; }
            else { odd += v; no++; }
        }
        if (ne == 0 || no == 0) return false;
        even /= ne;
        odd /= no;
        double mx = Math.Max(even, odd);
        double limit = 60 * _f / tau > Tune.FastOctaveDownBpm ? Math.Max(OctaveDownRatio, Tune.FastOctaveDownRatio) : OctaveDownRatio;
        return mx > 1e-9 && Math.Min(even, odd) / mx < limit;
    }

    /// <summary>
    /// 追加の判定: 拍の中間にも拍と同じくらいの低音があれば、本当の周期は半分。
    /// 平均だけでなく、拍の中間の多く（OctaveUpHitShare 以上）で低音が鳴っていることも確かめる
    /// （ヒップホップのように 1 小節に 1 回だけ裏拍にキックがある曲を、倍のテンポにしないため）
    /// </summary>
    private bool OctaveUp(double tau)
    {
        double half = tau / 2;
        if (half < _tauMin) return false;
        int phi = BestLowPhase(tau, out int beats);
        double on = 0, off = 0;
        for (int k = 0; k < beats; k++)
        {
            on += Max3(_n - phi - (long)Math.Round(k * tau));
            off += Max3(_n - phi - (long)Math.Round((k + 0.5) * tau));
        }
        if (on <= 1e-9 || off / on < OctaveUpRatio) return false;
        double need = OctaveUpHitLevel * on / beats;
        int hits = 0;
        for (int k = 0; k < beats; k++)
            if (Max3(_n - phi - (long)Math.Round((k + 0.5) * tau)) >= need) hits++;
        return hits >= OctaveUpHitShare * beats;

        double Max3(long i) => Math.Max(LowAt(i - 1), Math.Max(LowAt(i), LowAt(i + 1)));
    }

    // ================================================================
    // ビートの位置

    /// <summary>
    /// 周期 tau で、新しい端から phi コマ前をビートとしたときの「そろい具合」S[phi] を _phaseScore に入れる。
    /// S[φ] = Σ_k (0.5·odf[i−1] + odf[i] + 0.5·odf[i+1])·0.85^k、i = n − φ − round(k·tau)。戻り値は φ の数
    /// </summary>
    private int PhaseScores(double tau)
    {
        int p = Math.Min(_phaseScore.Length, Math.Max(1, (int)Math.Ceiling(tau)));
        int beats = (int)(AcquireWindowSec * _f / tau);
        long oldest = _n - _count + 1;
        for (int phi = 0; phi < p; phi++)
        {
            double s = 0, w = 1;
            for (int k = 0; k <= beats; k++)
            {
                long i = _n - phi - (long)Math.Round(k * tau);
                if (i - 1 < oldest) break;
                s += (0.5 * OdfAt(i - 1) + OdfAt(i) + 0.5 * OdfAt(i + 1)) * w;
                w *= AcquireDecay;
            }
            _phaseScore[phi] = s;
        }
        return p;
    }

    /// <summary>今の周期で、ビートの位置を取り直す</summary>
    private void AcquirePhase(bool allowGlide)
    {
        DiagLog?.Invoke($"acquire glide={allowGlide} t {_tNow:F2} period {60 * _f / _period:F1}");
        int p = PhaseScores(_period);
        int best = 0;
        for (int i = 1; i < p; i++) if (_phaseScore[i] > _phaseScore[best]) best = i;
        double off = SmallStats.ParabolicOffset(_phaseScore[(best - 1 + p) % p], _phaseScore[best], _phaseScore[(best + 1) % p]);
        double lastPos = _n - (best + off);
        double next = lastPos;
        while (next <= _n) next += _period;

        double oldLast = _nextBeat - _period;
        bool had = _hasGrid;
        if (had)
        {
            // 拍の番号が時刻とずれないように、前の予測でいちばん近い拍の番号を引き継ぐ
            double oldPeriod = _period;
            long idx = _nextIdx + (long)Math.Round((next - _nextBeat) / Math.Max(1, oldPeriod));
            double shift = next - _period - oldLast;
            _nextIdx = idx;
            if (allowGlide && Math.Abs(shift) < 0.25 * _period) _glide -= shift / _f;
            else _glide = 0;
        }
        else
        {
            _glide = 0;
        }
        _nextBeat = next;
        _hasGrid = true;
        _stale = _check = false;
        _pendCount = 0;
        ClearHist();
        _goodBeats = 0;
        // ロック中の位置の取り直しでは、確かさの低い拍の数を消さない（拍のない音で取り直しをくり返し、いつまでもロックを外せなかった）。
        // ただし曲が続いている（SteadyTempo）なら消す（シンコペーションで取り直しただけ）
        if (_lock == BeatLock.Unlocked || SteadyTempo()) _badBeats = 0;
        if (!allowGlide)
        {
            Array.Clear(_sdb);
            _sdbCount = 0;
        }
    }

    /// <summary>
    /// ロック中に半分のテンポ（周期 slow ≒ 今の 2 倍）にする。拍の並びは今のまま 1 拍おきに間引き、残すのは
    /// 低音（キック・スネアの胴）の立ち上がりが強いほう（本当の拍。拍の間は刻みやベースの 8 分音符が多い）。
    /// 位置を探し直すと、拍の間のほうがそろう曲で裏拍に移ってしまうため
    /// </summary>
    private void HalveKeepGrid(double slow)
    {
        if (!_hasGrid || _period <= 0) { _period = slow; AcquirePhase(allowGlide: false); return; }
        double fast = _period;
        double last = _nextBeat - fast;
        int beats = Math.Max(1, (int)(Math.Min(_count, OctaveWindowSec * _f) / (2 * fast)));
        double Score(double anchor)
        {
            double s = 0;
            for (int k = 0; k < beats; k++)
            {
                long i = (long)Math.Round(anchor - k * 2 * fast);
                s += Math.Max(LowAt(i - 1), Math.Max(LowAt(i), LowAt(i + 1)));
            }
            return s;
        }
        double keep = Score(last) >= Score(last - fast) ? last : last - fast;
        double next = keep + slow;
        while (next <= _n) next += slow;
        _nextIdx += (long)Math.Round((next - _nextBeat) / slow);
        _period = slow;
        _nextBeat = next;
        _glide = 0;
        _pendCount = 0;
        ClearHist();
        _goodBeats = _badBeats = 0;
        // ロック中にテンポの判定が何度も同じ半分を言った: 曲の拍の並びとみなし、ロックした直後の見張りをやめる
        _probation = false;
        Array.Clear(_sdb);
        _sdbCount = 0;
    }

    /// <summary>周期を変える（いちばん最近のビートの位置は動かさず、次のビートの位置を動かす）</summary>
    private void SetPeriodKeepLast(double period)
    {
        period = Math.Clamp(period, _tauMin * 0.9, _tauMax * 1.1);
        if (_hasGrid)
        {
            double last = _nextBeat - _period;
            _nextBeat = last + period;
        }
        _period = period;
    }

    /// <summary>予測したビートの前後で、実際の立ち上がりの山を探して位置と周期を直し、確かさを更新する</summary>
    private void Verify(double pb, long idx, int w, bool gateOpen)
    {
        if (!gateOpen)
        {
            // 無音の間は合わせない（確かさだけ少しずつ下げる）
            _conf *= SilentBeatDecay;
            _phaseConf *= SilentBeatDecay;
            return;
        }
        long c = (long)Math.Round(pb);
        int best = 0;
        double mx = double.NegativeInfinity, segSum = 0, lowMx = 0;
        for (int j = 0; j <= 2 * w; j++)
        {
            double v = OdfAt(c - w + j);
            lowMx = Math.Max(lowMx, LowAt(c - w + j));
            segSum += v;
            if (v > mx)
            {
                mx = v;
                best = j;
            }
        }
        double off = 0;
        if (best > 0 && best < 2 * w) off = SmallStats.ParabolicOffset(OdfAt(c - w + best - 1), mx, OdfAt(c - w + best + 1));
        double e = c - w + best + off - pb;

        // ふだんの強さ: 直近 2 拍分の中央値と平均
        int span = Math.Min(_count, Math.Max(3, (int)Math.Round(2 * _period)));
        double sum = 0;
        for (int k = 0; k < span; k++)
        {
            double v = OdfAt(_n - k);
            _span[k] = v;
            sum += v;
        }
        Array.Sort(_span, 0, span);
        double median = (span & 1) == 1 ? _span[span >> 1] : 0.5 * (_span[(span >> 1) - 1] + _span[span >> 1]);
        double baseV = Math.Max(median, BaseFloor);
        double meanAll = Math.Max(sum / span, 1e-6);
        double s = Math.Clamp(mx / (2 * baseV) - 0.5, 0, 1);
        // 予測から OutlierSec より離れた山は、その拍の音ではなく近くの別の音（拍の少し前のキックなど）とみなす:
        // 「音のない拍」として数え、位置の修正も弱くする（スウィングやシンコペーションで 1 小節に 1 回ずれた音に引っぱられないように）
        bool outlier = Math.Abs(e) > OutlierSec * _f;
        // 離れた音が、同じ向きに同じくらいのずれで続く: 拍でない音ではなく、予測した拍の並びがずれている。ふつうどおりに直す
        if (outlier && Tune.OffsetRun > 0)
        {
            _offErr[_offHead] = e;
            _offHead = (_offHead + 1) % _offErr.Length;
            if (_offCount < _offErr.Length) _offCount++;
            if (ConsistentOffset())
            {
                outlier = false;
                DiagLog?.Invoke($"consistent offset {e * 1000 / _f:F0}ms: correcting the phase");
            }
        }
        else if (!outlier) _offCount = 0;
        // 曲が変わったあと、ロック中の拍の並びが新しい曲にも合うかを確かめている: 予測した拍のすぐ近くに音がなければ探し直す
        if (_check)
        {
            bool hit = s > 0.2 && Math.Abs(e) <= Tune.SongCheckErrSec * _f;
            DiagLog?.Invoke($"song check beat {idx} t {_tNow:F2} e {e * 1000 / _f:F0}ms s {s:F2}: {(hit ? "hit" : "miss")}");
            if (!hit)
            {
                Restart();
                return;
            }
            if (++_checkHits >= Tune.SongCheckBeats)
            {
                _check = _stale = false;
                DiagLog?.Invoke($"song changed: the grid goes on in the new song (t {_tNow:F2})");
            }
        }
        double gain = outlier ? s * OutlierGain : s;

        // 位置と周期の修正（比例・積分）。公開する位置は、なめらかに追いつかせる
        double oldLast = _nextBeat - _period;
        // 強い立ち上がりが同じ側に続くときだけ、拍の位置と周期を速く追い直す。
        int previous = (_histHead + HistLen - 1) % HistLen;
        int earlier = (previous + HistLen - 1) % HistLen;
        if (!outlier && s >= 0.7 && Math.Abs(e) >= 0.010 * _f && _histCount >= 2
            && _hitHist[previous] && _hitHist[earlier] && _errHist[previous] * e > 0 && _errHist[earlier] * e > 0)
            gain *= 2;
        _nextBeat += PhaseGain * gain * e;
        double newPeriod = NearAnchor(Math.Clamp(_period + PeriodGain * gain * e, _tauMin * 0.9, _tauMax * 1.1));
        _period = newPeriod;
        _glide -= (_nextBeat - _period - oldLast) / _f;

        bool hitBeat = s > 0.2 && !outlier;
        // 音のない拍が続いた数。拍の上の音が、これまでの拍の音（中央値）の MissPeakRatio 倍より小さければ、音のない拍として数える
        // （ジングルのあと、シンバルの余韻の小さな山を拍の音とみなして、話し声の上でロックしたままだった）
        bool heard = hitBeat, refs = HitMedians(out double refOdf, out double refLow);
        if (heard && Tune.MissPeakRatio > 0 && refs)
            heard = (refOdf <= 0 && refLow <= 0) || (refOdf > 0 && mx >= Tune.MissPeakRatio * refOdf) || (refLow > 0 && lowMx >= Tune.MissPeakRatio * refLow);
        if (heard) _missRun = 0;
        else
        {
            // 音のない拍の近くの音のずれが、前の音のない拍とばらばら（話し声の音節）か。音がない拍どうしは、ばらばらとみなさない
            bool scattered = _missRun > 0 && s > 0.2 && _missSound
                             && (Math.Sign(e) != Math.Sign(_missE) || Math.Abs(e - _missE) > Tune.OffsetSpreadSec * _f);
            _missScattered = _missRun > 0 && (_missScattered || scattered);
            _missRun++;
            _missE = e;
            _missSound = s > 0.2;
        }
        // 低音が拍から消えた拍が続いた数（前の拍からこの拍までの低音の山が、これまでの拍の低音の LowGoneRatio 倍より小さい。話し声の低い音は、キックやベースよりずっと小さい。
        // 1 拍分さかのぼって見るのは、テンポがゆれて拍の並びが先に進んでも、遅れて届くキックがあれば消えたとみなさないため）
        bool lowGone = false;
        if (Tune.LowGoneRatio > 0 && refs && refLow > 0 && lowMx < Tune.LowGoneRatio * refLow)
        {
            double wide = 0;
            for (long i = c - (long)Math.Round(_period); i <= c + w; i++) wide = Math.Max(wide, LowAt(i));
            lowGone = wide < Tune.LowGoneRatio * refLow;
        }
        _lowGoneRun = lowGone ? _lowGoneRun + 1 : 0;
        AddHist(e, (segSum / (2 * w + 1)) / meanAll, hitBeat, mx, lowMx);
        DiagLog?.Invoke($"beat {idx} t {_tNow:F2} e {e * 1000 / _f:F0}ms s {s:F2} peak {mx:F2} low {lowMx:F2} ratio {(segSum / (2 * w + 1)) / meanAll:F2} w {w * 1000 / _f:F0}ms{(outlier ? " outlier" : "")}");
        UpdateConfidence();
        UpdateLock();
        UpdateDownbeat(idx, c, w);
    }

    /// <summary>直近 OffsetRun 回の離れた音が、同じ向きで、ずれのばらつきが OffsetSpreadSec 以内か</summary>
    private bool ConsistentOffset()
    {
        int n = Tune.OffsetRun;
        if (n <= 0 || _offCount < n || n > _offErr.Length) return false;
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        for (int k = 1; k <= n; k++)
        {
            double v = _offErr[(_offHead - k + _offErr.Length) % _offErr.Length];
            lo = Math.Min(lo, v);
            hi = Math.Max(hi, v);
        }
        return (lo > 0 || hi < 0) && hi - lo <= Tune.OffsetSpreadSec * _f;
    }

    /// <summary>
    /// 確かさ = 時刻のずれ（音があった拍だけで測る）× 拍の位置の強さ × 音のあった拍の割合。
    /// 音のない拍を「いちばん大きなずれ」として数えると、1 小節に 1 拍だけ音のない曲（ヒップホップ・ドラムンベースなど）で
    /// いつまでもロックできないので、音のない拍は割合（HitShareFull 以上で満点）でだけ見る
    /// </summary>
    private void UpdateConfidence()
    {
        if (_histCount == 0) return;
        double e2 = 0, ratio = 0;
        int hits = 0;
        for (int i = 0; i < _histCount; i++)
        {
            ratio += _ratioHist[i];
            if (!_hitHist[i]) continue;
            e2 += _errHist[i] * _errHist[i];
            hits++;
        }
        double cErr = 0;
        if (hits > 0)
        {
            double rmsMs = Math.Sqrt(e2 / hits) * 1000 / _f;
            cErr = Math.Clamp((Tune.ErrZeroMs - rmsMs) / (Tune.ErrZeroMs - Tune.ErrFullMs), 0, 1);
        }
        double r0 = _dottedSuspect ? Tune.SuspectRatioZero : Tune.RatioZero, r1 = _dottedSuspect ? Tune.SuspectRatioFull : Tune.RatioFull;
        double cRatio = Math.Clamp((ratio / _histCount - r0) / (r1 - r0), 0, 1);
        double cHit = Math.Clamp((hits / (double)_histCount - HitShareZero) / (HitShareFull - HitShareZero), 0, 1);
        _phaseConf = cErr * cRatio * cHit;
        DiagConf?.Invoke(cErr, cRatio, cHit);
        _conf = _phaseConf * (0.5 + 0.5 * _tempoConf);
        if (AiStrong()) _conf = Math.Max(_conf, Tune.AiConfFloor);
    }

    /// <summary>
    /// ロックする前に: いちばん新しい 2 拍のどちらかに、音のあった拍の山（立ち上がり・低音それぞれの中央値）の LockStillRatio 倍以上の音があるか。
    /// 曲が終わったあとの余韻や話し声の小さな山だけで、終わった曲の拍の並びにロックしないように
    /// </summary>
    private bool StillSounding()
    {
        if (Tune.LockStillRatio <= 0 || _histCount < 3 || !HitMedians(out double refOdf, out double refLow)) return true;
        for (int k = 1; k <= 2; k++)
        {
            int i = (_histHead - k + HistLen) % HistLen;
            if ((refOdf > 0 && _peakHist[i] >= Tune.LockStillRatio * refOdf) || (refLow > 0 && _lowHist[i] >= Tune.LockStillRatio * refLow)) return true;
        }
        DiagLog?.Invoke($"lock: no sound on the newest beats (t {_tNow:F2}), wait");
        return false;
    }

    /// <summary>直近の確かさの記録のうち、音のあった拍の山（立ち上がり・低音）の中央値。音のあった拍がなければ false</summary>
    private bool HitMedians(out double refOdf, out double refLow)
    {
        Span<double> po = stackalloc double[HistLen], pl = stackalloc double[HistLen];
        int hits = 0;
        for (int i = 0; i < _histCount; i++)
        {
            if (!_hitHist[i]) continue;
            po[hits] = _peakHist[i];
            pl[hits] = _lowHist[i];
            hits++;
        }
        refOdf = refLow = 0;
        if (hits == 0) return false;
        po[..hits].Sort();
        pl[..hits].Sort();
        refOdf = po[hits / 2];
        refLow = pl[hits / 2];
        return true;
    }

    /// <summary>音のない拍が続いてロックを外すまでの、低音のない時間（秒）。近くの音のずれがばらばら（話し声）なら短く、そろっていれば長く待つ</summary>
    private double MissSec() => _missScattered ? Tune.MissUnlockMinSec : Math.Max(Tune.MissUnlockMinSec, Tune.MissUnlockSlowSec);

    /// <summary>
    /// 曲が続いている: くし形のフィルターが今の拍の並びのテンポをはっきり見ていて、低音の立ち上がりも拍の上にそろっている
    /// （今の周期から KickSpread までずれた周期の並びでもよい。生演奏のテンポがゆっくり揺れて、拍の位置が少しずつずれても曲とみなす）
    /// </summary>
    private bool SteadyTempo() =>
        Tune.SteadyTempoConf > 0 && _tempoConf >= Tune.SteadyTempoConf && _rawTau > 0 && _period > 0
        && OctaveDistance(_rawTau, _period) < CloseLogRatio && KicksNearGrid(_period);

    /// <summary>SteadyTempo で、低音の立ち上がりの並びを探す周期の幅（今の周期に対する割合）</summary>
    private const double KickSpread = 0.08;

    /// <summary>周期 tau か、tau から KickSpread までずれた周期（0.5 コマごと）で、低音の立ち上がりが拍の上にそろっている（KicksOnGrid）</summary>
    private bool KicksNearGrid(double tau)
    {
        if (KicksOnGrid(tau)) return true;
        for (double d = 0.5; d <= tau * KickSpread; d += 0.5)
            if (KicksOnGrid(tau + d) || KicksOnGrid(tau - d)) return true;
        return false;
    }

    private void UpdateLock()
    {
        RememberTempo();
        UpdateDoubt();
        _goodBeats = _conf >= LockConf ? _goodBeats + 1 : 0;
        // 曲が続いている（SteadyTempo）間は、確かさが下がっても拍の数でも時間でも外さない
        // （シンコペーションで拍の位置を取り直した・生演奏のテンポがゆっくり揺れただけ）。
        // 拍の AI が同じ並びを確かめている間（AiConfirmed）も外さない
        bool steady = SteadyTempo() || AiHolding();
        _badBeats = _conf < UnlockConf && !steady ? Math.Max(_badBeats + 1, _aiLetGo ? LockBeats : 0) : 0;
        _aiLetGo = false;
        if (_conf >= UnlockConf || _lock == BeatLock.Unlocked || steady) _okConfT = _tNow;
        // 自分でロックした直後（ProbationBeats 拍まで）に確かさが下がった（曲が続いているときは見ない）
        if (_probation && _lock != BeatLock.Unlocked && ++_probationBeats > Tune.ProbationBeats) _probation = false;
        bool probationFail = _probation && _lock != BeatLock.Unlocked && _conf < Tune.ProbationConf && !steady;
        if (_lock == BeatLock.Unlocked)
        {
            if (_goodBeats >= LockBeats && StillSounding())
            {
                _lock = BeatLock.Locked;
                _stale = false;
                _lockSinceT = _tNow;
                // 覚えているテンポ（さっきまで曲でしっかりロックしていた）でのロックは見張らない（テンポの揺れる演奏で、つかみ直すたびに外れていた）
                _probation = Tune.ProbationBeats > 0 && !(MemoryWeight() >= Tune.MemKeepMin && _memPeriod > 0 && MemoryDistance(_period) < CloseLogRatio);
                _probationBeats = 0;
            }
        }
        else if (Tune.MissUnlockBeats > 0 && _missRun >= Tune.MissUnlockBeats
                 && (_n - _lastLowOnset > Math.Max(MissSec() * _f, Tune.MissUnlockLowBeats * _period) || _lowGoneRun >= Math.Max(Tune.MissUnlockBeats, MissSec() * _f / _period))
                 && !AiStrong())
        {
            // 予測した拍に音がなく、低音も止まった（曲が終わって話し声だけになった）: すぐに外す。
            // 確かさの記録も消す（消さないと、残った曲の拍の記録で次の拍にまたロックしていた）
            DiagLog?.Invoke($"miss unlock t {_tNow:F2}");
            _aiHoldUntil = double.NegativeInfinity;
            _lock = BeatLock.Unlocked;
            ClearHist();
            _phaseConf = _conf = 0;
            _goodBeats = 0;
            _probation = false;
            _missReleased = true;
            // 別のテンポの曲に変わったのかもしれないので、覚えたテンポを見張る（WatchMemory）
            _memWatch = true;
            _memRivalCount = 0;
        }
        else if (_badBeats >= LockBeats || _tNow - _okConfT > Math.Max(CoastMaxSec, LockBeats * _period / _f)
                 || probationFail)
        {
            DiagLog?.Invoke($"unlock: {(probationFail ? "probation" : _badBeats >= LockBeats ? "bad beats" : "coasting too long")} conf {_conf:F2} tempo {_tempoConf:F2} (t {_tNow:F2})");
            _probation = false;
            _lock = BeatLock.Unlocked;
            // 拍が合わなくなって外した: 曲のテンポが変わったかもしれないので、覚えたテンポを見張る（WatchMemory）
            _memWatch = true;
            _memRivalCount = 0;
        }
        else
        {
            _lock = _conf >= LockConf ? BeatLock.Locked : BeatLock.Coasting;
        }
    }

    /// <summary>
    /// 小節の頭: 4 拍のうち、キックがはっきり強い拍があれば、それを 1 拍目とする。
    /// 仕様 A7 は「低音の立ち上がりの強さ」だが、それは平均で割ってあり強弱の差が小さく出るので、
    /// キックの包絡線の振幅（強く叩くほど大きい）を使う。4 つの枠がそれぞれ 2 回以上たまるまでは決めない
    /// </summary>
    private void UpdateDownbeat(long idx, long c, int w)
    {
        double m = 0;
        for (long i = c - w; i <= c + w; i++) m = Math.Max(m, AccAt(i));
        int slot = (int)(((idx % 4) + 4) % 4);
        _sdb[slot] = DownbeatDecay * _sdb[slot] + m;
        if (_sdbCount < 8 && ++_sdbCount < 8) return;
        int best = 0;
        for (int i = 1; i < 4; i++) if (_sdb[i] > _sdb[best]) best = i;
        double second = 0;
        for (int i = 0; i < 4; i++) if (i != best && _sdb[i] > second) second = _sdb[i];
        if (_sdb[best] > 1e-9 && (_sdb[best] - second) / _sdb[best] > DownbeatClear) _downbeat = best;
    }

    /// <summary>
    /// 今のテンポでロックできないまま時間がたった: そのテンポ（±4%）をしばらく抑え、テンポの記録を半分忘れて、
    /// 次に強い候補を試せるようにする（シンコペーションの多い曲で、拍ではない繰り返しのテンポに張りつかないように）
    /// </summary>
    private void VetoCurrentTempo()
    {
        _stuckFrames = 0;
        if (_period <= 0) return;
        // 覚えているテンポ（さっきまでロックできていた）なら、テンポは捨てずに拍の位置だけ取り直す
        if (MemoryWeight() >= Tune.MemKeepMin && NearMemory(_period))
        {
            DiagLog?.Invoke($"stuck: keep remembered {60 * _f / _period:F1} BPM, re-acquire the phase");
            AcquirePhase(allowGlide: false);
            return;
        }
        DiagLog?.Invoke($"stuck: veto {60 * _f / _period:F1} BPM");
        for (int j = 0; j < _m; j++)
            if (Math.Abs(Math.Log((_tauMin + j) / _period)) < VetoLogWidth) _veto[j] = Math.Min(_veto[j], VetoFloor);
        _candidateCount = 0;
        // ロックできない原因でいちばん多いのは倍・半分の取り違えなので、まず倍のテンポ、次に半分のテンポを試す
        double up = _period / 2, down = _period * 2;
        double next = up >= _tauMin * 0.97 && VetoAt(up) >= 0.5 ? up : down <= _tauMax * 1.03 && VetoAt(down) >= 0.5 ? down : 0;
        if (next > 0)
        {
            // 試すテンポに、テンポの記録を寄せる（すぐに元の候補へ戻らず、ロックできるか確かめる時間をとる）
            double sum = 0;
            for (int j = 0; j < _m; j++)
            {
                double d = Math.Log((_tauMin + j) / next) / TransitionSigma;
                _post[j] = Math.Exp(-0.5 * d * d) + 1e-6;
                sum += _post[j];
            }
            for (int j = 0; j < _m; j++) _post[j] /= sum;
            DiagLog?.Invoke($"stuck: try {60 * _f / next:F1} BPM");
            _period = next;
            AcquirePhase(allowGlide: false);
            return;
        }
        for (int j = 0; j < _m; j++) _post[j] = 0.3 * _post[j] + 0.7 / _m;
    }

    // ================================================================
    // テンポの記憶: 曲のテンポは途中でほとんど変わらないので、しっかりロックできたテンポを覚えておき、
    // ロックが外れて探し直すときに選びやすくする（覚えたテンポとその倍・半分。時間がたつと薄れ、無音で忘れる）

    /// <summary>ロック中で確かさが高い拍が続いたら、そのテンポを覚える（拍の確かめのたびに呼ぶ）</summary>
    private void RememberTempo()
    {
        if (Tune.MemBoost <= 0 || _period <= 0) return;
        if (_memHold)
        {
            // 曲が変わったあと: ロックが一度外れる（新しい曲で拍を探し直した）か、MemHoldSec 秒たつまでは覚えない
            if (_lock == BeatLock.Unlocked || _tNow >= _memHoldUntil) _memHold = false;
            else { _memBeats = 0; return; }
        }
        _memBeats = _lock == BeatLock.Locked && RawConf >= Tune.MemConf ? _memBeats + 1 : 0;
        if (_memBeats < Tune.MemMinBeats) return;
        _memPeriod = _period;
        _memAtSec = _tNow;
    }

    /// <summary>
    /// 確かさの低い拍が続いてロックを外したあと（_memWatch）: くし形の結果（記憶の重みを掛ける前）が、覚えたテンポ（倍・半分を含む）から
    /// CloseLogRatio 以上離れた同じテンポ（倍・半分を含む）を ConfirmUpdates 回続けて言い、その拍の上に低音の立ち上がりがそろっていたら、
    /// 覚えたテンポを忘れる。曲の間に無音のないまま別のテンポの曲に変わると、前の曲のテンポに引っぱられ、
    /// 新しいテンポでロックするまで 12〜15 秒かかっていた。
    /// 連射の銃声では、くし形の結果は同じテンポを言い続けるが、低音が拍の並びに乗らないので忘れない（忘れると、拍の見当の光が変わった）。
    /// ロックしたら見張りをやめる
    /// </summary>
    private void WatchMemory()
    {
        if (!_memWatch) return;
        if (_lock != BeatLock.Unlocked || _memPeriod <= 0)
        {
            _memWatch = false;
            return;
        }
        double raw = _rawTau;
        if (raw <= 0 || MemoryDistance(raw) < CloseLogRatio)
        {
            _memRivalCount = 0;
            return;
        }
        bool kicks = KicksOnGrid(raw) || (2 * raw <= _tauMax * 1.03 && KicksOnGrid(2 * raw));
        if (!kicks)
        {
            _memRivalCount = 0;
            return;
        }
        _memRivalCount = _memRivalCount > 0 && OctaveDistance(raw, _memRival) < CloseLogRatio ? _memRivalCount + 1 : 1;
        _memRival = raw;
        if (_memRivalCount < ConfirmUpdates) return;
        DiagLog?.Invoke($"tempo memory: {60 * _f / _memPeriod:F1} BPM forgotten ({60 * _f / raw:F1} BPM {ConfirmUpdates} times after the unlock) t {_tNow:F2}");
        _memPeriod = 0;
        _memBeats = 0;
        _memWatch = false;
        _memRivalCount = 0;
    }

    /// <summary>
    /// 周期 tau の拍の並び（いちばんそろう位置）の直近 MemKickBeats 拍のうち、低音の立ち上がりがあった拍が 1 拍を除いて全部で、
    /// 並びから外れた低音の立ち上がりが、並びの上の数より多くないか（連射の銃声のように、拍の並びと関係なく続く音では false）
    /// </summary>
    private bool KicksOnGrid(double tau)
    {
        if (tau <= 0) return false;
        int beats = MemKickBeats;
        long span = (long)Math.Ceiling(beats * tau);
        if (span + 3 >= _count) return false;
        bool On(long q) => q >= 0 && q <= _n && _n - q < _count && _lowOn[(int)(q % _len)];
        int p = Math.Max(1, (int)Math.Ceiling(tau)), best = -1, bestPhi = 0;
        for (int phi = 0; phi < p; phi++)
        {
            int hits = 0;
            for (int k = 0; k < beats; k++)
            {
                long c = _n - phi - (long)Math.Round(k * tau);
                for (long q = c - 2; q <= c + 2; q++) if (On(q)) { hits++; break; }
            }
            if (hits > best) { best = hits; bestPhi = phi; }
        }
        int all = 0, onGrid = 0;
        for (long q = _n - span; q <= _n; q++)
        {
            if (!On(q)) continue;
            all++;
            double ph = (_n - bestPhi - q) / tau;
            if (Math.Abs(ph - Math.Round(ph)) * tau <= 2.5) onGrid++;
        }
        return best >= beats - 1 && all - onGrid <= onGrid;
    }

    /// <summary>覚えたテンポを忘れる前に、新しいテンポの拍の上の低音を確かめる拍の数</summary>
    private const int MemKickBeats = 8;

    /// <summary>2 つの周期の距離（対数の比。倍・半分も同じテンポとみなす）</summary>
    private static double OctaveDistance(double a, double b)
    {
        double d = Math.Abs(Math.Log(a / b));
        return Math.Min(d, Math.Min(Math.Abs(Math.Log(a / (2 * b))), Math.Abs(Math.Log(2 * a / b))));
    }

    /// <summary>覚えているテンポの重み（0〜1。最後にしっかりロックしてから MemFadeSec で 1/e に薄れる）</summary>
    private double MemoryWeight() =>
        Tune.MemBoost <= 0 || _memPeriod <= 0 ? 0 : Math.Exp(-Math.Max(0, _tNow - _memAtSec) / Tune.MemFadeSec);

    /// <summary>周期 tau が、覚えているテンポ（またはその倍・半分）に近いか（±4%）</summary>
    private bool NearMemory(double tau) => _memPeriod > 0 && MemoryDistance(tau) < 0.04;

    /// <summary>周期 tau と、覚えているテンポ（倍・半分を含む）との距離（対数の比）</summary>
    private double MemoryDistance(double tau)
    {
        double d = Math.Abs(Math.Log(tau / _memPeriod));
        d = Math.Min(d, Math.Abs(Math.Log(tau / (2 * _memPeriod))));
        return Math.Min(d, Math.Abs(Math.Log(tau / (0.5 * _memPeriod))));
    }

    /// <summary>くし形の結果に、覚えているテンポの近くを選びやすくする重みを掛ける（テンポを求めるたびに）</summary>
    private void ApplyTempoMemory()
    {
        double w = MemoryWeight();
        if (w <= 0.01) return;
        double sum = 0;
        for (int j = 0; j < _m; j++)
        {
            double d = MemoryDistance(_tauMin + j) / MemSigma;
            _obs[j] *= 1 + Tune.MemBoost * w * Math.Exp(-0.5 * d * d);
            sum += _obs[j];
        }
        if (sum > 1e-12) for (int j = 0; j < _m; j++) _obs[j] /= sum;
    }

    /// <summary>覚えているテンポの近くとみなす幅（対数の比。±3% ほど）</summary>
    private const double MemSigma = 0.03;

    /// <summary>抑えたテンポを少しずつ元に戻す（テンポを求め直すたびに呼ぶ）</summary>
    private void RecoverVeto()
    {
        for (int j = 0; j < _m; j++) _veto[j] += (1 - _veto[j]) * _vetoRecover;
    }

    /// <summary>周期 tau（コマ）のテンポを抑えている重み（範囲の外なら 1）</summary>
    private double VetoAt(double tau)
    {
        int j = (int)Math.Round(tau) - _tauMin;
        return j >= 0 && j < _m ? _veto[j] : 1;
    }

    private void SilenceReset()
    {
        _externalTempoUntil = double.NegativeInfinity;
        ForgetAi();
        _pubHalfAnchor = double.NaN;
        _rejectedPeriod = 0;
        _sideMidLevel = 0;
        _sideRun = 0;
        _silenceDone = true;
        _memPeriod = 0; // 曲の切れ目: 覚えているテンポを忘れる
        _memBeats = 0;
        _hasGrid = false;
        _pendCount = 0;
        ClearHist();
        _phaseConf = _conf = 0;
        _lock = BeatLock.Unlocked;
        _goodBeats = _badBeats = 0;
        _candidateCount = 0;
        _glide = 0;
        for (int j = 0; j < _m; j++) _post[j] = 0.5 * _post[j] + 0.5 / _m;
        _stuckFrames = 0;
    }

    // ================================================================
    // 公開

    private void Publish(double tempoFactor)
    {
        if (!_hasGrid || _period <= 0)
        {
            // ビートの位置を忘れたとき: 拍の数え方は残し、ロックと確かさだけ 0 にする
            if (_published.Locked || _published.Confidence > 0 || _published.Stale)
                _published = _published with { Locked = false, Confidence = 0, Stale = false };
            return;
        }
        double periodSec = _period / _f;
        double lastPos = _nextBeat - _period;
        long idx = _nextIdx - 1;
        double tLast = _tNow - (_n - lastPos) / _f - BeatLatencySec + _glide;

        double fac = tempoFactor >= 1.5 ? 2 : tempoFactor <= 0.75 ? 0.5 : 1;
        double pp = periodSec / fac;
        long idxP = idx;
        double tP = tLast;
        int db = _downbeat;
        if (fac == 2)
        {
            idxP = 2 * idx;
            db = (2 * _downbeat) % 4;
        }
        else if (fac == 0.5)
        {
            long even = idx - (((idx % 2) + 2) % 2);
            tP = tLast - (idx - even) * periodSec;
            idxP = even / 2;
            db = _downbeat >> 1;
        }
        if (!double.IsNaN(_pubHalfAnchor))
        {
            // 長く使わなかった（20 秒）: やめる。テンポが一時的に変わった・ロックが一時的に外れただけなら、
            // 同じテンポに戻ったとき同じ 1 拍おきを続ける
            if (tLast - _pubHalfAnchor > 20) _pubHalfAnchor = double.NaN;
            else if (PubHalfActive())
            {
                long m = (long)Math.Round((tLast - _pubHalfAnchor) / periodSec);
                double tA = tLast;
                long iA = idx;
                bool odd = (m & 1) != 0;
                if (odd) { tA -= periodSec; iA--; }
                _pubHalfAnchor = tA;
                // 1 拍おきの並び（光らせるテンポ）。テンポの倍率は、この並びに掛ける
                long iH = (long)Math.Floor(iA / 2.0);
                int dbH = _downbeat >> 1;
                if (fac == 2)
                {
                    // 2 倍: 追跡している速い拍をそのまま（番号は 1 拍おきの並びに合わせる）
                    pp = periodSec;
                    tP = tLast;
                    idxP = 2 * iH + (odd ? 1 : 0);
                    db = (2 * dbH) % 4;
                }
                else if (fac == 0.5)
                {
                    // 半分: 1 拍おきの並びの、さらに 1 拍おき
                    long evenH = iH - (((iH % 2) + 2) % 2);
                    pp = 4 * periodSec;
                    tP = tA - (iH - evenH) * 2 * periodSec;
                    idxP = evenH / 2;
                    db = dbH >> 1;
                }
                else
                {
                    pp = 2 * periodSec;
                    tP = tA;
                    idxP = iH;
                    db = dbH;
                }
            }
        }
        bool locked = _lock != BeatLock.Unlocked && !_check;
        double conf = Math.Round(_conf, 3);

        var old = _published;
        bool changed = !old.HasTempo
            || old.Locked != locked
            || old.Stale != _stale
            || old.DownbeatOffset != db
            || Math.Abs(old.Confidence - conf) >= 0.02
            || Math.Abs(old.Period - pp) >= 2e-4 * pp
            || idxP - old.IndexAtLast >= 8
            || idxP < old.IndexAtLast;
        if (!changed)
        {
            // 前に公開した拍の並びのままで、今の位置とのずれが 0.5 ミリ秒未満なら差し替えない（メモリの確保を減らす）
            double predicted = old.LastBeatT + (idxP - old.IndexAtLast) * old.Period;
            changed = Math.Abs(predicted - tP) >= 0.0005;
        }
        if (changed) _published = new BeatState(pp, tP, idxP, conf, locked, db) { Stale = _stale };
    }

    // ================================================================
    // 小さな道具

    private int Window() => Math.Max(_minW, (int)Math.Round(WindowFraction * _period));

    private double OdfAt(long i) => i > _n || i <= _n - _count || i < 0 ? 0 : _odf[(int)(i % _len)];

    private double LowAt(long i) => i > _n || i <= _n - _count || i < 0 ? 0 : _low[(int)(i % _len)];

    private double MidAt(long i) => i > _n || i <= _n - _count || i < 0 ? 0 : _mid[(int)(i % _len)];

    private double MidPeak(long i) => Math.Max(MidAt(i - 1), Math.Max(MidAt(i), MidAt(i + 1)));

    private double AccAt(long i) => i > _n || i <= _n - _count || i < 0 ? 0 : _acc[(int)(i % _len)];

    private void AddPending(double pos, long idx)
    {
        if (_pendCount == _pendPos.Length) RemovePending(0);
        _pendPos[_pendCount] = pos;
        _pendIdx[_pendCount] = idx;
        _pendCount++;
    }

    private void RemovePending(int i)
    {
        for (int k = i + 1; k < _pendCount; k++)
        {
            _pendPos[k - 1] = _pendPos[k];
            _pendIdx[k - 1] = _pendIdx[k];
        }
        _pendCount--;
    }

    private void AddHist(double err, double ratio, bool hit, double peak, double low)
    {
        _errHist[_histHead] = err;
        _ratioHist[_histHead] = ratio;
        _hitHist[_histHead] = hit;
        _peakHist[_histHead] = peak;
        _lowHist[_histHead] = low;
        _histHead = (_histHead + 1) % HistLen;
        if (_histCount < HistLen) _histCount++;
    }

    private void ClearHist()
    {
        _histCount = _histHead = 0;
        _offCount = 0;
        _missRun = _lowGoneRun = 0;
        _missScattered = false;
    }
}

/// <summary>
/// 曲の盛り上がり（ドロップ）の判定（仕様 A7 の試作の考え方。実際の曲での調整はまだ）。
///   ブレイク: キックの帯の立ち上がりの 0.5 秒平均 ÷ 8 秒平均 が 0.25 未満の状態が 2 拍以上続いた
///   ドロップ: ブレイクの後、強い立ち上がり（しきい値の 3 倍以上）があり、比が 0.8 以上に戻った
/// </summary>
public sealed class DropDetector
{
    private const double FastSec = 0.5;
    private const double SlowSec = 8.0;
    private const double BreakdownRatio = 0.25;
    private const double DropRatio = 0.8;
    private const double DropStrength = 3.0;
    /// <summary>強い立ち上がりの後、比が戻るのを待つ時間（秒）</summary>
    private const double CandidateSec = 1.5;
    /// <summary>テンポが分からないときに「2 拍」とみなす長さ（秒）</summary>
    private const double DefaultBreakdownSec = 1.0;
    /// <summary>8 秒平均が安定するまで判定しない時間（秒）</summary>
    private const double WarmupSec = 4.0;

    private readonly double _dt, _aFast, _aSlow;
    private readonly long _warmFrames;
    private WarmEma _fast, _slow;
    private double _lowTime;
    private bool _breakdown;
    private double _candT = double.NaN;
    private float _candS;
    private double _candAge;

    public DropDetector(double dt)
    {
        _dt = dt;
        _aFast = TimeConst.Alpha(dt, FastSec);
        _aSlow = TimeConst.Alpha(dt, SlowSec);
        _warmFrames = (long)Math.Round(WarmupSec / dt);
    }

    /// <summary>いまブレイク（静かな部分）の中</summary>
    public bool InBreakdown => _breakdown;

    public void Reset()
    {
        _fast.Reset();
        _slow.Reset();
        _lowTime = 0;
        _breakdown = false;
        _candT = double.NaN;
    }

    /// <summary>1 コマ分を処理する。ドロップと判定したら true（時刻と強さを返す）</summary>
    /// <param name="kickFlux">キックの帯の立ち上がりの合計（OnsetDetector.KickFlux）</param>
    /// <param name="strongest">今回の立ち上がりの強さ（なければ 0）</param>
    /// <param name="onsetT">今回の立ち上がりの本当の時刻</param>
    /// <param name="beatSec">1 拍の長さ（秒。分からなければ 0）</param>
    public bool Update(double kickFlux, bool gateOpen, double strongest, double onsetT, double beatSec, out double t, out float strength)
    {
        t = 0;
        strength = 0;
        if (!gateOpen) return false;
        double fast = _fast.Step(kickFlux, _aFast);
        double slow = _slow.Step(kickFlux, _aSlow);
        if (_slow.N < _warmFrames || slow < 1e-6) return false;
        double ratio = fast / slow;
        double need = beatSec > 0 ? 2 * beatSec : DefaultBreakdownSec;
        if (ratio < BreakdownRatio)
        {
            _lowTime += _dt;
            if (_lowTime > need) _breakdown = true;
        }
        else _lowTime = 0;
        if (!_breakdown) return false;

        if (strongest > DropStrength && double.IsNaN(_candT))
        {
            _candT = onsetT;
            _candS = (float)strongest;
            _candAge = 0;
        }
        if (!double.IsNaN(_candT))
        {
            _candAge += _dt;
            if (ratio > DropRatio)
            {
                t = _candT;
                strength = _candS;
                _breakdown = false;
                _lowTime = 0;
                _candT = double.NaN;
                return true;
            }
            if (_candAge > CandidateSec) _candT = double.NaN;
        }
        return false;
    }
}
