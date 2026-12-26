using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Heft.Core;

namespace Heft;

public sealed record DlgRow(string Left, string Right, string Path);

public partial class MainWindow : Window
{
    static readonly long[] Sizes = [0, 1L << 20, 100L << 20, 1L << 30, 10L << 30];
    static readonly int[] Months = [0, 1, 6, 12, 36];
    static readonly string[] CatNames = ["Video", "Images", "Audio", "Documents", "Archives", "Apps", "Other"];

    readonly ScanClient fast = new();
    readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    FileIndex? ix;
    QueryResult res = new();
    Query q = new();
    CancellationTokenSource scanStop = new(), queryStop = new();
    string scanNote = "";
    int tickedCount, lastTick = -1;
    long tickedSize;
    bool busy, standardOnly;
    TaskCompletionSource<bool>? dialog;
    IInputElement? dialogReturn;
    readonly RadioButton[] chips = new RadioButton[8];

    public MainWindow()
    {
        InitializeComponent();
        for (int i = 0; i < 8; i++)
        {
            int c = i - 1;
            chips[i] = new RadioButton { Style = (Style)FindResource("Chip"), GroupName = "cat", IsChecked = i == 0 };
            chips[i].Checked += (_, _) => { q = q with { Cat = c < 0 ? null : (Category)c }; Refresh(true); };
            Chips.Children.Add(chips[i]);
        }
        SearchBox.TextChanged += (_, _) => { SearchHint.Visibility = SearchBox.Text == "" ? Visibility.Visible : Visibility.Collapsed; q = q with { Text = SearchBox.Text }; Refresh(true); };
        SizeBox.SelectionChanged += (_, _) => { q = q with { MinSize = Sizes[SizeBox.SelectedIndex] }; Refresh(true); };
        AgeBox.SelectionChanged += (_, _) =>
        {
            int m = Months[AgeBox.SelectedIndex];
            q = q with { ModifiedBefore = m == 0 ? long.MaxValue : DateTime.UtcNow.AddMonths(-m).ToFileTimeUtc() }; Refresh(true);
        };
        toastTimer.Tick += (_, _) => { toastTimer.Stop(); Toast.Visibility = Visibility.Collapsed; };
        App.ThemeChanged += () => { DrawSummary(); Files.Items.Refresh(); };
        PreviewKeyDown += Window_KeyDown;
        Closed += (_, _) => { scanStop.Cancel(); fast.Dispose(); };
        ContentRendered += (_, _) =>
        {
            foreach (var d in Drive.Internal()) DriveBox.Items.Add(d);
            DriveBox.SelectionChanged += (_, _) => _ = ScanAsync();
            if (DriveBox.Items.Count > 0) DriveBox.SelectedIndex = 0; else Status.Text = "No internal drives found.";
        };
        DrawHeads();
    }

    // ---------------------------------------------------------------- scanning

    async Task ScanAsync()
    {
        if (busy || DriveBox.SelectedItem is not Drive drive) return;
        busy = true;
        scanStop = new(); var ct = scanStop.Token;
        ShowScan($"Scanning {drive.Root[..2]}", "Windows will ask for permission to read the drive's file index.", true);
        var sw = Stopwatch.StartNew(); string note = "";
        try
        {
            FileIndex? found = null;
            if (drive.Ntfs && !standardOnly)
            {
                try
                {
                    bool started = false;
                    found = await fast.ScanAsync(drive.Root, pct =>
                    {
                        if (!started) { started = true; sw.Restart(); } // don't count time spent on the permission prompt
                        Dispatcher.BeginInvoke(() => { ScanText.Text = "Reading the file index"; ScanBar.IsIndeterminate = false; ScanBar.Value = pct; });
                    }, ct);
                }
                catch (ElevationDeclinedException) { standardOnly = true; note = "standard scan, because permission was declined"; }
                catch (IOException e) { note = $"standard scan, because the fast scan failed: {e.Message}"; }
            }
            if (found == null)
            {
                sw.Restart(); ScanBar.IsIndeterminate = true; ScanText.Text = "Going through folders";
                long last = 0;
                found = await Task.Run(() => FolderWalker.Scan(drive.Root, n =>
                {
                    long now = Environment.TickCount64; if (now - Interlocked.Read(ref last) < 100) return;
                    Interlocked.Exchange(ref last, now); Dispatcher.BeginInvoke(() => ScanText.Text = $"{n:N0} files so far");
                }, ct));
                if (found.Blocked > 0) note += $"{(note == "" ? "" : ", ")}{found.Blocked:N0} folders couldn't be read";
            }
            await Task.Run(found.Finish);
            var took = sw.Elapsed;
            ix = found; tickedCount = 0; tickedSize = 0; lastTick = -1; OnlyTicked.IsChecked = false;
            q = q with { Folder = -1, OnlyTicked = false }; FolderChip.Visibility = Visibility.Collapsed;
            scanNote = $"scanned in {took.TotalSeconds:N1} s" + (note == "" ? "" : $" ({note})");
            busy = false;
            await RefreshAsync(true); UpdateTicks();
            ScanView.Visibility = Visibility.Collapsed; Body.IsEnabled = true;
            SearchBox.Focus();
            // Work out the other sort orders now, so the first click on a column is instant.
            _ = Task.Run(() => { foreach (var k in Enum.GetValues<SortKey>()) found.Order(k); });
        }
        catch (OperationCanceledException)
        {
            busy = false;
            if (ix != null) { ScanView.Visibility = Visibility.Collapsed; Body.IsEnabled = true; Toasty("Scan cancelled. Still showing the last results.", false); }
            else ShowScan("Scan cancelled", "Nothing was changed.", false);
        }
        catch (Exception e) { busy = false; ShowScan("The scan didn't finish", e.Message, false); }
    }

