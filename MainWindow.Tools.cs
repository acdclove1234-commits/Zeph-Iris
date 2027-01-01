// ==================================================
// MainWindow.Tools.cs - 診断の画面（自動診断）・冷却テストの画面
// Dependencies: WPF / .NET 8 (MIT License)
// See CREDITS.txt for full license details.
// ==================================================

using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ProFanController.UI;
using ProFanController.UI.Controls;

namespace ProFanController;

public partial class MainWindow
{
    private readonly ObservableCollection<FindingVm> _findings = new();
    private CoolingTestRunner? _test;
    private CoolingTestReport? _lastTestReport;

    // =====================================================================
    // 自動診断
    // =====================================================================

    private void OnRunDiagnosticsClick(object sender, RoutedEventArgs e) => RunDiagnostics();

    private void RunDiagnostics()
    {
        if (_catalog is null) return;
        FlushCommit();
        int minutes = int.TryParse(DiagWindowCombo.SelectedValue as string, out var m) ? m : 120;
        var found = Diagnostics.Run(_history, Config, _controller.EffectiveProfile, _catalog.Temperatures, TimeSpan.FromMinutes(minutes));
        _findings.Clear();
        foreach (var f in found) _findings.Add(new FindingVm { Finding = f });
    }

    private void OnApplyFindingClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: FindingVm vm } || vm.Finding.Apply is null) return;
        string result = vm.Finding.Apply(Config);
        vm.MarkApplied(result);
        WatchConfig();
        ScheduleCommit();
        // 開いているカーブ画面にも反映する
        if (SelectedCurve is { } c) ShowCurve(c);
        UpdateCalibrationPanel();
    }

    // =====================================================================
    // 冷却テスト
    // =====================================================================

    private void OnStartTestClick(object sender, RoutedEventArgs e)
    {
        if (_catalog is null || _test is not null) return;
        if (SetupRunning)
        {
            MessageBox.Show(this, L("自動セットアップが実行中です。終わってから始めてください。"), AppIdentity.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var cpuTemp = SensorNames.CpuTemperature(_catalog.Temperatures)
                      ?? _catalog.Temperatures.FirstOrDefault(t => t.HardwareType.StartsWith("Cpu"));
        if (cpuTemp is null)
        {
            MessageBox.Show(this, L("CPU の温度センサーが見つかりません。"), AppIdentity.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        int minutes = Test5.IsChecked == true ? 5 : Test15.IsChecked == true ? 15 : 10;
        var answer = MessageBox.Show(this,
            L($"約 {minutes + 2} 分かけて冷却テストをします。\n\n") +
            L("・テスト中は CPU が全力で動くため、ファンの音が大きくなります。\n") +
            L($"・CPU 温度が {Config.EmergencyTemperature - 3:F0}°C に達したら自動で負荷を止めます。\n") +
            L("・ほかの重いアプリは閉じておいてください。"),
            L("冷却テスト"), MessageBoxButton.OKCancel, MessageBoxImage.Information);
        if (answer != MessageBoxResult.OK) return;

        var all = _catalog.AllSensors.ToList();
        var power = SensorNames.Find(all, "Cpu", "Power", SensorNames.CpuPower);
        var clocks = all.Where(s => s.HardwareType.StartsWith("Cpu") && s.SensorType == "Clock" && s.Name.Contains("Core") && !s.Name.Contains("Bus")).Select(s => s.Id).ToList();
        var fans = (Config.FindProfile(_controller.EffectiveProfile)?.Fans ?? new()).Select(f => (f.ControlId, f.Name)).ToList();

        _test = new CoolingTestRunner(cpuTemp.Id, power?.Id, clocks, fans, TimeSpan.FromMinutes(minutes), Config.EmergencyTemperature - 3);
        TestChart.Store = _history;
        TestChart.Series = new List<ChartSeries> { new() { Key = cpuTemp.Id, Name = "CPU", Brush = Palette.Series[0] } }
            .Concat(fans.Select((f, i) => new ChartSeries { Key = HistoryStore.RpmKey(f.ControlId), Name = f.Name, IsRpm = true, Brush = Palette.Series[(i + 2) % Palette.Series.Length] }))
            .ToList();
        StartTestButton.Visibility = Visibility.Collapsed;
        CancelTestButton.Visibility = Visibility.Visible;
        StartTuneButton.IsEnabled = false;
        TestResultCard.Visibility = Visibility.Collapsed;
        Logger.Info($"冷却テスト開始（{minutes} 分）");
    }

    private void OnCancelTestClick(object sender, RoutedEventArgs e)
    {
        _test?.Cancel();
        if (_test is not null) FinishTest();
    }

    /// <summary>毎周期: テストを進め、表示を更新する</summary>
    private void UpdateTest(EngineSnapshot s)
    {
        if (_test is null) return;
        _test.OnSnapshot(s);
        TestProgress.Value = Math.Clamp(_test.Progress * 100, 0, 100);
        TestStatus.Text = _test.StatusText;
        TestLive.Text = L($"現在 {_test.LastTemp:F0}°C ／ 最高 {_test.MaxTemp:F0}°C");
        TestChart.Range = (s.Time - _test.StartedAt) + TimeSpan.FromSeconds(10);
        if (TestPage.Visibility == Visibility.Visible) TestChart.Refresh();
        if (_test.Current == CoolingTestRunner.Phase.Done) FinishTest();
    }

    private void FinishTest()
    {
        if (_test is null) return;
        _lastTestReport = _test.Report;
        _test.Dispose();
        _test = null;
        StartTestButton.Visibility = Visibility.Visible;
        CancelTestButton.Visibility = Visibility.Collapsed;
        StartTuneButton.IsEnabled = true;
        TestProgress.Value = 100;
        if (_lastTestReport is null) return;

        TestStatus.Text = _lastTestReport.AbortReason ?? L("完了しました");
        TestVerdict.Text = L($"{_lastTestReport.Verdict}（安定時 {_lastTestReport.SteadyTemp:F0}°C）");
        // 色は温度で決める（判定の文字は画面の言語に訳してあるので、文字では比べない。判定の境目は CoolingTest.Verdict と同じ）
        TestVerdict.Foreground = _lastTestReport.AbortReason is not null ? Palette.Warn : _lastTestReport.SteadyTemp switch
        {
            < 85 => Palette.Ok,
            < 92 => Palette.Warn,
            _ => Palette.Danger,
        };
        TestReportText.Text = _lastTestReport.ToText();
        TestResultCard.Visibility = Visibility.Visible;
        ShowAlert(L($"冷却テストが終わりました: {_lastTestReport.Verdict}"), AlertLevel.Info);
        Logger.Info("冷却テスト終了\n" + _lastTestReport.ToText());
    }

    private void OnSaveReportClick(object sender, RoutedEventArgs e)
    {
        if (_lastTestReport is null) return;
        var dialog = new SaveFileDialog
        {
            Title = L("冷却テストのレポートを保存"),
            Filter = L("テキスト (*.txt)|*.txt"),
            FileName = $"CoolingTest_{_lastTestReport.StartedAt:yyyyMMdd_HHmm}.txt",
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, _lastTestReport.ToText(), new UTF8Encoding(true));
            ShowAlert(L($"レポートを保存しました: {Path.GetFileName(dialog.FileName)}"), AlertLevel.Info);
        }
        catch (Exception ex)
        {
            Logger.Warn($"冷却テストのレポートを保存できません: {ex.Message}");
            MessageBox.Show(this, L($"レポートを保存できませんでした。\n{ex.Message}"), AppIdentity.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>テスト・調整中にアプリを終了するときは、負荷を必ず止める</summary>
    public void StopTestIfRunning()
    {
        _test?.Dispose();
        _tuner?.Dispose();
        _gpuLoad?.Dispose();
    }
}
