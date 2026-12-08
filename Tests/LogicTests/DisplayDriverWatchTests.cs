// グラフィックスドライバーの入れ替え（DisplayDriverWatch）: 入れ替え中は GPU を触らない・落ちた原因がドライバーの入れ直しか
using System.Diagnostics;
using ProFanController;

namespace LogicTests;

public static class DisplayDriverWatchTests
{
    private static long At(long start, double seconds) => start + (long)(seconds * Stopwatch.Frequency);

    private const string Nvidia = @"\\?\PCI#VEN_10DE&DEV_2C05&SUBSYS_143A196E&REV_A1#4&2b6f8a1&0&0008#{5b45201d-f2f2-4f3b-85bb-30ff1f953599}";
    private const string IntelIgpu = @"\\?\PCI#VEN_8086&DEV_A780&SUBSYS_00000000&REV_04#3&11583659&0&10#{5b45201d-f2f2-4f3b-85bb-30ff1f953599}";
    private const string RemoteDisplay = @"\\?\SWD#RemoteDisplayEnum#RdpIdd_IndirectDisplay&SessionId_2#{5b45201d-f2f2-4f3b-85bb-30ff1f953599}";
    private const string VirtualDisplay = @"\\?\ROOT#DISPLAY#0000#{5b45201d-f2f2-4f3b-85bb-30ff1f953599}";

    public static void TestRealGpuOnly()
    {
        T.Check(DisplayDriverWatch.IsRealGpu(Nvidia), "NVIDIA PCI card");
        T.Check(DisplayDriverWatch.IsRealGpu(IntelIgpu), "Intel PCI graphics");
        T.Check(!DisplayDriverWatch.IsRealGpu(RemoteDisplay), "remote desktop display is ignored");
        T.Check(!DisplayDriverWatch.IsRealGpu(VirtualDisplay), "virtual display (ROOT) is ignored");
        T.Check(!DisplayDriverWatch.IsRealGpu(null) && !DisplayDriverWatch.IsRealGpu(""), "unknown path is ignored");
        DisplayDriverWatch.ResetForTest();
        try
        {
            long t0 = Stopwatch.GetTimestamp();
            int g0 = DisplayDriverWatch.Generation;
            T.Check(!DisplayDriverWatch.OnEvent(RemoteDisplay, arrival: false, t0), "remote session ending: not counted");
            T.Check(!DisplayDriverWatch.IsUnsettled(At(t0, 1)) && DisplayDriverWatch.Generation == g0, "GPU keeps being read, nothing reopened");
        }
        finally
        {
            DisplayDriverWatch.ResetForTest();
        }
    }

    public static void TestSettleTiming()
    {
        DisplayDriverWatch.ResetForTest();
        try
        {
            long t0 = Stopwatch.GetTimestamp();
            int g0 = DisplayDriverWatch.Generation;
            T.Check(!DisplayDriverWatch.IsUnsettled(t0), "no event yet: GPU can be read");

            // ドライバーの更新: 外れる → 付く
            DisplayDriverWatch.OnEvent(Nvidia, arrival: false, t0);
            T.Check(DisplayDriverWatch.IsUnsettled(At(t0, 1)), "removed: GPU is not read");
            T.Check(DisplayDriverWatch.IsUnsettled(At(t0, 30)), "still removed after 30 s (new driver not there yet): GPU is not read");
            // ほかのグラボ（内蔵 GPU）が付いても、外れたままの NVIDIA は待ち続ける
            DisplayDriverWatch.OnEvent(IntelIgpu, arrival: true, At(t0, 20));
            T.Check(DisplayDriverWatch.IsUnsettled(At(t0, 40)), "another adapter arriving does not end the wait for the removed card");
            DisplayDriverWatch.OnEvent(Nvidia, arrival: true, At(t0, 41));
            T.Check(DisplayDriverWatch.Generation == g0 + 3, "each event bumps the generation (old handles are stale)");
            T.Check(DisplayDriverWatch.IsUnsettled(At(t0, 41 + DisplayDriverWatch.ReattachSettleSeconds - 0.5)), "just after the card came back: still waiting");
            T.Check(!DisplayDriverWatch.IsUnsettled(At(t0, 41 + DisplayDriverWatch.ReattachSettleSeconds + 0.5)), "settled after the quiet time");

            // グラボが外れたまま戻らない（無効にしたなど）: いつまでも止めたままにはしない
            DisplayDriverWatch.ResetForTest();
            DisplayDriverWatch.OnEvent(Nvidia, arrival: false, t0);
            T.Check(!DisplayDriverWatch.IsUnsettled(At(t0, DisplayDriverWatch.MaxRemovedSeconds + 1)), "gives up waiting for a card that never comes back");

            // ほかのグラボが付いただけ（外れていない）: 短く待つ
            DisplayDriverWatch.ResetForTest();
            DisplayDriverWatch.OnEvent(IntelIgpu, arrival: true, t0);
            T.Check(DisplayDriverWatch.IsUnsettled(At(t0, DisplayDriverWatch.SettleSeconds - 0.5)), "a plain arrival waits a little");
            T.Check(!DisplayDriverWatch.IsUnsettled(At(t0, DisplayDriverWatch.SettleSeconds + 0.5)), "a plain arrival settles after the short wait");
        }
        finally
        {
            DisplayDriverWatch.ResetForTest();
        }
    }