    void ShowScan(string title, string text, bool running)
    {
        ScanTitle.Text = title; ScanText.Text = text; ScanBar.IsIndeterminate = running; ScanBar.Value = 0;
        ScanBar.Visibility = running ? Visibility.Visible : Visibility.Hidden;
        ScanCancel.Content = running ? "Cancel" : "Scan again";
        ScanView.Visibility = Visibility.Visible; Body.IsEnabled = false;
    }
    void ScanCancel_Click(object s, RoutedEventArgs e) { if (busy) scanStop.Cancel(); else _ = ScanAsync(); }
    void Rescan_Click(object s, RoutedEventArgs e) => _ = ScanAsync();

    // ---------------------------------------------------------------- list

    void Refresh(bool top) => _ = RefreshAsync(top);

    async Task RefreshAsync(bool top)
    {
        if (ix is not { } index) return;
        queryStop.Cancel(); var ct = (queryStop = new()).Token; var ask = q;
        QueryResult r;
        try { r = await Task.Run(() => Search.Run(index, ask, ct), ct); }
        catch (OperationCanceledException) { return; }
        if (ct.IsCancellationRequested || !ReferenceEquals(ix, index)) return;
        res = r; lastTick = -1;
        var keep = Files.SelectedItem as Row;
        double at = top ? 0 : Scroller()?.VerticalOffset ?? 0;
        Files.ItemsSource = new RowList(index, r);
        int pos = keep != null && ReferenceEquals(keep.Index, index) ? Array.IndexOf(r.Items, keep.Id) : -1;
        Files.SelectedItem = pos >= 0 ? Files.Items[pos] : null;
        Scroller()?.ScrollToVerticalOffset(at);
        Empty.Visibility = r.Items.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        DrawSummary(); UpdateTickAll();
    }

    ScrollViewer? Scroller() => VisualTreeHelper.GetChildrenCount(Files) > 0 ? VisualTreeHelper.GetChild(Files, 0) as ScrollViewer : null;

    void DrawSummary()
    {
        if (ix == null) return;
        Bar.ColumnDefinitions.Clear(); Bar.Children.Clear();
        long all = res.CatSize.Sum(); int col = 0;
        for (int c = 0; c < 7; c++)
        {
            if (res.CatSize[c] == 0) continue;
            Bar.ColumnDefinitions.Add(new() { Width = new(Math.Max(res.CatSize[c], all / 400.0), GridUnitType.Star) });
            var seg = new Border { Background = App.Cats[c], Margin = new(0, 0, 2, 0), Opacity = q.Cat is { } on && (int)on != c ? .3 : 1, Cursor = Cursors.Hand, ToolTip = $"{CatNames[c]}: {Fmt.Size(res.CatSize[c])}" };
            int pick = c + 1; seg.MouseLeftButtonUp += (_, _) => chips[pick].IsChecked = true;
            Grid.SetColumn(seg, col++); Bar.Children.Add(seg);
        }
        for (int i = 0; i < 8; i++)
        {
            var t = new TextBlock();
            if (i > 0) t.Inlines.Add(new System.Windows.Documents.Run("●  ") { Foreground = App.Cats[i - 1], FontSize = 10 });
            t.Inlines.Add(i == 0 ? "All" : CatNames[i - 1]);
            var size = new System.Windows.Documents.Run("  " + Fmt.Size(i == 0 ? all : res.CatSize[i - 1]));
            size.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Text2");
            t.Inlines.Add(size); chips[i].Content = t;
        }
        Status.Text = $"{Fmt.Files(res.Items.Length)}, {Fmt.Size(res.Total)}  ·  {scanNote}";
    }

