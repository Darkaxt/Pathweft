using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace FileExplorer.Automations;

// AUTO-06 (docs/AUTOMATION.md): one automation's name, events and steps, as Edit action has its fields (Notes/ActionDialog.cs).
internal sealed class AutomationEditor : Window
{
    internal sealed record Choice(string Id, string Name);

    /// What may stay empty; every other choice has to be filled in.
    static readonly HashSet<string> Optional = ["include", "exclude", "networks", "arguments", "days", "device"];

    readonly AutomationItem item;
    readonly AutomationItem[] others;
    readonly TextBox name;
    readonly ComboBox combine = Combo("How the events combine", 190);
    readonly StackPanel events = new(), steps = new();
    readonly CheckBox atSignIn = new() { Content = "Also at sign-in when it already applies", Margin = new(0, 4, 0, 4) };
    readonly CheckBox inMenu = new() { Content = "Show in Quick controls and in the icon's menu", Margin = new(0, 4, 0, 4) };
    readonly TextBlock byHand = new() { Text = "Without an event it runs when you start it.", Margin = new(2, 0, 0, 6) }, problem = new() { TextWrapping = TextWrapping.Wrap, Margin = new(2, 10, 0, 0) };
    readonly List<PartRow> eventRows = [], stepRows = [];
    readonly Button save;
    internal AutomationItem Result { get; private set; }

    AutomationEditor(Window owner, AutomationItem item, AutomationItem[] others)
    {
        (this.item, this.others) = (item, others);
        Owner = owner;
        Title = item.Name.Length == 0 ? "New automation" : "Edit automation";
        Width = 600;
        SizeToContent = SizeToContent.Height;
        MaxHeight = Math.Max(420, SystemParameters.WorkArea.Height - 80);
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        Background = Brushes.Transparent;
        Foreground = MainWindow.Hex("#E8EEF6");
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 12;
#if DEBUG
        HiddenTrialPresentation.Prepare(this);
#endif
        SourceInitialized += (_, _) => MainWindow.ApplyAcrylic(this);

        var body = new StackPanel();
        body.Children.Add(Label("Name"));
        body.Children.Add(name = Field("Name", item.Name));

        combine.Items.Add(new Choice("any", "Any of these happens")); combine.Items.Add(new Choice("all", "All of these are true"));
        combine.SelectedIndex = item.All ? 1 : 0;
        combine.HorizontalAlignment = HorizontalAlignment.Left;
        combine.Margin = new(0, 0, 0, 6);
        body.Children.Add(Heading("When"));
        body.Children.Add(byHand); body.Children.Add(combine); body.Children.Add(events);
        body.Children.Add(Adder("Add event…", AutomationEvents.Kinds.Where(k => k.Available()).Select(k => (k.Id, k.Group, k.Name)), id => { Add(events, eventRows, new(id), false); Arrange(); }));
        atSignIn.IsChecked = item.AtSignIn; inMenu.IsChecked = item.InMenu;
        atSignIn.Click += (_, _) => Arrange();
        body.Children.Add(atSignIn); body.Children.Add(inMenu);

        body.Children.Add(Heading("Do"));
        body.Children.Add(steps);
        body.Children.Add(Adder("Add step…", AutomationSteps.Kinds.Where(k => k.Available()).Select(k => (k.Id, k.Group, k.Name)), id => { Add(steps, stepRows, new(id), true); Arrange(); }));
        problem.SetResourceReference(TextBlock.ForegroundProperty, "RiskHigh");
        problem.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Polite);

