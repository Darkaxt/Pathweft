using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace FileExplorer;

// F4 editor: Monaco (VS Code's editor) in WebView2, one window with a tab per file. Editor\editor.html
// does the editing, the tabs and the status bar; this window reads, writes and watches the files, keeps
// each one's encoding, asks before losing changes, and remembers the open files and the settings.
public sealed class EditorWindow : Window
{
    const string Host = "pathweft.editor";
    const long MaxBytes = 20 * 1024 * 1024; // Monaco copes, but past this it's a log, not something to edit
    static readonly string EditorDir = Path.Combine(AppContext.BaseDirectory, "Editor");
    static string StateFile => Path.Combine(Settings.Dir, "editor.json");
    static Task<CoreWebView2Environment> env;
    static EditorWindow instance;
    internal static bool HasOpenWindow=>instance!=null;

    // What Enter opens in the editor (Settings → "Open code and text files in the Pathweft editor"):
    // every extension Monaco colours, plus plain-text formats it shows uncoloured. F4 opens anything.
    static readonly HashSet<string> TextExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".text", ".log", ".md", ".markdown", ".mdx", ".rst", ".csv", ".tsv", ".nfo", ".diz", ".srt", ".vtt", ".sub",
        ".json", ".jsonc", ".json5", ".jsonl", ".geojson", ".webmanifest", ".har", ".ipynb",
        ".xml", ".xsd", ".xsl", ".xslt", ".xaml", ".axaml", ".svg", ".plist", ".resx", ".config", ".manifest", ".nuspec",
        ".csproj", ".vbproj", ".fsproj", ".vcxproj", ".props", ".targets", ".sln", ".slnx", ".wxs",
        ".yaml", ".yml", ".toml", ".ini", ".cfg", ".conf", ".cnf", ".properties", ".env", ".editorconfig", ".gitignore",
        ".gitattributes", ".gitmodules", ".dockerignore", ".npmrc", ".prettierrc", ".eslintrc", ".babelrc", ".reg", ".inf", ".lock",
        ".html", ".htm", ".xhtml", ".shtml", ".css", ".scss", ".sass", ".less", ".styl",
        ".js", ".mjs", ".cjs", ".jsx", ".ts", ".mts", ".cts", ".tsx", ".vue", ".svelte", ".astro",
        ".php", ".phtml", ".twig", ".blade", ".hbs", ".handlebars", ".mustache", ".liquid", ".pug", ".jade", ".ejs", ".cshtml", ".razor",
        ".py", ".pyw", ".pyi", ".rb", ".erb", ".pl", ".pm", ".lua", ".r", ".jl", ".tcl", ".dart", ".ex", ".exs", ".erl", ".clj", ".cljs",
        ".scm", ".rkt", ".lisp", ".el", ".hs", ".ml", ".mli", ".fs", ".fsi", ".fsx", ".scala", ".sc", ".kt", ".kts", ".groovy", ".gradle",
        ".java", ".c", ".h", ".cc", ".cpp", ".cxx", ".hpp", ".hh", ".hxx", ".inl", ".ino", ".m", ".mm", ".swift", ".go", ".rs", ".zig",
        ".nim", ".d", ".v", ".sv", ".svh", ".vhd", ".vhdl", ".asm", ".s", ".pas", ".pp", ".dpr", ".cs", ".csx", ".vb", ".vbs", ".bas",
        ".sol", ".move", ".wgsl", ".glsl", ".hlsl", ".frag", ".vert", ".shader", ".cg", ".proto", ".thrift", ".graphql", ".gql",
        ".sql", ".psql", ".mysql", ".cql", ".sparql", ".rq", ".kql", ".dax", ".pq", ".m4",
        ".ps1", ".psm1", ".psd1", ".ps1xml", ".bat", ".cmd", ".sh", ".bash", ".zsh", ".fish", ".ksh", ".awk", ".sed", ".mk", ".cmake",
        ".tf", ".tfvars", ".hcl", ".bicep", ".nix", ".dockerfile", ".containerfile", ".http", ".rest", ".tex", ".bib", ".sty", ".cls",
        ".diff", ".patch", ".ahk", ".au3", ".iss", ".nsi", ".nsh", ".qs", ".coffee", ".elm", ".purs", ".re", ".res", ".st", ".abap",
        ".apex", ".trigger", ".cypher", ".ecl", ".flow", ".ftl", ".mips", ".pla", ".postiats", ".redis", ".sb", ".tsp",
    };
    static readonly HashSet<string> TextNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Dockerfile", "Containerfile", "Makefile", "GNUmakefile", "CMakeLists.txt", "Jenkinsfile", "Vagrantfile", "Gemfile",
        "Rakefile", "Procfile", "LICENSE", "README", "CHANGELOG", "AUTHORS", "CODEOWNERS", "hosts",
    };

    public static bool IsText(string path) => TextExt.Contains(Path.GetExtension(path)) || TextNames.Contains(Path.GetFileName(path));
    // CORE-37 (owner 2026-11-27: "Double click on an html file seems to be opening the code viewer instead of opening it in a
    // browsesr"): pages Windows opens in a viewer keep their association on Enter and double-click; F4 and Edit still edit them.
    static readonly HashSet<string> ViewedExt = new(StringComparer.OrdinalIgnoreCase) { ".html", ".htm", ".xhtml", ".shtml", ".svg" };
    internal static bool OpensInViewer(string path) => ViewedExt.Contains(Path.GetExtension(path));

    sealed class Doc
    {
        public string Path;
        public string Encoding;          // utf8, utf8bom, utf16le, utf16be, legacy — see Decode
        public bool Dirty;               // as the page last told
        public (int Version, string Encoding)? Saved; // what the last write held, of the page's text; null: nothing written since it was read
        public DateTime KnownWrite;      // the file's stamp when we last read or wrote it
        public FileSystemWatcher Watcher;
        public bool Saving; public int Saves; // our own write: its change events are not another program's
    }

    readonly WebView2 web = new() { DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x0f, 0x13, 0x1b) };
    readonly Dictionary<int, Doc> docs = new();
    internal static bool OwnsArchiveCopy(string path) => instance?.docs.Values.Any(d => d.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) == true;
    readonly List<string> queue = new(); // messages for the page, held until it is ready
    bool ready, closing, gone;
    int nextId = 1;

    EditorWindow()
    {
#if DEBUG
        HiddenTrialPresentation.Prepare(this);
#endif
        Width = 1200; Height = 800; MinWidth=640;MinHeight=400;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = MainWindow.Hex("#0f131b");
        Title = "Pathweft editor";
        Content = web;
        AuxiliaryWindows.Prepare(this,web,scaleContent:false);
        ApplyWebBackground();
        SourceInitialized += (_, _) => MainWindow.ApplyAcrylic(this);
        Loaded += async (_, _) => await Start();
        Application.Current.SessionEnding += SignOut;
    }

    /// <summary>Opens a file in the editor window, as a new tab or by switching to its tab.</summary>
    public static void Open(string path)
        => OpenPrepared(path);

    /// <summary>CONTENT-05: opens a file at a line (a content search match), or moves its open tab's cursor there.</summary>
    public static async void OpenAt(string path, int line)
    {
        path = Path.GetFullPath(path);
        (string Text, string Encoding)? prepared = null;
        if (!OwnsArchiveCopy(path) && instance?.docs.Values.Any(d => string.Equals(d.Path, path, StringComparison.OrdinalIgnoreCase)) != true) // CORE-50: read on a worker
        {
            var (read, refused) = await BrowsedPath.Soon(() => ReadFile(path));
            if (read == null) { Refuse(refused); return; }
            prepared = read;
        }
        var fresh = instance == null;
        if (fresh) { instance = new EditorWindow(); instance.RestoreSession(except: path); }
        instance.AddFile(path, activate: true, line: Math.Max(1, line), column: 1, quiet: false, prepared, reveal: true);
        Show(fresh);
    }

    /// <summary>Automatic open: let the Windows association handle files this editor cannot read.</summary>
    public static bool TryOpen(string path)
    {
        if (!Takes(path)) return false;
        path = Path.GetFullPath(path);
        // Keep an existing document, including unsaved edits, rather than re-reading it.
        if (OwnsArchiveCopy(path)) { Open(path); return true; }
        if (Read(path, quiet: true) is not { } read) return false;
        OpenPrepared(path, read);
        return true;
    }

    /// CORE-50: whether a double-click opens this file here; asks no disk.
    internal static bool Takes(string path) => IsText(path) && !OpensInViewer(path);
    /// A file read before, on a worker. An open document keeps its unsaved edits.
    internal static void OpenRead(string path, (string Text, string Encoding) read) => OpenPrepared(Path.GetFullPath(path), read);
    /// Edit (F4): the file is read on a worker, then shown; one that can't be read says why.
    internal static async Task OpenAsync(string path)
    {
        path = Path.GetFullPath(path);
        if (OwnsArchiveCopy(path)) { Open(path); return; }
        var (read, refused) = await BrowsedPath.Soon(() => ReadFile(path));
        if (read is { } ready) OpenPrepared(path, ready); else Refuse(refused);
    }

    static void OpenPrepared(string path, (string Text, string Encoding)? prepared = null)
    {
        var fresh = instance == null;
        if (fresh)
        {
            instance = new EditorWindow();
            instance.RestoreSession(except: path);
        }
        instance.AddFile(path, activate: true, line: 1, column: 1, quiet: false, prepared);
        Show(fresh);
    }

    /// <summary>Two files side by side, differences marked, in a read-only tab.</summary>
    public static async void Compare(string left, string right)
    {
        var (first, second) = await BrowsedPath.Soon(() => (ReadFile(left), ReadFile(right)));
        if (first.Read is not { } l) { Refuse(first.Refused); return; }
        if (second.Read is not { } r) { Refuse(second.Refused); return; }
        var fresh = instance == null;
        instance ??= new EditorWindow();
        instance.Post(new JsonObject
        {
            ["type"] = "diff", ["id"] = instance.nextId++,
            ["left"] = new JsonObject { ["name"] = Path.GetFileName(left), ["text"] = l.Text },
            ["right"] = new JsonObject { ["name"] = Path.GetFileName(right), ["text"] = r.Text },
        });
        Show(fresh);
    }

    static void Show(bool fresh)
    {
        if (fresh) instance.Show();
#if DEBUG
        if(HiddenTrialPresentation.Enabled)return;
#endif
        if (instance.WindowState == WindowState.Minimized) instance.WindowState = WindowState.Normal;
        instance.Activate();
    }

    /// <summary>Apply the shared appearance to both the native host and Monaco.</summary>
    public static void AccentChanged()
    {
        if(instance==null)return;
        instance.ApplyWebBackground();
        if(!instance.ready)return; // init reads the current palette, not stale queued themes
#if DEBUG
        instance.appearanceReady=new(TaskCreationOptions.RunContinuationsAsynchronously);
#endif
        instance.Post(instance.ThemeMessage("accent"));
    }
    void ApplyWebBackground()
    {
        var color=Appearance.Resolve("#0F131B");
        web.DefaultBackgroundColor=System.Drawing.Color.FromArgb(color.R,color.G,color.B);
    }
    int themeRevision;
    JsonObject ThemeMessage(string type)
    {
        string Hex(System.Windows.Media.Color color)=>$"#{color.R:X2}{color.G:X2}{color.B:X2}";
        var accent=Appearance.Accent;
        var foreground=MainWindow.Contrast(System.Windows.Media.Colors.White,accent)>=4.5?"#FFFFFF":"#000000";
        return new JsonObject
        {
            ["type"]=type,["accent"]=Hex(accent),["revision"]=++themeRevision,
            ["appearance"]=new JsonObject
            {
                ["base"]=SystemParameters.HighContrast?(Appearance.Background.R>128?"hc-light":"hc-black"):Appearance.Light?"vs":"vs-dark",
                ["light"]=Appearance.Light,["bg"]=Hex(Appearance.Resolve("#0F131B")),["bar"]=Hex(Appearance.Resolve("#0B0E14")),
                ["panel"]=Hex(Appearance.Resolve("#161B26")),["text"]=Hex(Appearance.Resolve("#E6E9EF")),["mute"]=Hex(Appearance.Resolve("#8B93A3")),
                ["line"]=SystemParameters.HighContrast?Hex(SystemColors.WindowTextColor):Appearance.Light?"#CECECE":"#414141",
                ["hover"]=Appearance.Light?"#E3E3E3":"#333333",["accentText"]=foreground
            }
        };
    }