    void DrawHeads()
    {
        foreach (var (b, k) in new[] { (HType, SortKey.Type), (HName, SortKey.Name), (HSize, SortKey.Size), (HModified, SortKey.Modified), (HFolder, SortKey.Folder) })
        {
            bool on = q.Sort == k, down = k == SortKey.Size ? !q.Reverse : q.Reverse;
            b.Content = k + (on ? down ? "  ↓" : "  ↑" : "");
            b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
    void Head_Click(object s, RoutedEventArgs e)
    {
        var k = Enum.Parse<SortKey>((string)((Button)s).Tag);
        q = q with { Sort = k, Reverse = q.Sort == k && !q.Reverse };
        DrawHeads(); Refresh(true);
    }

    void ClearAll_Click(object s, RoutedEventArgs e)
    {
        SearchBox.Text = ""; SizeBox.SelectedIndex = 0; AgeBox.SelectedIndex = 0; chips[0].IsChecked = true; OnlyTicked.IsChecked = false;
        FolderChip.Visibility = Visibility.Collapsed; q = q with { Folder = -1, OnlyTicked = false }; Refresh(true);
    }
    void ClearFolder_Click(object s, RoutedEventArgs e) { FolderChip.Visibility = Visibility.Collapsed; q = q with { Folder = -1 }; Refresh(true); }

    // ---------------------------------------------------------------- ticking

    void SetTick(int id, bool on)
    {
        if (ix!.Ticked[id] == on) return;
        ix.Ticked[id] = on; tickedCount += on ? 1 : -1; tickedSize += on ? ix.Size[id] : -ix.Size[id];
    }
    void Tick_Click(object s, RoutedEventArgs e)
    {
        if (((FrameworkElement)s).DataContext is not Row r) return;
        bool on = !r.Ticked;
        if (Keyboard.Modifiers == ModifierKeys.Shift && lastTick >= 0 && lastTick < res.Items.Length)
        {
            for (int p = Math.Min(lastTick, r.Pos); p <= Math.Max(lastTick, r.Pos); p++) SetTick(res.Items[p], on);
            RefreshRows();
        }
        else { SetTick(r.Id, on); r.Refresh(); }
        lastTick = r.Pos; UpdateTicks();
    }
    void TickAll_Click(object s, RoutedEventArgs e)
    {
        bool on = TickAll.IsChecked == true;
        foreach (var id in res.Items) SetTick(id, on);
        RefreshRows(); UpdateTicks();
    }
    void TickOne_Click(object s, RoutedEventArgs e) => TickSelected();
    void TickSelected()
    {
        if (Files.SelectedItem is not Row r) return;
        SetTick(r.Id, !r.Ticked); lastTick = r.Pos; RefreshRows(); UpdateTicks();
    }
    void Untick_Click(object s, RoutedEventArgs e)
    {
        Array.Clear(ix!.Ticked); tickedCount = 0; tickedSize = 0; UpdateTicks();
        if (OnlyTicked.IsChecked == true) { OnlyTicked.IsChecked = false; q = q with { OnlyTicked = false }; Refresh(true); } else RefreshRows();
    }
    void OnlyTicked_Click(object s, RoutedEventArgs e)
    {
        // Reviewing shows every ticked file, whatever search or filter is set.
        bool on = OnlyTicked.IsChecked == true;
        if (on) ClearAll_Click(s, e);
        OnlyTicked.IsChecked = on; q = q with { OnlyTicked = on }; UpdateTicks(); Refresh(true);
    }
    /// <summary>Repaints ticks on the rows currently on screen, keeping scroll position and keyboard focus.</summary>
    void RefreshRows()
    {
        void Walk(DependencyObject o)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
                if (VisualTreeHelper.GetChild(o, i) is var c && c is ListBoxItem { DataContext: Row r }) r.Refresh(); else Walk(c);
        }
        Walk(Files);
    }
    void UpdateTicks()
    {
        TickBar.Visibility = tickedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        TickText.Text = $"{Fmt.Files(tickedCount)} ticked, {Fmt.Size(tickedSize)}";
        OnlyTicked.Content = OnlyTicked.IsChecked == true ? "Back to list" : "Review";
        DeleteBtn.IsEnabled = tickedCount > 0;
        UpdateTickAll();
    }
    void UpdateTickAll() => TickAll.IsChecked = ix != null && res.Items.Length > 0 && tickedCount >= res.Items.Length && res.Items.All(i => ix.Ticked[i]);

    // ---------------------------------------------------------------- details

    async void Files_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        var r = Files.SelectedItem as Row;
        Details.Visibility = r == null ? Visibility.Collapsed : Visibility.Visible;
        NoDetails.Visibility = r == null ? Visibility.Visible : Visibility.Collapsed;
        if (r == null) return;
        var i = r.Index; bool online = (i.Flags[r.Id] & (byte)FileFlags.OnlineOnly) != 0;
        DName.Text = r.Name; DSize.Text = r.Size; DFolder.Text = r.Folder;
        var d = Fmt.Date(i.Modified[r.Id]); DDate.Text = d == DateTime.MinValue ? "Unknown" : $"{d:d MMMM yyyy}, {Fmt.Ago(d)}";
        var notes = new List<string>();
        if (online) notes.Add($"Stored online only ({Fmt.Size(i.Logical[r.Id])}). Deleting it frees no space here and also removes it from the cloud.");
        else if (i.Logical[r.Id] - i.Size[r.Id] > 4096) notes.Add($"Compressed on disk. Full size is {Fmt.Size(i.Logical[r.Id])}.");
        if (i.Links[r.Id] > 1) notes.Add($"This file appears in {i.Links[r.Id]} places. Space is freed only when all of them are deleted.");
        DNote.Text = string.Join("\n", notes); DNote.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DImage.Source = null;
        await Task.Delay(60); // skip previews while arrowing quickly through the list
        if (!r.Equals(Files.SelectedItem)) return;
        var img = await ShellTools.PreviewAsync(r.Path, online);
        if (r.Equals(Files.SelectedItem)) DImage.Source = img;
    }