    /// <summary>起動してから入れ替わったら、落ち着いたあとも GPU は使わない（アプリを起動し直すまで）。起動前の入れ替えは数えない</summary>
    public static void TestChangedSinceStart()
    {
        DisplayDriverWatch.ResetForTest();
        try
        {
            long t0 = Stopwatch.GetTimestamp();
            T.Check(!DisplayDriverWatch.ChangedSinceStart, "no start mark yet (tests, watchdog): never true");
            DisplayDriverWatch.AssumeRecentChange();   // 落ちて起動し直したとき: 起動の前に入れ替わっていたかもしれない
            DisplayDriverWatch.MarkStart();
            T.Check(!DisplayDriverWatch.ChangedSinceStart, "a change before start does not ask for a restart");
            DisplayDriverWatch.OnEvent(RemoteDisplay, arrival: true, t0);
            T.Check(!DisplayDriverWatch.ChangedSinceStart, "a virtual display does not ask for a restart");
            DisplayDriverWatch.OnEvent(Nvidia, arrival: false, t0);
            T.Check(DisplayDriverWatch.ChangedSinceStart, "the card's driver changed after start: restart once settled");
        }
        finally
        {
            DisplayDriverWatch.ResetForTest();
        }
    }

    /// <summary>内蔵 GPU（Intel）のドライバーが入れ替わっても、NVIDIA のグラボは読み続ける（ファンも止めない）</summary>
    public static void TestHoldsOnlyThatVendor()
    {
        DisplayDriverWatch.ResetForTest();
        try
        {
            long t0 = Stopwatch.GetTimestamp();
            DisplayDriverWatch.MarkStart();
            DisplayDriverWatch.OnEvent(IntelIgpu, arrival: false, t0);
            T.Check(DisplayDriverWatch.IsHeld(DisplayDriverWatch.Intel, At(t0, 1)), "Intel is held while its driver is replaced");
            T.Check(!DisplayDriverWatch.IsHeld(DisplayDriverWatch.Nvidia, At(t0, 1)), "NVIDIA keeps being read");
            T.Check(HardwareHub.VendorOf("/gpu-nvidia/0/control/0") == DisplayDriverWatch.Nvidia
                    && HardwareHub.VendorOf("/gpu-intel/0/control/0") == DisplayDriverWatch.Intel
                    && HardwareHub.VendorOf("/lpc/nct6686d/0/control/1") is null, "fan controls map to their GPU maker; board fans to none");
            int g = DisplayDriverWatch.VendorGeneration(DisplayDriverWatch.Nvidia);
            DisplayDriverWatch.OnEvent(IntelIgpu, arrival: true, At(t0, 2));
            T.Check(DisplayDriverWatch.VendorGeneration(DisplayDriverWatch.Nvidia) == g, "an Intel change does not make NVIDIA handles stale");
            T.Check(DisplayDriverWatch.IsHeld(DisplayDriverWatch.Intel, At(t0, 100)), "Intel stays held after settling, until the app restarts");
        }
        finally
        {
            DisplayDriverWatch.ResetForTest();
        }
    }

    public static void TestDisplayDriverEvent()
    {
        T.Check(DisplayDriverWatch.IsDisplayDriverEvent(new[] { "PCI\\VEN_10DE&DEV_2C05", "nvlddmkm", "0x0" }), "NVIDIA kernel driver");
        T.Check(DisplayDriverWatch.IsDisplayDriverEvent(new[] { "NVDisplay.ContainerLocalSystem" }), "NVIDIA display container");
        T.Check(DisplayDriverWatch.IsDisplayDriverEvent(new[] { "amdkmdag" }), "AMD");
        T.Check(DisplayDriverWatch.IsDisplayDriverEvent(new[] { "igfxn" }), "Intel");
        T.Check(DisplayDriverWatch.IsDisplayDriverEvent(new[] { "oem42.inf", "{4d36e968-e325-11ce-bfc1-08002be10318}" }), "driver install log with the Display class");
        T.Check(!DisplayDriverWatch.IsDisplayDriverEvent(new[] { "USB\\VID_046D", "usbccgp", null }), "a USB device is not a graphics driver");
        T.Check(!DisplayDriverWatch.IsDisplayDriverEvent(Array.Empty<string?>()), "no fields");
    }

    /// <summary>入れ替え中は、グラボの LED に書かない（失敗に数えて OpenRGB に切り替えてしまわない）。落ち着いたら書く</summary>
    public static void TestPnyWaitsForDriver()
    {
        DisplayDriverWatch.ResetForTest();
        try
        {
            var bus = new CountingBus();
            var gpu = new PnyEpicXGpu(bus, "test");
            var frame = Enumerable.Repeat(new Rgb(10, 20, 30), PnyEpicXEncoder.LedCount).ToArray();
            DisplayDriverWatch.OnEvent(Nvidia, arrival: false, Stopwatch.GetTimestamp());
            for (int i = 0; i < PnyEpicXGpu.FallbackAfterFailures + 2; i++)
            {
                gpu.Submit(frame);
                T.Check(gpu.Flush(2000), "frame handled in time");
            }
            T.Check(bus.Writes == 0, "no I2C writes while the driver is being replaced");
            T.Check(!gpu.Faulted, "waiting for the driver is not counted as failures");

            DisplayDriverWatch.ResetForTest();
            gpu.Submit(frame);
            T.Check(gpu.Flush(2000), "frame written in time");
            T.Check(bus.Writes > 0, "writes again once the driver has settled");
        }
        finally
        {
            DisplayDriverWatch.ResetForTest();
        }
    }

    private sealed class CountingBus : II2cBlockWriter
    {
        public int Writes;
        public bool WriteBlock(byte register, ReadOnlySpan<byte> data)
        {
            Writes++;
            return true;
        }
    }
}
