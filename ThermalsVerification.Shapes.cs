#if DEBUG
using System.Windows;
using FileExplorer.Thermals;

namespace FileExplorer;

public partial class MainWindow
{
    // THERM-57: schematic component shapes, drive bus mapping, geometry caching and rotor animation.
    static void VerifyShapes57(ComponentsMap liveMap, Action<bool, string> check)
    {
        // 1. Every shape builds frozen geometry inside its target size at small and large scales, and caches per (shape, size).
        bool shapesOk = true, cachedOk = true;
        foreach (ComponentShapes.ShapeKind kind in Enum.GetValues<ComponentShapes.ShapeKind>())
        {
            foreach (var size in new[] { new Size(32, 32), new Size(300, 50), new Size(500, 150) })
            {
                var a = ComponentShapes.Get(kind, size);
                var b = ComponentShapes.Get(kind, size);
                bool frozen = (a.Body?.IsFrozen ?? true) && (a.Outline?.IsFrozen ?? true) && (a.Detail?.IsFrozen ?? true);
                bool hasGeo = a.Body != null && !a.Body.Bounds.IsEmpty && a.Outline != null && !a.Outline.Bounds.IsEmpty;
                bool fits = kind == ComponentShapes.ShapeKind.FanRotor
                    ? a.Outline.Bounds.Width <= size.Width + 1 && a.Outline.Bounds.Height <= size.Height + 1
                    : a.Body.Bounds.Width <= size.Width + 1 && a.Body.Bounds.Height <= size.Height + 1;
                if (!frozen || !hasGeo || !fits) shapesOk = false;
                if (!ReferenceEquals(a, b)) cachedOk = false;
            }
        }
        check(shapesOk && cachedOk, "THERM-57 every schematic shape builds frozen geometry inside its area at small and large sizes and caches per (shape, size)");

        // 2. Drive bus mapping in the hardware service and shape selection on the map.
        bool busOk = Pathweft.Hardware.DiskIdentity.BusName(17) == "nvme"
            && Pathweft.Hardware.DiskIdentity.BusName(11) == "sata"
            && Pathweft.Hardware.DiskIdentity.BusName(3) == "sata"
            && Pathweft.Hardware.DiskIdentity.BusName(7) == "usb"
            && Pathweft.Hardware.DiskIdentity.BusName(8) == null
            && Pathweft.Hardware.DiskIdentity.BusName(0) == null
            && ComponentShapes.DriveShape("nvme", true) == ComponentShapes.ShapeKind.M2
            && ComponentShapes.DriveShape("nvme", false) == ComponentShapes.ShapeKind.M2Plain
            && ComponentShapes.DriveShape("sata", true) == ComponentShapes.ShapeKind.SataEnclosure
            && ComponentShapes.DriveShape("usb", true) == ComponentShapes.ShapeKind.UsbEnclosure
            && ComponentShapes.DriveShape(null, true) == ComponentShapes.ShapeKind.M2;
        check(busOk, "THERM-57 STORAGE_BUS_TYPE maps NVMe/SATA/ATA/USB and RAID/unknown to null, and each bus picks its drive shape");

        // 3. Rotor animation: advances with RPM without re-rendering the map; stops when animations are off, hidden, or at 0 RPM.
        var prevAnim = liveMap.AnimationsEnabledForVerification;
        try
        {
            liveMap.AnimationsEnabledForVerification = () => true;
            liveMap.RefreshAnimationForVerification();
            bool runningOn = liveMap.RotorCountForVerification > 0 && liveMap.IsAnimatingForVerification;
            int rendersBefore = liveMap.OnRenderCountForVerification;
            double angleBefore = liveMap.RotorAngleForVerification("part_fan|CPU fan");
            liveMap.StepRotorsForVerification(0.25);
            double angleAfter = liveMap.RotorAngleForVerification("part_fan|CPU fan");
            bool advanced = angleAfter > angleBefore && liveMap.OnRenderCountForVerification == rendersBefore;

            liveMap.AnimationsEnabledForVerification = () => false;
            liveMap.RefreshAnimationForVerification();
            bool stoppedOff = !liveMap.IsAnimatingForVerification;
            liveMap.StepRotorsForVerification(0.25);
            bool stillOff = Math.Abs(liveMap.RotorAngleForVerification("part_fan|CPU fan") - angleAfter) < 1e-6;

            liveMap.AnimationsEnabledForVerification = () => true;
            liveMap.Visibility = Visibility.Hidden;
            bool stoppedHidden = !liveMap.IsAnimatingForVerification;
            liveMap.Visibility = Visibility.Visible;

            // A 0-RPM fan does not animate.
            var idle = new ComponentsMap { AnimationsEnabledForVerification = () => true };
            idle.Measure(new Size(600, 360)); idle.Arrange(new Rect(0, 0, 600, 360));
            idle.Set(new HardwareSnapshot(DateTimeOffset.UtcNow, HardwareReading.Empty with { Fans = [new HardwareFan("Test fan", 0, 5000)] }, null, null, null, null, false), null);
            bool stoppedZero = !idle.IsAnimatingForVerification;

            check(runningOn && advanced && stoppedOff && stillOff && stoppedHidden && stoppedZero,
                $"THERM-57 rotors advance with RPM without re-rendering the map and stop with animations off, hidden or at 0 RPM (on={runningOn}, adv={advanced}, off={stoppedOff}/{stillOff}, hidden={stoppedHidden}, zero={stoppedZero})");
        }
        finally
        {
            liveMap.Visibility = Visibility.Visible;
            liveMap.AnimationsEnabledForVerification = prevAnim;
            liveMap.RefreshAnimationForVerification();
        }
    }
}
#endif