        foreach (var e in item.Events) Add(events, eventRows, e, false);
        foreach (var s in item.Steps) Add(steps, stepRows, s, true);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 14, 0, 0) };
        var cancel = Action("Cancel"); cancel.IsCancel = true; cancel.Margin = new(0, 0, 6, 0);
        save = Action("Save"); save.Tag = "on"; save.IsDefault = true;
        save.Click += (_, _) => { if (Take()) DialogResult = true; };
        buttons.Children.Add(cancel); buttons.Children.Add(save);

        var layout = new DockPanel { Margin = (Thickness)Application.Current.FindResource("AuxiliaryMargin") };
        var foot = new StackPanel { Children = { problem, buttons } };
        DockPanel.SetDock(foot, Dock.Bottom);
        layout.Children.Add(foot);
        layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        var root = new Grid { Background = MainWindow.Tint(), Children = { layout } };
        Content = root;
        AuxiliaryWindows.Prepare(this, root);
        Arrange();
        Loaded += (_, _) =>
        {
#if DEBUG
            if (!HiddenTrialPresentation.SuppressFocus(this))
#endif
                name.Focus();
        };
    }

    internal static AutomationItem Ask(Window owner, AutomationItem item, AutomationItem[] others)
    {
        var dialog = new AutomationEditor(owner, item, others);
        return dialog.ShowDialog() == true ? dialog.Result : null;
    }

    // --- What is shown depends on what is there ---

    void Arrange()
    {
        bool any = eventRows.Count > 0;
        byHand.Visibility = inMenu.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        combine.Visibility = eventRows.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        atSignIn.Visibility = eventRows.Any(r => r.Part.Kind != AutomationRunner.SignIn) ? Visibility.Visible : Visibility.Collapsed;
        bool unattended = any && atSignIn.IsChecked == true || eventRows.Any(r => r.Part.Kind == AutomationRunner.SignIn);
        foreach (var rows in new[] { eventRows, stepRows })
            for (int i = 0; i < rows.Count; i++) rows[i].Place(i, rows.Count, unattended);
    }

    void Add(StackPanel to, List<PartRow> rows, AutomationPart part, bool step)
    {
        PartRow row = null;
        row = new PartRow(this, part, step, move: by =>
        {
            int at = rows.IndexOf(row), next = at + by;
            if (next < 0 || next >= rows.Count) return;
            rows.RemoveAt(at); rows.Insert(next, row);
            to.Children.RemoveAt(at); to.Children.Insert(next, row.View);
            Arrange();
        }, remove: () => { to.Children.RemoveAt(rows.IndexOf(row)); rows.Remove(row); Arrange(); });
        rows.Add(row);
        to.Children.Add(row.View);
    }

    bool Take()
    {
        string why = name.Text.Trim().Length == 0 ? "Give it a name." : stepRows.Count == 0 ? "Add a step." : eventRows.Concat(stepRows).Select(r => r.Problem()).FirstOrDefault(p => p != null);
        problem.Text = why ?? "";
        problem.Visibility = why == null ? Visibility.Collapsed : Visibility.Visible;
        if (why != null) return false;
        Result = item with
        {
            Name = name.Text.Trim(), All = eventRows.Count > 1 && ((Choice)combine.SelectedItem).Id == "all", AtSignIn = eventRows.Count > 0 && atSignIn.IsChecked == true,
            InMenu = eventRows.Count == 0 && inMenu.IsChecked == true, Events = [.. eventRows.Select(r => r.Value())], Steps = [.. stepRows.Select(r => r.Value())],
        };
        return true;
    }

    /// One event or step: its name, its choices, and for a step its place in the order.
    sealed class PartRow
    {
        readonly AutomationEditor editor;
        readonly AutomationOption[] options;
        readonly Dictionary<string, Func<string>> read = [];
        readonly Button up, down;
        readonly string title;
        readonly TextBlock unattendedNote;
        internal AutomationPart Part { get; }
        internal Border View { get; }

        internal PartRow(AutomationEditor editor, AutomationPart part, bool step, Action<int> move, Action remove)
        {
            (this.editor, Part) = (editor, part);
            var stepKind = step ? AutomationSteps.Of(part.Kind) : null;
            var eventKind = step ? null : AutomationEvents.Of(part.Kind);
            options = stepKind?.Options ?? eventKind?.Options ?? [];
            bool notOnThisPc = !step && (eventKind == null || !eventKind.Available());
            title = (stepKind?.Name ?? eventKind?.Name ?? $"Unknown ({part.Kind})") + (notOnThisPc ? " · Not on this PC" : "");
            var head = new DockPanel();
            var icons = new StackPanel { Orientation = Orientation.Horizontal };
            if (step) { icons.Children.Add(up = Icon("", "Move up", () => move(-1))); icons.Children.Add(down = Icon("", "Move down", () => move(1))); }
            icons.Children.Add(Icon("", "Remove", remove));
            DockPanel.SetDock(icons, Dock.Right);
            head.Children.Add(icons);
            head.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var content = new StackPanel { Children = { head } };
            foreach (var o in options) content.Children.Add(Row(o.Name, Control(o)));
            if (stepKind?.Disturbs == true)
            {
                unattendedNote = new TextBlock { Text = "This also runs at sign-in, before you see the desktop.", TextWrapping = TextWrapping.Wrap, Margin = new(2, 2, 0, 4) };
                unattendedNote.SetResourceReference(TextBlock.ForegroundProperty, "TransferWarn");
                content.Children.Add(unattendedNote);
            }
            View = new Border { Child = content, Margin = new(0, 0, 0, 6), Padding = new(10, 4, 6, 4), CornerRadius = new(6) };
            View.SetResourceReference(Border.BackgroundProperty, "Palette.14FFFFFF");
            AutomationProperties.SetName(View, title);

            Button Icon(string glyph, string tip, Action run)
            {
                var b = new Button { Content = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Padding = new(7, 5, 7, 5), ToolTip = tip };
                b.SetResourceReference(StyleProperty, "Ghost");
                AutomationProperties.SetName(b, tip + " " + title);
                b.Click += (_, _) => run();
                return b;
            }
        }

        internal void Place(int at, int count, bool unattended)
        {
            if (up != null) (up.IsEnabled, down.IsEnabled) = (at > 0, at < count - 1);
            if (unattendedNote != null) unattendedNote.Visibility = unattended ? Visibility.Visible : Visibility.Collapsed;
        }

        /// Choices of a newer version that this one has no control for stay as they were.
        internal AutomationPart Value()
        {
            var values = Part.Options == null ? [] : new Dictionary<string, string>(Part.Options);
            foreach (var (id, value) in read)
                if (value() is { Length: > 0 } v) values[id] = v; else values.Remove(id);
            return Part with { Options = values.Count == 0 ? null : values };
        }

        internal string Problem()
        {
            foreach (var o in options)
            {
                string v = read[o.Id]();
                if (string.IsNullOrWhiteSpace(v)) { if (Optional.Contains(o.Id) || o.Blank?.Invoke(Value()) == true) continue; return $"{title}: fill in {o.Name}."; }
                if (o.Input == AutomationInput.Number && (!int.TryParse(v, out int n) || n < o.Min || n > o.Max)) return $"{title}: {o.Name} is a number from {o.Min} to {o.Max}.";
                if (o.Input == AutomationInput.Time && !TimeOnly.TryParseExact(v, ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return $"{title}: write {o.Name} as 09:30.";
            }
            return null;
        }

        FrameworkElement Control(AutomationOption o)
        {
            string now = Part[o.Id] ?? o.Fallback ?? "";
            switch (o.Input)
            {
                case AutomationInput.Choice: return Pick(o, (o.Choices?.Invoke() ?? []).Select(c => new Choice(c.Id, c.Name)), now);
                case AutomationInput.Automation: return Pick(o, editor.others.Where(i => i.ByHand && i.Id != editor.item.Id).Select(i => new Choice(i.Id, i.Name)), now);
                case AutomationInput.Device:
                    // Its name is kept beside its id, so the list can say which it was while it is not connected.
                    var device = Pick(o, [new("", "Any device"), .. now.Length > 0 ? new[] { new Choice(now, Part["name"] ?? now) } : []], now);
                    read["name"] = () => device.SelectedItem is Choice { Id.Length: > 0 } c ? c.Name : null;
                    _ = FillDevices(device);
                    return device;
                case AutomationInput.Days: return Days(o, now);
                case AutomationInput.Number or AutomationInput.Time:
                    var small = Text(o, now, 70);
                    return o.Unit == null ? small : new StackPanel { Orientation = Orientation.Horizontal, Children = { small, new TextBlock { Text = o.Unit, VerticalAlignment = VerticalAlignment.Center, Margin = new(6, 0, 0, 0) } } };
                case AutomationInput.Program: return WithBrowse(Text(o, now, 230), "Programs|*.exe;*.cmd;*.bat|All files|*.*", (box, path) => box.Text = path);
                case AutomationInput.SoundFile: return WithBrowse(Text(o, now, 230), "Sounds|*.wav", (box, path) => box.Text = path);
                case AutomationInput.LightFile: return WithBrowse(Text(o, now, 230), "Keyboard light profiles|*.json", (box, path) => box.Text = path);
                case AutomationInput.Programs or AutomationInput.Networks:
                    var list = Text(o, string.Join("; ", now.Split('|', StringSplitOptions.RemoveEmptyEntries)), 230);
                    list.ToolTip = "Several are separated by ;";
                    read[o.Id] = () => string.Join('|', list.Text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    return o.Input == AutomationInput.Networks ? list : WithBrowse(list, "Programs|*.exe", (box, path) => box.Text = (box.Text.Trim().Length == 0 ? "" : box.Text.TrimEnd(' ', ';') + "; ") + System.IO.Path.GetFileName(path));
                default: return Text(o, now, 310);
            }
        }

        ComboBox Pick(AutomationOption o, IEnumerable<Choice> choices, string now)
        {
            var c = Combo(title + ": " + o.Name, 230);
            foreach (var x in choices) c.Items.Add(x);
            c.SelectedItem = c.Items.Cast<Choice>().FirstOrDefault(x => x.Id == now);
            // PC-16: a saved value not available on this PC stays, marked "Not on this PC".
            if (c.SelectedItem == null && now.Length > 0 && Part[o.Id] != null) { var gone = new Choice(now, "Not on this PC"); c.Items.Add(gone); c.SelectedItem = gone; }
            read[o.Id] = () => (c.SelectedItem as Choice)?.Id;
            return c;
        }

        TextBox Text(AutomationOption o, string now, double width)
        {
            var box = Field(title + ": " + o.Name, now);
            box.Width = width;
            read[o.Id] = () => o.Blank != null ? box.Text : box.Text.Trim();
            return box;
        }

        WrapPanel Days(AutomationOption o, string now)
        {
            var on = now.Split('|', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
            var bar = new WrapPanel();
            int first = (int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
            for (int i = 0; i < 7; i++)
            {
                string day = ((first + i) % 7).ToString(CultureInfo.InvariantCulture);
                var b = new Button { Content = CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedDayNames[(first + i) % 7], Padding = new(8, 4, 8, 4), Tag = on.Count == 0 || on.Contains(day) ? "on" : null };
                b.SetResourceReference(StyleProperty, "Tab");
                AutomationProperties.SetName(b, CultureInfo.InvariantCulture.DateTimeFormat.DayNames[(first + i) % 7]);
                b.Click += (_, _) => b.Tag = b.Tag == null ? "on" : null;
                b.Uid = day;
                bar.Children.Add(b);
            }
            read[o.Id] = () =>
            {
                var chosen = bar.Children.Cast<Button>().Where(b => b.Tag != null).Select(b => b.Uid).ToArray();
                return chosen.Length is 0 or 7 ? null : string.Join('|', chosen); // none and all are every day
            };
            return bar;
        }

        StackPanel WithBrowse(TextBox box, string filter, Action<TextBox, string> chosen)
        {
            var browse = Action("Browse…"); browse.Margin = new(6, 0, 0, 0);
            browse.Click += (_, _) =>
            {
                var dialog = new Microsoft.Win32.OpenFileDialog { Filter = filter };
                if (dialog.ShowDialog(editor) == true) chosen(box, dialog.FileName);
            };
            return new StackPanel { Orientation = Orientation.Horizontal, Children = { box, browse } };
        }

        /// What can be plugged in and out: USB and Bluetooth devices that are here now.
        static async Task FillDevices(ComboBox box)
        {
            try
            {
                var found = await Windows.Devices.Enumeration.DeviceInformation.FindAllAsync("System.Devices.Present:=System.StructuredQueryType.Boolean#True", [], Windows.Devices.Enumeration.DeviceInformationKind.Device);
                var known = box.Items.Cast<Choice>().Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var d in found.Where(d => d.Name.Length > 0 && (d.Id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) || d.Id.StartsWith("BTH", StringComparison.OrdinalIgnoreCase))).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase))
                    if (known.Add(d.Id)) box.Items.Add(new Choice(d.Id, d.Name));
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException or UnauthorizedAccessException) { } // Any device and the saved one remain
        }
    }

    // --- Pathweft's own controls ---

    static Button Action(string text)
    {
        var b = new Button { Content = text };
        b.SetResourceReference(StyleProperty, "AuxiliaryAction");
        return b;
    }

    /// The menu of kinds, by group; opened from its button.
    static Button Adder(string text, IEnumerable<(string Id, string Group, string Name)> kinds, Action<string> add)
    {
        var b = Action(text);
        b.HorizontalAlignment = HorizontalAlignment.Left;
        b.Margin = new(0, 0, 0, 6);
        var menu = new ContextMenu { PlacementTarget = b, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var group in kinds.GroupBy(k => k.Group))
        {
            var at = new MenuItem { Header = group.Key };
            foreach (var k in group)
            {
                var entry = new MenuItem { Header = k.Name };
                entry.Click += (_, _) => add(k.Id);
                at.Items.Add(entry);
            }
            menu.Items.Add(at);
        }
        b.Click += (_, _) => menu.IsOpen = true;
        return b;
    }

    static ComboBox Combo(string name, double width)
    {
        var c = new ComboBox { DisplayMemberPath = "Name", Width = width };
        c.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(c, name);
        return c;
    }

    static TextBox Field(string name, string text)
    {
        var box = new TextBox { Text = text, VerticalContentAlignment = VerticalAlignment.Center };
        box.SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(box, name);
        return box;
    }

    static TextBlock Label(string text)
    {
        var t = new TextBlock { Text = text, Margin = new(2, 0, 0, 6) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
        return t;
    }

    static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new(0, 14, 0, 6) };

    static Grid Row(string label, FrameworkElement control)
    {
        var row = new Grid { Margin = new(0, 2, 4, 4) };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var text = Label(label); text.Margin = new(0, 0, 12, 0); text.VerticalAlignment = VerticalAlignment.Center; text.TextWrapping = TextWrapping.Wrap;
        row.Children.Add(text);
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

#if DEBUG
    internal static AutomationEditor MakeForVerification(AutomationItem item, params AutomationItem[] others) => new(null, item, others);
    internal bool TakeForVerification() => Take();
    internal void AddForVerification(string kind, bool step) { Add(step ? steps : events, step ? stepRows : eventRows, new(kind), step); Arrange(); }
    internal string ProblemForVerification => problem.Text;
    internal (bool Combine, bool AtSignIn, bool InMenu) ShownForVerification => (combine.Visibility == Visibility.Visible, atSignIn.Visibility == Visibility.Visible, inMenu.Visibility == Visibility.Visible);
#endif
}