#if DEBUG
    TaskCompletionSource appearanceReady=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource documentReady=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource browserStopped=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal static Task AppearanceReadyForVerification=>instance.appearanceReady.Task;
    internal static Task BrowserStoppedForVerification=>instance.browserStopped.Task;
    internal static async Task VerifyDependency117(string output,Action<bool,string> check)
    {
        await instance.appearanceReady.Task;await instance.documentReady.Task;
        await Dependency117Checks.Editor(instance.web.CoreWebView2,output,check);
    }
    internal static async Task CaptureForVerification(string path,bool light)
    {
        await instance.appearanceReady.Task;
        await instance.documentReady.Task;
        var core=instance.web.CoreWebView2;
        if(core.Source!="https://pathweft.editor/editor.html")throw new InvalidOperationException("The editor's actual served URL changed.");
        string state=await core.ExecuteScriptAsync("JSON.stringify({background:getComputedStyle(document.body).backgroundColor,text:getComputedStyle(document.body).color,editor:getComputedStyle(document.querySelector('.monaco-editor-background')).backgroundColor,base:document.documentElement.dataset.themeBase})");
        using var document=JsonDocument.Parse(JsonSerializer.Deserialize<string>(state));
        if(document.RootElement.GetProperty("base").GetString()!=(light?"vs":"vs-dark"))throw new InvalidOperationException("Monaco did not apply the selected theme.");
        if(light&&document.RootElement.GetProperty("editor").GetString()!="rgb(249, 249, 249)")throw new InvalidOperationException("Monaco's rendered background stayed dark.");
        File.WriteAllText(path+".json",document.RootElement.GetRawText());
        using var image=File.Create(path+".png");await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,image);
    }
    // The status bar's cursor position ("Ln 5, Col 1"), as the user sees it.
    internal static async Task<string> PositionForVerification()
    {
        await instance.appearanceReady.Task;await instance.documentReady.Task;
        return JsonSerializer.Deserialize<string>(await instance.web.CoreWebView2.ExecuteScriptAsync("document.getElementById('pos').textContent"));
    }
    /// 0: save, 1: don't save, 2: cancel. Answers in place of the question.
    internal static Func<int> LeaveForVerification;
    /// Comes before a write. False: the write fails.
    internal static Func<string,Task<bool>> WriteForVerification;
    internal static bool SignOutForVerification{set=>signingOut=value;}
    internal static string TitleForVerification=>instance?.Title;
    internal static bool DirtyForVerification=>instance.docs.Values.Any(d=>d.Dirty);
    /// Types at the cursor. The text the shown tab has then: the page may not have taken it.
    internal static async Task<string> TypeForVerification(string text)
    {
        var editor=instance;
        await editor.appearanceReady.Task;await editor.documentReady.Task;
        string got=JsonSerializer.Deserialize<string>(await editor.web.CoreWebView2.ExecuteScriptAsync($"(()=>{{const e=monaco.editor.getEditors()[0];e.trigger('check','type',{{text:{JsonSerializer.Serialize(text)}}});return e.getModel().getValue();}})()"));
        await Task.Delay(100); // the window hears of it
        return got;
    }
    static int Shown=>instance.docs.Single(d=>instance.Title.StartsWith(Path.GetFileName(d.Value.Path)+" ")).Key;
    /// As Ctrl+S.
    internal static async Task<Task<bool>> SaveForVerification()
    {
        var (editor,id)=(instance,Shown);
        var t=JsonNode.Parse(await editor.web.CoreWebView2.ExecuteScriptAsync("unsaved({})"))!.AsArray().Single(x=>(int)x!["id"]==id);
        return editor.SaveTab(id,(string)t["text"],(string)t["encoding"],(int)t["version"]);
    }
    /// As the x of the shown tab.
    internal static Task CloseTabForVerification()=>instance.CloseDirtyTab(Shown);
    /// In the page: "undo", "x" (of the shown tab), "reload" (as offered when the file changed). Tells the text of the shown tab.
    internal static async Task<string> PressForVerification(string what)
    {
        var editor=instance;string e="monaco.editor.getEditors()[0]";
        string press=what switch{"undo"=>e+".trigger('check','undo')","x"=>"document.querySelector('.tab.on .x').click()",_=>"document.getElementById('disk-reload').click()"};
        string got=JsonSerializer.Deserialize<string>(await editor.web.CoreWebView2.ExecuteScriptAsync($"(()=>{{{press};return {e}.getModel()?.getValue()??'';}})()"));
        await Task.Delay(100);
        return got;
    }
    internal static void CloseWindowForVerification()=>instance.Close();
    internal static async Task CloseForVerification()
    {
        var editor=instance;var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        editor.Closed+=(_,_)=>done.TrySetResult();editor.Close();await done.Task;await editor.browserStopped.Task;
    }
