// HOST-05 (docs/DOWNLOADS-HOSTS.md): a host's CAPTCHA in a web view, for the user to answer. The provider's own box is shown at the
// address of the host's page, because its key works only there; the page itself is not loaded, only the box and what it needs.
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace FileExplorer.Preview;

internal sealed class CaptchaPage : IDisposable
{
    const int LongestAnswer = 16384;
    readonly CaptchaAsk ask;
    readonly Action<string> answered, failed, stage;
    readonly string address, html;
    readonly CancellationTokenSource closed = new();
    readonly TaskCompletionSource exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    CoreWebView2Environment environment;
    Stream response;
    string profile;
    bool started, first = true, served;

    internal WebView2 View { get; } = new() { DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x16, 0x1B, 0x24) };

    /// stage: "asked" when Cloudflare's check wants a click, "trouble" when it did not go through, "question" and "box" as a picture question opens and closes.
    internal CaptchaPage(CaptchaAsk ask, Action<string> answered, Action<string> failed, Action<string> stage = null)
    {
        this.ask = ask; this.answered = answered; this.failed = failed; this.stage = stage;
        address = Address(ask.Page);
        html = Html(ask);
        System.Windows.Automation.AutomationProperties.SetName(View, "CAPTCHA of " + ask.Host);
    }

    /// What it is opened at: the host's page without its fragment, or null when that is no web address.
    internal static string Address(string page) =>
        Uri.TryCreate(page, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0 ? uri.GetLeftPart(UriPartial.Query) : null;

    static readonly string[] Google = ["https://www.google.com", "https://www.gstatic.com", "https://www.recaptcha.net"],
        HCaptcha = ["https://hcaptcha.com", "https://*.hcaptcha.com"], Cloudflare = ["https://challenges.cloudflare.com"];
    static string[] Sites(string kind) => kind switch { "hcaptcha" => HCaptcha, "turnstile" => Cloudflare, "recaptcha2" or "recaptcha3" => Google, _ => null };

    /// The page with the provider's box, or null for a CAPTCHA that cannot be shown this way.
    internal static string Html(CaptchaAsk ask)
    {
        if (Sites(ask.Kind) == null || ask.SiteKey is not { } key || !Regex.IsMatch(key, @"\A[\w.\-]{4,200}\z", RegexOptions.CultureInvariant) || Address(ask.Page) == null) return null;
        string action = ask.Action is { } a && Regex.IsMatch(a, @"\A[\w/\-]{1,100}\z", RegexOptions.CultureInvariant) ? a : "";
        // A box without anything to click still waits for the user: nothing is answered before Continue is pressed.
        bool button = ask.Invisible || ask.Kind == "recaptcha3";
        string size = ask.Invisible ? " data-size=\"invisible\"" : "", go = button ? "<button id=\"go\" disabled>Continue</button>" : "";
        var (script, box, run) = ask.Kind switch
        {
            "recaptcha3" => ($"https://www.google.com/recaptcha/api.js?onload=ready&render={key}", "", $"grecaptcha.execute({JsonSerializer.Serialize(key)}, {{ action: {JsonSerializer.Serialize(action.Length > 0 ? action : "submit")} }}).then(done, failed)"),
            "recaptcha2" => ("https://www.google.com/recaptcha/api.js?onload=ready", $"<div class=\"g-recaptcha\" data-sitekey=\"{key}\" data-theme=\"dark\" data-callback=\"done\"{size}></div>", "grecaptcha.execute()"),
            "hcaptcha" => ("https://js.hcaptcha.com/1/api.js?onload=ready", $"<div class=\"h-captcha\" data-sitekey=\"{key}\" data-theme=\"dark\" data-callback=\"done\"{size}></div>", "hcaptcha.execute()"),
            _ => ("https://challenges.cloudflare.com/turnstile/v0/api.js?onload=ready", $"<div class=\"cf-turnstile\" data-sitekey=\"{key}\" data-theme=\"dark\" data-callback=\"done\" data-before-interactive-callback=\"asked\" data-error-callback=\"trouble\"{(action.Length > 0 ? $" data-action=\"{WebUtility.HtmlEncode(action)}\"" : "")}{(ask.Invisible ? " data-execution=\"execute\"" : "")}></div>", "turnstile.execute('.cf-turnstile')"),
        };
        return $$"""
            <!doctype html><html><head><meta charset="utf-8"><title>CAPTCHA</title><style>
            html{color-scheme:dark}body{margin:12px;background:#161B24;color:#E8EEF6;font:13px "Segoe UI",sans-serif}
            button{padding:8px 18px;border:1px solid #3A4456;border-radius:6px;background:#243040;color:inherit;font:inherit}button:disabled{opacity:.5}
            </style><script>
            function done(token){ if (token) chrome.webview.postMessage("token:" + token); }
            function failed(){ chrome.webview.postMessage("failed"); }
            function asked(){ chrome.webview.postMessage("asked"); }
            function trouble(){ chrome.webview.postMessage("trouble"); }
            var shown = "box";
            // The providers put a picture question in a frame of its own beside the box; the badge of an invisible one is none.
            setInterval(function(){
              var open = Array.prototype.some.call(document.querySelectorAll("iframe"), function(f){
                if (f.closest(".g-recaptcha,.h-captcha,.cf-turnstile,.grecaptcha-badge")) return false;
                var r = f.getBoundingClientRect();
                return getComputedStyle(f).visibility === "visible" && r.width > 50 && r.height > 50 && r.bottom > 0 && r.right > 0;
              });
              var now = open ? "question" : "box";
              if (now !== shown) chrome.webview.postMessage(shown = now);
            }, 200);
            function ready(){ var b = document.getElementById("go"); if (b) { b.disabled = false; b.onclick = function(){ b.disabled = true; {{run}}; }; } }
            </script></head><body>{{box}}{{go}}<script src="{{script}}" async defer onerror="failed()"></script></body></html>
            """;
    }

    internal async Task OpenAsync()
    {
        try
        {
            if (html == null) { failed("Pathweft cannot show this kind of CAPTCHA."); return; }
            if (!View.IsLoaded)
            {
                var attached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                View.Loaded += (_, _) => attached.TrySetResult();
                await attached.Task.WaitAsync(closed.Token);
            }
            profile = Path.Combine(DataFolder.Cache, "captcha", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);
            environment = await CoreWebView2Environment.CreateAsync(null, profile, new() { AllowSingleSignOnUsingOSPrimaryAccount = false });
            environment.BrowserProcessExited += (_, _) => exited.TrySetResult();
            if (closed.IsCancellationRequested) return;
            await View.EnsureCoreWebView2Async(environment);
            started = true;
            if (closed.IsCancellationRequested) return;
            var core = View.CoreWebView2; var settings = core.Settings;
            settings.AreHostObjectsAllowed = false; settings.AreDefaultScriptDialogsEnabled = false; settings.AreDevToolsEnabled = false; settings.IsStatusBarEnabled = false;
            settings.AreDefaultContextMenusEnabled = false; settings.AreBrowserAcceleratorKeysEnabled = false; settings.IsPasswordAutosaveEnabled = false; settings.IsGeneralAutofillEnabled = false;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Document);
            // The first document asked for is its own page, however the browser writes the address: the host's page never loads here.
            core.WebResourceRequested += (_, e) => { if (served) return; served = true; e.Response = Page(); };
            core.NavigationCompleted += (_, _) => { if (served || closed.IsCancellationRequested) return; core.Stop(); failed("The CAPTCHA could not be shown."); };
            core.NavigationStarting += (_, e) => { e.Cancel = !first; first = false; }; // only its own page, once
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.ProcessFailed += (_, e) => { if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited && !closed.IsCancellationRequested) failed("The web view stopped."); };
            core.WebMessageReceived += (_, e) => Take(e.TryGetWebMessageAsString());
            core.Navigate(address);
        }
        catch (WebView2RuntimeNotFoundException) { failed("CAPTCHAs need the Microsoft Edge WebView2 Runtime."); }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or InvalidOperationException) { if (!closed.IsCancellationRequested) failed("The CAPTCHA could not be shown: " + ex.Message); }
    }

    void Take(string message)
    {
        if (closed.IsCancellationRequested || message == null) return;
        if (message.StartsWith("token:", StringComparison.Ordinal) && message.Length is > 6 and < LongestAnswer) answered(message[6..]);
        else if (message == "failed") failed("The CAPTCHA could not be loaded.");
        else if (message is "asked" or "trouble" or "question" or "box") stage?.Invoke(message);
    }

    CoreWebView2WebResourceResponse Page()
    {
        string sites = string.Join(' ', Sites(ask.Kind));
        response?.Dispose();
        response = new MemoryStream(Encoding.UTF8.GetBytes(html), false);
        return environment.CreateWebResourceResponse(response, 200, "OK", "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\n" +
            $"Content-Security-Policy: default-src 'none'; script-src 'unsafe-inline' {sites}; frame-src {sites}; connect-src {sites}; img-src data: {sites}; font-src {sites}; style-src 'unsafe-inline' {sites}; worker-src blob: {sites}; base-uri 'none'; form-action 'none'\r\n");
    }

    public void Dispose()
    {
        if (closed.IsCancellationRequested) return;
        closed.Cancel();
        View.Dispose();
        _ = CleanAsync();
    }

    async Task CleanAsync()
    {
        if (started) await exited.Task;
        response?.Dispose();
        if (profile != null) await Task.Run(() => { try { Directory.Delete(profile, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } });
    }
}
