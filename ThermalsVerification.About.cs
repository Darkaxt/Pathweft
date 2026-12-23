#if DEBUG
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using FileExplorer.Thermals;
using Microsoft.Win32;

namespace FileExplorer;

public partial class MainWindow
{
    sealed class FakeWarrantyHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        internal int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(responder(request));
        }
    }

    internal async Task VerifyAboutAndHwinfo237Async(Action<bool, string> check)
    {
        // LN-24: About this laptop hides serial until Show is pressed
        var prevMachine = LenovoMachine.ForVerification;
        LenovoMachine.ForVerification = new("LENOVO", "Test Laptop", "82XX", "ZZCN10WW", "2025-01-01");
        try
        {
            int serialReads = 0;
            var about = new LaptopAbout { SerialReaderForVerification = () => { serialReads++; return "FAKE-SN-001"; } };
            check(serialReads == 0 && about.SerialTextForVerification == "Hidden",
                "LN-24 About section does not read serial number until Show is pressed");

            await about.ShowSerialForVerificationAsync();
            check(serialReads == 1 && about.SerialTextForVerification == "FAKE-SN-001",
                "LN-24 Show reveals serial number on demand");

            // LN-24: nothing sent before the warranty question is accepted
            var cancelHandler = new FakeWarrantyHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
            about.WarrantyHandlerForVerification = cancelHandler;
            about.ChooseForVerification = (_, _, _) => 1; // Cancel
            await about.CheckWarrantyForVerificationAsync();
            check(cancelHandler.Requests == 0, "LN-24 cancelling warranty prompt sends nothing");

            // LN-24: warranty found, not found, no connection, redirect elsewhere
            var foundHandler = new FakeWarrantyHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"code\":0,\"data\":{\"baseWarranties\":[{\"startDate\":\"2025-01-01\",\"endDate\":\"2027-01-01\"}]}}", Encoding.UTF8, "application/json"),
            });
            about.WarrantyHandlerForVerification = foundHandler;
            about.ChooseForVerification = (_, _, _) => 0; // Accept
            about.ChinaForVerification = false;
            await about.CheckWarrantyForVerificationAsync();
            string settingsText = File.Exists(ThermalsSettings.FilePath) ? File.ReadAllText(ThermalsSettings.FilePath) : "";
            check(foundHandler.Requests == 1 && about.WarrantyTextForVerification.Contains("2025-01-01") && !settingsText.Contains("FAKE-SN-001"),
                "LN-24 warranty found shows dates and never writes serial number to settings");
            RenderThemeCaptures(about, 560, 330, "laptop-about");

            var notFound = await LenovoWarranty.LookupAsync("FAKE-SN-001", "82XX", false,
                new FakeWarrantyHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"code\":1}", Encoding.UTF8, "application/json") }));
            check(notFound.Outcome == WarrantyOutcome.NotFound, "LN-24 warranty not found returns NotFound");

            var noConn = await LenovoWarranty.LookupAsync("FAKE-SN-001", "82XX", false,
                new FakeWarrantyHandler(_ => throw new HttpRequestException("offline")));
            check(noConn.Outcome == WarrantyOutcome.NoConnection, "LN-24 warranty connection error returns NoConnection");

            var redir = await LenovoWarranty.LookupAsync("FAKE-SN-001", "82XX", false,
                new FakeWarrantyHandler(_ =>
                {
                    var r = new HttpResponseMessage(HttpStatusCode.Redirect);
                    r.Headers.Location = new Uri("https://other.example/steal");
                    return r;
                }));
            check(redir.Outcome == WarrantyOutcome.MissingAnswer, "LN-24 warranty redirect to another host is refused");

            var shape = await LenovoWarranty.LookupAsync("FAKE-SN-001", "82XX", false,
                new FakeWarrantyHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"code\":0,\"data\":\"none\"}", Encoding.UTF8, "application/json") }));
            check(shape.Outcome == WarrantyOutcome.MissingAnswer && LenovoWarranty.IsChineseMachine("Legion Y9000P") && !LenovoWarranty.IsChineseMachine("Legion Test 16ABC8"),
                "LN-24 an answer of another shape is said to be unreadable; China's service is only for the models sold there");

            Uri opened = null;
            about.OpenUrlForVerification = u => opened = u;
            about.OpenSupportForVerification();
            check(opened != null && opened.Host == LenovoWarranty.GlobalHost && opened.AbsoluteUri.Contains("82XX"),
                "LN-24 Open support page uses locally built Lenovo URL");
        }
        finally
        {
            LenovoMachine.ForVerification = prevMachine;
        }

        // LN-25: HWiNFO publisher under fake registry root
        string testRoot = @"Software\Pathweft\Tests\" + Guid.NewGuid().ToString("N");
        try
        {
            using var pub = new HwinfoPublisher(testRoot);
            var fans = new[] { new HardwareFan("CPU Fan", 2400), new HardwareFan("GPU Fan", 2800) };

            // Root absent -> writes nothing
            pub.Update(1000, true, fans, 33.5);
            using (var absent = Registry.CurrentUser.OpenSubKey(pub.GroupKeyPath))
                check(absent == null, "LN-25 HWiNFO writes nothing when root key does not exist");

            // Create fake root + sibling custom sensor
            using (var r = Registry.CurrentUser.CreateSubKey($@"{testRoot}\Sensors\Custom\OtherTool"))
                r?.SetValue("Name", "KeepMe");

            pub.Update(3000, true, fans, 33.5);
            using (var fan0 = Registry.CurrentUser.OpenSubKey($@"{pub.GroupKeyPath}\Fan0"))
            using (var temp0 = Registry.CurrentUser.OpenSubKey($@"{pub.GroupKeyPath}\Temp0"))
                check(Equals(fan0?.GetValue("Value"), 2400) && Equals(temp0?.GetValue("Value"), "33.5"),
                    "LN-25 HWiNFO writes fan speed and battery temperature under Pathweft key");

            // A fan that went away does not stay with its last value
            pub.Update(4000, true, fans[..1], 33.5);
            using (var fan1 = Registry.CurrentUser.OpenSubKey($@"{pub.GroupKeyPath}\Fan1"))
            using (var fan0 = Registry.CurrentUser.OpenSubKey($@"{pub.GroupKeyPath}\Fan0"))
                check(fan1 == null && Equals(fan0?.GetValue("Name"), "CPU Fan"), "LN-25 a fan that is gone is removed from HWiNFO's sensors");

            // Switch off -> deletes Pathweft key only, keeps sibling
            pub.Update(5000, false, fans, 33.5);
            using (var gone = Registry.CurrentUser.OpenSubKey(pub.GroupKeyPath))
            using (var kept = Registry.CurrentUser.OpenSubKey($@"{testRoot}\Sensors\Custom\OtherTool"))
                check(gone == null && kept != null, "LN-25 switching off removes only Pathweft key");

            // Leftover after crash -> next start Clear() removes it
            using (var leftover = Registry.CurrentUser.CreateSubKey($@"{pub.GroupKeyPath}\Temp0"))
                leftover?.SetValue("Value", "40.0");
            using (var nextStart = new HwinfoPublisher(testRoot))
                nextStart.Clear();
            using (var cleared = Registry.CurrentUser.OpenSubKey(pub.GroupKeyPath))
            using (var kept2 = Registry.CurrentUser.OpenSubKey($@"{testRoot}\Sensors\Custom\OtherTool"))
                check(cleared == null && kept2 != null, "LN-25 next start after crash clears leftover Pathweft key only");
        }
        finally
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(testRoot, throwOnMissingSubKey: false); } catch { }
        }
    }
}
#endif
