#if DEBUG
namespace FileExplorer;

internal static class NetworkDevicesVerification
{
    internal static Task Run(Action<bool, string> check)
    {
        var t0 = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);

        static ScannerDevice Dev(string mac, string ip, DateTimeOffset seen, bool away = false, int missed = 0) =>
            new() { Mac = mac, Ip = ip, FirstSeen = seen, LastSeen = seen, Away = away, Missed = missed };

        // 1. First scan ever is silent and clears flags.
        {
            var s = new ScannerState { Devices = [Dev("02:00:00:00:00:01", "192.0.2.10", t0, away: true, missed: 2)] };
            var c = NetworkDevices.Compare(s, [], ["02:00:00:00:00:01"], null, onlyUnknown: false);
            check(c.Count == 0 && !s.Devices[0].Away && s.Devices[0].Missed == 0,
                "first scan ever emits no changes and resets Away/Missed");
        }

        // 2. A new device joins (both onlyUnknown false and true).
        {
            var d1 = Dev("02:00:00:00:00:01", "192.0.2.10", t0.AddMinutes(10));
            var d2 = Dev("02:00:00:00:00:02", "192.0.2.11", t0.AddMinutes(10));
            var s = new ScannerState { Devices = [d1, d2] };
            var c = NetworkDevices.Compare(s, [d1.Mac], [d1.Mac, d2.Mac], t0, onlyUnknown: true);
            check(c.Count == 1 && c[0].Device == d2 && c[0].Joined,
                "new device reports Joined even when onlyUnknown is true");
        }

        // 3. One missed scan is silent; second missed scan emits Left when onlyUnknown is false.
        {
            var d1 = Dev("02:00:00:00:00:01", "192.0.2.10", t0.AddMinutes(10));
            var d2 = Dev("02:00:00:00:00:02", "192.0.2.11", t0);
            var s = new ScannerState { Devices = [d1, d2] };
            var c1 = NetworkDevices.Compare(s, [d1.Mac, d2.Mac], [d1.Mac], t0, onlyUnknown: false);
            check(c1.Count == 0 && !d2.Away && d2.Missed == 1,
                "first missed scan is silent and increments Missed to 1");
            d1.LastSeen = t0.AddMinutes(20);
            var c2 = NetworkDevices.Compare(s, [d1.Mac, d2.Mac], [d1.Mac], t0.AddMinutes(10), onlyUnknown: false);
            check(c2.Count == 1 && c2[0].Device == d2 && !c2[0].Joined && d2.Away && d2.Missed == 2,
                "second missed scan marks Away and reports Left when onlyUnknown is false");
        }

        // 4. Two missed scans with onlyUnknown true still mark Away but emit no event.
        {
            var d1 = Dev("02:00:00:00:00:01", "192.0.2.10", t0.AddMinutes(10));
            var d2 = Dev("02:00:00:00:00:02", "192.0.2.11", t0);
            var s = new ScannerState { Devices = [d1, d2] };
            NetworkDevices.Compare(s, [d1.Mac, d2.Mac], [d1.Mac], t0, onlyUnknown: true);
            d1.LastSeen = t0.AddMinutes(20);
            var c2 = NetworkDevices.Compare(s, [d1.Mac, d2.Mac], [d1.Mac], t0.AddMinutes(10), onlyUnknown: true);
            check(c2.Count == 0 && d2.Away,
                "second missed scan with onlyUnknown true marks Away silently");
        }

        // 5. A returning device emits Joined only when onlyUnknown is false.
        {
            var d1 = Dev("02:00:00:00:00:01", "192.0.2.10", t0.AddMinutes(30));
            var d2 = Dev("02:00:00:00:00:02", "192.0.2.11", t0.AddMinutes(30), away: true, missed: 2);
            var s = new ScannerState { Devices = [d1, d2] };
            var cFalse = NetworkDevices.Compare(s, [d1.Mac, d2.Mac], [d1.Mac, d2.Mac], t0.AddMinutes(20), onlyUnknown: false);
            check(cFalse.Count == 1 && cFalse[0].Device == d2 && cFalse[0].Joined && !d2.Away && d2.Missed == 0,
                "returning device reports Joined when onlyUnknown is false");

            d2.Away = true; d2.Missed = 2;
            var cTrue = NetworkDevices.Compare(s, [d1.Mac, d2.Mac], [d1.Mac, d2.Mac], t0.AddMinutes(20), onlyUnknown: true);
            check(cTrue.Count == 0 && !d2.Away && d2.Missed == 0,
                "returning device clears Away silently when onlyUnknown is true");
        }

        // 6. Another network is silent in both directions (there and back).
        {
            var home = Dev("02:00:00:00:00:01", "192.0.2.10", t0);
            var office = Dev("02:00:00:00:00:99", "198.51.100.20", t0.AddMinutes(10));
            var s = new ScannerState { Devices = [home, office] };
            var there = NetworkDevices.Compare(s, [home.Mac], [office.Mac], t0, onlyUnknown: false);
            check(there.Count == 0 && home.Away && home.Missed == 0 && !office.Away && office.Missed == 0,
                "moving to another network is silent and marks old devices Away");

            home.LastSeen = t0.AddMinutes(20);
            var back = NetworkDevices.Compare(s, [home.Mac, office.Mac], [home.Mac], t0.AddMinutes(10), onlyUnknown: false);
            check(back.Count == 0 && !home.Away && home.Missed == 0 && office.Away && office.Missed == 0,
                "returning to the original network is also silent");
        }

        // 7. An empty scan changes nothing (no flags, no events).
        {
            var d1 = Dev("02:00:00:00:00:01", "192.0.2.10", t0.AddMinutes(-20), away: false, missed: 1);
            var s = new ScannerState { Devices = [d1] };
            var c = NetworkDevices.Compare(s, [d1.Mac], [], t0, onlyUnknown: false);
            check(c.Count == 0 && !d1.Away && d1.Missed == 1,
                "empty scan changes no flags and emits no events");
        }

        // 8. Legacy file (Away/Missed absent) with an older offline device gives no burst.
        {
            var online = Dev("02:00:00:00:00:01", "192.0.2.10", t0.AddMinutes(10));
            var legacyOffline = Dev("02:00:00:00:00:02", "192.0.2.11", t0.AddMinutes(-30));
            var s = new ScannerState { Devices = [online, legacyOffline] };
            var c = NetworkDevices.Compare(s, [online.Mac, legacyOffline.Mac], [online.Mac], t0, onlyUnknown: false);
            check(c.Count == 0 && legacyOffline.Away && legacyOffline.Missed == 0,
                "legacy offline device becomes Away silently without a burst");
        }

        // 9. MAC comparison is case-insensitive.
        {
            var d1 = Dev("02:aa:bb:cc:dd:ee", "203.0.113.5", t0.AddMinutes(10));
            var s = new ScannerState { Devices = [d1] };
            var c = NetworkDevices.Compare(s, ["02:AA:BB:CC:DD:EE"], ["02:Aa:Bb:Cc:Dd:Ee"], t0, onlyUnknown: false);
            check(c.Count == 0 && !d1.Away && d1.Missed == 0,
                "MAC addresses compare without case");
        }

        return Task.CompletedTask;
    }
}
#endif
