// ==================================================
// DisplayDriverWatch.cs - グラフィックスドライバーの入れ替え（更新・入れ直し）を見張る
//   ドライバーが入れ替わる間に古いハンドルで NVML / NvAPI を呼ぶと、アプリごと落ちる
//   （AccessViolationException は .NET では受け止められない）。入れ替えの知らせを受けたら、
//   落ち着くまでそのメーカーの GPU を読み書きしない。LHM の NVML などは同じプロセスの中では開き直せないので、
//   入れ替わったら、落ち着いてからアプリを起動し直す（App の DriverRestartCheck）
// Dependencies: .NET 8 (MIT License), cfgmgr32 (Windows)
// See CREDITS.txt for full license details.
// ==================================================

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ProFanController;

public static class DisplayDriverWatch
{
    /// <summary>最後の知らせから、これだけたてば落ち着いたとみなす</summary>
    public const double SettleSeconds = 8;
    /// <summary>外れた同じグラボが付き直したあとは、長めに待つ（ドライバーの入れ替えは、標準のドライバーを挟んで何段階かで進む）</summary>
    public const double ReattachSettleSeconds = 15;
    /// <summary>グラボが外れたまま戻らないとき（デバイスマネージャーで無効にしたなど）も、これだけたてば待つのをやめる</summary>
    public const double MaxRemovedSeconds = 60;

    /// <summary>メーカー（PCI のベンダー番号）。NVIDIA・AMD・Intel</summary>
    public const string Nvidia = "10DE", Amd = "1002", Intel = "8086";
    /// <summary>どのメーカーか分からない入れ替え（落ちて起動し直したときの用心）: すべてのメーカーに当てはまる</summary>
    private const string AnyVendor = "*";
    private static readonly string[] Vendors = { Nvidia, Amd, Intel };

    private static readonly object Gate = new();
    /// <summary>メーカー → この時刻までは落ち着いていない</summary>
    private static readonly Dictionary<string, long> SettleUntil = new();
    /// <summary>外れたままのグラボ（デバイスのパス → 外れた時刻）</summary>
    private static readonly Dictionary<string, long> Removed = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>アプリが起動してから入れ替わったメーカー（MarkStart のあと）</summary>
    private static readonly HashSet<string> ChangedVendors = new();
    private static bool _started;
    private static int _generation;

    /// <summary>入れ替えの知らせを受けるたびに増える。ハンドルを作ったときの値と違えば、そのハンドルは古い</summary>
    public static int Generation => Volatile.Read(ref _generation);

    private static readonly Dictionary<string, int> VendorGenerations = new();

    /// <summary>そのメーカー（またはメーカーの分からない入れ替え）の知らせを受けるたびに増える</summary>
    public static int VendorGeneration(string vendor)
    {
        lock (Gate) return VendorGenerations.GetValueOrDefault(vendor) + VendorGenerations.GetValueOrDefault(AnyVendor);
    }

    /// <summary>
    /// アプリが GPU を使い始める前に呼ぶ。これより後に入れ替わったら、アプリを起動し直すまでそのメーカーの GPU は使わない
    /// （LHM の NVML などは同じプロセスの中では開き直せない。前のセッションを使い続け、古いハンドルで呼ぶと落ちる）
    /// </summary>
    public static void MarkStart()
    {
        lock (Gate)
        {
            _started = true;
            ChangedVendors.Clear();
        }
    }

    /// <summary>アプリが起動してから、どれかのグラボのドライバーが入れ替わった（落ち着いたら起動し直す）</summary>
    public static bool ChangedSinceStart
    {
        get { lock (Gate) return ChangedVendors.Count > 0; }
    }

    /// <summary>どれかのグラボのドライバーが入れ替えの途中（または終わったばかり）</summary>
    public static bool Unsettled => IsUnsettled(Stopwatch.GetTimestamp());

    /// <summary>そのメーカーの GPU を読み書きしてはいけない（入れ替えの途中か、起動してから入れ替わった）</summary>
    public static bool IsHeld(string vendor) => IsHeld(vendor, Stopwatch.GetTimestamp());

