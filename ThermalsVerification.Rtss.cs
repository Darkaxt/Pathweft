#if DEBUG
using System.IO.MemoryMappedFiles;
using System.Text;
using FileExplorer.Thermals;

namespace FileExplorer;

public partial class MainWindow
{
    static void VerifyRtss48(Action<bool, string> check)
    {
        string name = "Pathweft-RTSS-fixture-" + Guid.NewGuid().ToString("N");
        const int size = 300000, start = 40, count = 4, last = start + 3 * size;
        using var writer = new RtssPublisher(name);
        var enabled = ThermalsSettings.Read() with { Rtss = true, RtssInterval = 250, RtssCustom = false };
        writer.Update(0, enabled, 0); // mapping doesn't exist yet
        using var map = MemoryMappedFile.CreateNew(name, start + size * count);
        using var view = map.CreateViewAccessor();
        view.Write(0, 0x52545353u); view.Write(4, 0x00020014u);
        view.Write(20, size); view.Write(24, start); view.Write(28, count);
        Put(start + 256, "Reserved"); Put(start + size + 256, "Foreign"); Put(start + 2 * size + 256, "Pathweft");
        writer.Update(RtssPublisher.BackoffMs - 1, enabled, 0);
        check(view.ReadInt32(32) == 0, "THERM-48 absence is quiet and a newly created mapping waits out backoff");
        int when = RtssPublisher.BackoffMs;
        foreach (var (offset, bad, good) in new[] { (0, 0, 0x52545353), (4, 0x00010000, 0x00020014), (4, 0x00030000, 0x00020014), (4, -1, 0x00020014), (20, 511, size), (28, 99, count) })
        {
            view.Write(offset, bad);
            writer.Update(when, enabled, 0);
            when += RtssPublisher.BackoffMs;
            view.Write(offset, good);
        }
        check(view.ReadInt32(32) == 0 && Text(start + 2 * size + 256) == "Pathweft", "THERM-48 audit 186: invalid signature, unsupported major versions, entry size and array bounds leave slots unchanged");
        view.Write(36, 5);
        writer.Update(when, enabled, 0);
        check(view.ReadInt32(36) == 5 && view.ReadInt32(32) == 0 && writer.State != RtssPublisher.RtssState.Busy, "THERM-48 busy RTSS mapping is left alone");
        view.Write(36, 4);
        when += RtssPublisher.BusyMs; // a moment later, not after the long wait
        writer.Update(when, enabled, 0);
        const string zero = "<C><S>Cooler Fan: 0 RPM";
        check(Text(last) == zero && Text(last + 512) == zero && Text(last + 266752) == zero && Text(last + 256) == "Pathweft"
            && Text(start + 256) == "Reserved" && Text(start + size + 256) == "Foreign" && Text(start + 2 * size + 256) == ""
            && view.ReadInt32(36) == 4 && view.ReadInt32(32) == 1, "THERM-48 writes highest entry and both extended fields, preserving foreign/slot zero and removing duplicate ownership");
        var custom = enabled with { RtssCustom = true, RtssX = -31, RtssY = 2 };
        writer.Update(when + 249, custom, 1111);
        check(Text(last) == zero, "THERM-48 refresh is not early");
        writer.Update(when + 250, custom, 1111);
        check(Text(last) == "<P=-31,2><C><S>Cooler Fan: 1111 RPM", "THERM-48 refresh includes exact custom position prefix");
        writer.Update(when + 251, custom, null);
        bool disconnected = Text(last + 256) == "";
        writer.Update(when + 252, custom, 5);
        view.Write(36, 5);
        var disabled = custom with { Rtss = false };
        writer.Update(when + 253, disabled, 5);
        bool pending = writer.ReleasePending && Text(last + 256) == "Pathweft";
        view.Write(36, 4);
        writer.Update(when + 503, disabled, 5);
        check(disconnected && pending && !writer.ReleasePending && Text(last + 256) == "" && Text(start + size + 256) == "Foreign",
            "THERM-48 audit 185: disable defers a busy clear and retries once free, without clearing foreign entries");
        Put(last + 256, "Pathweft");
        using var fresh = new RtssPublisher(name);
        fresh.Update(0, enabled, null);
        check(Text(last + 256) == "" && Text(start + size + 256) == "Foreign",
            "THERM-48 audit 185: a fresh publisher with no reading clears stale Pathweft entries only");

        void Put(int at, string text) { byte[] bytes = Encoding.ASCII.GetBytes(text + '\0'); view.WriteArray(at, bytes, 0, bytes.Length); }
        string Text(int at) { byte[] bytes = new byte[256]; view.ReadArray(at, bytes, 0, bytes.Length); return Encoding.ASCII.GetString(bytes, 0, Array.IndexOf(bytes, (byte)0)); }
    }
}
#endif
