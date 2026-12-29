using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer.Preview;

// Shared metadata tree for native folders and virtual archive folders. Native
// branches are enumerated only when expanded; archive rows never extract data.
internal static class ArchiveTree
{
    internal sealed class Node(string name, string path, bool directory)
    {
        internal string Name { get; } = name;
        internal string Path { get; } = path;
        internal bool Directory { get; set; } = directory;
        internal long Size { get; set; }
        internal string PhysicalPath { get; init; }
        internal FileAttributes Attributes { get; set; }
        internal Task Expansion { get; set; } = Task.CompletedTask;
        internal Dictionary<string, Node> Children { get; } = new(StringComparer.Ordinal);
    }

    internal static Node ReadDirectory(string path,CancellationToken token,bool hidden)
    {
        var root=new Node("",path,true){PhysicalPath=path};
        // ACCESS-10: with administrator browsing on, a folder the user may not list is read by the approved session
        if(AdministratorSession.BrowsingFor(path)&&AdministratorSession.Available&&!Listable(path))
        {
            foreach(var entry in MaintenanceClient.ReadFolder(path,token).GetAwaiter().GetResult())
            {
                if(!FileVisibility.Visible(entry.Name,entry.Attributes,hidden))continue;
                bool directory=(entry.Attributes&FileAttributes.Directory)!=0;
                root.Children.TryAdd(entry.Name,new(entry.Name,entry.Path,directory){PhysicalPath=directory?entry.Path:null,Attributes=entry.Attributes,Size=directory?0:entry.Bytes});
            }
            return root;
        }
        foreach(var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var attributes=entry.Attributes;
                if(!FileVisibility.Visible(entry.Name,attributes,hidden))continue;
                bool directory=(attributes&FileAttributes.Directory)!=0;
                root.Children.Add(entry.Name,new(entry.Name,entry.FullName,directory){PhysicalPath=directory?entry.FullName:null,Attributes=attributes,Size=directory?0:((FileInfo)entry).Length});
            }
            catch(FileNotFoundException){} // Entry was removed during enumeration.
        }
        return root;
    }

    static bool Listable(string path)
    {
        try{using var entries=new DirectoryInfo(path).EnumerateFileSystemInfos().GetEnumerator();entries.MoveNext();return true;}
        catch(UnauthorizedAccessException){return false;}
    }

    internal static Node Read(string archive, string inner, CancellationToken token) => Read(Archive.Read(archive), inner, token);
    internal static Node Read(IReadOnlyList<Archive.Raw> entries, string inner, CancellationToken token)
    {
        var root = new Node("", "", true);
        string prefix = inner.Length == 0 ? "" : Archive.Clean(inner) + "/";
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (!entry.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            string relative = entry.Path[prefix.Length..];
            if (relative.Length == 0) continue;
            var parts = relative.Split('/'); var parent = root;
            for (int i = 0; i < parts.Length; i++)
            {
                bool directory = i < parts.Length - 1 || entry.IsDir;
                if (!parent.Children.TryGetValue(parts[i], out var node))
                {
                    node = new(parts[i], (parent.Path.Length == 0 ? "" : parent.Path + "/") + parts[i], directory);
                    parent.Children.Add(parts[i], node);
                }
                node.Directory |= directory;
                if (i == parts.Length - 1) {node.Size = entry.Size;node.Attributes=entry.Attributes;}
                parent = node;
            }
        }
        return root;
    }

    // PREVIEW-58: each level lists at most this many rows, then a "+N more" chip. Building one row per item on the UI
    // thread froze the window for minutes on a folder of 30,000 files; a preview is a glance, the folder shows them all.
    internal const int RowLimit = 500;

    internal sealed class Row(Node node, ObservableCollection<object> parent)
    {
        ImageSource icon;
        internal Node Node { get; } = node;
        internal ObservableCollection<object> ParentCollection { get; } = parent;
        public string Name => Node.Name;
        public string Path => Node.Path;
        public string SizeText => Node.Directory ? "" : MainWindow.Fmt(Node.Size);
        public Visibility SizeVisibility => Node.Directory ? Visibility.Collapsed : Visibility.Visible;
        // Use Windows' type icon by filename on demand; never opens or extracts an entry.
        public ImageSource Icon => icon ??= Thumbnails.TypeIcon(Node.Name, Node.Directory);
        public ObservableCollection<object> Children { get; } = new();
    }

    internal static TreeView View(Node root, ContextObject context)
    {
        var tree = new TreeView { Background = Brushes.Transparent, BorderThickness = new(0), Padding = new(6) };
        tree.SetResourceReference(Control.ForegroundProperty, "Palette.E8EEF6");
        tree.Resources[SystemColors.HighlightBrushKey] = Application.Current.FindResource("AccentSelect");
        tree.Resources[SystemColors.HighlightTextBrushKey] = Application.Current.FindResource("AccentSelectText");
        tree.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = Application.Current.FindResource("AccentSelect");
        tree.Resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = Application.Current.FindResource("AccentSelectText");
        VirtualizingPanel.SetIsVirtualizing(tree, true);
        VirtualizingPanel.SetVirtualizationMode(tree, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(tree, true);
        ScrollViewer.SetHorizontalScrollBarVisibility(tree, ScrollBarVisibility.Auto);
        bool hidden=PaneView.ShowHidden;
        AutomationProperties.SetName(tree, root.PhysicalPath==null?"Archive contents":"Folder contents");
        var header = new FrameworkElementFactory(typeof(StackPanel));
        header.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var icon = new FrameworkElementFactory(typeof(Image));
        icon.SetBinding(Image.SourceProperty, new Binding(nameof(Row.Icon)));
        icon.SetValue(FrameworkElement.WidthProperty, 16.0);
        icon.SetValue(FrameworkElement.HeightProperty, 16.0);
        icon.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 7, 0));
        icon.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        header.AppendChild(icon);
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(Row.Name)));
        name.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        header.AppendChild(name);
        var size = new FrameworkElementFactory(typeof(TextBlock));
        size.SetBinding(TextBlock.TextProperty, new Binding(nameof(Row.SizeText)));
        size.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(Row.SizeVisibility)));
        size.SetValue(FrameworkElement.MarginProperty, new Thickness(12, 0, 4, 0));
        size.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        size.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
        header.AppendChild(size);
        tree.Resources[new DataTemplateKey(typeof(Row))] = new HierarchicalDataTemplate(typeof(Row)) { ItemsSource = new Binding(nameof(Row.Children)), VisualTree = header };
        var containerStyle = new Style(typeof(TreeViewItem));
        containerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(2, 3, 4, 3)));
        containerStyle.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Palette.E8EEF6")));
        containerStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(nameof(Row.Path)) { FallbackValue = null }));
        containerStyle.Setters.Add(new Setter(AutomationProperties.NameProperty, new Binding(nameof(Row.Name)) { FallbackValue = "" }));
        tree.ItemContainerStyle = containerStyle;
        void Fill(ObservableCollection<object> target, Node node)
        {
            var shown = node.Children.Values.Where(n=>FileVisibility.Visible(n.Name,n.Attributes,hidden)).OrderByDescending(n => n.Directory).ThenBy(n => n.Name, ExplorerOrder.Instance).ToList();
            foreach (var child in shown.Take(RowLimit))
            {
                var row = new Row(child, target);
                if (child.Children.Count > 0 || child.Directory && child.PhysicalPath != null) row.Children.Add("…");
                target.Add(row);
            }
            if (shown.Count > RowLimit)
            {
                var more = PerformanceDetailBar.Chip($"+{shown.Count - RowLimit:N0} more", "Muted");
                more.HorizontalAlignment = HorizontalAlignment.Left; more.Margin = new(24, 4, 0, 4);
                more.ToolTip = $"The preview lists the first {RowLimit:N0} of {shown.Count:N0} items. Open the folder to see all of them.";
                target.Add(more);
            }
        }
        async Task Expand(Row row)
        {
            row.Children.Clear(); row.Children.Add(BuiltinViewer.Message("Loading…"));
            try
            {
                var loaded = await PreviewThread.Run(() => ReadDirectory(row.Node.PhysicalPath, context.Token, hidden), context.Token);
                if (!context.IsCurrent) return;
                row.Children.Clear(); Fill(row.Children, loaded);
                if (row.Children.Count == 0) row.Children.Add(BuiltinViewer.Message("Empty folder"));
            }
            catch (OperationCanceledException) when (!context.IsCurrent) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { if (context.IsCurrent) { row.Children.Clear(); row.Children.Add(BuiltinViewer.Message("Cannot read this folder: " + error.Message)); } }
        }
        tree.AddHandler(TreeViewItem.ExpandedEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is not TreeViewItem { DataContext: Row row }) return;
            e.Handled = true;
            if (!context.IsCurrent || row.Children.Count != 1 || row.Children[0] is not string) return;
            if (row.Node.PhysicalPath == null) { row.Children.Clear(); Fill(row.Children, row.Node); }
            else { row.Node.Expansion = Expand(row); context.Track(row.Node.Expansion); }
        }));
        var items = new ObservableCollection<object>();
        Fill(items, root);
        if (items.Count == 0) items.Add(new TextBlock { Text = root.PhysicalPath==null?"Empty archive folder":"Empty folder", Margin = new(8) });
        tree.ItemsSource = items;
        if (root.PhysicalPath != null) FileActions(tree, root.PhysicalPath);
        return tree;
    }

    const string NativeName = "FolderPreview";
