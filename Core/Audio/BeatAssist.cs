// ==================================================
// BeatAssist.cs - 拍の AI（BeatThis）で、リアルタイムの拍の追跡（BeatTracker）を確かめて直す
// Dependencies: .NET 8 (MIT License)
// See CREDITS.txt for full license details.
// ==================================================

namespace ProFanController;

/// <summary>
/// 鳴っている音の直近 WindowSec 秒を、数秒おきに拍の AI で調べ、リアルタイムの追跡が「違うテンポ」「裏拍」で
/// ロックしているとき（2 回続けて食い違ったとき）や、ロックできていないときに、AI の拍の並びに合わせる。
/// AI は少し後から音を見るので正確だが、いちばん新しい EdgeSec 秒は先が見えないので使わない。
/// AI は優先度の低い専用のスレッドで動かす（光の描画・音の取り込みを邪魔しない）。
/// 取り込みスレッドから <see cref="Push"/>、分析のコマごとに <see cref="Tick"/> を呼ぶ（どちらも同じスレッド）
/// </summary>
public sealed class BeatAssist : IDisposable
{
    /// <summary>AI に見せる長さ（秒）・最低これだけたまってから調べる（秒）</summary>
    public const double WindowSec = 20, MinSec = 10;
    /// <summary>いちばん新しいこの秒数の拍は使わない（AI は先が見えないので、端の拍はずれやすい）</summary>
    public const double EdgeSec = 1.5;
    /// <summary>調べる間隔（秒）: 追跡と合っている間はゆっくり、合っていない・ロックしていないときは早く</summary>
    public const double SlowEverySec = 15, FastEverySec = 6;
    /// <summary>周期の食い違い（割合）と、拍の位置の食い違い（周期の割合）がこれ以内なら「合っている」</summary>
    public const double PeriodTol = 0.03, PhaseTol = 0.15;
    /// <summary>このテンポより速い曲は、半分のテンポ（1 拍おき）で光らせる（BeatTracker の LockedHalveBpm と同じ考え）</summary>
    public static double HalveAboveBpm => BeatTracker.Tune.LockedHalveBpm;

    private readonly Func<float[], int, (List<double> Beats, List<double> Downbeats)> _analyze;
    private readonly AiResampler _rs;
    /// <summary>22,050 Hz になった音をリングに入れる（毎回ラムダを作らないよう、1 回だけ作っておく）</summary>
    private readonly SamplesSink _sink;
    private readonly float[] _ring;
    private int _ringPos, _ringCount;
    /// <summary>
    /// リングのいちばん新しい音の、次の音の時刻（秒）。入力の音の数と取り込みの時刻から求める（AiResampler.EndT。出てきた数を足していかない）
    /// </summary>
    private double _ringEndT = double.NaN;

    private readonly Thread _worker;
    private readonly AutoResetEvent _wake = new(false);
    private volatile bool _stop;
    /// <summary>AI に頼んだ音（Buf の先頭 Len 個・最初の音の時刻・頼んだときの取り込みの回）</summary>
    private sealed record Job(float[] Buf, int Len, double StartT, int Gen);
    private Job? _job;
    /// <summary>AI に渡す音の入れ物（リングと同じ長さを 2 つ、交互に使う。頼むたびにメモリを確保しない）</summary>
    private readonly float[][] _jobBufs = new float[2][];
    private int _nextJobBuf;
    private volatile Tagged? _result;
    private bool _busy;
    /// <summary>取り込みの回（Reset のたびに 1 つ進める）。前の回の音で出た AI の結果は使わない</summary>
    private int _gen;

    /// <summary>AI の結果と、それを頼んだときの取り込みの回</summary>
    private sealed record Tagged(Result R, int Gen);
    private double _lastStartT = double.NegativeInfinity;
    private int _disagree;
    private bool _lastAgreed;

    /// <summary>AI の結果（時刻は音の時刻）</summary>
    public sealed record Result(List<double> Beats, List<double> Downbeats, double WindowEndT, double ComputeSec);

    /// <summary>調べた回数・合っていた回数・直した回数（調査・ログ用）</summary>
    public int Runs { get; private set; }
    public int Agreed { get; private set; }
    public int Steered { get; private set; }
    /// <summary>AI の結果が出るたびに呼ぶ（覚えた曲の記録などに使う。分析のスレッドから）</summary>
    public Action<Result>? Analyzed;
    /// <summary>調査用の記録</summary>
    public Action<string>? Log;
    /// <summary>テスト・調査用: AI をその場で動かし、結果をすぐ使う（実時間より速く音を流すとき、結果の届く時刻がばらつかないように）</summary>
    public bool Inline { get; init; }

    public BeatAssist(BeatThis model, int inputRate) : this((a, n) => model.Analyze(a.AsSpan(0, n)), inputRate) { }