    void Try(Action<string> act)
    {
        if (Files.SelectedItem is not Row r) return;
        if (!File.Exists(r.Path)) { Toasty("That file is no longer there. Rescan to update the list.", false); return; }
        try { act(r.Path); }
        catch (Exception x) when (x is System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException) { Toasty(x.Message, false); }
    }
    void Show_Click(object s, RoutedEventArgs e) => Try(ShellTools.Reveal);
    void Open_Click(object s, RoutedEventArgs e) => Try(ShellTools.Open);
    void Copy_Click(object s, RoutedEventArgs e) => Try(p => { Clipboard.SetText(p); Toasty("Path copied", false); });
    void Only_Click(object s, RoutedEventArgs e)
    {
        if (Files.SelectedItem is not Row r) return;
        FolderChipText.Text = "Only " + r.Folder; FolderChip.Visibility = Visibility.Visible;
        q = q with { Folder = r.Index.FileDir[r.Id] }; Refresh(true);
    }
    void Row_DoubleClick(object s, MouseButtonEventArgs e) { if (e.ChangedButton == MouseButton.Left && e.OriginalSource is not System.Windows.Shapes.Path) Try(ShellTools.Reveal); }
    void Row_RightDown(object s, MouseButtonEventArgs e) => ((ListBoxItem)s).IsSelected = true;
    void Menu_Opened(object s, RoutedEventArgs e) { if (Files.SelectedItem == null) ((ContextMenu)s).IsOpen = false; }

    // ---------------------------------------------------------------- deleting

    async void Delete_Click(object s, RoutedEventArgs e) => await DeleteAsync();