    private static long Ticks(double seconds) => (long)(seconds * Stopwatch.Frequency);

    /// <summary>テスト用: 時刻（Stopwatch の値）を渡して判断する</summary>
    internal static bool IsUnsettled(long nowTicks)
    {
        lock (Gate) return Vendors.Any(v => UnsettledLocked(v, nowTicks));
    }

    /// <summary>テスト用: 時刻（Stopwatch の値）を渡して判断する</summary>
    internal static bool IsHeld(string vendor, long nowTicks)
    {
        lock (Gate)
            return UnsettledLocked(vendor, nowTicks) || ChangedVendors.Contains(vendor) || ChangedVendors.Contains(AnyVendor);
    }

    private static bool UnsettledLocked(string vendor, long nowTicks)
    {
        foreach (var key in new[] { vendor, AnyVendor })
            if (SettleUntil.TryGetValue(key, out long until) && nowTicks < until) return true;
        return Removed.Any(r => VendorOf(r.Key) == vendor && nowTicks - r.Value < Ticks(MaxRemovedSeconds));
    }

    /// <summary>デバイスのパスのメーカー（PCI の VEN_xxxx）。本物のグラボでなければ null</summary>
    internal static string? VendorOf(string? symbolicLink)
    {
        if (symbolicLink is not { Length: > 0 } link
            || !link.Replace('\\', '#').TrimStart('#', '?').StartsWith("PCI#", StringComparison.OrdinalIgnoreCase)) return null;
        return Vendors.FirstOrDefault(v => link.Contains("VEN_" + v, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 本物のグラボ（PCI の NVIDIA・AMD・Intel）のパスか。仮想ディスプレイ（リモートデスクトップ・DisplayLink・配信用の
    /// 仮想ディスプレイなど。SWD\ や ROOT\）は、付け外しが多く GPU のドライバーとは関係ないので見ない
    /// </summary>
    internal static bool IsRealGpu(string? symbolicLink) => VendorOf(symbolicLink) is not null;

    /// <summary>グラボ（ディスプレイアダプター）が外れた・付いたという知らせ。本物のグラボのときだけ数える（数えたら true）</summary>
    internal static bool OnEvent(string? symbolicLink, bool arrival, long nowTicks)
    {
        if (VendorOf(symbolicLink) is not { } vendor) return false;
        lock (Gate)
        {
            double settle = SettleSeconds;
            if (arrival)
            {
                if (Removed.Remove(symbolicLink!)) settle = ReattachSettleSeconds;
            }
            else Removed[symbolicLink!] = nowTicks;
            SettleUntil[vendor] = Math.Max(SettleUntil.GetValueOrDefault(vendor), nowTicks + Ticks(settle));
            if (_started) ChangedVendors.Add(vendor);
            VendorGenerations[vendor] = VendorGenerations.GetValueOrDefault(vendor) + 1;
            Interlocked.Increment(ref _generation);
        }
        return true;
    }

    /// <summary>
    /// 起動したとき（落ちて見張りが起動し直した・ドライバーの入れ替えで起動し直した）: 入れ替えがまだ途中かもしれないので、
    /// 少し待ってから GPU を開く（MarkStart の前に呼ぶ）
    /// </summary>
    public static void AssumeRecentChange(double seconds = ReattachSettleSeconds)
    {
        long now = Stopwatch.GetTimestamp();
        lock (Gate)
        {
            SettleUntil[AnyVendor] = Math.Max(SettleUntil.GetValueOrDefault(AnyVendor), now + Ticks(seconds));
            if (_started) ChangedVendors.Add(AnyVendor);
            VendorGenerations[AnyVendor] = VendorGenerations.GetValueOrDefault(AnyVendor) + 1;
            Interlocked.Increment(ref _generation);
        }
    }

    /// <summary>テスト用: 知らせを受ける前の状態に戻す</summary>
    internal static void ResetForTest()
    {
        lock (Gate)
        {
            SettleUntil.Clear();
            Removed.Clear();
            ChangedVendors.Clear();
            _started = false;
        }
    }

    // ---- 落ちたあと: 直前にグラフィックスドライバーが入れ替わっていたか（Windows のシステムのログで調べる）

    /// <summary>グラフィックスドライバーのサービス名（NVIDIA・AMD・Intel）と、ドライバーを入れたときのログにあるディスプレイのクラスの GUID</summary>
    private static readonly string[] DisplayServices = { "nvlddmkm", "NVDisplay.Container", "amdkmdag", "amdwddmg", "igfxn", "igfx", "iigd", "4d36e968-e325-11ce-bfc1-08002be10318" };

    /// <summary>ドライバーの追加・更新のログの中身（サービス名・クラス・デバイスの ID など）が、グラフィックスドライバーのものか</summary>
    internal static bool IsDisplayDriverEvent(IEnumerable<string?> fields)
        => fields.Any(f => f is { Length: > 0 } && DisplayServices.Any(s => f.Contains(s, StringComparison.OrdinalIgnoreCase)));
    // システムのログを読むところは SystemLog.cs（ログを読む部品はアプリ本体にだけある）

    // ---- Windows からの知らせ（CM_Register_Notification。ウィンドウが無くても受け取れる）

    private static readonly Guid DisplayAdapterInterface = new("5B45201D-F2F2-4F3B-85BB-30FF1F953599"); // GUID_DEVINTERFACE_DISPLAY_ADAPTER
    private const uint FilterTypeDeviceInterface = 0;
    private const uint ActionInterfaceArrival = 0;
    private const uint ActionInterfaceRemoval = 1;

    [StructLayout(LayoutKind.Explicit, Size = 416)]
    private struct CmNotifyFilter
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public uint Flags;
        [FieldOffset(8)] public uint FilterType;
        [FieldOffset(12)] public uint Reserved;
        [FieldOffset(16)] public Guid ClassGuid;
    }

    private delegate uint NotifyCallback(IntPtr notify, IntPtr context, uint action, IntPtr eventData, uint eventDataSize);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Register_Notification(ref CmNotifyFilter filter, IntPtr context, NotifyCallback callback, out IntPtr notify);

    // 知らせの関数はアプリが終わるまで捨てない（GC に回収されると、知らせが来たときに落ちる）
    private static NotifyCallback? _callback;
    private static IntPtr _handle;

    /// <summary>見張りを始める（何度呼んでも 1 回だけ）。始められなくても、アプリはこれまで通り動く</summary>
    public static void Start()
    {
        lock (Gate)
        {
            if (_callback is not null) return;
            _callback = OnNotify;
        }
        try
        {
            var filter = new CmNotifyFilter
            {
                Size = (uint)Marshal.SizeOf<CmNotifyFilter>(),
                FilterType = FilterTypeDeviceInterface,
                ClassGuid = DisplayAdapterInterface,
            };
            uint cr = CM_Register_Notification(ref filter, IntPtr.Zero, _callback, out _handle);
            if (cr != 0) Logger.Warn($"グラフィックスドライバーの入れ替えを見張れません（CONFIGRET {cr}）");
        }
        catch (Exception ex)
        {
            Logger.Warn($"グラフィックスドライバーの入れ替えを見張れません: {ex.Message}");
        }
    }

    private static uint OnNotify(IntPtr notify, IntPtr context, uint action, IntPtr eventData, uint eventDataSize)
    {
        if (action is ActionInterfaceArrival or ActionInterfaceRemoval)
        {
            bool arrival = action == ActionInterfaceArrival;
            // CM_NOTIFY_EVENT_DATA: FilterType・Reserved（各 4 バイト）→ ClassGuid（16 バイト）→ SymbolicLink（文字列）
            string? link = null;
            try { if (eventData != IntPtr.Zero && eventDataSize > 24) link = Marshal.PtrToStringUni(eventData + 24); }
            catch { /* 読めなければ、本物のグラボかどうか分からないので数えない */ }
            if (OnEvent(link, arrival, Stopwatch.GetTimestamp()))
                Logger.Info(arrival ? $"グラボが付きました（落ち着くまで GPU を読みません）: {link}" : $"グラボが外れました（GPU を読むのを止めます）: {link}");
        }
        return 0;
    }
}