    /// <summary>テスト用: 拍の AI の代わりに analyze（22,050 Hz の音の先頭 n 個 → 音の先頭からの拍・小節の頭の秒）を使う</summary>
    internal BeatAssist(Func<float[], int, (List<double> Beats, List<double> Downbeats)> analyze, int inputRate)
    {
        _analyze = analyze;
        _rs = new AiResampler(inputRate, BeatThis.SampleRate);
        _sink = OnResampled;
        _ring = new float[(int)(WindowSec * BeatThis.SampleRate)];
        _jobBufs[0] = new float[_ring.Length];
        _jobBufs[1] = new float[_ring.Length];
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "拍の AI", Priority = ThreadPriority.BelowNormal };   // no-loc（スレッドの名前）
        _worker.Start();
    }

    /// <summary>Push に渡す音のサンプリング周波数（AudioEngine は、これが分析の周波数なら落とした音を、取り込みの周波数なら届いたままの音を渡す）</summary>
    public int InputRate => _rs.InputRate;

    /// <summary>
    /// 鳴っている音を足す（InputRate の音。tFirst = mono[0] の時刻）。時刻が飛んだ・戻った（取り込みが途切れた）ら、たまった音を捨てる。
    /// 少しだけ先に飛んだ（音が届かなかった）ら、その間を無音で埋める
    /// </summary>
    public void Push(ReadOnlySpan<float> mono, double tFirst)
    {
        long fill = _rs.Sync(tFirst);
        if (fill < 0) _ringCount = 0;
        else if (fill > 0) _rs.PushSilence(fill, _sink);
        _rs.Push(mono, _sink);
        _ringEndT = _rs.EndT;
    }

    private void OnResampled(ReadOnlySpan<float> s)
    {
        var ring = _ring;
        int pos = _ringPos;
        foreach (float x in s)
        {
            ring[pos] = x;
            if (++pos == ring.Length) pos = 0;
        }
        _ringPos = pos;
        _ringCount = Math.Min(ring.Length, _ringCount + s.Length);
    }

    /// <summary>テスト用: 22,050 Hz にする変換器（入れた数・出した数）</summary>
    internal AiResampler Resampler => _rs;

    /// <summary>テスト用: リングの音（古い順）と、その最初の音の時刻（AI に渡すときと同じ求め方）</summary>
    internal (float[] Audio, double StartT) Snapshot()
    {
        var a = new float[_ringCount];
        CopyRing(a);
        return (a, _ringEndT - a.Length / (double)BeatThis.SampleRate);
    }

    /// <summary>リングの中身を古い順に dst の先頭に写す（写した数を返す）</summary>
    private int CopyRing(float[] dst)
    {
        int start = (_ringPos - _ringCount + _ring.Length) % _ring.Length;
        int first = Math.Min(_ringCount, _ring.Length - start);
        Array.Copy(_ring, start, dst, 0, first);
        if (first < _ringCount) Array.Copy(_ring, 0, dst, first, _ringCount - first);
        return _ringCount;
    }

    /// <summary>曲の拍の記憶（null なら覚えない）</summary>
    public SongMemory? Memory { get; init; }
    /// <summary>覚えた曲に合わせられている間、AI で確かめる間隔（秒。覚えた拍の抜けを埋めるため、ときどきは調べる）</summary>
    public const double RecalledEverySec = 30;
    /// <summary>覚えた拍と追跡を比べる間隔（秒）</summary>
    public const double MemoryCheckSec = 3;
    private double _lastMemoryCheck = double.NegativeInfinity;
    private int _memDisagree;
    /// <summary>覚えた曲の、今の部分に使える拍の並びがある（なければ AI で確かめる）</summary>
    private bool _memoryGrid;

    /// <summary>直近の低音の強さ（分析のコマごと。約 16 秒ぶん）。拍の位置が表か裏かを、キックで確かめるのに使う</summary>
    private readonly double[] _lowT = new double[1600], _lowV = new double[1600];
    /// <summary>同じコマの、立ち上がりの強さと、音が鳴っていたか（拍の並びに今も音があるかを確かめるのに使う）</summary>
    private readonly double[] _odfV = new double[1600];
    /// <summary>同じコマの、中音（スネアの帯）の立ち上がりの強さ（拍が表か裏かを、スネアでも確かめるのに使う）</summary>
    private readonly double[] _midV = new double[1600];
    private readonly bool[] _gateV = new bool[1600];
    private int _lowPos;
    /// <summary>ロックしていないとき: 決めた窓のあとの拍に、窓の中の拍のこの割合以上の音がひとつもなければ、合わせない</summary>
    public const double StillThereRatio = 0.5;
    /// <summary>半拍ずらした位置の低音が、この倍以上強ければ、そちらを拍とする</summary>
    public const double KickSideRatio = 1.15;
    /// <summary>キックで確かめる長さ（秒）・前後に見る幅（秒）</summary>
    public const double KickCheckSec = 12, KickWindowSec = 0.04;
    /// <summary>AI の並びに使う拍が、並びの枠のこの割合以上うまっていること（抜けの多い並びは、拍のない音のことが多い）</summary>
    public const double MinGridCover = 0.8;
    /// <summary>追跡がロックを外したあと: 外してからの AI の拍の上のキックが、半拍ずらした位置のこの倍以上強ければ、外す前の拍も使ってよい</summary>
    public const double ReleaseKickRatio = 3;
    /// <summary>AI が追跡と同じ並びを見たあと、この秒数は確かさが下がってもロックを外させない（次のゆっくりした確認まで + 余裕）</summary>
    public const double AiHoldSec = SlowEverySec + 2;
    /// <summary>
    /// キックが半拍後ろでも、今の位置の中音（スネアの帯）がこの倍以上強ければ、半拍ずらさない。
    /// キックが裏拍に多いシンコペーションの曲で、AI の正しい拍をキックだけで半拍ずらしていた（実際の曲で、拍の上の光 49〜62% → 82〜84%）
    /// </summary>
    public const double MidVetoRatio = 1.15;
    /// <summary>追跡と AI が半拍ずれているとき、AI の位置の中音（スネア）がこの倍以上強ければ、追跡の位置のままにしない</summary>
    public const double MidKeepRatio = 1.3;
    private BeatLock _prevLock = BeatLock.Unlocked;
    /// <summary>追跡がロックを外した時刻（音の時刻）</summary>
    private double _releaseT = double.NegativeInfinity;

    /// <summary>曲が変わったと知らされた時刻（音の時刻）。これより前の拍（前の曲の拍）は、拍の並びを決めるのにも、曲の記憶にも使わない</summary>
    private double _songT = double.NegativeInfinity;
    /// <summary>曲が変わったとき、前の曲の拍を使わない（false = 使う。調べる用。アプリの中では変えない）</summary>
    internal static bool SongCut = true;
    /// <summary>
    /// 曲が変わったあと、拍の並びを決めるのに要る新しい曲の拍の数と長さ（秒。どちらかを満たせばよい）。
    /// 8 拍だけで決めると、速い曲を半分より遅いテンポ（180 BPM の曲を 95 BPM）に合わせてしまうことがあった
    /// </summary>
    internal static int SongMinBeats = 12;
    internal static double SongMinSpanSec = 6;
    /// <summary>曲が変わったあと、キックで表か裏かを決めるのに要る新しい曲の長さ（秒。足りなければ AI の位置のまま。前の曲のキックで決めない）</summary>
    internal const double SongKickMinSec = 3;

    /// <summary>
    /// 曲が変わった（AudioEngine.NewSong。t = 新しい曲の始まり）: AI に見せる音には前の曲が残っているので、それより前の拍は使わない
    /// （拍の並びを決めるのにも、キックで表か裏かを決めるのにも、曲の記憶にも）。
    /// 前の曲の拍で直すと、新しい曲で前の曲の拍の並びにロックしてしまう（拍がそろっているので、AI の結果としては確かに見える）。
    /// 次に AI に頼むのは、新しい曲の拍が SongMinSpanSec 秒分たまってから（それより早いと、前の曲の拍を除くと足りず、結果を使えない）
    /// </summary>
    public void SongChanged(double t)
    {
        if (!SongCut) return;
        _songT = t;
        _memoryGrid = false;
        _lastMemoryCheck = double.NegativeInfinity;
        _disagree = 0;
        _memDisagree = 0;
        _lastAgreed = false;
        _lastStartT = Math.Max(_lastStartT, t + EdgeSec + SongMinSpanSec + 0.5 - FastEverySec);
    }

    /// <summary>今の曲の頭からやり直す（出力先が変わった・取り込み直した）</summary>
    public void Reset()
    {
        _songT = double.NegativeInfinity;
        // 前の音で頼んだ AI の結果（もう出ているもの・これから出るもの）を捨てる
        Interlocked.Increment(ref _gen);
        Interlocked.Exchange(ref _job, null);
        _result = null;
        _busy = false;
        _ringCount = 0;
        _ringEndT = double.NaN;
        Array.Fill(_lowT, double.NegativeInfinity);
        _lastMemoryCheck = double.NegativeInfinity;
        _memoryGrid = false;
        _memDisagree = 0;
        _rs.Reset();   // 変換器の中に残っている前の音も捨てる
        _disagree = 0;
        _lastAgreed = false;
        _lastStartT = double.NegativeInfinity;
        _prevLock = BeatLock.Unlocked;
        _releaseT = double.NegativeInfinity;
    }

    /// <summary>分析のコマごとに呼ぶ: 時間が来たら AI に頼み、結果が出ていれば追跡と比べて直す。覚えた曲なら、覚えた拍で直す</summary>
    public void Tick(double tNow, BeatTracker tracker, bool gateOpen, double odf = 0, double low = 0, double mid = 0)
    {
        _lowT[_lowPos] = tNow;
        _lowV[_lowPos] = double.IsFinite(low) ? low : 0;
        _odfV[_lowPos] = double.IsFinite(odf) ? odf : 0;
        _midV[_lowPos] = double.IsFinite(mid) ? mid : 0;
        _gateV[_lowPos] = gateOpen;
        _lowPos = (_lowPos + 1) % _lowT.Length;
        // 追跡がロックを外した時刻（このあとは、それより前の拍で並びを押しつけない）
        var lk = tracker.Lock;
        if (lk == BeatLock.Unlocked && _prevLock != BeatLock.Unlocked) _releaseT = tNow;
        _prevLock = lk;
        Memory?.Tick(tNow, odf, gateOpen);
        if (_result is { } tagged)
        {
            _result = null;
            _busy = false;
            if (tagged.Gen == Volatile.Read(ref _gen))
            {
                Learn(tagged.R);
                if (!_memoryGrid) Decide(tagged.R, tracker);
            }
        }
        // 覚えた曲: 覚えた拍の並びと追跡を比べ、ロックしていなければすぐ、ロック中なら 2 回続けて食い違ったら合わせる
        // （1 回で合わせると、覚えた拍が少しずれている部分で、正しく追えている追跡を動かしてしまう曲があった）。
        // 覚えた拍がそろっていない部分（_memoryGrid = false）では、ふだんどおり AI で確かめる
        if (Memory?.Aligned != true) { _memoryGrid = false; _memDisagree = 0; }
        else if (tNow - _lastMemoryCheck >= MemoryCheckSec)
        {
            _lastMemoryCheck = tNow;
            var mgOpt = Memory.GridAt(tNow, lightingTempo: true);
            _memoryGrid = mgOpt is not null;
            if (mgOpt is { } mg)
            {
                var g = PhaseByKicks(mg, tNow);
                // 速い曲で、覚えた並びを 1 拍おきにした（HalveFast）: 追跡は倍速のまま、光らせ方だけ 1 拍おきにするので、
                // 倍速の候補を今の周期として扱う期限（tempoUntil）は付けない（付けると 2 回目の再生で半分のテンポと倍速の間を行き来していた）
                bool halved = Memory.GridAt(tNow) is { } raw && Math.Abs(mg.Period / (2 * raw.Period) - 1) < PeriodTol;
                if (tracker.Lock == BeatLock.Unlocked && (!gateOpen || !HeardRecalledBeats(g, tNow)))
                {
                    _memDisagree = 0;
                    _memoryGrid = false;
                }
                else if (Agrees(tracker, g) || KeepTrackerPhase(tracker, g, tNow))
                {
                    _memDisagree = 0;
                    // 覚えた曲の並びと追跡が同じ: 次の確認まで、確かさが下がってもロックを外させない
                    if (tracker.Lock != BeatLock.Unlocked) tracker.AiConfirmed(tNow + MemoryCheckSec * 2, externalTempo: !halved);
                }
                else if (tracker.Lock == BeatLock.Unlocked || ++_memDisagree >= 2)
                {
                    _memDisagree = 0;
                    Steered++;
                    Log?.Invoke($"覚えた曲の拍に合わせる: {60 / g.Period:F1} BPM");   // no-loc（ログだけ）
                    tracker.Steer(g.Period, g.BeatT, tempoUntil: halved ? double.NegativeInfinity : tNow + MemoryCheckSec * 2);
                }
            }
            else _memDisagree = 0;
        }
        if (_busy || !gateOpen || _ringCount < MinSec * BeatThis.SampleRate) return;
        double every = _memoryGrid ? RecalledEverySec
            : tracker.Lock == BeatLock.Unlocked || !_lastAgreed ? FastEverySec : SlowEverySec;
        if (tNow - _lastStartT < every) return;
        _lastStartT = tNow;
        // リングの中身を古い順に写して、AI のスレッドに渡す（入れ物は交互に使う。前に頼んだ音を AI のスレッドがまだ読んでいても上書きしない）
        var buf = _jobBufs[_nextJobBuf];
        _nextJobBuf ^= 1;
        int len = CopyRing(buf);
        double s0 = _ringEndT - len / (double)BeatThis.SampleRate;
        if (Inline)
        {
            var (bi, di) = _analyze(buf, len);
            var res = new Result(bi.Select(b => s0 + b).ToList(), di.Select(b => s0 + b).ToList(), s0 + len / (double)BeatThis.SampleRate, 0);
            Analyzed?.Invoke(res);
            Learn(res);
            if (!_memoryGrid) Decide(res, tracker);
            return;
        }
        Volatile.Write(ref _job, new Job(buf, len, s0, Volatile.Read(ref _gen)));
        _busy = true;
        _wake.Set();
    }

    /// <summary>いまの取り込みの回（テスト用）</summary>
    internal int Generation => Volatile.Read(ref _gen);

    /// <summary>
    /// AI の結果を渡す（分析のスレッド・テストから）。頼んだあとに取り込み直していたら（回が違えば）捨てる。
    /// 覚えた曲の記録（Analyzed）にも、前の音の結果は入れない
    /// </summary>
    internal void Deliver(Result res, int gen)
    {
        if (gen != Volatile.Read(ref _gen)) return;
        Analyzed?.Invoke(res);
        _result = new Tagged(res, gen);
    }

    private void WorkerLoop()
    {
        while (!_stop)
        {
            _wake.WaitOne();
            if (_stop) break;
            var job = Interlocked.Exchange(ref _job, null);
            if (job is null) continue;
            double t0 = job.StartT;
            int gen = job.Gen;
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var (beats, downs) = _analyze(job.Buf, job.Len);
                var res = new Result(beats.Select(b => t0 + b).ToList(), downs.Select(b => t0 + b).ToList(),
                    t0 + job.Len / (double)BeatThis.SampleRate, sw.Elapsed.TotalSeconds);
                Deliver(res, gen);
            }
            catch (Exception ex)
            {
                Log?.Invoke("拍の AI に失敗: " + ex.Message);   // no-loc（ログだけ）
                if (gen == Volatile.Read(ref _gen)) _result = new Tagged(new Result(new(), new(), t0, 0), gen);
            }
        }
    }

    /// <summary>
    /// AI の拍から、いま使う拍の並び（周期・拍の時刻）を決める。端の EdgeSec 秒を除いた直近 16 秒の拍が 8 個以上あり、
    /// 間隔がほぼそろっている（拍の番号に対する時刻の直線から 30 ミリ秒以内）ときだけ。
    /// 速い曲（HalveAboveBpm より速い）は周期を 2 倍にし、小節の頭（AI の downbeat）がそろうほうの 1 拍おきを使う
    /// </summary>
    public static (double Period, double BeatT)? EstimateGrid(IReadOnlyList<double> beats, IReadOnlyList<double> downbeats, double windowEnd)
    {
        var b = beats.Where(t => t <= windowEnd - EdgeSec && t >= windowEnd - EdgeSec - 16).ToList();
        if (SongMemory.FitGrid(b) is not { } fit) return null;
        double last = fit.A + Math.Round((b[^1] - fit.A) / fit.Period) * fit.Period;
        return FoldSlow(HalveFast(fit.Period, last, downbeats));
    }

    /// <summary>
    /// 追跡の範囲（BeatTracker.MinBpm）より遅いテンポは、倍の速さにする（拍の時刻はそのまま）。
    /// AI が半分のテンポ（84 BPM の曲で 42 BPM）を言うと、追跡と合わないとして合わせ直し、範囲の端で切られて
    /// どのテンポとも合わない 63 BPM になっていた。倍の速さの並びは AI の拍を全部ふくむので、そのまま比べられる
    /// </summary>
    internal static (double Period, double BeatT) FoldSlow((double Period, double BeatT) g)
    {
        double p = g.Period;
        while (p > 0 && 60 / p < BeatTracker.MinBpm) p /= 2;
        return (p, g.BeatT);
    }

    /// <summary>
    /// 速い曲（HalveAboveBpm より速い）は、半分のテンポ（1 拍おき）にする。残すのは、小節の頭（downbeat）に近い拍が多いほう。
    /// 小節の頭が分からなければ、今の拍のまま
    /// </summary>
    public static (double Period, double BeatT) HalveFast(double p, double last, IReadOnlyList<double> downbeats)
    {
        if (HalveAboveBpm <= 0 || 60 / p <= HalveAboveBpm) return (p, last);
        int Near(double anchor) => downbeats.Count(d => Math.Abs(Wrap((d - anchor) / (2 * p))) < 0.1);
        if (Near(last - p) > Near(last)) last -= p;
        return (2 * p, last);
    }

    /// <summary>位相の差を -0.5〜0.5 に</summary>
    private static double Wrap(double x) => x - Math.Round(x);

    /// <summary>
    /// テンポは AI のまま、拍が表か裏かをキックで決める。小さい AI は、曲によって拍を半拍ずれた位置（裏拍）に置くことがある
    /// （実際の 20 曲のうち、テンポは合っているのに曲の間ずっと半拍ずれた曲があった。キックは物差しの拍の上にあった）。
    /// 直近 KickCheckSec 秒の拍の位置と、半拍ずらした位置の低音の強さを比べ、ずらしたほうが KickSideRatio 倍以上強ければずらす
    /// </summary>
    private (double Period, double BeatT) PhaseByKicks((double Period, double BeatT) g, double tNow)
    {
        if (tNow - _songT < SongKickMinSec) return g;   // 曲が変わったばかり: 新しい曲のキックが足りない
        var (on, off) = KickBalance(g, tNow);
        if (off > on * KickSideRatio && off > 0)
        {
            // スネアが今の位置にあれば、キックが裏拍に多いだけ（シンコペーション）: ずらさない
            var (mOn, mOff, accents) = BandBalance(_midV, g, tNow, double.NegativeInfinity);
            if (mOn > MidVetoRatio * mOff || accents.HasBackbeat(mOff))
            {
                Log?.Invoke($"キックは半拍後ろ（{off / Math.Max(on, 1e-9):F2} 倍）だが、スネアは今の位置（{mOn / Math.Max(mOff, 1e-9):F2} 倍）: ずらさない");   // no-loc（ログだけ）
                return g;
            }
            Log?.Invoke($"拍の AI の位置を半拍ずらす（キックは半拍後ろ: {off / Math.Max(on, 1e-9):F2} 倍）");   // no-loc（ログだけ）
            return (g.Period, g.BeatT + g.Period / 2);
        }
        return g;
    }

    /// <summary>直近 KickCheckSec 秒（曲が変わったあとなら、新しい曲の分だけ）の、拍の位置の低音の合計と、半拍ずらした位置の低音の合計</summary>
    private (double On, double Off) KickBalance((double Period, double BeatT) g, double tNow, double from = double.NegativeInfinity)
    {
        var (on, off, _) = BandBalance(_lowV, g, tNow, from);
        return (on, off);
    }

    /// <summary>
    /// 追跡が同じテンポでロックしていて、AI と半拍だけずれているとき: キックが AI の位置をはっきり支えていなければ、追跡の位置のままにする。
    /// 表か裏かは、AI もキックも決めきれない曲がある（実際の曲で、AI に合わせると拍の上の光が 92% → 64% に減った曲があった）
    /// </summary>
    private bool KeepTrackerPhase(BeatTracker tracker, (double Period, double BeatT) g, double tNow)
    {
        double pt = tracker.PeriodSec, lt = tracker.GridLastBeatT;
        if (tracker.Lock == BeatLock.Unlocked || !(pt > 0) || !double.IsFinite(lt)) return false;
        if (tNow - _songT < SongKickMinSec) return false;   // 曲が変わったばかり: キックで決めきれない（前の曲のキックで決めない）
        if (Math.Abs(pt / g.Period - 1) >= PeriodTol || Math.Abs(Wrap((lt - g.BeatT) / g.Period)) < 0.35) return false;
        // スネアが AI の位置をはっきり支えていれば、AI に合わせる（キックが裏拍に多い曲で、追跡が裏拍に乗っていた）
        var (mOn, mOff, _) = BandBalance(_midV, g, tNow, double.NegativeInfinity);
        if (mOn > MidKeepRatio * mOff && mOn > 0) return false;
        var (on, off) = KickBalance(g, tNow);
        return !(on > off * KickSideRatio);
    }

    private (double On, double Off, BeatAccents Accents) BandBalance(double[] band, (double Period, double BeatT) g, double tNow, double from)
    {
        double p = g.Period, on = 0, off = 0;
        var accents = new BeatAccents();
        if (!(p > 0)) return (0, 0, accents);
        // 表と裏の両方を観測し終えた組だけを比べる。
        double lo = Math.Max(Math.Max(tNow - KickCheckSec, _songT), from) + KickWindowSec;
        double end = tNow - KickWindowSec - p / 2;
        double last = g.BeatT + Math.Floor((end - g.BeatT) / p) * p;
        for (double t = last; t >= lo; t -= p)
        {
            double peak = PeakAround(band, t);
            double offPeak = PeakAround(band, t + p / 2);
            accents.Add(peak, offPeak);
            on += peak;
            off += offPeak;
        }
        return (on, off, accents);
    }

    private double PeakAround(double[] band, double t)
    {
        double m = 0;
        for (int i = 0; i < _lowT.Length; i++)
            if (Math.Abs(_lowT[i] - t) <= KickWindowSec && band[i] > m) m = band[i];
        return m;
    }

    /// <summary>時刻 t の前後 KickWindowSec 秒の、いちばん強い低音</summary>
    private double LowAround(double t) => PeakAround(_lowV, t);

    /// <summary>時刻 t の前後 KickWindowSec 秒の、いちばん強い立ち上がり</summary>
    private double OdfAround(double t) => PeakAround(_odfV, t);

    // 曲を認識できても、静かな間奏や自由なテンポの部分に、記憶だけで拍を作らない。
    // 直近の別々の 2 拍で、拍の間よりも拍の上の立ち上がりがはっきりしていることを確かめる。
    private bool HeardRecalledBeats((double Period, double BeatT) g, double tNow)
    {
        double end = tNow - KickWindowSec;
        double start = Math.Max(_songT, tNow - MemoryCheckSec) + KickWindowSec;
        double last = g.BeatT + Math.Floor((end - g.BeatT) / g.Period) * g.Period;
        int hits = 0;
        for (double t = last; t - g.Period / 2 >= start; t -= g.Period)
        {
            if (!GateAround(t)) continue;
            double off = t - g.Period / 2;
            if ((OdfAround(t) > KickSideRatio * OdfAround(off) || LowAround(t) > KickSideRatio * LowAround(off))
                && ++hits >= 2) return true;
        }
        return false;
    }

    /// <summary>時刻 t の前後 KickWindowSec 秒に、音が鳴っていたコマがあるか</summary>
    private bool GateAround(double t)
    {
        for (int i = 0; i < _lowT.Length; i++)
            if (_gateV[i] && Math.Abs(_lowT[i] - t) <= KickWindowSec) return true;
        return false;
    }

    /// <summary>
    /// AI の拍の並びに、今も音があるか（ロックしていないときに合わせる前に確かめる）。
    /// 足音が止まったあとに、足音でできた AI の並びに合わせてロックし、音のない間に拍の見当で光っていた。
    /// 窓の中の拍の音（立ち上がり・低音の中央値）を基準にし、窓のあと（いちばん新しい EdgeSec 秒と、AI を待つ間）の
    /// 並びの拍のうち、音が鳴っている拍で、どちらかが基準の StillThereRatio 倍以上の拍が 1 つでもあれば true。
    /// 音が鳴っている拍がひとつもなければ、判定せずに true（いつもどおり合わせる。音が戻ったばかりの曲で合わせ損ねないように）
    /// </summary>
    private bool StillThere((double Period, double BeatT) g, List<double> beats, double windowEnd, double tNow)
    {
        double edge = windowEnd - EdgeSec;
        var refB = beats.Where(t => t <= edge && t >= edge - 16).ToList();
        if (refB.Count == 0 || !(g.Period > 0)) return true;
        var ro = refB.Select(OdfAround).OrderBy(x => x).ToList();
        var rl = refB.Select(LowAround).OrderBy(x => x).ToList();
        double refOdf = ro[ro.Count / 2], refLow = rl[rl.Count / 2];
        double p = g.Period, t0 = g.BeatT;
        while (t0 > edge) t0 -= p;
        int n = 0;
        for (double t = t0 + p; t <= tNow - KickWindowSec; t += p)
        {
            if (!GateAround(t)) continue;
            n++;
            if ((refOdf > 0 && OdfAround(t) >= StillThereRatio * refOdf) || (refLow > 0 && LowAround(t) >= StillThereRatio * refLow)) return true;
        }
        return n == 0;
    }

    /// <summary>
    /// 追跡が、この拍の並びとテンポも位置も合っているか（ロックしていなければ合っていない）。
    /// 速い曲で、並びが 1 拍おき（HalveFast）、追跡が倍速で、並びの拍が追跡の拍の上にあるときも合っているとみなし、
    /// 光らせ方をその 1 拍おきにする（BeatTracker.PublishHalf）
    /// </summary>
    private static bool Agrees(BeatTracker tracker, (double Period, double BeatT) g)
    {
        double pt = tracker.PeriodSec, lt = tracker.GridLastBeatT;
        bool locked = tracker.Lock != BeatLock.Unlocked && pt > 0 && double.IsFinite(lt);
        if (!locked) return false;
        if (Math.Abs(pt / g.Period - 1) < PeriodTol && Math.Abs(Wrap((lt - g.BeatT) / g.Period)) < PhaseTol) return true;
        // 間引きの境目では、推定周期のわずかな揺れで AI の拍数が倍になる。
        // すでに 1 拍おきでロックし、その拍が AI の拍に重なる間は同じテンポを保つ。
        if (HalveAboveBpm > 0 && Math.Abs(60 / g.Period / HalveAboveBpm - 1) < PeriodTol
            && Math.Abs(pt / (2 * g.Period) - 1) < PeriodTol
            && Math.Abs(Wrap((lt - g.BeatT) / g.Period)) < PhaseTol) return true;
        if (Math.Abs(2 * pt / g.Period - 1) >= PeriodTol || Math.Abs(Wrap((lt - g.BeatT) / pt)) >= PhaseTol) return false;
        tracker.PublishHalf(g.BeatT);
        return true;
    }

    /// <summary>
    /// AI の結果のうち、窓の両端（前は 2 秒・後ろは EdgeSec 秒）を除いた確かな拍を、曲の記憶に貯める。
    /// 間隔がそろっている窓だけを使い（拍の間の音が混じった窓は覚えない）、キックが半拍後ろにあれば半拍ずらして覚える
    /// </summary>
    private void Learn(Result r)
    {
        if (Memory is null || r.Beats.Count == 0) return;
        double from = Math.Max(r.WindowEndT - WindowSec + 2, _songT), to = r.WindowEndT - EdgeSec;
        var beats = r.Beats.Where(t => t >= from && t <= to).ToList();
        if (SongMemory.FitGrid(beats) is not { } fit) return;
        double last = fit.A + Math.Round((beats[^1] - fit.A) / fit.Period) * fit.Period;
        double shift = PhaseByKicks((fit.Period, last), to).BeatT - last;
        Memory.AddBeats(beats.Select(t => t + shift), r.Downbeats.Where(t => t >= from && t <= to).Select(t => t + shift));
    }

    /// <summary>ロックを外したあと、スネアで AI の拍を認めるときの、低音の下限（裏に対する表の倍率）と追跡のテンポの確かさの下限</summary>
    private const double ReleaseKickFloor = 0.7, ReleaseTempoConf = 0.8;

    private void Decide(Result r, BeatTracker tracker)
    {
        Runs++;
        // 追跡がロックを外したあとは、外したあとに聞こえた拍だけで決める（窓に残った前の曲の拍で、話し声や効果音に拍の並びを
        // 押しつけていた）。今のキックがはっきり AI の拍の上にあるときだけは、窓の拍をそのまま使う
        double cutT = _songT;
        // 外したあとに聞こえた拍だけで決めた並び（話し声でも AI はそろった拍を返すことがある）
        bool afterRelease = false;
        if (tracker.Lock == BeatLock.Unlocked && _releaseT > cutT)
        {
            double tNow = _lowT[(_lowPos - 1 + _lowT.Length) % _lowT.Length];
            bool kicksNow = false;
            if (tNow - _releaseT >= 2 && EstimateGrid(r.Beats.Where(t => t >= _songT).ToList(), r.Downbeats, r.WindowEndT) is { } fg)
            {
                var (on, off) = KickBalance(PhaseByKicks(fg, tNow), tNow, _releaseT);
                kicksNow = on > ReleaseKickRatio * off && on > 0;
            }
            if (!kicksNow)
            {
                cutT = _releaseT;
                afterRelease = true;
            }
        }
        bool cut = r.Beats.Count > 0 && r.Beats[0] < cutT;
        var beats = cut ? r.Beats.Where(t => t >= cutT).ToList() : r.Beats;
        var downs = r.Downbeats.Count == 0 || r.Downbeats[0] >= cutT ? r.Downbeats : r.Downbeats.Where(t => t >= cutT).ToList();
        // 前の曲の拍を除いたあと、新しい曲の拍が少ないときは使わない（新しい曲の拍がたまるのを待って早めに調べ直す。FastEverySec）
        if (cut && !EnoughSongBeats(beats, r.WindowEndT)) { _disagree = 0; _lastAgreed = false; return; }
        // 小節の頭が不明なときは、窓の最後が偶数拍か奇数拍かで点灯位置が変わるのを防ぐ。
        IReadOnlyList<double> anchors = downs;
        if (downs.Count == 0 && tracker.Lock != BeatLock.Unlocked && double.IsFinite(tracker.GridLastBeatT)
            && tracker.PeriodSec > 0 && 60 / tracker.PeriodSec <= HalveAboveBpm)
            anchors = new[] { tracker.GridLastBeatT };
        if (EstimateGrid(beats, anchors, r.WindowEndT) is not { } g0) { _disagree = 0; _lastAgreed = !cut; return; }
        var g = PhaseByKicks(g0, _lowT[(_lowPos - 1 + _lowT.Length) % _lowT.Length]);
        double pt = tracker.PeriodSec;
        bool locked = tracker.Lock != BeatLock.Unlocked && pt > 0 && double.IsFinite(tracker.GridLastBeatT);
        double tLast = _lowT[(_lowPos - 1 + _lowT.Length) % _lowT.Length];
        bool agree = Agrees(tracker, g) || KeepTrackerPhase(tracker, g, tLast);
        if (agree)
        {
            Agreed++;
            // AI が追跡と同じ並びを見ている: 次の確認まで、確かさが下がってもロックを外させない
            if (locked) tracker.AiConfirmed(tLast + AiHoldSec);
            _disagree = 0;
            _lastAgreed = true;
            return;
        }
        _lastAgreed = false;
        // ロックしていないときは、AI の拍の並びに今も音があるかを確かめてから合わせる（足音が止まったあとに、足音の並びでロックしていた）
        if (!locked && !StillThere(g, beats, r.WindowEndT, tLast))
        {
            Log?.Invoke("拍の AI の並びに今は音がない: 合わせない");   // no-loc（ログだけ）
            return;
        }
        // 外したあとの音だけで決めた並びは、外したあとの低音（キック）がその拍の上にあるときだけ使う
        // （曲が止まったあと、話し声の上で、窓に残った前の曲の拍の続きや、話し声にそろえた拍に合わせていた）
        if (afterRelease)
        {
            var (on, off) = KickBalance(g, tLast, _releaseT);
            // キックが拍の上になくても（シンコペーション）、キックが裏に偏っておらず、スネアが拍の上にあり、
            // 追跡が一定のテンポを聞いている（話し声ではない）なら使う
            var (mOn, mOff, _) = BandBalance(_midV, g, tLast, _releaseT);
            bool snareOk = on > 0 && on >= ReleaseKickFloor * off && mOn > MidKeepRatio * mOff && tracker.TempoConfidence >= ReleaseTempoConf;
            if (!(on > KickSideRatio * off && on > 0) && !snareOk)
            {
                Log?.Invoke("ロックを外したあとの低音が AI の拍の上にない: 合わせない");   // no-loc（ログだけ）
                return;
            }
        }
        if (locked && ++_disagree < 2) return;   // 1 回だけの食い違いは様子を見る（AI が迷う部分もある）
        _disagree = 0;
        Steered++;
        Log?.Invoke($"拍の AI に合わせる: {60 / g.Period:F1} BPM（追跡は {(pt > 0 ? 60 / pt : 0):F1} BPM・{(locked ? "ロック中" : "ロックなし")}）");   // no-loc（ログだけ）
        // 外したあとの音だけで決めた並びは、追跡が拍に音がないと分かればすぐ外す（大声の言い合いで、AI の並びに合わせて 1.5 秒光っていた）
        tracker.Steer(g.Period, g.BeatT, probation: afterRelease, tempoUntil: tLast + FastEverySec + 2);
    }

    /// <summary>曲が変わったあとの、拍の並びを決めるのに使える拍（窓の後ろの端を除く）が、SongMinBeats 個以上か SongMinSpanSec 秒以上あるか</summary>
    private static bool EnoughSongBeats(List<double> beats, double windowEnd)
    {
        int n = 0;
        double first = double.NaN, last = double.NaN;
        foreach (double t in beats)
        {
            if (t > windowEnd - EdgeSec) break;
            if (n++ == 0) first = t;
            last = t;
        }
        return n >= SongMinBeats || (n >= 2 && last - first >= SongMinSpanSec);
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _worker.Join(2000);
        _wake.Dispose();
    }
}