    async Task DeleteAsync()
    {
        if (busy || ix is not { } index || DialogView.IsVisible) return;
        var ids = Enumerable.Range(0, index.Count).Where(i => index.Ticked[i]).ToArray(); // largest first
        if (ids.Length == 0) return;
        busy = true;
        try
        {
            long size = ids.Sum(i => index.Size[i]); var bin = Recycler.Bin(index.Root);
            if (bin.Disabled) { await Ask("The Recycle Bin is turned off", "Heft only deletes through the Recycle Bin, so files can be restored. Turn it back on in the Recycle Bin's properties, then try again.", [], null); return; }
            if (bin.Capacity >= 0 && size > bin.Capacity)
            {
                await Ask("That's more than the Recycle Bin can hold", $"You ticked {Fmt.Size(size)}, and the bin holds up to {Fmt.Size(bin.Capacity)}. Delete in smaller batches and empty the bin in between, or raise the limit in the Recycle Bin's properties.", [], null); return;
            }
            var text = "You can restore them from the Recycle Bin. The space is freed when you empty it.";
            if (bin.Capacity >= 0 && size + bin.Used > bin.Capacity) text += $"\n\nThe bin already holds {Fmt.Size(bin.Used)} of its {Fmt.Size(bin.Capacity)} limit, so Windows may permanently remove older items to make room.";
            int online = ids.Count(i => (index.Flags[i] & (byte)FileFlags.OnlineOnly) != 0);
            if (online > 0) text += $"\n\n{Fmt.Files(online)} stored online only. Deleting also removes from the cloud.";
            var rows = ids.Select(i => new DlgRow(index.Name(i).ToString(), Fmt.Size(index.Size[i]), index.FullPath(i))).ToList();
            if (!await Ask($"Move {Fmt.Files(ids.Length)} ({Fmt.Size(size)}) to the Recycle Bin?", text, rows, "Move to Recycle Bin")) return;

            Body.IsEnabled = false; Status.Text = $"Moving {Fmt.Files(ids.Length)} to the Recycle Bin";
            var rep = await Recycler.DeleteAsync(rows.Select(r => r.Path).ToList(), new WindowInteropHelper(this).Handle,
                p => Dispatcher.BeginInvoke(() => { if (!Body.IsEnabled) Status.Text = $"Moving {Fmt.Files(ids.Length)} to the Recycle Bin, {p}%"; }));
            long freed = 0; int done = 0;
            for (int k = 0; k < ids.Length; k++)
                if (rep.Removed.Contains(rows[k].Path)) { SetTick(ids[k], false); index.Gone[ids[k]] = true; freed += index.Size[ids[k]]; done++; }
            Body.IsEnabled = true;
            if (tickedCount == 0) { OnlyTicked.IsChecked = false; q = q with { OnlyTicked = false }; }
            await RefreshAsync(false); UpdateTicks();
            if (done > 0) Toasty($"Moved {Fmt.Files(done)} ({Fmt.Size(freed)})", true);
            if (rep.Failed.Count > 0)
                await Ask($"{Fmt.Files(rep.Failed.Count)} couldn't be moved", "These are still where they were, and still ticked.", rep.Failed.Select(f => new DlgRow(Path.GetFileName(f.Path), f.Reason, f.Path)).ToList(), null);
        }
        finally { busy = false; Body.IsEnabled = true; }
    }

    /// <summary>Shows the in-window dialog. With no action it is just a message with a Close button.</summary>
    async Task<bool> Ask(string title, string text, List<DlgRow> rows, string? action)
    {
        DlgTitle.Text = title; DlgText.Text = text;
        DlgList.ItemsSource = rows; DlgList.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DlgYes.Style = (Style)FindResource("BtnDanger"); DlgYes.Content = action; DlgYes.Visibility = action == null ? Visibility.Collapsed : Visibility.Visible;
        DlgNo.Content = action == null ? "Close" : "Cancel";
        dialogReturn = Keyboard.FocusedElement; dialog = new();
        Body.IsEnabled = false; DialogView.Visibility = Visibility.Visible; UpdateLayout(); Keyboard.Focus(DlgNo);
        bool yes = await dialog.Task;
        DialogView.Visibility = Visibility.Collapsed; Body.IsEnabled = true; Keyboard.Focus(dialogReturn);
        return yes;
    }
    void DlgYes_Click(object s, RoutedEventArgs e) => dialog?.TrySetResult(true);
    void DlgNo_Click(object s, RoutedEventArgs e) => dialog?.TrySetResult(false);

    void Toasty(string text, bool bin)
    {
        ToastText.Text = text; ToastBtn.Visibility = bin ? Visibility.Visible : Visibility.Collapsed;
        Toast.Visibility = Visibility.Visible; toastTimer.Stop(); toastTimer.Start();
    }
    void OpenBin_Click(object s, RoutedEventArgs e) => ShellTools.OpenBin();

    // ---------------------------------------------------------------- keyboard

    void Window_KeyDown(object s, KeyEventArgs e)
    {
        if (DialogView.IsVisible) { if (e.Key == Key.Escape) { DlgNo_Click(s, e); e.Handled = true; } return; }
        if (ScanView.IsVisible) return;
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (e.Key == Key.F5) { _ = ScanAsync(); e.Handled = true; }
        else if (ctrl && e.Key == Key.F) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.Escape && SearchBox.Text != "") { SearchBox.Text = ""; e.Handled = true; }
        else if (e.Key == Key.Down && SearchBox.IsKeyboardFocused && Files.Items.Count > 0)
        {
            Files.SelectedIndex = 0; Files.UpdateLayout();
            (Files.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus(); e.Handled = true;
        }
    }
    void Files_KeyDown(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Space) TickSelected();
        else if (e.Key == Key.Enter) Try(ShellTools.Reveal);
        else if (e.Key == Key.Delete) { if (tickedCount == 0) TickSelected(); _ = DeleteAsync(); }
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) Copy_Click(s, e);
        else return;
        e.Handled = true;
    }
}