#if DEBUG
    internal static Action<ProcessStartInfo> OpenForVerification;
#endif

    static DependencyObject Up(DependencyObject d) => d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    static bool MenuKey(Key key, ModifierKeys modifiers) => key == Key.Apps && modifiers == ModifierKeys.None || key == Key.F10 && modifiers == ModifierKeys.Shift;

    /// PREVIEW-52: the keys a native folder preview handles itself, which the main window's file shortcuts leave to it.
    internal static bool OwnsKey(DependencyObject source, Key key, ModifierKeys modifiers)
    {
        if (!(key == Key.Enter && modifiers == ModifierKeys.None || key == Key.C && modifiers == ModifierKeys.Control || MenuKey(key, modifiers))) return false;
        for (var d = source; d != null; d = Up(d)) if (d is TreeView { Name: NativeName }) return true;
        return false;
    }

    // PREVIEW-52: a native folder's rows act as files: Windows' menu (with Show in folder and Copy path), the folder's
    // background menu, Enter or a double-click opens a file, Ctrl+C copies it and it can be dragged out. Archive rows
    // have no file on disk, so they keep their read-only tree.
    static void FileActions(TreeView tree, string folder)
    {
        tree.Name = NativeName;
        TreeViewItem RowAt(object source)
        {
            for (var d = source as DependencyObject; d != null && d != tree; d = Up(d)) if (d is TreeViewItem row) return row;
            return null;
        }
        static Row DataOf(TreeViewItem row) => row?.DataContext as Row;
        // after a menu command or a drag the file may be gone (deleted, moved); its row goes with it
        static async void Prune(Row data, string path)
        {
            if (await BrowsedPath.Soon(() => !File.Exists(path) && !System.IO.Directory.Exists(path))) data?.ParentCollection?.Remove(data);
        }
        async void Menu(Row data, (int X, int Y)? at)
        {
            var owner = Window.GetWindow(tree) ?? Application.Current.MainWindow;
            if (owner == null) return;
            if (data?.Node.Path is { } path)
            {
                await ShellMenu.ShowAsync(owner, System.IO.Path.GetDirectoryName(path.TrimEnd('\\')), new[] { path }, rename: false,
                    top: new (string, Action)[] { ("&Show in folder", () => (Application.Current.MainWindow as MainWindow)?.RevealItem(path)), ("Copy &path", () => Clipboard.SetText(path)) }, at: at);
                Prune(data, path);
            }
            else _ = ShellMenu.ShowAsync(owner, folder, Array.Empty<string>(), rename: false, at: at);
        }
        async void Open(Node node)
        {
            if (node is not { Directory: false }) return;
            var start = new ProcessStartInfo(node.Path) { UseShellExecute = true, WorkingDirectory = System.IO.Path.GetDirectoryName(node.Path) ?? "" };
#if DEBUG
            if (OpenForVerification != null) { OpenForVerification(start); return; }
#endif
            try { await BrowsedPath.Soon(() => Process.Start(start)); }
            catch (Win32Exception error) when (error.NativeErrorCode == 1223) { } // cancelled in Windows' own dialog
            catch (Win32Exception error) { MessageBox.Show(Window.GetWindow(tree), "Could not open: " + error.Message, "Pathweft", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }
        tree.MouseRightButtonUp += (_, e) =>
        {
            var row = RowAt(e.OriginalSource);
            if (row != null) row.IsSelected = true;
            Menu(DataOf(row), null); e.Handled = true;
        };
        tree.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left && DataOf(RowAt(e.OriginalSource)) is { Node: { Directory: false } node }) { Open(node); e.Handled = true; }
        };
        tree.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var selected = tree.SelectedItem as Row;
            var row = RowAt(e.OriginalSource) ?? RowAt(Keyboard.FocusedElement);
            if (row != null && !ReferenceEquals(row.DataContext, selected)) row = null;
            if (MenuKey(key, Keyboard.Modifiers))
            {
                var point = (row ?? (FrameworkElement)tree).PointToScreen(new Point(32, 22));
                Menu(selected, ((int)point.X, (int)point.Y)); e.Handled = true;
            }
            else if (key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && selected != null)
            {
                if (selected.Node.Directory) { if (row != null) row.IsExpanded = !row.IsExpanded; }
                else Open(selected.Node);
                e.Handled = true;
            }
            else if (key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && selected?.Node.Path is { } path)
            {
                Clipboard.SetFileDropList(new StringCollection { path }); e.Handled = true;
            }
        };
        TreeViewItem pressed = null; Point pressedAt = default;
        tree.PreviewMouseLeftButtonDown += (_, e) => { pressed = RowAt(e.OriginalSource); pressedAt = e.GetPosition(tree); };
        tree.PreviewMouseMove += (_, e) =>
        {
            if (pressed == null) return;
            if (e.LeftButton != MouseButtonState.Pressed) { pressed = null; return; }
            var now = e.GetPosition(tree);
            if (Math.Abs(now.X - pressedAt.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(now.Y - pressedAt.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var row = pressed; pressed = null;
            if (DataOf(row) is not { Node.Path: { } path } data) return;
            DragDrop.DoDragDrop(row, new DataObject(DataFormats.FileDrop, new[] { path }), DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
            Prune(data, path);
        };
    }
}
