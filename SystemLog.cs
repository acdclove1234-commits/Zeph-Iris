// ==================================================
// SystemLog.cs - Windows のシステムのログを読む（グラフィックスドライバーを入れ直した直後か）
//   ログを読む部品（System.Diagnostics.EventLog）はアプリ本体にだけあるので、Core ではなくここに置く
// Dependencies: .NET 8 (MIT License)
// See CREDITS.txt for full license details.
// ==================================================

using System.Diagnostics.Eventing.Reader;

namespace ProFanController;

internal static class SystemLog
{
    /// <summary>
    /// 直近 window の間に、Windows がグラフィックスドライバーを入れた・入れ直したか
    /// （Microsoft-Windows-UserPnp の 20001 / 20003。新しいものから順に読む）。調べられなければ false
    /// </summary>
    public static bool DisplayDriverInstalledWithin(TimeSpan window)
    {
        try
        {
            long ms = Math.Max(1, (long)window.TotalMilliseconds);
            string xpath = "*[System[Provider[@Name='Microsoft-Windows-UserPnp'] and (EventID=20001 or EventID=20003)"
                + $" and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
            var query = new EventLogQuery("System", PathType.LogName, xpath) { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            for (int i = 0; i < 100 && reader.ReadEvent() is { } rec; i++)
            {
                using (rec)
                {
                    if (DisplayDriverWatch.IsDisplayDriverEvent(rec.Properties.Select(p => p.Value?.ToString()))) return true;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"システムのログを読めません: {ex.Message}");
        }
        return false;
    }
}