#endif

    void AddFile(string path, bool activate, int line, int column, bool quiet, (string Text, string Encoding)? prepared = null, bool reveal = false)
    {
        path = Path.GetFullPath(path);
        var open = docs.FirstOrDefault(d => string.Equals(d.Value.Path, path, StringComparison.OrdinalIgnoreCase));
        if (open.Value != null)
        {
            if (activate) Post(reveal ? new JsonObject { ["type"] = "focus", ["id"] = open.Key, ["line"] = line, ["column"] = column } : new JsonObject { ["type"] = "focus", ["id"] = open.Key });
            return;
        }
        if ((prepared ?? Read(path, quiet)) is not { } read) return;
        var (text, encoding) = read;
        var id = nextId++;
        var doc = new Doc { Path = path, Encoding = encoding };
        doc.KnownWrite = BrowsedPath.Ask(() => Stamp(path), default, late: stamp => { if (doc.Saves == 0) doc.KnownWrite = stamp; });
        docs[id] = doc;
        Watch(id, doc);
        Post(new JsonObject
        {
            ["type"] = "open", ["id"] = id, ["name"] = Path.GetFileName(path), ["path"] = path, ["text"] = text,
            ["encoding"] = encoding, ["activate"] = activate, ["line"] = line, ["column"] = column, ["detectIndent"] = true,
        });
    }

    // ACCESS-10: with administrator browsing on, a file the user may not read opens from the approved session's copy
    // (saving it already goes through that session).
    static byte[] ReadBytes(string path)
    {
        if (!AdministratorCopies.Needed(path)) return File.ReadAllBytes(path);
        string copy = Task.Run(() => AdministratorCopies.Copy(path, MaxBytes, CancellationToken.None)).GetAwaiter().GetResult();
        try { return File.ReadAllBytes(copy); } finally { AdministratorCopies.Release(copy); }
    }

    internal static (string Text, string Encoding)? Read(string path, bool quiet) // internal for the ACCESS-10 check
    {
        var (read, refused) = ReadFile(path);
        if (read == null && !quiet) Refuse(refused);
        return read;
    }
    static void Refuse(string message) => PromptDialog.Choose(instance is { IsVisible: true } ? instance : Application.Current.MainWindow, "The editor can't open this file", message, "OK");

    /// The text, or why there is none. Shows nothing, so it runs on any thread.
    internal static ((string Text, string Encoding)? Read, string Refused) ReadFile(string path)
    {
        try
        {
            if (new FileInfo(path).Length > MaxBytes) return (null, $"{Path.GetFileName(path)} is over 20 MB, too big for the editor.");
            return Decode(ReadBytes(path)) is { } decoded ? (decoded, null) : (null, $"{Path.GetFileName(path)} isn't a text file.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, ex.Message); }
    }

    static DateTime Stamp(string path) => File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;

    // BOM first; otherwise strict UTF-8; otherwise Latin-1, which maps every byte to one character and
    // back, so a file in an old code page is saved byte for byte as it was, apart from the edits.
    // A NUL in the first 8 KB means binary.
    static (string, string)? Decode(byte[] b)
    {
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return (Encoding.UTF8.GetString(b, 3, b.Length - 3), "utf8bom");
        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return (Encoding.Unicode.GetString(b, 2, b.Length - 2), "utf16le");
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return (Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2), "utf16be");
        if (Array.IndexOf(b, (byte)0, 0, Math.Min(b.Length, 8192)) >= 0) return null;
        try { return (new UTF8Encoding(false, true).GetString(b), "utf8"); }
        catch (DecoderFallbackException) { return (Encoding.Latin1.GetString(b), "legacy"); }
    }

    static byte[] Encode(string text, string encoding) => encoding switch
    {
        "utf8bom" => new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray(),
        "utf16le" => Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray(),
        "utf16be" => Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes(text)).ToArray(),
        "legacy" => Encoding.Latin1.GetBytes(text),
        _ => Encoding.UTF8.GetBytes(text),
    };

    // Another program changing the file shows a bar in its tab: Reload, or keep what's in the editor.
    // Our own saves update KnownWrite first, so they don't count.
    async void Watch(int id, Doc doc)
    {
        var watcher = await BrowsedPath.Soon(() =>
        {
            try
            {
                return new FileSystemWatcher(Path.GetDirectoryName(doc.Path)!, Path.GetFileName(doc.Path))
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                    EnableRaisingEvents = true,
                };
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
            {
                return null; // a share that won't be watched: the file still edits, just without the bar
            }
        });
        if (watcher == null) return;
        if (instance != this || !docs.ContainsKey(id)) { watcher.Dispose(); return; } // closed meanwhile
        doc.Watcher = watcher;
        void Changed() => Dispatcher.BeginInvoke(async () =>
        {
            DateTime stamp; int saves;
            do
            {
                if (!docs.ContainsKey(id) || doc.Saving) return;
                saves = doc.Saves;
                stamp = await BrowsedPath.Soon(() => Stamp(doc.Path));
            } while (saves != doc.Saves); // saved here while the drive answered: that stamp is old
            if (!docs.ContainsKey(id) || stamp == doc.KnownWrite) return;
            doc.KnownWrite = stamp;
            Post(new JsonObject { ["type"] = "diskChanged", ["id"] = id, ["deleted"] = stamp == DateTime.MinValue });
        });
        doc.Watcher.Changed += (_, _) => Changed();
        doc.Watcher.Created += (_, _) => Changed();
        doc.Watcher.Deleted += (_, _) => Changed();
        doc.Watcher.Renamed += (_, _) => Changed();
    }

    async Task Start()
    {
        try
        {
            env ??= CoreWebView2Environment.CreateAsync(null, DataFolder.WebView2);
            await web.EnsureCoreWebView2Async(await env);
            if (gone) return;
        }
        catch (Exception) when (gone) { return; } // Quit closes a window that is still starting, and that ends what it was starting
        catch (WebView2RuntimeNotFoundException)
        {
            env = null;
#if DEBUG
            if(HiddenTrialPresentation.Enabled){appearanceReady.TrySetException(new InvalidOperationException("The installed WebView2 runtime is unavailable."));closing=true;Close();return;}
#endif
            PromptDialog.Choose(Application.Current.MainWindow, "The editor needs the Microsoft Edge WebView2 Runtime",
                "It is part of Windows 11 but not installed here. Get it from https://go.microsoft.com/fwlink/p/?LinkId=2124703", "OK");
            closing = true; Close();
            return;
        }
        var core = web.CoreWebView2;
#if DEBUG
        (await env).BrowserProcessExited+=(_,_)=>browserStopped.TrySetResult();
#endif
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        // F5 would reload the page and drop every open tab; Ctrl+P would print it
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.SetVirtualHostNameToFolderMapping(Host, EditorDir, CoreWebView2HostResourceAccessKind.Deny);
        core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith($"https://{Host}/")) e.Cancel = true; };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.WebMessageReceived += OnMessage;
        core.Navigate($"https://{Host}/editor.html");
    }

    void Post(JsonObject message)
    {
        var json = message.ToJsonString();
        if (ready) web.CoreWebView2.PostWebMessageAsJson(json); else queue.Add(json);
    }

    async void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        using var doc = JsonDocument.Parse(e.WebMessageAsJson);
        var m = doc.RootElement;
        int Id() => m.GetProperty("id").GetInt32();
        switch (m.GetProperty("type").GetString())
        {
            case "ready":
                ready = true;
                var initial=ThemeMessage("init");initial["settings"]=LoadState()?["settings"]?.DeepClone();
                web.CoreWebView2.PostWebMessageAsJson(initial.ToJsonString());
                foreach (var json in queue) web.CoreWebView2.PostWebMessageAsJson(json);
                queue.Clear();
                break;
            case "appearanceApplied":
#if DEBUG
                if(m.GetProperty("revision").GetInt32()==themeRevision)appearanceReady.TrySetResult();
#endif
                break;
            case "dirty":
                if (docs.TryGetValue(Id(), out var d)) d.Dirty = m.GetProperty("value").GetBoolean();
                break;
            case "active":
#if DEBUG
                if(Id()!=0)documentReady.TrySetResult();
#endif
                Title = m.GetProperty("title").GetString() is { Length: > 0 } t ? $"{Path.GetFileName(t)}  ·  {Path.GetDirectoryName(t)}" : "Pathweft editor";
                break;
            case "save":
                await SaveTab(Id(), m.GetProperty("text").GetString(), m.GetProperty("encoding").GetString(), m.GetProperty("version").GetInt32());
                break;
            case "closeRequest":
                _ = CloseDirtyTab(Id());
                break;
            case "closed":
                if (docs.Remove(Id(), out var gone)) gone.Watcher?.Dispose();
                if (m.GetProperty("empty").GetBoolean()) Close();
                break;
            case "reload":
                Reload(Id());
                break;
            case "settings":
                SaveState(settings: JsonNode.Parse(m.GetProperty("settings").GetRawText()), session: null);
                break;
        }
    }

    Task<bool> saving=Task.FromResult(true);
    Task<bool> SaveTab(int id,string text,string encoding,int version)
    {var previous=saving;return saving=SaveAfter(previous,id,text,encoding,version);}
    async Task<bool> SaveAfter(Task<bool> previous,int id, string text, string encoding, int version)
    {
        await previous;
        if (!docs.TryGetValue(id, out var d)) return true; // its tab was closed meanwhile, with its own question
        d.Saving = true; d.Saves++;
        try
        {
            if (!await Write(d.Path, Encode(text, encoding))) return false;
            d.KnownWrite = await BrowsedPath.Soon(() => Stamp(d.Path));
        }
        finally { d.Saving = false; }
        d.Encoding = encoding;
        d.Saved = (version, encoding); // Dirty is the page's to tell: it may have been edited since (#921)
        Post(new JsonObject { ["type"] = "saved", ["id"] = id, ["version"] = version, ["encoding"] = encoding });
        return true;
    }

    // Written next to the file, then swapped in: a failed write never leaves a half-written file.
    // File.Replace keeps the original's attributes and permissions. A file the user may not write
    // (hosts, anything under Program Files) uses the approved helper's atomic save.
    async Task<bool> Write(string path, byte[] bytes)
    {
#if DEBUG
        if (WriteForVerification != null && !await WriteForVerification(path)) return false;
#endif
        var (final, error) = await BrowsedPath.Soon(() => Swap(path, bytes)); // CORE-50
        path = final;
        if (error == null) return true;
        if (error is UnauthorizedAccessException)
            return PromptDialog.Choose(this, $"Save {Path.GetFileName(path)} as administrator?",
                AdministratorSession.Available?"Use the approved administrator session to save this file.":"You don't have permission to change this file. Windows will ask to confirm.", "Save as administrator", "Cancel") == 0
                && await WriteElevated(path, bytes);
        PromptDialog.Choose(this, $"Couldn't save {Path.GetFileName(path)}", error.Message, "OK");
        return false;
    }

    /// The file really written, and why it could not be.
    static (string Path, Exception Error) Swap(string path, byte[] bytes)
    {
        // Swapping in a new file would replace a symbolic link itself; save its final target.
        try { if (new FileInfo(path) is { LinkTarget: not null } link && link.ResolveLinkTarget(true) is { } target) path = target.FullName; }
        catch (IOException) { }
        var temp = path + ".pathweft-"+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {output.Write(bytes);output.Flush(true);}
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
            return (path, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { TryDelete(temp); return (path, ex); }
    }

    // Reuse the approved session; its fixed save operation verifies the staged
    // contents and atomically replaces the destination without a shell command.
    async Task<bool> WriteElevated(string path, byte[] bytes)
    {
        web.IsEnabled=false;
        try
        {
            await MaintenanceClient.SaveEditor(path,bytes);return true;
        }
        catch (System.ComponentModel.Win32Exception) { return false; } // UAC prompt declined
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or OperationCanceledException)
        {PromptDialog.Choose(this,$"Couldn't save {Path.GetFileName(path)}",error.Message,"OK");return false;}
        finally { web.IsEnabled=true; }
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    async void Reload(int id)
    {
        var d = docs[id];
        var (stamp, (read, refused)) = await BrowsedPath.Soon(() => (Stamp(d.Path), ReadFile(d.Path)));
        if (!docs.ContainsKey(id)) return;
        if (read is not { } now) { Refuse(refused); return; }
        var (text, encoding) = now;
        d.Encoding = encoding;
        d.KnownWrite = stamp;
        d.Saved = null;
        Post(new JsonObject { ["type"] = "reloaded", ["id"] = id, ["text"] = text, ["encoding"] = encoding });
    }

    sealed record Unsaved(int Id, string Text, string Encoding, int Version);
    int holds; // a tab and the window can be closing at the same time

    /// #921: the page takes no edits from here to ReleaseAsync, so what is asked about, saved and closed is one and the same text.
    /// Tells what is unsaved; null when the page does not answer any more.
    async Task<List<Unsaved>> HoldAsync()
    {
        holds++;
        try
        {
            await web.CoreWebView2.ExecuteScriptAsync("hold()");
            // Judged only when no write is under way: Undo during one makes a tab look clean that differs from what is on the disk then.
            while (!saving.IsCompleted) await saving;
            var written = new JsonObject();
            foreach (var (id, d) in docs)
                if (d.Saved is { } on) written[id.ToString()] = new JsonObject { ["version"] = on.Version, ["encoding"] = on.Encoding };
            return [.. JsonNode.Parse(await web.CoreWebView2.ExecuteScriptAsync($"unsaved({written.ToJsonString()})"))!.AsArray()
                .Select(t => new Unsaved((int)t!["id"], (string)t["text"], (string)t["encoding"], (int)t["version"])).Where(t => docs.ContainsKey(t.Id))];
        }
        catch (Exception ex) when (PageGone(ex)) { return null; }
    }

    async Task ReleaseAsync()
    {
        if (--holds > 0 || gone) return;
        try { await web.CoreWebView2.ExecuteScriptAsync("release()"); }
        catch (Exception ex) when (PageGone(ex)) { }
    }

    static bool PageGone(Exception ex) => ex is InvalidOperationException or System.Runtime.InteropServices.COMException or JsonException;

    /// 0: save, 1: don't save, anything else: cancel.
    int Ask(string question, string detail, string save)
    {
#if DEBUG
        if (LeaveForVerification != null) return LeaveForVerification();
#endif
        return PromptDialog.Choose(this, question, detail, save, "Don't save", "Cancel");
    }

    async Task CloseDirtyTab(int id)
    {
        try
        {
            var held = await HoldAsync();
            if (!docs.TryGetValue(id, out var d)) return;
            var unsaved = held?.FirstOrDefault(t => t.Id == id);
            if (held == null || unsaved != null)
            {
                int answer = Ask($"Save changes to {Path.GetFileName(d.Path)}?", "Your changes are lost if you don't save them.", "Save");
                if (answer is not (0 or 1)) return;
                if (answer == 0 && (held == null || !await SaveTab(id, unsaved.Text, unsaved.Encoding, unsaved.Version))) return;
            }
            await web.CoreWebView2.ExecuteScriptAsync($"closeHeld({id})");
        }
        catch (Exception ex) when (PageGone(ex)) { }
        finally { await ReleaseAsync(); }
    }

    // ---- window close: one question for every unsaved tab, then the session is remembered ----
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (closing || !ready) return;
        e.Cancel = true;
        if (asking is not { Task.IsCompleted: false })_ = CloseAll(); // else its question is open
        if (!signingOut) return;
        // Windows closes this window whatever Cancel says: only waiting here lets the question and the save come to their end.
        var wait = new System.Windows.Threading.DispatcherFrame();
        _ = asking.Task.ContinueWith(_ => wait.Continue = false, TaskScheduler.Default);
        System.Windows.Threading.Dispatcher.PushFrame(wait);
        e.Cancel = !closing;
    }

    TaskCompletionSource asking;
    static bool signingOut;
    static void SignOut(object sender, SessionEndingCancelEventArgs e) => signingOut = true;

    /// #911: Quit ends the editor too, with its question. False: it stays, as that was cancelled or a file could not be saved.
    internal static async Task<bool> EndAsync()
    {
        if (instance is not { } editor) return true;
        if (editor.docs.Values.Any(d => d.Dirty)) MainWindow.Bring(editor); // minimized, the question would not be seen
        editor.Close();
        if (editor.asking is { } asked) await asked.Task;
        return !ReferenceEquals(instance, editor);
    }

    async Task CloseAll()
    {
        var done = asking = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try { await AskAndClose(); }
        finally { done.TrySetResult(); }
    }

    async Task AskAndClose()
    {
        try
        {
            var held = await HoldAsync();
            var dirty = held?.Select(t => docs[t.Id].Path).ToList() ?? docs.Values.Where(d => d.Dirty).Select(d => d.Path).ToList();
            if (dirty.Count > 0)
            {
                int answer = Ask($"Save changes to {(dirty.Count == 1 ? "this file" : $"these {dirty.Count} files")}?",
                    string.Join("\n", dirty.Select(Path.GetFileName)), dirty.Count == 1 ? "Save" : "Save all");
                if (answer is not (0 or 1) || answer == 0 && held == null) return;
                if (answer == 0)
                    foreach (var t in held)
                        if (!await SaveTab(t.Id, t.Text, t.Encoding, t.Version)) return;
            }
            try
            {
                var session = JsonNode.Parse(await web.CoreWebView2.ExecuteScriptAsync("sessionState()"));
                SaveState(settings: null, session: restoring ? null : session); // tabs still being read are not lost
            }
            catch (Exception ex) when (PageGone(ex)) { } // a page that crashed must not keep Pathweft from ending
            closing = true;
            if (!signingOut) Close(); // else OnClosing waits for this
        }
        finally { if (!closing) await ReleaseAsync(); }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        gone = true;
        Application.Current.SessionEnding -= SignOut;
        foreach (var d in docs.Values) d.Watcher?.Dispose();
        web.Dispose();
        instance = null;
    }

    // ---- editor.json: { settings: {...}, session: { active, files: [{ path, line, column }] } } ----
    static JsonObject LoadState()
    {
        try { return JsonNode.Parse(File.ReadAllText(StateFile)) as JsonObject; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    static void SaveState(JsonNode settings, JsonNode session)
    {
        var state = LoadState() ?? new JsonObject();
        if (settings != null) state["settings"] = settings;
        if (session != null) state["session"] = session;
        try
        {
            Directory.CreateDirectory(Settings.Dir);
            Settings.WriteAllLines(StateFile, new[] { state.ToJsonString() });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // only convenience is lost
    }

    // The tabs open when the editor was last closed come back, cursors where they were. Files since
    // deleted or unreadable are skipped without a message.
    // CORE-50: they are read together on a worker, so one on a slow drive does not hold the window.
    bool restoring;
    async void RestoreSession(string except)
    {
        if (LoadState()?["session"]?["files"] is not JsonArray files) return;
        var wanted = files.Select(f => (Path: (string)f?["path"], Line: (int?)f?["line"] ?? 1, Column: (int?)f?["column"] ?? 1))
            .Where(f => f.Path != null && !string.Equals(Path.GetFullPath(f.Path), Path.GetFullPath(except), StringComparison.OrdinalIgnoreCase)).ToList();
        restoring = true;
        var texts = await BrowsedPath.Soon(() => wanted.Select(f => File.Exists(f.Path) ? ReadFile(f.Path).Read : null).ToList());
        restoring = false;
        if (closing || instance != null && instance != this) return;
        foreach (var (f, text) in wanted.Zip(texts))
            if (text != null) AddFile(f.Path, activate: false, f.Line, f.Column, quiet: true, prepared: text);
    }
}
