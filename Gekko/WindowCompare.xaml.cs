using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Shapes;
using System.Windows.Interop;

namespace Gekko
{
    /// <summary>One row in the numbered list: a databank (Datafiles state) or a folder (Folders state).</summary>
    public sealed class BankItem : INotifyPropertyChanged
    {
        static readonly Brush GreyNumber = BankColors.FromRgb(0xB4, 0xB4, 0xB4);

        int position;
        bool inComparison;
        bool hiddenInDiagram;
        bool isDragging;
        string contents;

        public BankItem(CompareBank bank)
        {
            Bank = bank;
        }

        /// <summary>A row for a folder (Folders state).</summary>
        public static BankItem ForFolder(string path)
        {
            return new BankItem((CompareBank)null) { FolderPath = path, IsFolderRow = true };
        }

        /// <summary>The empty row always at the end of the list (no bank or folder). Its [Recent] button adds one.</summary>
        public static BankItem CreatePlaceholder(bool folderList)
        {
            return new BankItem((CompareBank)null) { IsFolderRow = folderList };
        }

        public CompareBank Bank { get; }
        public string FolderPath { get; private set; }
        public bool IsFolderRow { get; private set; }
        public bool IsPlaceholder => Bank == null && FolderPath == null;

        /// <summary>The file or folder path that identifies the row (null for artificial data and the empty row).</summary>
        public string SourcePath => FolderPath ?? Bank?.FilePath;

        public string Name => Bank != null ? Bank.Name : FolderPath != null ? FolderResult.FolderName(FolderPath) : "";

        public string PathText
        {
            get
            {
                if (IsPlaceholder) return IsFolderRow ? "(drop a folder here)" : "(drop a datafile here)";
                return FolderPath ?? Bank.FilePath ?? "(artificial data)";
            }
        }

        /// <summary>
        /// The Series/Files column, a plain number set by the window: banks, the number of series in the selected
        /// frequency that pass the filter (as in the diagram's boxes); folders, the number of files (when compared).
        /// </summary>
        public string SeriesText => IsPlaceholder ? "" : contents ?? "";

        public void SetContents(string text)
        {
            contents = text;
            Raise(nameof(SeriesText));
        }

        /// <summary>The number badge is not shown on the empty row.</summary>
        public Visibility RowVisibility => IsPlaceholder ? Visibility.Collapsed : Visibility.Visible;

        /// <summary>
        /// True for the databanks opened from the Folders state while folders are selected: they belong to the folder
        /// file, so they cannot be replaced (Recent) or removed (X) here.
        /// </summary>
        public bool Locked
        {
            get { return locked; }
            set
            {
                if (locked == value) return;
                locked = value;
                Raise(nameof(RecentVisibility));
                Raise(nameof(RemoveVisibility));
            }
        }

        bool locked;

        public Visibility RecentVisibility => Locked ? Visibility.Collapsed : Visibility.Visible;
        public Visibility RemoveVisibility => IsPlaceholder || Locked ? Visibility.Collapsed : Visibility.Visible;

        public string RecentTip
        {
            get
            {
                string what = IsFolderRow ? "folder" : "datafile";
                return IsPlaceholder
                    ? "Add one of the most recently compared " + what + "s"
                    : "Replace this " + what + " with one of the most recently compared " + what + "s";
            }
        }

        public int Position
        {
            get { return position; }
            set
            {
                if (position == value) return;
                position = value;
                Raise(nameof(Position));
                Raise(nameof(NumberBrush));
            }
        }

        /// <summary>True for the first 2 or 3 rows, which are the ones in the diagram.</summary>
        public bool InComparison
        {
            get { return inComparison; }
            set
            {
                if (inComparison == value) return;
                inComparison = value;
                Raise(nameof(InComparison));
                Raise(nameof(NumberBrush));
                Raise(nameof(ItemOpacity));
            }
        }

        /// <summary>True when the row is compared but hidden (hide link) or greyed out by a focus on another one.</summary>
        public bool HiddenInDiagram
        {
            get { return hiddenInDiagram; }
            set
            {
                if (hiddenInDiagram == value) return;
                hiddenInDiagram = value;
                Raise(nameof(HiddenInDiagram));
                Raise(nameof(NumberBrush));
            }
        }

        /// <summary>True while the row is being dragged (shown in bold).</summary>
        public bool IsDragging
        {
            get { return isDragging; }
            set
            {
                if (isDragging == value) return;
                isDragging = value;
                Raise(nameof(IsDragging));
            }
        }

        /// <summary>The number badge has the circle's color for compared rows that are shown, grey otherwise.</summary>
        public Brush NumberBrush => InComparison && !HiddenInDiagram ? BankColors.Solid(Position - 1) : GreyNumber;
        public double ItemOpacity => InComparison || IsPlaceholder ? 1.0 : 0.6;

        public event PropertyChangedEventHandler PropertyChanged;

        void Raise(string property)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        }
    }

    /// <summary>One line in the Files tab (Folders state).</summary>
    public sealed class FileRow
    {
        public FileComparison File { get; set; }
        public string Text { get; set; }
        public Brush Foreground { get; set; }
        public string Tip { get; set; }
        public Cursor Cursor { get; set; }

        /// <summary>Grey for the file last opened in the Datafiles state (like the bookmarked name in the Names tab).</summary>
        public Brush Background { get; set; }
    }

    /// <summary>
    /// Compares 2 or 3 databanks ("Datafiles" state: series inside) or 2 or 3 folders ("Folders" state: data files
    /// inside). Both states share the list at the top, the Venn diagram, the controls and the tabs; each state keeps
    /// its own list, comparison and selection, so switching back and forth loses nothing. Clicking a file found in
    /// several folders opens those files in the Datafiles state.
    /// </summary>
    public partial class WindowCompare : Window
    {
        enum CompareState { Datafiles, Folders }

        /// <summary>The view settings of one state, swapped in and out when switching state.</summary>
        sealed class ViewState
        {
            public int SelectedMask;
            public int SelectedBank = -1;
            public FlagFilter Found = FlagFilter.Any;
            public int FocusSlot = -1;
            public bool[] ActiveBeforeFocus;
            public bool[] Active = { true, true, true };

            // The filter box: series names (Datafiles) or data files (Folders). Swapped in by SwitchState only.
            public string FilterText = "";
            public bool FilterRegex;
        }

        const string DragFormat = "GekkoBankCompareItem";
        static readonly Brush DropHighlight = BankColors.FromRgb(0x2E, 0x6D, 0xB4);
        static readonly Brush DropNormal = BankColors.FromRgb(0x99, 0x99, 0x99);
        static readonly Brush InvalidBack = BankColors.FromRgb(0xFB, 0xE3, 0xE3);
        static readonly Brush AutoPeriodBrush = BankColors.FromRgb(0x88, 0x88, 0x88);
        // Found names/files in the Names/Files tab, same dark red as the red numbers in the diagram.
        static readonly Brush DeviatingNameBrush = BankColors.DeviationText;
        static readonly Brush RecentPathBrush = BankColors.FromRgb(0x88, 0x88, 0x88);
        static readonly Brush ToggleIconBrush = BankColors.FromRgb(0x44, 0x44, 0x44);
        // The background of the bookmarked name in the Names tab (the one last clicked to see its values).
        static readonly Brush BookmarkBrush = BankColors.FromRgb(0xE0, 0xE0, 0xE0);
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // Length of the "Recent" lists (LRU, stored in the user settings).
        const int MaxRecentBanks = 20;
        const char RecentSeparator = '|';  // cannot occur in a Windows path

        // ---- The two states. 'banks' is the list of the current state, so the list code serves both.
        CompareState state = CompareState.Datafiles;
        readonly ObservableCollection<BankItem> bankItems = new ObservableCollection<BankItem>();
        readonly ObservableCollection<BankItem> folderItems = new ObservableCollection<BankItem>();
        readonly CompositeCollection bankListSource;
        readonly CompositeCollection folderListSource;
        readonly ViewState datafilesView = new ViewState();
        readonly ViewState foldersView = new ViewState { FilterText = FolderCompareEngine.DefaultFileFilter };
        // What a state needs when it is shown again, after changes made while the other state was shown:
        // DirtyRecompute (the filter or a threshold changed) or DirtyList (its list changed: BanksChanged).
        const int DirtyNone = 0, DirtyRecompute = 1, DirtyList = 2;
        int datafilesDirty;
        int foldersDirty;

        ObservableCollection<BankItem> banks => state == CompareState.Folders ? folderItems : bankItems;
        ViewState View => state == CompareState.Folders ? foldersView : datafilesView;
        IVennModel Model => state == CompareState.Folders ? (IVennModel)folderResult : current;

        // ---- Settings shared by both states (the panel to the right of the diagram): compare first 2 or 3,
        // the period, the check and its thresholds. The filter box is per state: series names (Datafiles) or data
        // files (Folders, "*.gbk" to begin with). The frequency (buttons at the top, right of the Folders | Datafiles
        // switch) is only used by the Datafiles state; the Folders state checks all frequencies of each file.
        readonly CheckSettings settings = new CheckSettings();
        bool compare3Choice = true;  // the user's choice; "first 3" is used when the list has 3 or more
        bool[] active = { true, true, true };
        readonly DispatcherTimer recomputeTimer;
        bool ready;
        bool busy;
        bool loadingFilter;  // the filter box is being swapped by SwitchState: no recompute

        VennResult current;          // Datafiles state
        FolderResult folderResult;   // Folders state
        CancellationTokenSource folderCts;
        int folderGeneration;
        bool folderComputing;
        string folderStatus;   // the last folder comparison's summary (or error), shown again with the Folders state
        bool folderFailed;     // the last folder comparison failed: do not start it again just by showing the state
        // Files are read both here (UI thread) and by the folder comparison (worker thread); LoadForCompare takes
        // DatabankLoader.Lock, so only one file is read at a time.
        static CompareBank LoadBank(string path)
        {
            return DatabankLoader.LoadForCompare(path);
        }

        // Summaries of data files from earlier folder comparisons in this window (keyed by path, size, time, filter).
        // Content hashes are cached on disk, between sessions: see CompareHashCache.
        readonly ConcurrentDictionary<string, object> folderCache = new ConcurrentDictionary<string, object>();
        FileComparison openedFrom;   // the folder file the datafiles were opened from, if any

        // ---- Scope: which banks/folders are shown (hide/show links) and the focus (Alt+1/2/3).
        // focusSlot is the only one shown, or -1. activeBeforeFocus is the hide/show state to return to.
        int focusSlot = -1;
        bool[] activeBeforeFocus;

        // ---- The check (tabs at the bottom of the controls panel, shared by both states) and the drill-down filters.
        //   Check:  Differences, Missings or Zeroes.
        //   Area:   one area (selectedMask != 0) or a whole bank/folder (selectedBank >= 0), or nothing.
        //   Period: the From/To boxes, as typed, in any frequency (null: open). Shared by both states; each
        //           frequency gets its own first and last period (PeriodRange).
        //   Found:  foundFilter, Any or Yes (the red number / a histogram bar): only what the check finds.
        CheckKind check = CheckKind.Differences;
        int selectedMask;
        int selectedBank = -1;
        FlagFilter foundFilter = FlagFilter.Any;
        string fromText;
        string toText;
        GekkoTime? periodAnchor;  // the first bar clicked, for Shift+click ranges (a period of the selected frequency)
        EFreq? selectedFreq;  // Datafiles: the frequency button that is pressed

        Selection selection;                                              // Datafiles: the area filter, resolved
        List<SeriesComparison> shown = new List<SeriesComparison>();      // Datafiles: series passing all filters
        FileSelection fileSelection;                                      // Folders: the area filter, resolved
        List<FileComparison> shownFiles = new List<FileComparison>();     // Folders: files passing all filters

        // Datafiles, Values tab: all series of the Names list, as lines of the virtualizing ValuesList (valuesLines makes
        // them on demand). blockStarts[k] is the line where series blockSeries[k] starts; Previous/Next jump between
        // them. The list is only set up while the tab is shown.
        List<SeriesComparison> navList = new List<SeriesComparison>();
        readonly List<int> blockStarts = new List<int>();
        readonly List<SeriesComparison> blockSeries = new List<SeriesComparison>();
        bool valuesDirty = true;
        int? pendingValuesBlock;  // scroll to this series once the list is laid out
        int valuesBlock = -1;     // the series shown at the top: set by jumps, and by scrolling by hand
        double valuesOffset = double.NaN;  // the scroll position valuesBlock belongs to
        bool applyingValuesScroll;
        string valuesTopName;     // the series at the top of the list, kept when the list is set up again
        ValuesLineList valuesLines;  // the lines of the Values list; null while DevText shows (a message, or Folders)

        List<FileComparison> fileNav = new List<FileComparison>();
        int fileNavIndex = -1;
        const string NoSelectionMessage = "Click a number, an area or a box in the diagram.";
        string devMessage = NoSelectionMessage;

        // The Names tab is a RichTextBox (for the dark red names), so keep the plain text for Copy.
        string namesPlainText = "";

        bool diagramHidden;
        GridLength savedBankListHeight = new GridLength(106);
        // The number of circles (2 or 3) the diagram row height is currently fitted to. See FitVennRow.
        int layoutSlots = 3;
        GridLength savedVennHeight = new GridLength(1.25, GridUnitType.Star);

        Point dragStart;
        BankItem dragCandidate;
        InsertionLineAdorner insertionLine;

        public WindowCompare()
        {
            InitializeComponent();

            // Create the busy circle as soon as the window has been drawn, so its visual is connected before the
            // first long piece of work (created lazily, it did not show the first time folders were dropped).
            ContentRendered += (s, e) => EnsureBusyCircle();            

            bankListSource = new CompositeCollection
            {
                new CollectionContainer { Collection = bankItems },
                BankItem.CreatePlaceholder(false)
            };
            folderListSource = new CompositeCollection
            {
                new CollectionContainer { Collection = folderItems },
                BankItem.CreatePlaceholder(true)
            };
            BankList.ItemsSource = bankListSource;
            RestoreWindowPlacement();

            recomputeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            recomputeTimer.Tick += (s, e) => Recompute();

            Venn.AreaClicked += Venn_AreaClicked;
            Venn.BankSelected += Venn_BankSelected;
            Venn.HideClicked += ToggleHidden;
            Histogram.BarClicked += Bar_Clicked;
            Histogram.BarDoubleClicked += period => Tabs.SelectedItem = NamesTab;
            BuildNamesContextMenu();
            // The RichTextBox sets (and handles) its own I-beam cursor in QueryCursor, and there is no Preview version
            // of that event; so listen to handled events too: this runs after the box and can put the hand there.
            NamesText.AddHandler(Mouse.QueryCursorEvent, new QueryCursorEventHandler(NamesText_QueryCursor), true);
            // Selecting names (mouse or keyboard) ends the bookmark, like a click does.
            NamesText.SelectionChanged += (o, e) => { if (NamesText.Selection != null && !NamesText.Selection.IsEmpty) ClearBookmark(); };

            ReadThresholds();
            UpdateDiagramToggle();

            // The grey years in the period boxes follow the datafiles in the list (see UpdateAutoPeriod).
            bankItems.CollectionChanged += (s, e) => UpdateAutoPeriod();

            ready = true;
            UpdateStateControls();
            BanksChanged();
            SetStatus("Drop datafiles to compare them (or click Folders to compare folders), drag rows to reorder.");
        }

        /// <summary>The number of banks/folders in the diagram: 1 when the list has only one, else "first 2" or "first 3".</summary>
        int SlotCount => banks.Count <= 1 ? 1 : Compare3Radio.IsChecked == true && banks.Count >= 3 ? 3 : 2;

        EFreq? SelectedFreq => selectedFreq;

        /// <summary>The period filter of the From/To boxes, for any frequency.</summary>
        PeriodRange period = PeriodRange.All;

        /// <summary>Sets the period filter (null or empty: open). Does not refresh.</summary>
        void SetPeriodTexts(string from, string to)
        {
            period = new PeriodRange(from, to);
            fromText = period.FromText;
            toText = period.ToText;
        }

        /// <summary>
        /// Folders are selected (the folder list is not empty): the Datafiles state then only compares the copies of
        /// a file opened from the Folders state, and its drop field is switched off.
        /// </summary>
        bool DatafilesLocked => folderItems.Count > 0;

        // ---------------------------------------------------------------- user settings

        // Adjust to however the existing UserSettings instance is reached in Gekko. Use the shared
        // instance rather than a new UserSettings(): two instances saving would overwrite each other.
        static UserSettings Settings => Globals.userSettings;

        /// <summary>Size and position from the last session, kept inside the screen(s) present now.</summary>
        void RestoreWindowPlacement()
        {
            UserSettings s = Settings;
            double w = s.CompareWindowWidth;
            double h = s.CompareWindowHeight;
            if (w <= 0 || h <= 0) return;  // never saved: keep the XAML defaults

            double screenLeft = SystemParameters.VirtualScreenLeft;
            double screenTop = SystemParameters.VirtualScreenTop;
            double screenWidth = SystemParameters.VirtualScreenWidth;
            double screenHeight = SystemParameters.VirtualScreenHeight;

            w = Math.Max(MinWidth, Math.Min(w, screenWidth));
            h = Math.Max(MinHeight, Math.Min(h, screenHeight));
            double left = Math.Max(screenLeft, Math.Min(s.CompareWindowLeftDistance, screenLeft + screenWidth - w));
            double top = Math.Max(screenTop, Math.Min(s.CompareWindowTopDistance, screenTop + screenHeight - h));

            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = w;
            Height = h;
            Left = left;
            Top = top;
        }

        /// <summary>The splitters can only be set once the rows have their actual sizes.</summary>
        void Window_Loaded(object sender, RoutedEventArgs e)
        {
            UserSettings s = Settings;

            double bankListHeight = s.CompareWindowSplitterDistance1;
            if (bankListHeight > 0)
            {
                // Leave room for the diagram (200), splitters and the tabs (150) below.
                double max = Math.Max(BankListRow.MinHeight, RootGrid.ActualHeight - 420);
                BankListRow.Height = new GridLength(Math.Max(BankListRow.MinHeight, Math.Min(bankListHeight, max)));
                UpdateLayout();
            }

            double vennHeight = s.CompareWindowSplitterDistance2;
            if (vennHeight > 0)
            {
                // Star sizes in the saved proportion, so both parts still grow when the window is resized.
                double total = VennRow.ActualHeight + DetailsRow.ActualHeight;
                double venn = Math.Max(VennRow.MinHeight, Math.Min(vennHeight, total - DetailsRow.MinHeight));
                if (venn > 0 && total - venn > 0)
                {
                    VennRow.Height = new GridLength(venn, GridUnitType.Star);
                    DetailsRow.Height = new GridLength(total - venn, GridUnitType.Star);
                }
            }

            // The saved height is for 3 circles; shrink it if the window starts out comparing 2.
            UpdateLayout();
            if (Model != null) FitVennRow(Model.SlotCount);
            FitVennRowToWidth();
        }

        /// <summary>
        /// When the circles are as big as the width allows, a taller diagram row only adds empty space above and below
        /// them: the row then shrinks to the diagram's height plus a little air (VennView.HeightFor), and the tabs below
        /// get the rest. Never below what the controls to the right need (so they do not start to scroll), and never
        /// taller: a smaller row just gives smaller circles. Done when the window loads, when the number of circles
        /// changes, when the diagram gets narrower or wider, and when the controls get shorter (e.g. a hint line goes);
        /// not when the splitter is dragged (that is the user's).
        /// </summary>
        void FitVennRowToWidth()
        {
            if (diagramHidden || Model == null || Venn.ActualWidth <= 0 || VennRow.ActualHeight <= 0) return;
            UpdateLayout();
            int slots = Model.SlotCount == 3 ? 3 : 2;
            double venn = Venn.HeightFor(Venn.ActualWidth, slots) + Venn.Margin.Top + Venn.Margin.Bottom + 2;  // + the border
            // What the controls take as laid out now (their own height plus margins), + the panel's border.
            double controls = ControlsGrid.ActualHeight + ControlsGrid.Margin.Top + ControlsGrid.Margin.Bottom + 2;
            double target = Math.Max(VennRow.MinHeight, Math.Max(venn, controls));
            if (DebugVennFit)
                SetStatus("Diagram row " + VennRow.ActualHeight.ToString("0", Inv) + ": the diagram needs " + venn.ToString("0", Inv)
                          + ", the controls " + controls.ToString("0", Inv) + ", the minimum is " + VennRow.MinHeight.ToString("0", Inv) + ".");
            if (VennRow.ActualHeight <= target + 1) return;

            double total = VennRow.ActualHeight + DetailsRow.ActualHeight;
            if (total - target <= DetailsRow.MinHeight) return;
            VennRow.Height = new GridLength(target, GridUnitType.Star);
            DetailsRow.Height = new GridLength(total - target, GridUnitType.Star);
        }

        double lastVennWidth;

        /// <summary>
        /// The smallest the diagram row can be (also when dragging the splitter; the XAML has the same number). Low, so that the row can fit small
        /// diagrams (one or two circles in a narrow window) without empty space; the circles never get smaller than a
        /// radius of 40 anyway.
        /// </summary>
        public const double VennRowMinHeight = 120;

        /// <summary>Shows in the status line what decides the diagram row's height (FitVennRowToWidth). For testing.</summary>
        static readonly bool DebugVennFit = false;  // set to false when done

        /// <summary>The controls got shorter or taller (a hint line shown or hidden): fit the diagram row again.</summary>
        void ControlsGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!ready || !e.HeightChanged) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(FitVennRowToWidth));
        }

        /// <summary>The diagram got narrower or wider (the window, or the controls shown or hidden): fit its row again.</summary>
        void Venn_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!e.WidthChanged || Math.Abs(e.NewSize.Width - lastVennWidth) < 1) return;
            lastVennWidth = e.NewSize.Width;
            if (!ready) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(FitVennRowToWidth));
        }

        /// <summary>
        /// Going from 3 to 2 circles removes the room the bottom circle took, and gives it to the tabs
        /// below; going back from 2 to 3 takes it back. The circles keep their size.
        /// </summary>
        void FitVennRow(int slots)
        {
            slots = slots == 3 ? 3 : 2;  // one circle takes the same height as two
            if (slots == layoutSlots || diagramHidden) return;
            if (Venn.ActualWidth <= 0 || Venn.ActualHeight <= 0) return;  // not laid out yet, Window_Loaded does it

            double radius = Venn.RadiusFor(Venn.ActualWidth, Venn.ActualHeight, layoutSlots);
            double change = VennView.ThirdCircleHeight(radius) * (slots == 2 ? -1 : 1);

            // The controls to the right of the diagram scroll when they do not fit, so only the minimum height counts.
            double total = VennRow.ActualHeight + DetailsRow.ActualHeight;
            double venn = Math.Max(VennRow.MinHeight, Math.Min(VennRow.ActualHeight + change, total - DetailsRow.MinHeight));
            if (venn > 0 && total - venn > 0)
            {
                VennRow.Height = new GridLength(venn, GridUnitType.Star);
                DetailsRow.Height = new GridLength(total - venn, GridUnitType.Star);
            }
            layoutSlots = slots;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(FitVennRowToWidth));
        }

        void Window_Closing(object sender, CancelEventArgs e)
        {
            folderCts?.Cancel();
            busyCircle?.Shutdown();
            try
            {
                SaveLayout();
                SaveResume();
                Settings.Save();
            }
            catch (Exception)
            {
                // Failing to save the layout must never prevent closing the window.
            }
        }

        /// <summary>The window's size, place and splitters into the user settings (not saved to disk here).</summary>
        void SaveLayout()
        {
            UserSettings s = Settings;
            Rect r = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            if (!r.IsEmpty)
            {
                s.CompareWindowLeftDistance = r.Left;
                s.CompareWindowTopDistance = r.Top;
                s.CompareWindowWidth = r.Width;
                s.CompareWindowHeight = r.Height;
            }
            s.CompareWindowSplitterDistance1 = diagramHidden ? savedBankListHeight.Value : BankListRow.ActualHeight;
            // Only when the controls are shown; otherwise keep the height from when they were.
            // Always saved as the height for 3 circles (Window_Loaded shrinks it again for 2).
            if (!diagramHidden)
            {
                double venn = VennRow.ActualHeight;
                if (layoutSlots == 2 && Venn.ActualWidth > 0)
                    venn += VennView.ThirdCircleHeight(Venn.RadiusFor(Venn.ActualWidth, Venn.ActualHeight, 2));
                s.CompareWindowSplitterDistance2 = venn;
            }
        }

        // ---------------------------------------------------------------- the two states

        void StateButton_Checked(object sender, RoutedEventArgs e)
        {
            if (!ready || busy) return;
            bool folders = ReferenceEquals(sender, FoldersStateButton);
            if (folders) ShowExperimentalNote();
            else HideExperimentalNote();
            SwitchState(folders ? CompareState.Folders : CompareState.Datafiles);
        }

        DispatcherTimer experimentalNoteTimer;

        /// <summary>
        /// The yellow "Folders mode is experimental" note right of the Datafiles|Folders buttons, for 5 seconds (clicking
        /// Folders again starts the 5 seconds anew). It is placed just right of the busy circle, so that stays visible.
        /// </summary>
        void ShowExperimentalNote()
        {
            var row = (UIElement)ExperimentalNote.Parent;
            Point right = BusyHost.TranslatePoint(new Point(BusyHost.ActualWidth, 0), row);
            ExperimentalNote.Margin = new Thickness(right.X + 10, 0, 0, 0);
            ExperimentalNote.Visibility = Visibility.Visible;
            if (experimentalNoteTimer == null)
            {
                experimentalNoteTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                experimentalNoteTimer.Tick += (s, e) => HideExperimentalNote();
            }
            experimentalNoteTimer.Stop();
            experimentalNoteTimer.Start();
        }

        void HideExperimentalNote()
        {
            experimentalNoteTimer?.Stop();
            ExperimentalNote.Visibility = Visibility.Collapsed;
        }

        /// <summary>
        /// Switches between comparing databanks and comparing folders. Each state keeps its own list, comparison,
        /// selection, hidden banks/folders and check, so going back shows the same as before.
        /// </summary>
        void SwitchState(CompareState to)
        {
            if (to == state) return;
            if (recomputeTimer.IsEnabled)
            {
                // A recompute was pending (typing in the filter or a threshold box): do it when this state is shown again.
                recomputeTimer.Stop();
                MarkDirty(state, DirtyRecompute);
            }
            ApplyEditsForSwitch();
            SaveView();
            state = to;
            LoadView();
            LoadFilter();

            busy = true;
            try
            {
                DatafilesStateButton.IsChecked = state == CompareState.Datafiles;
                FoldersStateButton.IsChecked = state == CompareState.Folders;
                Compare2Radio.IsEnabled = banks.Count >= 2;
                Compare3Radio.IsEnabled = banks.Count >= 3;
                bool three = compare3Choice && banks.Count >= 3;
                Compare3Radio.IsChecked = three;
                Compare2Radio.IsChecked = !three;
            }
            finally
            {
                busy = false;
            }
            UpdateStateControls();

            int dirty = state == CompareState.Folders ? foldersDirty : datafilesDirty;
            if (dirty == DirtyList) BanksChanged();
            else if (dirty == DirtyRecompute) Recompute();
            else if (state == CompareState.Folders)
            {
                if (folderResult == null && folderItems.Count >= 1 && !folderComputing && !folderFailed) Recompute();
                else
                {
                    Refresh();
                    if (folderStatus != null && !folderComputing) SetStatus(folderStatus);
                }
            }
            else
            {
                if (current == null) Recompute();
                else Refresh();
            }
        }

        void MarkDirty(CompareState which, int level)
        {
            if (which == CompareState.Folders) foldersDirty = Math.Max(foldersDirty, level);
            else datafilesDirty = Math.Max(datafilesDirty, level);
        }

        void SaveView()
        {
            ViewState v = View;
            v.SelectedMask = selectedMask;
            v.SelectedBank = selectedBank;
            v.Found = foundFilter;
            v.FocusSlot = focusSlot;
            v.ActiveBeforeFocus = activeBeforeFocus;
            v.Active = active;
        }

        void LoadFilter()
        {
            loadingFilter = true;
            try
            {
                FilterBox.Text = View.FilterText ?? "";
                RegexCheck.IsChecked = View.FilterRegex;
                filterError = null;
                FilterBox.ClearValue(Control.BackgroundProperty);
            }
            finally
            {
                loadingFilter = false;
            }
            UpdateFilterHint();
        }

        /// <summary>
        /// The tooltip of the filter box and the Regex box (the same text on both), for the state and the Regex choice.
        /// An error in the applied filter comes first.
        /// </summary>
        void UpdateFilterHint()
        {
            bool regex = RegexCheck.IsChecked == true;
            string hint;
            if (state == CompareState.Folders)
                hint = regex
                    ? "Data files: regular expression, case-insensitive, e.g. \\.gbk$"
                    : "Data files: wildcards * and ?, patterns separated by spaces, - excludes, e.g. *.gbk -old\\*";
            else
                hint = regex
                    ? "Series: regular expression, case-insensitive, e.g. ^x\\d+$"
                    : "Series: wildcards * and ?, patterns separated by spaces, - excludes, e.g. p* q* -pa* -pd*";
            string tip = (filterError != null ? filterError + "\n\n" : "") + hint + "\n\n" + FilterTip;
            FilterBox.ToolTip = tip;
            RegexCheck.ToolTip = tip;
        }

        string FilterTip => state == CompareState.Folders
            ? "Only these datafiles are compared (matched against the file name and the path inside the folder, e.g. *.gbk or sub\\*.gbk). A pattern starting with - leaves files out, e.g. *.gbk -old\\*. Empty: all files."
            : "Only these series are compared. A pattern starting with - leaves series out: p* q* -pa* -pd* is all p... and q... series except pa... and pd.... Empty: all series. A ticked File list (below) restricts the series further.";

        void LoadView()
        {
            ViewState v = View;
            selectedMask = v.SelectedMask;
            selectedBank = v.SelectedBank;
            foundFilter = v.Found;
            focusSlot = v.FocusSlot;
            activeBeforeFocus = v.ActiveBeforeFocus;
            active = v.Active;
        }

        /// <summary>
        /// Names tabs, columns, the drop field and the frequency buttons for the current state. The settings panel to
        /// the right of the diagram is the same in both states.
        /// </summary>
        void UpdateStateControls()
        {
            bool folders = state == CompareState.Folders;
            Title = folders ? "Compare folders" : "Compare datafiles";
            UpdateFreqBar();
            UpdateFilterHint();
            UpdateFileListControls();
            UpdateResumeButton();
            NamesText.Visibility = folders ? Visibility.Collapsed : Visibility.Visible;
            FilesList.Visibility = folders ? Visibility.Visible : Visibility.Collapsed;
            IgnoreDimsCheck.Visibility = folders ? Visibility.Collapsed : Visibility.Visible;
            ValuesTab.Header = folders ? "Details" : "Values";
            OnlyFoundCheck.Visibility = folders ? Visibility.Collapsed : Visibility.Visible;
            ShowRobustCheck.Visibility = OnlyFoundCheck.Visibility;
            ContentsColumn.Header = folders ? "Files" : "Series";
            UpdateDropAndList();
            UpdateOpenedFromText();
            UpdatePeriodBoxes();
        }

        void UpdateOpenedFromText()
        {
            if (state == CompareState.Datafiles && openedFrom != null)
            {
                StateInfoText.Text = "Opened from the folders: " + openedFrom.RelativePath + ". Click Folders to go back.";
                StateInfoText.Visibility = Visibility.Visible;
            }
            else if (state == CompareState.Datafiles && DatafilesLocked)
            {
                StateInfoText.Text = "Folders are selected: open a datafile from the Files tab of the Folders view.";
                StateInfoText.Visibility = Visibility.Visible;
            }
            else
            {
                StateInfoText.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// The drop field and the list, for the current state. Datafiles: "Drop datafiles here"; while folders are
        /// selected, the field is switched off and the rows (copies of a folder file) cannot be replaced, removed or
        /// reordered, and there is no empty row. Folders: "Drop folders here".
        /// </summary>
        void UpdateDropAndList()
        {
            bool locked = DatafilesLocked;
            foreach (BankItem item in bankItems) item.Locked = locked;
            bool folders = state == CompareState.Folders;
            System.Collections.IEnumerable source = folders ? folderListSource
                                                  : locked ? (System.Collections.IEnumerable)bankItems
                                                  : bankListSource;
            if (!ReferenceEquals(BankList.ItemsSource, source)) BankList.ItemsSource = source;

            bool off = !folders && locked;
            DropZone.AllowDrop = !off;
            BankList.AllowDrop = !off;
            DropZone.Opacity = off ? 0.55 : 1.0;
            DropZoneBorder.Stroke = DropNormal;
            DropZoneHintText.Text = folders ? "Drop folders here"
                                  : off ? "Folders are selected: you cannot drop datafiles here"
                                  : "Drop datafiles here";
            DropZone.ToolTip = off
                ? "The Datafiles view compares the copies of a datafile opened from the Files tab of the Folders view. Remove the folders to compare datafiles of your own."
                : null;
        }

        /// <summary>
        /// The folder list changed (folders added, removed, replaced or reordered): the Datafiles state starts over,
        /// waiting for a data file to be opened from the Folders state.
        /// </summary>
        void ResetDatafiles()
        {
            bankItems.Clear();
            current = null;
            openedFrom = null;
            ResetDatafilesView();
            datafilesDirty = DirtyList;
            UpdateDropAndList();
        }

        /// <summary>A fresh selection (and no hidden banks or focus) for the Datafiles state.</summary>
        void ResetDatafilesView()
        {
            datafilesView.SelectedMask = 0;
            datafilesView.SelectedBank = -1;
            datafilesView.Found = FlagFilter.Any;
            datafilesView.FocusSlot = -1;
            datafilesView.ActiveBeforeFocus = null;
            datafilesView.Active = new[] { true, true, true };
            periodAnchor = null;
        }

        /// <summary>
        /// A file in the Files tab (Folders state) was clicked: compare its 2 or 3 copies as databanks (or look at the
        /// one copy, if it is in one folder only). They replace the list of the Datafiles state, which starts with a
        /// fresh selection.
        /// </summary>
        void OpenFileInDatafiles(FileComparison fc)
        {
            if (!fc.IsReadable)
            {
                SetStatus(fc.RelativePath + " cannot be opened: only the timeseries of " + string.Join(", ", FolderCompareEngine.ReadableExtensions) + " files can be read for now.");
                return;
            }
            using (ShowBusy()) OpenFileInDatafilesBusy(fc);
        }

        void OpenFileInDatafilesBusy(FileComparison fc)
        {
            var loaded = new List<BankItem>();
            for (int i = 0; i < fc.FullPaths.Length; i++)
            {
                try
                {
                    loaded.Add(new BankItem(LoadBank(fc.FullPaths[i])));
                }
                catch (Exception ex)
                {
                    SetStatus("Could not read " + fc.FullPaths[i] + ": " + ex.Message);
                    return;
                }
            }

            // Prepare the Datafiles state before showing it, so the old list is not compared first.
            // The period, the check and the thresholds are shared by both states and stay as they are.
            bankItems.Clear();
            foreach (BankItem item in loaded) bankItems.Add(item);
            ResetDatafilesView();
            openedFrom = fc;
            datafilesDirty = DirtyList;
            UpdateDropAndList();

            if (state == CompareState.Datafiles)
            {
                LoadView();
                BanksChanged();
            }
            else
            {
                SwitchState(CompareState.Datafiles);  // dirty: recomputes the new list
            }
            UpdateOpenedFromText();
            SetStatus((fc.IsComparison ? "Comparing the series of " + fc.RelativePath + " in folders "
                                       : "The series of " + fc.RelativePath + " in folder ")
                      + string.Join(" and ", fc.Slots.Select(s => (s + 1).ToString(Inv))) + ". Click Folders (top left) to go back.");
        }

        // ---------------------------------------------------------------- recent databanks and folders

        /// <summary>The "Recent" lists (LRU, in the user settings): databanks, folders and file lists for the filter.</summary>
        enum RecentKind { Banks, Folders, FileLists }

        static RecentKind KindOf(bool folders)
        {
            return folders ? RecentKind.Folders : RecentKind.Banks;
        }

        static List<string> LoadRecent(bool folders)
        {
            return LoadRecent(KindOf(folders));
        }

        static List<string> LoadRecent(RecentKind kind)
        {
            string text = (kind == RecentKind.Folders ? Settings.CompareRecentFolders
                         : kind == RecentKind.FileLists ? Settings.CompareRecentFileLists
                         : Settings.CompareRecentBanks) ?? "";
            return text.Split(new[] { RecentSeparator }, StringSplitOptions.RemoveEmptyEntries).ToList();
        }

        static void SaveRecent(RecentKind kind, List<string> paths)
        {
            try
            {
                string text = string.Join(RecentSeparator.ToString(), paths.Take(MaxRecentBanks));
                if (kind == RecentKind.Folders) Settings.CompareRecentFolders = text;
                else if (kind == RecentKind.FileLists) Settings.CompareRecentFileLists = text;
                else Settings.CompareRecentBanks = text;
                Settings.Save();
            }
            catch (Exception)
            {
                // The list is a convenience; never fail loading a bank, folder or file list because of it.
            }
        }

        /// <summary>Moves (or adds) the path to the top of the LRU list.</summary>
        static void TouchRecent(bool folders, string path)
        {
            TouchRecent(KindOf(folders), path);
        }

        static void TouchRecent(RecentKind kind, string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            List<string> paths = LoadRecent(kind);
            paths.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            paths.Insert(0, path);
            SaveRecent(kind, paths);
        }

        static void ForgetRecent(bool folders, string path)
        {
            ForgetRecent(KindOf(folders), path);
        }

        static void ForgetRecent(RecentKind kind, string path)
        {
            List<string> paths = LoadRecent(kind);
            if (paths.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) > 0) SaveRecent(kind, paths);
        }

        // ---------------------------------------------------------------- Resume

        // What was in the lists when the window was last closed, for [Resume] (in the user setting CompareResume):
        //   "3|D>c:\a.gbk|D>c:\b.gbk|F>c:\folder1"
        // The first field is the compare mode (2 or 3 first); then the databanks (D>) and folders (F>) in list order.
        // '|' and '>' cannot occur in a Windows path. A list that is empty at closing keeps what was saved before,
        // so opening and closing an empty window does not lose it.
        const string ResumeBankTag = "D>", ResumeFolderTag = "F>";

        sealed class ResumeInfo
        {
            public bool Compare3 = true;
            public List<string> Banks = new List<string>();
            public List<string> Folders = new List<string>();
        }

        static ResumeInfo LoadResume()
        {
            var info = new ResumeInfo();
            string text = Settings.CompareResume ?? "";
            string[] fields = text.Split(new[] { RecentSeparator }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string field in fields)
            {
                if (field == "2" || field == "3") info.Compare3 = field == "3";
                else if (field.StartsWith(ResumeBankTag, StringComparison.Ordinal)) info.Banks.Add(field.Substring(ResumeBankTag.Length));
                else if (field.StartsWith(ResumeFolderTag, StringComparison.Ordinal)) info.Folders.Add(field.Substring(ResumeFolderTag.Length));
            }
            return info;
        }

        /// <summary>
        /// Called when the window closes. The Datafiles list is not saved while folders are selected
        /// (its rows are then copies of a file in the folders, not databanks of the user's own).
        /// </summary>
        void SaveResume()
        {
            ResumeInfo info = LoadResume();
            List<string> bankPaths = bankItems.Select(b => b.Bank?.FilePath).Where(p => !string.IsNullOrEmpty(p)).ToList();
            List<string> folderPaths = folderItems.Select(f => f.FolderPath).Where(p => !string.IsNullOrEmpty(p)).ToList();
            bool saveBanks = bankPaths.Count > 0 && !DatafilesLocked;
            bool saveFolders = folderPaths.Count > 0;
            if (!saveBanks && !saveFolders) return;
            if (saveBanks) info.Banks = bankPaths;
            if (saveFolders) info.Folders = folderPaths;
            info.Compare3 = compare3Choice;
            var fields = new List<string> { info.Compare3 ? "3" : "2" };
            fields.AddRange(info.Banks.Select(p => ResumeBankTag + p));
            fields.AddRange(info.Folders.Select(p => ResumeFolderTag + p));
            Settings.CompareResume = string.Join(RecentSeparator.ToString(), fields);
        }

        /// <summary>
        /// [Refresh]: reads all databanks again from their files, in the same order, so changes made on disk since they
        /// were loaded show up. Hidden banks, the focus, the selection, the period and the filters stay as they are. A
        /// bank that cannot be read now keeps its old contents (said in the status line).
        /// Folders state: the folders are compared again (data files changed since are read again; unchanged ones come
        /// from the cache), and the data files opened from them in the Datafiles state are read again too.
        /// </summary>
        void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            if (!ready || busy) return;
            if (bankItems.Count == 0 && folderItems.Count == 0)
            {
                SetStatus("Nothing to refresh: no datafiles or folders are loaded.");
                return;
            }
            using (ShowBusy())
            {
                var failed = new List<string>();
                int reread = 0;
                for (int i = 0; i < bankItems.Count; i++)
                {
                    string path = bankItems[i].Bank?.FilePath;
                    if (string.IsNullOrEmpty(path)) continue;
                    try
                    {
                        bankItems[i] = new BankItem(LoadBank(path));
                        reread++;
                    }
                    catch (Exception ex)
                    {
                        failed.Add(System.IO.Path.GetFileName(path) + " (" + ex.Message + ")");
                    }
                }

                string what;
                if (state == CompareState.Folders)
                {
                    if (reread > 0) MarkDirty(CompareState.Datafiles, DirtyList);
                    Recompute();  // compares the folders again
                    what = "Comparing the folders again"
                           + (reread > 0 ? "; " + reread + (reread == 1 ? " opened datafile" : " opened datafiles") + " read again." : ".");
                }
                else
                {
                    if (reread > 0) BanksChanged(keepScope: true);
                    what = reread == 1 ? "1 datafile read again." : reread + " datafiles read again.";
                }
                if (failed.Count > 0) what += " Could not read (old contents kept): " + string.Join(", ", failed) + ".";
                SetStatus(what);
            }
        }

        /// <summary>
        /// [Resume] is enabled while the list of the current state is empty and something was saved for it (and, in the
        /// Datafiles state, no folders are selected). The tooltip says what it loads.
        /// </summary>
        void UpdateResumeButton()
        {
            if (ResumeButton == null) return;
            bool folders = state == CompareState.Folders;
            ResumeInfo info = LoadResume();
            List<string> paths = folders ? info.Folders : info.Banks;
            bool can = banks.Count == 0 && paths.Count > 0 && (folders || !DatafilesLocked);
            ResumeButton.IsEnabled = can;
            string what = folders ? "folders" : "datafiles";
            ResumeButton.ToolTip = paths.Count == 0
                ? "Load the " + what + " that were in the list when the window was last closed (none saved yet)"
                : "Load the " + what + " that were in the list when the window was last closed, comparing the first "
                  + (info.Compare3 ? "3" : "2") + ":\n" + string.Join("\n", paths.Select((p, i) => (i + 1) + ". " + p))
                  + (can ? "" : banks.Count > 0 ? "\n\n(Only while the list is empty.)"
                                                : "\n\n(Not while folders are selected.)");
            ToolTipService.SetShowOnDisabled(ResumeButton, true);
        }

        void ResumeButton_Click(object sender, RoutedEventArgs e)
        {
            if (!ready || busy || banks.Count > 0) return;
            bool folders = state == CompareState.Folders;
            ResumeInfo info = LoadResume();
            List<string> paths = folders ? info.Folders : info.Banks;
            if (paths.Count == 0) return;
            List<string> found = paths.Where(p => folders ? Directory.Exists(p) : File.Exists(p)).ToList();
            List<string> missing = paths.Except(found).ToList();
            if (found.Count == 0)
            {
                SetStatus("None of the " + (folders ? "folders" : "datafiles") + " from last time exist any more: " + string.Join(", ", missing) + ".");
                return;
            }
            compare3Choice = info.Compare3;  // BanksChanged sets "first 2" / "first 3" from it
            if (folders) AddFolders(found.ToArray(), 0);
            else AddFiles(found.ToArray(), 0);
            if (missing.Count > 0) SetStatus(StatusText.Text + " Not found any more: " + string.Join(", ", missing) + ".");
            UpdateResumeButton();
        }

        static bool IsIn(ObservableCollection<BankItem> list, string path)
        {
            return list.Any(b => string.Equals(b.SourcePath, path, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The [Recent] button on a row: a numbered list of the most recently compared databanks (or folders, in
        /// the Folders state); those already in the list are greyed out. On a filled row the chosen one replaces
        /// it; on the empty row it is added.
        /// </summary>
        void RowRecent_Click(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            var target = button.Tag as BankItem;
            if (target == null) return;
            bool folders = target.IsFolderRow;
            var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
            List<string> paths = LoadRecent(folders);
            if (paths.Count == 0)
            {
                menu.Items.Add(new MenuItem { Header = new TextBlock { Text = folders ? "No recent folders" : "No recent datafiles" }, IsEnabled = false });
            }
            for (int i = 0; i < paths.Count; i++)
            {
                string path = paths[i];
                bool open = IsIn(banks, path);
                // TextBlocks rather than a string header: '_' in file names would otherwise become access keys.
                var header = new StackPanel { Orientation = Orientation.Horizontal, Opacity = open ? 0.45 : 1.0 };
                header.Children.Add(new TextBlock { Text = (i + 1) + ".", Width = 26 });
                header.Children.Add(new TextBlock
                {
                    Text = folders ? FolderResult.FolderName(path) : System.IO.Path.GetFileName(path),
                    MinWidth = 160,
                    Margin = new Thickness(0, 0, 16, 0)
                });
                header.Children.Add(new TextBlock { Text = path, Foreground = RecentPathBrush });
                var item = new MenuItem
                {
                    Header = header,
                    IsEnabled = !open,
                    ToolTip = open ? "Already in the list" : null
                };
                item.Click += (o, args) => OpenRecent(path, target);
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        }

        void OpenRecent(string path, BankItem target)
        {
            bool folders = target.IsFolderRow;
            if (IsIn(banks, path)) return;
            if (!folders && DatafilesLocked) return;  // the rows are copies of a folder file (no Recent button then)
            if (folders ? !Directory.Exists(path) : !File.Exists(path))
            {
                ForgetRecent(folders, path);
                SetStatus(path + " no longer exists and was removed from the recent list.");
                return;
            }
            int index = banks.IndexOf(target);
            if (target.IsPlaceholder || index < 0)
            {
                if (folders) AddFolders(new[] { path }, folderItems.Count);
                else AddFiles(new[] { path }, bankItems.Count);
                return;
            }
            try
            {
                using (ShowBusy())
                {
                    BankItem item = folders ? BankItem.ForFolder(path) : new BankItem(LoadBank(path));
                    banks[index] = item;
                    TouchRecent(folders, path);
                    if (folders) ResetDatafiles();
                    else openedFrom = null;
                    BanksChanged();
                    UpdateOpenedFromText();
                    SetStatus(target.Name + " replaced by " + item.Name + ".");
                }
            }
            catch (Exception ex)
            {
                SetStatus("Could not read " + System.IO.Path.GetFileName(path) + ": " + ex.Message);
            }
        }

        // ---------------------------------------------------------------- recomputation

        /// <summary>
        /// Call when the list of the current state changes (added, removed, reordered) or the compare mode changes.
        /// keepScope: the same banks, read again (Refresh): hidden banks and the focus stay as they are.
        /// </summary>
        void BanksChanged(bool keepScope = false)
        {
            if (!ready) return;
            UpdateDropAndList();
            UpdateOpenedFromText();
            UpdateResumeButton();
            busy = true;
            try
            {
                // "first 3" whenever the user chose it and there are 3 or more (also after the list was shorter).
                bool three = compare3Choice && banks.Count >= 3;
                Compare2Radio.IsEnabled = banks.Count >= 2;
                Compare3Radio.IsEnabled = banks.Count >= 3;
                Compare3Radio.IsChecked = three;
                Compare2Radio.IsChecked = !three;
                int n = SlotCount;
                for (int i = 0; i < banks.Count; i++)
                {
                    banks[i].Position = i + 1;
                    banks[i].InComparison = i < n;
                }
                if (!keepScope)
                {
                    for (int s = 0; s < active.Length; s++) active[s] = true;
                    focusSlot = -1;
                    activeBeforeFocus = null;
                }
                if (state == CompareState.Datafiles)
                {
                    RefreshFrequencies();
                    datafilesDirty = DirtyNone;
                }
                else
                {
                    foldersDirty = DirtyNone;
                    for (int i = n; i < folderItems.Count; i++) folderItems[i].SetContents("");
                }
            }
            finally
            {
                busy = false;
            }
            Recompute();
        }

        /// <summary>A frequency button and its period text (updated when banks are hidden or focused).</summary>
        sealed class FreqButton
        {
            public EFreq Freq;
            public string Name;
            public RadioButton Button;
            public TextBlock SpanText;
        }

        readonly List<FreqButton> freqButtons = new List<FreqButton>();

        /// <summary>Space (pixels) between two frequency buttons.</summary>
        const double FreqButtonGap = 6;

        /// <summary>Datafiles: the number of banks compared (2 or 3), also while the Folders state is shown.</summary>
        int DatafilesSlotCount => bankItems.Count <= 1 ? 1 : compare3Choice && bankItems.Count >= 3 ? 3 : 2;

        /// <summary>Datafiles: which compared banks are shown (not hidden, not greyed out by a focus), in either state.</summary>
        bool[] DatafilesActive => (state == CompareState.Datafiles ? active : datafilesView.Active) ?? new[] { true, true, true };

        /// <summary>The compared datafiles that are shown in the diagram.</summary>
        List<CompareBank> ShownDatafiles()
        {
            bool[] shown = DatafilesActive;
            return bankItems.Take(DatafilesSlotCount)
                            .Select((b, i) => new { b.Bank, i })
                            .Where(x => x.Bank != null && (x.i >= shown.Length || shown[x.i]))
                            .Select(x => x.Bank)
                            .ToList();
        }

        /// <summary>
        /// The frequency buttons at the top of the window, right of the Folders | Datafiles switch (Datafiles): one per
        /// frequency that exists in the compared banks, side by side, each with its name and its largest period in the
        /// shown banks, e.g. "Quarterly 2000q1–2025q4". They work like radio buttons; the pressed one is dark grey, like
        /// the Folders | Datafiles switch.
        /// </summary>
        void RefreshFrequencies()
        {
            FreqPanel.Children.Clear();
            freqButtons.Clear();
            List<CompareBank> compared = bankItems.Take(DatafilesSlotCount).Select(b => b.Bank).ToList();
            List<EFreq> freqs = CompareBank.AllFreqs.Where(f => compared.Any(b => b != null && b.Count(f) > 0)).ToList();
            if (!selectedFreq.HasValue || !freqs.Contains(selectedFreq.Value))
            {
                selectedFreq = freqs.Count > 0 ? freqs[0] : (EFreq?)null;
                periodAnchor = null;
            }

            const double r = 3;
            for (int i = 0; i < freqs.Count; i++)
            {
                EFreq f = freqs[i];
                string name = PeriodConvert.FrequencyName(f);
                var spanText = new TextBlock
                {
                    FontSize = 10.5,
                    Opacity = 0.8,
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(new TextBlock { Text = ShortFrequencyName(f), FontWeight = FontWeights.SemiBold });
                // A thin vertical line between the frequency and its period, in the button's text color (white when pressed).
                var line = new Border { Width = 1, Margin = new Thickness(6, 1, 0, 1), Opacity = 0.6 };
                line.SetBinding(Border.BackgroundProperty, new Binding("Foreground")
                {
                    RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(RadioButton), 1)
                });
                content.Children.Add(line);
                content.Children.Add(spanText);
                // Separate buttons with a little air between them (FreqButtonGap), each with all corners rounded,
                // so the row does not look like one broad button.
                var button = new RadioButton
                {
                    Style = (Style)FindResource("FreqButtonStyle"),
                    Content = content,
                    Tag = new CornerRadius(r),
                    Margin = new Thickness(i == 0 ? 0 : FreqButtonGap, 0, 0, 0),
                    IsChecked = selectedFreq.HasValue && f.Equals(selectedFreq.Value)
                };
                EFreq chosen = f;
                button.Checked += (o, e) => FreqButton_Checked(chosen);
                FreqPanel.Children.Add(button);
                freqButtons.Add(new FreqButton { Freq = f, Name = name, Button = button, SpanText = spanText });
            }
            UpdateFrequencySpans();
            UpdateFreqBar();
        }

        /// <summary>
        /// The period in each frequency button, over the shown banks only: hiding a bank or focusing on one changes it.
        /// The tooltip lists the series count per bank.
        /// </summary>
        void UpdateFrequencySpans()
        {
            if (freqButtons.Count == 0) return;
            List<CompareBank> compared = bankItems.Take(DatafilesSlotCount).Select(b => b.Bank).ToList();
            bool[] shown = DatafilesActive;
            foreach (FreqButton fb in freqButtons)
            {
                GekkoTime start = GekkoTime.tNull, end = GekkoTime.tNull;
                var counts = new List<string>();
                for (int s = 0; s < compared.Count; s++)
                {
                    bool on = s >= shown.Length || shown[s];
                    int count = compared[s] == null ? 0 : compared[s].Count(fb.Freq);
                    if (on && count > 0)
                    {
                        GekkoTime first, last;
                        compared[s].Span(fb.Freq, out first, out last);
                        ComparePeriods.Widen(ref start, ref end, first, last);
                    }
                    counts.Add("datafile " + (s + 1) + ": " + count + " series" + (on ? "" : " (not shown)"));
                }
                string span = ComparePeriods.IsRange(start, end) ? start + "–" + end : "no data shown";
                fb.SpanText.Text = span;
                fb.Button.ToolTip = "Compare the " + fb.Name.ToLowerInvariant() + " series. Shown datafiles: " + span
                                    + " (" + string.Join(", ", counts) + ")";
            }
        }

        /// <summary>"A", "Q", "M", ... for the frequency buttons (the tooltip has the full name).</summary>
        static string ShortFrequencyName(EFreq freq)
        {
            string name = PeriodConvert.FrequencyName(freq);
            return name.Length > 0 ? name.Substring(0, 1).ToUpperInvariant() : name;
        }

        /// <summary>The frequency buttons are shown in the Datafiles state, when there is something to compare.</summary>
        void UpdateFreqBar()
        {
            FreqPanel.Visibility = state == CompareState.Datafiles && FreqPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void FreqButton_Checked(EFreq freq)
        {
            if (!ready || busy) return;
            if (selectedFreq.HasValue && selectedFreq.Value.Equals(freq)) return;
            selectedFreq = freq;
            periodAnchor = null;  // a period of the other frequency
            Recompute();
        }

        void ScheduleRecompute()
        {
            recomputeTimer.Stop();
            recomputeTimer.Start();
        }

        /// <summary>The name filter (matched against series names, or against file names and relative paths).</summary>
        Func<string, bool> ReadFilter()
        {
            string error;
            // Datafiles: series names. Folders: data files, by file name or relative path (the function takes the path).
            // The filter in force is the one applied (Enter) for this state, not what is being typed in the box.
            string text = View.FilterText ?? "";
            bool regex = View.FilterRegex;
            Func<string, bool> filter = state == CompareState.Folders
                ? CompareEngine.BuildFileFilter(text, regex, out error)
                : CompareEngine.BuildFilter(text, regex, out error);
            filterError = error;
            if (error != null) SetStatus(error);
            UpdateEditLook(FilterBox);
            UpdateFilterHint();
            // Datafiles: the file list (when loaded and ticked) restricts the series to the names in it, on top of the box.
            if (state == CompareState.Datafiles) filter = WithFileList(filter);
            return filter;
        }

        // ---------------------------------------------------------------- the file list (Datafiles filter)

        // A list of series names read from a text file (one per line), below the Regex box. While it is loaded and
        // ticked, only series in the list are compared (and the filter box applies on top of that). Datafiles only:
        // the Folders state filters data files, not series.
        string fileListPath;
        HashSet<string> fileListNames;  // without frequency, case-insensitive

        bool FileListOn => fileListNames != null && FileListCheck.IsChecked == true;

        Func<string, bool> WithFileList(Func<string, bool> filter)
        {
            if (!FileListOn) return filter;
            HashSet<string> names = fileListNames;
            return name => names.Contains(G.Chop_RemoveFreq(name)) && (filter == null || filter(name));
        }

        /// <summary>The file list row: Datafiles only; the box can only be ticked while a list is loaded.</summary>
        void UpdateFileListControls()
        {
            FileListDrop.Visibility = state == CompareState.Datafiles ? Visibility.Visible : Visibility.Collapsed;
            FileListCheck.IsEnabled = fileListNames != null;
            if (fileListNames == null)
            {
                // No line under the row while no list is loaded; the hint is in the row's tooltip.
                FileListText.Visibility = Visibility.Collapsed;
                FileListText.Text = "";
                FileListText.ToolTip = null;
                FileListDrop.ToolTip = "No list loaded: open one with Open or Recent, or drop a list file on this row";
            }
            else
            {
                FileListText.Visibility = Visibility.Visible;
                FileListText.Text = System.IO.Path.GetFileName(fileListPath) + " (" + fileListNames.Count.ToString(Inv)
                                    + (fileListNames.Count == 1 ? " name)" : " names)");
                FileListText.ToolTip = fileListPath;
                FileListDrop.ToolTip = "List file: " + fileListPath + "\n(drop another list file on this row to replace it)";
            }
        }

        // ---- dropping a list file on the File list rows (the same as [Open])

        static readonly Brush FileListDropBack = BankColors.FromRgb(0xEA, 0xF1, 0xFA);

        /// <summary>The one file being dragged over the File list rows, or null if it cannot be dropped there.</summary>
        static string DroppableListFile(DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return null;
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths == null || paths.Length != 1) return null;
            return File.Exists(paths[0]) ? paths[0] : null;  // a file, not a folder
        }

        void FileListDrop_DragEnter(object sender, DragEventArgs e)
        {
            bool ok = DroppableListFile(e) != null;
            FileListDrop.BorderBrush = ok ? DropHighlight : Brushes.Transparent;
            FileListDrop.Background = ok ? FileListDropBack : Brushes.Transparent;
            if (!ok && e.Data.GetDataPresent(DataFormats.FileDrop)) SetStatus("Drop one list file here (a text file with one series name per line).");
        }

        void FileListDrop_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = DroppableListFile(e) != null ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        void FileListDrop_DragLeave(object sender, DragEventArgs e)
        {
            FileListDrop.BorderBrush = Brushes.Transparent;
            FileListDrop.Background = Brushes.Transparent;
        }

        void FileListDrop_Drop(object sender, DragEventArgs e)
        {
            FileListDrop_DragLeave(sender, e);
            string path = DroppableListFile(e);
            e.Handled = true;
            if (path == null || busy) return;
            LoadFileList(path);
            Activate();  // the drag came from Explorer: bring the window to the front
        }

        void FileListCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (!ready || busy) return;
            ApplyFileList();
        }

        /// <summary>The list was loaded or (un)ticked: Datafiles compares again (the Folders state does not use it).</summary>
        void ApplyFileList()
        {
            UpdateFileListControls();
            if (state == CompareState.Datafiles)
            {
                using (ShowBusy()) Recompute();
            }
            else MarkDirty(CompareState.Datafiles, DirtyRecompute);
        }

        void FileListOpen_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Choose a list of series names (one per line)",
                Filter = "Text files (*.txt;*.lst)|*.txt;*.lst|All files (*.*)|*.*",
                CheckFileExists = true
            };
            string last = fileListPath ?? LoadRecent(RecentKind.FileLists).FirstOrDefault();
            try
            {
                string dir = last == null ? null : System.IO.Path.GetDirectoryName(last);
                if (dir != null && Directory.Exists(dir)) dialog.InitialDirectory = dir;
            }
            catch (Exception)
            {
                // Just no initial folder.
            }
            if (dialog.ShowDialog(this) == true) LoadFileList(dialog.FileName);
        }

        /// <summary>The [Recent] button of the file list: the most recently used list files (LRU).</summary>
        void FileListRecent_Click(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
            List<string> paths = LoadRecent(RecentKind.FileLists);
            if (paths.Count == 0)
                menu.Items.Add(new MenuItem { Header = new TextBlock { Text = "No recent list files" }, IsEnabled = false });
            for (int i = 0; i < paths.Count; i++)
            {
                string path = paths[i];
                bool loaded = string.Equals(path, fileListPath, StringComparison.OrdinalIgnoreCase);
                var header = new StackPanel { Orientation = Orientation.Horizontal };
                header.Children.Add(new TextBlock { Text = (i + 1) + ".", Width = 26 });
                header.Children.Add(new TextBlock
                {
                    Text = System.IO.Path.GetFileName(path),
                    MinWidth = 160,
                    Margin = new Thickness(0, 0, 16, 0),
                    FontWeight = loaded ? FontWeights.SemiBold : FontWeights.Normal
                });
                header.Children.Add(new TextBlock { Text = path, Foreground = RecentPathBrush });
                var item = new MenuItem
                {
                    Header = header,
                    ToolTip = loaded ? "Loaded now: click to read it again" : null
                };
                item.Click += (o, args) => LoadFileList(path);
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        }

        /// <summary>
        /// Reads the list file: one series name per line, without frequency
        /// empty lines are skipped. The loaded list starts ticked.
        /// </summary>
        void LoadFileList(string path)
        {
            if (!File.Exists(path))
            {
                ForgetRecent(RecentKind.FileLists, path);
                SetStatus(path + " no longer exists and was removed from the recent list.");
                return;
            }
            HashSet<string> names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                //names = new HashSet<string>(
                //    File.ReadAllLines(path)
                //        .Select(line => G.Chop_RemoveFreq(line.Trim()))
                //        .Where(line => line.Length > 0),
                //    StringComparer.OrdinalIgnoreCase);                

                List m = O.GetRawListElements(path);

                int i = 0;
                foreach (var item in m.list)
                {
                    i++;
                    ScalarString ss = item as ScalarString;
                    if (ss == null)
                    {
                        SetStatus("Could not read " + System.IO.Path.GetFileName(path) + ": " + "Element #" + i + ": is not a string");
                        return;
                    }
                    names.Add(G.Chop_RemoveFreq(O.ConvertToString(ss)));
                }
            }
            catch (Exception ex)
            {
                SetStatus("Could not read " + System.IO.Path.GetFileName(path) + ": " + ex.Message);
                return;
            }
            fileListPath = path;
            fileListNames = names;
            TouchRecent(RecentKind.FileLists, path);
            busy = true;
            try
            {
                FileListCheck.IsEnabled = true;
                FileListCheck.IsChecked = true;
            }
            finally
            {
                busy = false;
            }
            ApplyFileList();
            SetStatus("File list " + System.IO.Path.GetFileName(path) + " loaded: " + names.Count + " names."
                      + (state == CompareState.Datafiles ? "" : " It filters the series in the Datafiles view."));
        }

        /// <summary>
        /// Recomputes the comparison of the current state. Needed when the scope changes: the list, compare mode,
        /// hide/focus, frequency, name filter or a threshold. The check and the drill-down filters only need Refresh().
        /// </summary>
        void Recompute()
        {
            if (!ready) return;
            recomputeTimer.Stop();
            if (state == CompareState.Folders)
            {
                if (foldersDirty == DirtyRecompute) foldersDirty = DirtyNone;
                RecomputeFolders();
                return;
            }
            if (datafilesDirty == DirtyRecompute) datafilesDirty = DirtyNone;

            // Hiding or focusing banks changes the periods in the frequency buttons and the grey period years.
            UpdateFrequencySpans();
            UpdateAutoPeriod();

            EFreq? freq = SelectedFreq;
            if (bankItems.Count == 0 || !freq.HasValue)
            {
                current = null;
                selectedMask = 0;
                selectedBank = -1;
                string message = bankItems.Count == 0 && DatafilesLocked
                                     ? "Folders are selected. Click a datafile in the Files tab of the Folders view (top left) to compare its copies here."
                               : bankItems.Count == 0 ? "Drop datafiles into the drop field to begin: one to look at its series, 2 or 3 to compare them."
                               : "The datafiles contain no series.";
                Venn.SetState(null, message, 0, -1, FlagFilter.Any, -1);
                selection = null;
                UpdateSeriesCounts(null);
                ShowDetails();
                UpdatePeriodBoxes();
                UpdateListBadges();
                return;
            }

            // The period boxes need no conversion here: each frequency gets its own periods from the texts.
            Func<string, bool> filter = ReadFilter();
            UpdateSeriesCounts(filter);
            List<CompareBank> compared = bankItems.Take(SlotCount).Select(b => b.Bank).ToList();
            using (ShowBusy()) current = CompareEngine.Compute(compared, active, freq.Value, filter, settings);
            Refresh();
        }

        /// <summary>
        /// The Series column of the Datafiles list: per databank the number of series in the selected frequency that pass
        /// the filter, as in the diagram's boxes. Empty when no frequency is selected.
        /// </summary>
        void UpdateSeriesCounts(Func<string, bool> filter)
        {
            EFreq? freq = selectedFreq;
            foreach (BankItem item in bankItems)
            {
                if (item.Bank == null) continue;
                string text = "";
                if (freq.HasValue)
                {
                    IReadOnlyDictionary<string, Series> series = item.Bank.Get(freq.Value);
                    text = (filter == null ? series.Count : series.Keys.Count(filter)).ToString(Inv);
                }
                item.SetContents(text);
            }
        }

        /// <summary>
        /// Compares the folders in the background (listing files and comparing contents can take a while).
        /// A newer comparison cancels an older one.
        /// </summary>
        async void RecomputeFolders()
        {
            folderCts?.Cancel();
            int generation = ++folderGeneration;
            folderResult = null;
            folderFailed = false;
            folderStatus = null;
            if (folderItems.Count == 0)
            {
                folderComputing = false;
                folderCts = null;
                Refresh();
                return;
            }

            // The filter box selects the data files here; all series inside them are compared.
            Func<string, bool> fileFilter = ReadFilter();
            const string filterKey = "";
            List<string> paths = folderItems.Take(SlotCount).Select(f => f.FolderPath).ToList();
            bool[] shownFolders = (bool[])active.Clone();
            var cts = new CancellationTokenSource();
            folderCts = cts;
            folderComputing = true;
            Refresh();  // shows "Comparing the folders ..."
            Action<string> progress = text => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (generation == folderGeneration && state == CompareState.Folders) SetStatus(text);
            }));

            FolderResult result = null;
            string error = null;
            IDisposable busyToken = ShowBusy();
            try
            {
                // The files are read on a worker thread, one at a time (see LoadBank).
                result = await Task.Run(() => FolderCompareEngine.Compute(paths, shownFolders, fileFilter, null, filterKey,
                                                                          LoadBank, progress, cts.Token, folderCache));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            finally
            {
                busyToken.Dispose();  // also when cancelled by a newer comparison (which shows its own)
            }
            if (generation != folderGeneration) return;  // a newer comparison has started

            folderComputing = false;
            folderCts = null;
            folderResult = result;
            if (result != null)
            {
                for (int i = 0; i < folderItems.Count; i++)
                    folderItems[i].SetContents(i < result.SlotCount ? result.FileCount[i].ToString(Inv) : "");
            }
            if (error != null)
            {
                folderFailed = true;
                folderStatus = "Could not compare the folders: " + error;
            }
            else
            {
                List<FileComparison> all = result.Areas.Values.SelectMany(a => a.Files).ToList();
                int read = all.Count(f => f.IsReadable);
                int errors = all.Count(f => f.Error != null);
                folderStatus = (result.SlotCount == 1 ? "Folder read: " : "Folders compared: ") + all.Count + " files"
                               + (read == all.Count ? "" : ", of which the series of the " + read + " "
                                  + string.Join(", ", FolderCompareEngine.ReadableExtensions) + " files were read")
                               + (errors > 0 ? "; " + errors + " could not be read" : "") + "."
                               + (result.Cancelled ? " (Stopped before all files were read.)" : "");
            }
            if (state != CompareState.Folders) return;  // the result and its status are shown when the Folders state is shown again
            Refresh();
            SetStatus(folderStatus);
        }

        /// <summary>
        /// Datafiles: the period filter in the selected frequency, as offsets on the comparison's axis (cut to it).
        /// PeriodFrom &gt; PeriodTo when no period is left.
        /// </summary>
        int PeriodFrom
        {
            get
            {
                int lo, hi;
                PeriodOffsets(out lo, out hi);
                return lo;
            }
        }

        int PeriodTo
        {
            get
            {
                int lo, hi;
                PeriodOffsets(out lo, out hi);
                return hi;
            }
        }

        void PeriodOffsets(out int lo, out int hi)
        {
            lo = 0;
            hi = -1;
            if (current == null || !current.HasSpan) return;
            current.Axis.Clamp(period.From(current.Freq), period.To(current.Freq), out lo, out hi);
        }

        /// <summary>Applies the check and the drill-down filters to the current comparison and updates every view.</summary>
        void Refresh()
        {
            if (state == CompareState.Folders)
            {
                RefreshFolders();
                return;
            }
            if (current == null)
            {
                Recompute();
                return;
            }
            CompareEngine.UpdateCounts(current, check, PeriodFrom, PeriodTo);
            ValidateSelection();

            Venn.SetState(current, null, selectedMask, selectedBank, foundFilter, focusSlot);
            FitVennRow(current.SlotCount);

            selection = BuildSelection();
            ShowDetails();
            UpdatePeriodBoxes();
            UpdateListBadges();
        }

        void RefreshFolders()
        {
            if (folderResult == null)
            {
                // Keep the selection: while the folders are compared again (e.g. after hiding one) it is restored.
                string message = folderComputing ? "Comparing the folders ..."
                               : folderItems.Count == 0 ? "Drop folders into the drop field: one to look at its datafiles, 2 or 3 to compare them."
                               : "The folders could not be compared. " + (folderStatus ?? "");
                Venn.SetState(null, message, 0, -1, FlagFilter.Any, -1);
            }
            else
            {
                folderResult.UpdateCounts(check, settings, period);
                ValidateSelection();
                Venn.SetState(folderResult, null, selectedMask, selectedBank, foundFilter, focusSlot);
                FitVennRow(folderResult.SlotCount);
            }
            fileSelection = BuildFileSelection();
            ShowDetails();
            UpdatePeriodBoxes();
            UpdateListBadges();
        }

        /// <summary>A selected area or bank/folder that no longer exists (e.g. after hiding) is dropped.</summary>
        void ValidateSelection()
        {
            IVennModel m = Model;
            if (selectedBank >= 0 && (selectedBank >= m.SlotCount || !m.Active[selectedBank])) selectedBank = -1;
            if (selectedMask != 0 && !m.AreaMasks.Contains(selectedMask)) selectedMask = 0;
            if (selectedBank >= 0) selectedMask = 0;
        }

        void UpdateListBadges()
        {
            UpdateSortCheck();  // called after every refresh, in both states
            IVennModel m = Model;
            for (int i = 0; i < banks.Count; i++)
                banks[i].HiddenInDiagram = m != null && i < m.SlotCount && !m.Active[i];
        }

        // ---------------------------------------------------------------- the check and its thresholds

        /// <summary>The tabs at the bottom of the controls panel: Differences, Missings, Zeroes.</summary>
        void CheckTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, CheckTabs)) return;  // ignore SelectionChanged bubbling from inside the tabs
            if (!ready || busy) return;
            var newCheck = (CheckKind)Math.Max(0, CheckTabs.SelectedIndex);
            if (newCheck == check) return;
            check = newCheck;
            Refresh();  // all checks are computed already (the other state applies it when shown)
        }

        /// <summary>One threshold box: false (and the box marked) if it is not a valid threshold.</summary>
        static bool ReadThreshold(TextBox box, out double value)
        {
            if (CompareEngine.TryParseThreshold(box.Text, out value))
            {
                box.ClearValue(Control.BackgroundProperty);
                return true;
            }
            box.Background = InvalidBack;
            return false;
        }

        /// <summary>
        /// Reads the thresholds and the Absolute/Relative/Robust boxes of the Differences check into the settings. Returns
        /// false (and marks the box) if a threshold is not valid.
        /// </summary>
        bool ReadThresholds()
        {
            double abs, rel, robust, zero;
            bool ok = ReadThreshold(DiffAbsThresholdBox, out abs);
            ok &= ReadThreshold(DiffRelThresholdBox, out rel);
            ok &= ReadThreshold(DiffRobustThresholdBox, out robust);
            ok &= ReadThreshold(ZeroThresholdBox, out zero);
            if (!ok)
            {
                SetStatus("A threshold must be a number of 0 or more, e.g. 0.001.");
                return false;  // nothing changes until all are valid
            }
            settings.DiffAbsThreshold = abs;
            settings.DiffRelThreshold = rel;
            settings.DiffRobustThreshold = robust;
            settings.ZeroThreshold = zero;
            settings.DiffAbsOn = DiffAbsCheck.IsChecked == true;
            settings.DiffRelOn = DiffRelCheck.IsChecked == true;
            settings.DiffRobustOn = DiffRobustCheck.IsChecked == true;
            appliedAbsText = DiffAbsThresholdBox.Text;
            appliedRelText = DiffRelThresholdBox.Text;
            appliedRobustText = DiffRobustThresholdBox.Text;
            appliedZeroText = ZeroThresholdBox.Text;
            foreach (TextBox box in ThresholdBoxes) UpdateEditLook(box);
            return true;
        }

        // ---------------------------------------------------------------- applying the filter and threshold boxes

        // The filter and threshold boxes are applied with Enter (or when the box is left), not while typing: applying
        // can take a while (Datafiles compares the banks again). A box with typed, not yet applied text is pale yellow;
        // Esc puts back the text in force. The Absolute/Relative/Robust and Regex boxes apply at once.
        static readonly Brush PendingBack = BankColors.FromRgb(0xFF, 0xF6, 0xD5);
        string appliedAbsText = "0", appliedRelText = "0", appliedRobustText = "0", appliedZeroText = "0";
        string filterError;  // the applied filter is not valid (shown in red)

        IEnumerable<TextBox> ThresholdBoxes => new[] { DiffAbsThresholdBox, DiffRelThresholdBox, DiffRobustThresholdBox, ZeroThresholdBox };

        /// <summary>Whether the Absolute/Relative/Robust boxes differ from the settings in force.</summary>
        bool CriteriaChanged()
        {
            return (DiffAbsCheck.IsChecked == true) != settings.DiffAbsOn
                   || (DiffRelCheck.IsChecked == true) != settings.DiffRelOn
                   || (DiffRobustCheck.IsChecked == true) != settings.DiffRobustOn;
        }

        /// <summary>The text in force for one of the boxes (what Esc goes back to).</summary>
        string AppliedText(TextBox box)
        {
            if (ReferenceEquals(box, FilterBox)) return View.FilterText ?? "";
            if (ReferenceEquals(box, DiffAbsThresholdBox)) return appliedAbsText;
            if (ReferenceEquals(box, DiffRelThresholdBox)) return appliedRelText;
            if (ReferenceEquals(box, DiffRobustThresholdBox)) return appliedRobustText;
            return appliedZeroText;
        }

        bool IsPending(TextBox box)
        {
            return !string.Equals(box.Text, AppliedText(box), StringComparison.Ordinal);
        }

        /// <summary>Pale yellow while typed text is not applied; red when the applied filter is not valid.</summary>
        void UpdateEditLook(TextBox box)
        {
            if (IsPending(box)) box.Background = PendingBack;
            else if (ReferenceEquals(box, FilterBox) && filterError != null) box.Background = InvalidBack;
            else box.ClearValue(Control.BackgroundProperty);
        }

        /// <summary>Typing in the filter box or a threshold box: only marks it as not applied yet.</summary>
        void EditBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!ready || loadingFilter) return;
            var box = (TextBox)sender;
            bool wasPending = box.Background == PendingBack;
            UpdateEditLook(box);
            if (!wasPending && IsPending(box)) SetStatus("Press Enter to apply (Esc to undo).");
        }

        void EditBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            var box = (TextBox)sender;
            if (e.Key == Key.Enter)
            {
                ApplyEdits();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && IsPending(box))
            {
                // Back to the text in force. Nothing typed to undo: Esc closes the window (Window_KeyDown).
                box.Text = AppliedText(box);
                box.CaretIndex = box.Text.Length;
                UpdateEditLook(box);
                SetStatus("");
                e.Handled = true;
            }
        }

        void EditBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (ready) ApplyEdits();
        }

        /// <summary>The Absolute/Relative/Robust boxes of the Differences check apply at once.</summary>
        void ThresholdCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (!ready) return;
            if (ReferenceEquals(sender, DiffRobustCheck)) UpdateShowRobust();
            ApplyEdits();
        }

        /// <summary>
        /// Applies what is typed in the filter and threshold boxes, and the Absolute/Relative choice, with the busy
        /// circle while it works. Nothing changed: nothing happens.
        ///   Filter (of the current state): compares again.
        ///   Thresholds: Datafiles compares again; Folders only re-evaluates the stored summaries, and the other state
        ///   catches up when it is shown.
        /// </summary>
        void ApplyEdits()
        {
            if (!ready || busy) return;
            bool filterChanged = IsPending(FilterBox);
            bool checksChanged = CriteriaChanged();
            bool thresholdsChanged = checksChanged || ThresholdBoxes.Any(IsPending);
            if (!filterChanged && !thresholdsChanged) return;
            if (thresholdsChanged && !ReadThresholds())
            {
                thresholdsChanged = false;  // the invalid box stays red; nothing of the thresholds is applied
                if (!filterChanged) return;
            }
            if (filterChanged) View.FilterText = FilterBox.Text;
            // The Datafiles comparison depends on the thresholds; the Folders one only needs the refresh it gets when shown.
            if (thresholdsChanged && state == CompareState.Folders) MarkDirty(CompareState.Datafiles, DirtyRecompute);
            using (ShowBusy())
            {
                if (filterChanged || state == CompareState.Datafiles) Recompute();  // Folders: in the background
                else Refresh();
            }
            UpdateEditLook(FilterBox);
        }

        /// <summary>Before the state changes: what is typed (and not applied) in the boxes is applied when it is shown.</summary>
        void ApplyEditsForSwitch()
        {
            if (IsPending(FilterBox))
            {
                View.FilterText = FilterBox.Text;
                MarkDirty(state, DirtyRecompute);
            }
            bool checksChanged = CriteriaChanged();
            if ((checksChanged || ThresholdBoxes.Any(IsPending)) && ReadThresholds())
                MarkDirty(CompareState.Datafiles, DirtyRecompute);  // Folders only needs the refresh it gets anyway
        }

        // ---------------------------------------------------------------- the area filter

        /// <summary>Datafiles: the area filter, resolved: one area of the diagram, or a whole bank (its full circle).</summary>
        sealed class Selection
        {
            public string Description;              // e.g. "In banks 1 and 2, not in bank 3"
            public List<SeriesComparison> Series;   // all series in it (the black number)
            public int SlotMask;                    // banks in which Missings/Zeroes look (bit s = slot s)
            public bool IsComparison;               // false: series in one bank only, no differences to look for
        }

        /// <summary>Folders: the area filter, resolved.</summary>
        sealed class FileSelection
        {
            public string Description;
            public List<FileComparison> Files;
            public Func<FileComparison, bool> Found;   // area: the file's copies together; whole folder: that folder's copy
        }

        Selection BuildSelection()
        {
            if (current == null) return null;
            if (selectedBank >= 0)
            {
                // A whole bank: the areas inside its circle. Differences are those of its overlaps with other banks;
                // missing values and zeroes count in this bank only.
                List<SeriesComparison> series = current.Areas.Values
                    .Where(a => (a.Mask & (1 << selectedBank)) != 0)
                    .SelectMany(a => a.Series)
                    .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                return new Selection
                {
                    Description = "All of datafile " + (selectedBank + 1) + " (" + current.Banks[selectedBank].Name + ", "
                                  + series.Count + " series)",
                    Series = series,
                    SlotMask = 1 << selectedBank,
                    IsComparison = series.Any(s => s.Slots.Length >= 2)
                };
            }
            VennArea area;
            if (selectedMask != 0 && current.Areas.TryGetValue(selectedMask, out area))
            {
                return new Selection
                {
                    Description = CompareEngine.DescribeArea(current, area.Mask),
                    Series = area.Series,
                    SlotMask = area.Mask,
                    IsComparison = area.IsComparison
                };
            }
            return null;
        }

        FileSelection BuildFileSelection()
        {
            if (folderResult == null) return null;
            if (selectedBank >= 0)
            {
                List<FileComparison> files = folderResult.FilesOfFolder(selectedBank);
                int slot = selectedBank;
                return new FileSelection
                {
                    Description = "All of folder " + (selectedBank + 1) + " (" + folderResult.SlotName(selectedBank) + ", "
                                  + files.Count + " files)",
                    Files = files,
                    Found = f => FolderResult.FoundInFolder(f, slot)
                };
            }
            FolderArea area;
            if (selectedMask != 0 && folderResult.Areas.TryGetValue(selectedMask, out area))
            {
                return new FileSelection
                {
                    Description = CompareEngine.DescribeArea(folderResult.SlotCount, folderResult.Active, area.Mask, "folder"),
                    Files = area.Files,
                    Found = f => f.Found
                };
            }
            return null;
        }

        // ---------------------------------------------------------------- clicks that set filters

        /// <summary>
        /// Inside an area: sets the area, keeps the found filter.
        /// Black number: the area, all of it. Red number: the area, only what the check finds.
        /// </summary>
        void Venn_AreaClicked(int mask, AreaClickKind kind, bool add)
        {
            IVennModel m = Model;
            if (m == null || !m.AreaMasks.Contains(mask)) return;
            selectedMask = mask;
            selectedBank = -1;
            if (kind == AreaClickKind.Total) foundFilter = FlagFilter.Any;
            if (kind == AreaClickKind.Deviating) foundFilter = FlagFilter.Yes;
            Refresh();  // the selected tab stays open
        }

        /// <summary>A box: the whole bank/folder as the area filter. Keeps the found filter.</summary>
        void Venn_BankSelected(int slot)
        {
            IVennModel m = Model;
            if (m == null || slot >= m.SlotCount || !m.Active[slot]) return;
            selectedBank = slot;
            selectedMask = 0;
            Refresh();  // the selected tab stays open
        }

        /// <summary>
        /// A histogram bar: sets the period (Shift: from the first clicked bar to this one). Keeps the area and the found
        /// filter: a red bar keeps showing only what the check finds, a blue bar (series with data) all series.
        /// </summary>
        void Bar_Clicked(int k, ModifierKeys keys)
        {
            if (state != CompareState.Datafiles || current == null || !current.HasSpan) return;
            if (k < 0 || k >= current.Axis.Length) return;
            GekkoTime t = current.Axis.At(k);
            GekkoTime from = t, to = t;
            if ((keys & ModifierKeys.Shift) != 0 && periodAnchor.HasValue && periodAnchor.Value.freq == t.freq)
            {
                from = ComparePeriods.Earlier(periodAnchor.Value, t);
                to = ComparePeriods.Later(periodAnchor.Value, t);
            }
            else
            {
                periodAnchor = t;
            }
            // Written in the bar's frequency; the other frequencies (and the Folders state) convert it. Undated periods
            // have no calendar, so for undated series a bar only filters on what the check finds.
            if (PeriodConvert.IsDated(current.Freq))
                SetPeriodTexts(from.ToString(), to.ToString());
            committingPeriod = true;  // also replace text typed (and not committed) in a period box
            try
            {
                Refresh();
            }
            finally
            {
                committingPeriod = false;
            }
            SetStatus(shown.Count + " series" + (foundFilter == FlagFilter.Yes ? " " + CheckText.Phrase(check) : "")
                      + current.CountPeriodText + ". Double-click a bar (or see the Names tab) to list them.");
        }

        // ---------------------------------------------------------------- hide and focus (scope)

        string BankLabel(int slot)
        {
            IVennModel m = Model;
            string word = m.SlotWord;
            return char.ToUpperInvariant(word[0]) + word.Substring(1) + " " + (slot + 1) + " (" + m.SlotName(slot) + ")";
        }

        static int MaskOf(bool[] flags, int slotCount)
        {
            int mask = 0;
            for (int s = 0; s < slotCount; s++) if (flags[s]) mask |= 1 << s;
            return mask;
        }

        /// <summary>
        /// Sets which banks/folders are shown, keeping a sensible area filter: "in all shown" stays "in all shown",
        /// an area drops the ones that disappear, a whole bank/folder stays selected unless it is hidden.
        /// Does not recompute.
        /// </summary>
        void ApplyActive(bool[] newActive)
        {
            int n = Model.SlotCount;
            int oldMask = MaskOf(active, n);
            for (int s = 0; s < active.Length; s++) active[s] = s >= n || newActive[s];
            int newMask = MaskOf(active, n);
            if (selectedMask != 0) selectedMask = selectedMask == oldMask ? newMask : selectedMask & newMask;
            if (selectedBank >= 0 && !active[selectedBank]) selectedBank = -1;
        }

        /// <summary>
        /// The hide/show link. Without a focus: hide a shown bank/folder (as long as another one stays shown) or show a
        /// hidden one. With a focus: showing another one ends the focus; the focused one itself cannot be hidden.
        /// </summary>
        void ToggleHidden(int slot)
        {
            IVennModel m = Model;
            if (m == null || slot >= m.SlotCount) return;
            string label = BankLabel(slot);
            var next = (bool[])active.Clone();

            if (focusSlot >= 0)
            {
                if (slot == focusSlot)
                {
                    SetStatus(label + " is in focus and cannot be hidden. Press Alt+" + (slot + 1) + " to show the others again.");
                    return;
                }
                focusSlot = -1;
                activeBeforeFocus = null;
                next[slot] = true;
                ApplyActive(next);
                Recompute();
                SetStatus(label + " is shown again, and the focus has ended.");
                return;
            }

            string message;
            if (!active[slot])
            {
                next[slot] = true;
                message = label + " is shown again.";
            }
            else if (m.ActiveCount > 1)
            {
                next[slot] = false;
                message = label + " is hidden. Click its show link to show it again.";
            }
            else
            {
                SetStatus(label + " is the only one shown, so it cannot be hidden.");
                return;
            }
            ApplyActive(next);
            Recompute();
            SetStatus(message);
        }

        /// <summary>
        /// Alt+1/2/3. Focus: only this bank/folder is shown, and all of it becomes the area filter.
        /// Again on the focused one: the ones shown before the focus come back, it stays selected.
        /// The check and the found and period filters are kept.
        /// </summary>
        void ToggleFocus(int slot)
        {
            IVennModel m = Model;
            if (m == null || slot >= m.SlotCount) return;
            string label = BankLabel(slot);

            if (focusSlot == slot)
            {
                bool[] restore = activeBeforeFocus ?? new[] { true, true, true };
                restore[slot] = true;
                focusSlot = -1;
                activeBeforeFocus = null;
                ApplyActive(restore);
                selectedMask = 0;
                selectedBank = slot;
                Recompute();
                SetStatus("Focus on " + label + " ended. It stays selected.");
                return;
            }

            if (focusSlot < 0) activeBeforeFocus = (bool[])active.Clone();
            focusSlot = slot;
            var only = new bool[3];
            only[slot] = true;
            ApplyActive(only);
            selectedMask = 0;
            selectedBank = slot;
            Recompute();
            SetStatus("Focus on " + label + ": the others are greyed out. Press Alt+" + (slot + 1) + " again to show them.");
        }

        // ---------------------------------------------------------------- details: names/files, histogram, values/details

        /// <summary>Applies the filters to the selection and fills the tabs.</summary>
        void ShowDetails()
        {
            if (state == CompareState.Folders)
            {
                ShowFileDetails();
                return;
            }

            if (selection == null || current == null)
            {
                shown = new List<SeriesComparison>();
                ShowNames();
                ShowHistogram();
                navList = shown;
                devMessage = NoSelectionMessage;
                ShowCurrentItem();
                return;
            }

            int from = PeriodFrom, to = PeriodTo;
            int mask = selection.SlotMask;
            shown = selection.Series
                .Where(s => SeriesComparison.Passes(foundFilter, s.FoundIn(check, from, to, mask)))
                .ToList();
            // The order of the Names and Values tabs: by name, or by the largest deviation in the period.
            if (SortByDeviation) shown = CompareEngine.SortByMaxDeviation(shown, from, to, settings, SortChoice);

            ShowNames();
            ShowHistogram();

            navList = shown;
            devMessage = "No series match the current filters.";
            ShowCurrentItem();
        }

        /// <summary>
        /// The histogram, per period, of the area (or whole bank):
        ///   red number in force (found filter Yes): red bars, the number of series found by the current check;
        ///   otherwise (a black number, or a click in an area or a box): dark blue bars, the number of series with
        ///   data (not M) in at least one of the area's banks. No comparison, so this works for one-bank areas too.
        /// It counts all series of the area. With a period filter only its periods are shown, else the whole
        /// universal period.
        /// </summary>
        void ShowHistogram()
        {
            if (state == CompareState.Folders)
            {
                Histogram.ShowMessage("There is no histogram for folders. Click a file in the Files tab to compare its series per period.");
                return;
            }
            if (selection == null || current == null)
            {
                Histogram.ShowMessage(NoSelectionMessage);
                return;
            }
            bool dataCounts = foundFilter != FlagFilter.Yes;
            if (!dataCounts && check == CheckKind.Differences && !selection.IsComparison)
            {
                Histogram.ShowMessage(current.SlotCount == 1
                    ? "With one datafile there is nothing to compare. Choose the Missings or Zeroes check."
                    : "Series that exist in only one datafile have nothing to be compared with. Choose an overlap, or the Missings or Zeroes check.");
                return;
            }
            if (!current.HasSpan)
            {
                Histogram.ShowMessage("No periods to show.");
                return;
            }
            // With a period filter, only its periods are shown.
            int? showFrom = current.IsPeriodRestricted ? PeriodFrom : (int?)null;
            int? showTo = current.IsPeriodRestricted ? PeriodTo : (int?)null;
            if (showFrom.HasValue && showFrom.Value > showTo.Value)
            {
                Histogram.ShowMessage("There are no " + PeriodConvert.FrequencyName(current.Freq).ToLowerInvariant()
                                      + " periods in the chosen period.");
                return;
            }
            if (dataCounts)
            {
                Histogram.SetData(selection.Description + ": number of series with data, per period",
                                  current.Axis, CompareEngine.DataCounts(selection.Series, selection.SlotMask, current.Axis.Length),
                                  "series with data", null, showFrom, showTo, true);
                return;
            }
            string phrase = "series " + CheckText.Phrase(check);
            Histogram.SetData(selection.Description + ": number of " + phrase + ", per period" + current.CountPeriodText,
                              current.Axis, CompareEngine.FoundCounts(selection.Series, check, selection.SlotMask, current.Axis.Length),
                              phrase, null, showFrom, showTo);
        }

        /// <summary>Folders: the Files tab, the (absent) histogram and the Details tab.</summary>
        void ShowFileDetails()
        {
            string keepPath = fileNavIndex >= 0 && fileNavIndex < fileNav.Count ? fileNav[fileNavIndex].RelativePath : null;
            ShowHistogram();

            if (fileSelection == null)
            {
                shownFiles = new List<FileComparison>();
                NamesTab.Header = "Files";
                NamesHeader.Text = folderResult == null ? "" : "Click a number, an area or a folder's box in the diagram to list its files.";
                NamesHeader.ToolTip = null;
                FilesList.ItemsSource = null;
                namesPlainText = "";
                fileNav = shownFiles;
                fileNavIndex = -1;
                devMessage = NoSelectionMessage;
                ShowCurrentItem();
                return;
            }

            Func<FileComparison, bool> isFound = fileSelection.Found;
            shownFiles = fileSelection.Files.Where(f => SeriesComparison.Passes(foundFilter, isFound(f))).ToList();
            int found = shownFiles.Count(isFound);
            string phrase = CheckText.Phrase(check);
            string header = fileSelection.Description + ": " + shownFiles.Count
                            + (shownFiles.Count == fileSelection.Files.Count ? "" : " of " + fileSelection.Files.Count) + " files"
                            + (foundFilter == FlagFilter.Yes ? " " + phrase : "");
            if (found > 0 && foundFilter != FlagFilter.Yes) header += " (" + found + " " + phrase + (RedNames ? ", in dark red" : "") + ")";
            header += folderResult.SlotCount == 1 ? ". Click a .gbk file to look at its series." : ". Click a .gbk file to compare its series.";
            NamesHeader.Text = header;
            NamesHeader.ToolTip = header;
            NamesTab.Header = "Files (" + shownFiles.Count + ")";
            FilesList.ItemsSource = shownFiles.Select(f => MakeFileRow(f, isFound(f))).ToList();
            namesPlainText = string.Join(Environment.NewLine, shownFiles.Select(f => f.RelativePath));

            fileNav = shownFiles;
            fileNavIndex = shownFiles.Count == 0 ? -1 : 0;
            if (keepPath != null)
            {
                int i = fileNav.FindIndex(f => string.Equals(f.RelativePath, keepPath, StringComparison.OrdinalIgnoreCase));
                if (i >= 0) fileNavIndex = i;
            }
            devMessage = "No files match the current filters.";
            ShowCurrentItem();
        }

        FileRow MakeFileRow(FileComparison f, bool found)
        {
            string where = (f.Slots.Length == 1 ? "Only in folder " : "In folders ")
                           + string.Join(" and ", f.Slots.Select(s => (s + 1).ToString(Inv)));
            string tip = where + (found && f.Why.Length > 0 ? ": " + f.Why : "") + ".";
            tip += !f.IsReadable ? "\nOnly the series of " + string.Join(", ", FolderCompareEngine.ReadableExtensions) + " files are read for now."
                 : f.IsComparison ? "\nClick to compare its series."
                 : "\nClick to look at its series.";
            // The file last opened in the Datafiles state gets a grey background, so it is easy to find when coming
            // back. Matched by path: the folders may have been compared again since, which makes new FileComparisons.
            bool opened = openedFrom != null && string.Equals(openedFrom.RelativePath, f.RelativePath, StringComparison.OrdinalIgnoreCase);
            if (opened) tip += "\nThe file last opened in the Datafiles view.";
            return new FileRow
            {
                File = f,
                Text = f.RelativePath,
                Foreground = found && RedNames ? DeviatingNameBrush : Brushes.Black,
                Background = opened ? BookmarkBrush : Brushes.Transparent,
                Tip = tip,
                Cursor = f.IsReadable ? Cursors.Hand : Cursors.Arrow
            };
        }

        // The file under the mouse when the button went down. Pressing can commit a typed period (the focus moves),
        // which rebuilds the list; only a click that starts and ends on the same file opens it.
        FileComparison pressedFile;

        void FilesList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            pressedFile = (item?.DataContext as FileRow)?.File;
        }

        /// <summary>A click on a file in the Files tab opens it in the Datafiles state.</summary>
        void FilesList_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            var item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            var row = item?.DataContext as FileRow;
            FileComparison pressed = pressedFile;
            pressedFile = null;
            if (row == null || !ReferenceEquals(row.File, pressed)) return;
            fileNavIndex = fileNav.IndexOf(row.File);
            ShowCurrentItem();
            OpenFileInDatafiles(row.File);
        }

        void FilesList_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            var row = FilesList.SelectedItem as FileRow;
            if (row == null) return;
            e.Handled = true;
            OpenFileInDatafiles(row.File);
        }

        // ---------------------------------------------------------------- period from/to (the period filter, both states)

        // The grey texts shown for open ends (what an unchanged grey text means when it is committed): the first and
        // last year with data in the datafiles of the Datafiles list, over all frequencies. Blank until datafiles are
        // selected; the same in both states and for every frequency. Set by UpdateAutoPeriod.
        string autoFromText = "";
        string autoToText = "";
        bool committingPeriod;

        /// <summary>
        /// The grey years of the period boxes: the largest span of the compared datafiles that are shown (not hidden,
        /// not greyed out by a focus), over all (dated) frequencies, as plain years (e.g. 1990 and 2025 for annual data
        /// from 1990, quarterly data to 2025q4). Called when the Datafiles list changes (also when it is filled from the
        /// Folders state) and when banks are hidden or focused. No datafiles leaves the years as they were, so the
        /// period carries over to the Folders state. A period typed by the user (black) is not touched.
        /// </summary>
        void UpdateAutoPeriod()
        {
            int first = int.MaxValue, last = int.MinValue;
            foreach (CompareBank bank in ShownDatafiles())
            {
                foreach (EFreq f in bank.Frequencies)
                {
                    if (!PeriodConvert.IsDated(f)) continue;  // undated series have no years
                    GekkoTime t1, t2;
                    bank.Span(f, out t1, out t2);
                    if (!ComparePeriods.IsRange(t1, t2)) continue;
                    first = Math.Min(first, t1.super);
                    last = Math.Max(last, t2.super);
                }
            }
            if (first > last) return;
            autoFromText = first.ToString(Inv);
            autoToText = last.ToString(Inv);
        }

        /// <summary>
        /// Black text: the period as typed (any frequency). Grey text: an open end, showing the years of the datafiles
        /// (see UpdateAutoPeriod). Both are the same in the Datafiles and Folders states and for every frequency.
        /// </summary>
        void UpdatePeriodBoxes()
        {
            string text = "The period filter, in any frequency (e.g. 2010, 2010q3 or 2010m7). It is used in every frequency "
                          + "(e.g. 2010 is 2010q1–2010q4 for quarterly series), for datafiles and folders. Clicking a histogram bar sets it too.";
            if (autoFromText.Length > 0) text += " Grey: the whole span of the shown datafiles.";
            if (state == CompareState.Datafiles && current != null && !PeriodConvert.IsDated(current.Freq))
                text += " It does not apply to undated series.";
            PeriodLabel.ToolTip = text;
            ShowPeriod(FromBox, fromText, autoFromText);
            ShowPeriod(ToBox, toText, autoToText);
            WholePeriodButton.IsEnabled = fromText != null || toText != null;
        }

        void ShowPeriod(TextBox box, string chosen, string automatic)
        {
            // Do not overwrite what is being typed and not yet committed (e.g. when a folder comparison finishes
            // meanwhile). box.Tag holds the text last shown here.
            if (box.IsKeyboardFocused && !committingPeriod && !string.Equals(box.Text, box.Tag as string ?? "", StringComparison.Ordinal)) return;
            box.Text = chosen ?? automatic;
            box.Tag = box.Text;
            if (chosen != null) box.ClearValue(Control.ForegroundProperty);
            else box.Foreground = AutoPeriodBrush;
            box.ClearValue(Control.BackgroundProperty);
        }

        /// <summary>A period text that Gekko reads: "2010", "2010q3", "2010m7", "2010w12", "2010m7d15".</summary>
        bool IsPeriodText(string text)
        {
            GekkoTime t;
            return PeriodConvert.TryParse(text, out t);
        }

        /// <summary>From must not start after To ends (in any frequencies).</summary>
        bool PeriodOrderOk(string from, string to)
        {
            return PeriodConvert.IsOrdered(from, to);
        }

        /// <summary>Reads the typed period. Returns false (and marks the box) if it is not valid.</summary>
        bool TryCommitPeriod(bool isFrom)
        {
            TextBox box = isFrom ? FromBox : ToBox;
            string text = box.Text.Trim();
            string old = isFrom ? fromText : toText;
            string auto = isFrom ? autoFromText : autoToText;

            // Empty, or the grey text left as it was: an open end.
            string value = text.Length == 0 || (old == null && string.Equals(text, auto, StringComparison.OrdinalIgnoreCase)) ? null : text;
            if (value != null && !IsPeriodText(value))
            {
                box.Background = InvalidBack;
                SetStatus("\"" + value + "\" is not a period. Type for example 2010, 2010q3 or 2010m7 (any frequency).");
                return false;
            }
            string from = isFrom ? value : fromText;
            string to = isFrom ? toText : value;
            if (!PeriodOrderOk(from, to))
            {
                box.Background = InvalidBack;
                SetStatus("The first period must not be after the last period.");
                return false;
            }
            box.ClearValue(Control.BackgroundProperty);
            SetPeriodTexts(from, to);
            return true;
        }

        void CommitPeriod(bool isFrom)
        {
            string oldFrom = fromText, oldTo = toText;
            if (!TryCommitPeriod(isFrom)) return;
            committingPeriod = true;
            try
            {
                if (oldFrom != fromText || oldTo != toText)
                {
                    periodAnchor = null;
                    RefreshForPeriod();
                }
                else UpdatePeriodBoxes();
            }
            finally
            {
                committingPeriod = false;
            }
        }

        /// <summary>
        /// The arrows, Up/Down and the mouse wheel step the text in its own frequency: 1990 becomes 1991, 1990q4
        /// becomes 1991q1. An open end steps from its grey text.
        /// </summary>
        void StepPeriod(bool isFrom, int delta)
        {
            if (!TryCommitPeriod(isFrom)) return;
            TextBox box = isFrom ? FromBox : ToBox;
            string text = (isFrom ? fromText : toText) ?? box.Text.Trim();
            string stepped;
            if (!PeriodConvert.TryStep(text, delta, out stepped)) return;
            string from = isFrom ? stepped : fromText;
            string to = isFrom ? toText : stepped;
            if (!PeriodOrderOk(from, to)) return;  // would pass the other end
            SetPeriodTexts(from, to);
            periodAnchor = null;
            committingPeriod = true;
            try
            {
                RefreshForPeriod();  // only re-filters (the Folders state re-evaluates its summaries), no reading
            }
            finally
            {
                committingPeriod = false;
            }
        }

        /// <summary>The period changed: both states use it (the other one when it is shown again).</summary>
        void RefreshForPeriod()
        {
            if (state == CompareState.Datafiles && current == null) UpdatePeriodBoxes();
            else
                using (ShowBusy()) Refresh();  // re-filters every view: the busy circle if it takes a while
        }

        void SpinButton_Click(object sender, RoutedEventArgs e)
        {
            switch ((sender as FrameworkElement)?.Tag as string)
            {
                case "FromUp": StepPeriod(true, 1); break;
                case "FromDown": StepPeriod(true, -1); break;
                case "ToUp": StepPeriod(false, 1); break;
                case "ToDown": StepPeriod(false, -1); break;
            }
        }

        void PeriodBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            bool isFrom = ReferenceEquals(sender, FromBox);
            switch (e.Key)
            {
                case Key.Enter:
                    CommitPeriod(isFrom);
                    e.Handled = true;
                    break;
                case Key.Escape:
                    // Nothing typed to undo: let Esc close the window (Window_KeyDown).
                    string inForce = isFrom ? (fromText ?? autoFromText) : (toText ?? autoToText);
                    TextBox periodBox = isFrom ? FromBox : ToBox;
                    if (string.Equals(periodBox.Text.Trim(), inForce, StringComparison.OrdinalIgnoreCase)
                        && periodBox.ReadLocalValue(Control.BackgroundProperty) == DependencyProperty.UnsetValue) break;
                    // Back to the period in force (the box has the focus, so say that this is not typing).
                    committingPeriod = true;
                    try
                    {
                        UpdatePeriodBoxes();
                    }
                    finally
                    {
                        committingPeriod = false;
                    }
                    e.Handled = true;
                    break;
                case Key.Up:
                    StepPeriod(isFrom, 1);
                    e.Handled = true;
                    break;
                case Key.Down:
                    StepPeriod(isFrom, -1);
                    e.Handled = true;
                    break;
            }
        }

        /// <summary>
        /// The first click into a period box selects its whole text, so typing replaces it (also the grey text of an
        /// open end). A click in a box that already has the focus places the caret as usual.
        /// </summary>
        void PeriodBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var box = (TextBox)sender;
            if (box.IsKeyboardFocusWithin) return;
            box.Focus();  // selects all (PeriodBox_GotKeyboardFocus)
            e.Handled = true;  // so the click does not then place the caret and drop the selection
        }

        void PeriodBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            ((TextBox)sender).SelectAll();
        }

        void PeriodBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (ready) CommitPeriod(ReferenceEquals(sender, FromBox));
        }

        /// <summary>The wheel steps the period only in a box that has the focus; otherwise it scrolls the panel.</summary>
        void PeriodBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            var box = (TextBox)sender;
            if (!box.IsKeyboardFocused)
            {
                // The text box's own scroll viewer would swallow the wheel; pass it on so the panel scrolls.
                e.Handled = true;
                var parent = VisualTreeHelper.GetParent(box) as UIElement;
                parent?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
                {
                    RoutedEvent = UIElement.MouseWheelEvent,
                    Source = box
                });
                return;
            }
            StepPeriod(ReferenceEquals(sender, FromBox), e.Delta > 0 ? 1 : -1);
            e.Handled = true;
        }

        void WholePeriod_Click(object sender, RoutedEventArgs e)
        {
            SetPeriodTexts(null, null);
            periodAnchor = null;
            committingPeriod = true;
            try
            {
                RefreshForPeriod();
            }
            finally
            {
                committingPeriod = false;
            }
        }

        // ---------------------------------------------------------------- names tab (Datafiles)

        /// <summary>The Sort buttons: None (by name), Abs, Rel. % or Rob. %.</summary>
        DeviationSort SortChoice =>
            SortAbsRadio.IsChecked == true ? DeviationSort.Abs
            : SortRelRadio.IsChecked == true ? DeviationSort.Rel
            : SortRobustRadio.IsChecked == true ? DeviationSort.Robust
            : DeviationSort.None;

        /// <summary>
        /// A Sort button other than None is chosen and two or three banks are compared (shown): the Names and Values
        /// tabs list the series by their largest deviation in the period, largest first (CompareEngine.SortByMaxDeviation).
        /// With three banks, each series' first two banks are compared for this.
        /// </summary>
        bool SortByDeviation => SortChoice != DeviationSort.None && state == CompareState.Datafiles
                                && current != null && current.ActiveCount >= 2;

        /// <summary>
        /// "Show Robust" (the % ROBUST column in the Values tab) starts unticked and is ticked when robust sorting or the
        /// Robust (%) criterion is chosen, unticked when neither is. It can still be switched by hand in between.
        /// </summary>
        void UpdateShowRobust()
        {
            bool robust = SortRobustRadio.IsChecked == true || DiffRobustCheck.IsChecked == true;
            if ((ShowRobustCheck.IsChecked == true) != robust) ShowRobustCheck.IsChecked = robust;
        }

        void SortRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (!ready) return;
            UpdateShowRobust();
            if (state == CompareState.Datafiles && current != null)
                using (ShowBusy()) Refresh();
            UpdateSortCheck();
        }

        /// <summary>
        /// The Sort buttons only do something in the Datafiles state, with two or more banks shown. With three, the
        /// hint under them says that the first two banks of each series are used.
        /// </summary>
        void UpdateSortCheck()
        {
            bool usable = state == CompareState.Datafiles && current != null && current.ActiveCount >= 2;
            SortPanel.IsEnabled = usable;
            SortHint.Visibility = usable && current.ActiveCount > 2 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Whether found names/files are shown in dark red (the "Red names" box). Off: all black.</summary>
        bool RedNames => RedNamesCheck.IsChecked == true;

        void RedNames_Changed(object sender, RoutedEventArgs e)
        {
            if (!ready) return;
            if (state == CompareState.Datafiles) ShowNames(true);
            else ShowFileDetails();
        }

        /// <summary>
        /// The series passing all filters, by their names as Freqpretty shows them. With "Red names", those found by the
        /// check in the selected periods are dark red. keepScroll: rebuilt in place (e.g. "Red names" ticked), so the
        /// text stays where it was scrolled to.
        /// </summary>
        void ShowNames(bool keepScroll = false)
        {
            if (selection == null || current == null)
            {
                NamesTab.Header = "Names";
                NamesHeader.Text = "Click a number, an area or a datafile's box in the diagram to list its series.";
                NamesHeader.ToolTip = null;
                SetNamesText(new List<string>(), new HashSet<string>(), false);
                return;
            }
            int from = PeriodFrom, to = PeriodTo;
            bool ignore = IgnoreDimsCheck.IsChecked == true;
            List<string> names = CompareEngine.NamesForDisplay(shown.Select(s => CompareEngine.Freqpretty(s.Name)), ignore, SortByDeviation);
            List<string> found = shown.Where(s => s.FoundIn(check, from, to, selection.SlotMask)).Select(s => CompareEngine.Freqpretty(s.Name)).ToList();
            var red = new HashSet<string>(RedNames ? CompareEngine.NamesForDisplay(found, ignore) : new List<string>(), StringComparer.OrdinalIgnoreCase);
            string phrase = CheckText.Phrase(check);

            string header = selection.Description + current.CountPeriodText + ": " + shown.Count
                            + (shown.Count == selection.Series.Count ? "" : " of " + selection.Series.Count) + " series"
                            + (foundFilter == FlagFilter.Yes ? " " + phrase : "");
            if (ignore) header += ", " + names.Count + " names without dimensions";
            if (found.Count > 0 && foundFilter != FlagFilter.Yes) header += " (" + found.Count + " " + phrase + (RedNames ? ", in dark red" : "") + ")";
            NamesHeader.Text = header;
            NamesHeader.ToolTip = header;
            NamesTab.Header = "Names (" + shown.Count + ")";
            SetNamesText(names, red, keepScroll);
        }

        /// <summary>
        /// Comma-separated names. Names in red are dark red, one Run each, and so is the bookmarked name (grey
        /// background); everything else (other names and all the separating commas) is black, in as few Runs as
        /// possible. Remembers where each name is, for clicking, hovering, selecting whole names and the context menu.
        /// keepScroll: stay where the text was scrolled to, else start at the top.
        /// </summary>
        void SetNamesText(List<string> names, HashSet<string> red, bool keepScroll)
        {
            HideNameHover();
            double offset = NamesText.VerticalOffset;
            bookmarkRun = null;
            namesShown = names;
            nameStarts = new int[names.Count];
            nameEnds = new int[names.Count];
            nameIsRed = new bool[names.Count];
            nameRuns.Clear();
            nameRunStarts.Clear();
            nameRunStartOf.Clear();
            var paragraph = new Paragraph { Margin = new Thickness(0) };
            var black = new StringBuilder();
            int pos = 0, blackStart = 0;
            Action<string, Brush, int> addRun = (text, brush, start) =>
            {
                var run = new Run(text);
                if (brush != null) run.Foreground = brush;
                paragraph.Inlines.Add(run);
                nameRuns.Add(run);
                nameRunStarts.Add(start);
                nameRunStartOf[run] = start;
            };
            for (int j = 0; j < names.Count; j++)
            {
                if (j > 0)
                {
                    black.Append(", ");
                    pos += 2;
                }
                nameStarts[j] = pos;
                nameEnds[j] = pos + names[j].Length;
                nameIsRed[j] = red.Contains(names[j]);
                bool marked = bookmarkName != null && string.Equals(names[j], bookmarkName, StringComparison.OrdinalIgnoreCase);
                if (nameIsRed[j] || marked)
                {
                    if (black.Length > 0) addRun(black.ToString(), null, blackStart);
                    black.Clear();
                    addRun(names[j], nameIsRed[j] ? DeviatingNameBrush : null, pos);
                    if (marked)
                    {
                        bookmarkRun = nameRuns[nameRuns.Count - 1];
                        bookmarkRun.Background = BookmarkBrush;
                    }
                    blackStart = nameEnds[j];
                }
                else
                {
                    black.Append(names[j]);
                }
                pos = nameEnds[j];
            }
            if (black.Length > 0) addRun(black.ToString(), null, blackStart);
            var document = new FlowDocument(paragraph)
            {
                PagePadding = new Thickness(0),
                FontFamily = NamesText.FontFamily,
                FontSize = NamesText.FontSize
            };
            NamesText.Document = document;
            if (keepScroll) NamesText.ScrollToVerticalOffset(offset);
            else NamesText.ScrollToHome();
            namesPlainText = string.Join(", ", names);
        }

        // ---- The bookmark: the name last clicked (to see its values) gets a grey background, so it is easy to find when
        // coming back to the Names tab. It stays (also when the list is built again) until the next click or selection.

        string bookmarkName;  // as shown (Freqpretty, maybe without dimensions), or null
        Run bookmarkRun;      // the Run that holds exactly that name in the current text, or null

        void SetBookmark(int k)
        {
            ClearBookmark();
            bookmarkName = namesShown[k];
            bookmarkRun = IsolateName(k);
            if (bookmarkRun != null) bookmarkRun.Background = BookmarkBrush;
        }

        void ClearBookmark()
        {
            bookmarkName = null;
            if (bookmarkRun != null) bookmarkRun.ClearValue(TextElement.BackgroundProperty);
            bookmarkRun = null;
        }

        /// <summary>
        /// The Run that holds exactly name k. A Run with more in it (black names and commas) is split in place into the
        /// text before, the name and the text after, so the text, its layout and the scroll position stay the same.
        /// </summary>
        Run IsolateName(int k)
        {
            int i = nameRunStarts.BinarySearch(nameStarts[k]);
            if (i < 0) i = ~i - 1;
            if (i < 0 || i >= nameRuns.Count) return null;
            Run run = nameRuns[i];
            int runStart = nameRunStarts[i];
            string text = run.Text;
            int a = nameStarts[k] - runStart, b = nameEnds[k] - runStart;
            if (a == 0 && b == text.Length) return run;
            var paragraph = run.Parent as Paragraph;
            if (paragraph == null || a < 0 || b > text.Length) return null;

            var starts = new List<int>();
            var texts = new List<string>();
            if (a > 0)
            {
                starts.Add(runStart);
                texts.Add(text.Substring(0, a));
            }
            starts.Add(runStart + a);
            texts.Add(text.Substring(a, b - a));
            if (b < text.Length)
            {
                starts.Add(runStart + b);
                texts.Add(text.Substring(b));
            }

            nameRuns.RemoveAt(i);
            nameRunStarts.RemoveAt(i);
            nameRunStartOf.Remove(run);
            Run nameRun = null;
            for (int p = 0; p < texts.Count; p++)
            {
                var piece = new Run(texts[p]);
                if (run.ReadLocalValue(TextElement.ForegroundProperty) != DependencyProperty.UnsetValue) piece.Foreground = run.Foreground;
                paragraph.Inlines.InsertBefore(run, piece);
                nameRuns.Insert(i + p, piece);
                nameRunStarts.Insert(i + p, starts[p]);
                nameRunStartOf[piece] = starts[p];
                if (starts[p] == nameStarts[k]) nameRun = piece;
            }
            paragraph.Inlines.Remove(run);
            return nameRun;
        }

        void IgnoreDims_Changed(object sender, RoutedEventArgs e)
        {
            if (ready && state == CompareState.Datafiles) ShowNames();
        }

        /// <summary>[Copy] in the Values tab (Details in the Folders state): its whole text.</summary>
        void CopyValues_Click(object sender, RoutedEventArgs e)
        {
            if (valuesLines != null && ValuesList.IsVisible)
            {
                string all;
                using (ShowBusy()) all = AllValuesText();
                CopyText(all, "Values copied to the clipboard (" + valuesLines.Count.ToString("N0", Inv) + " lines).");
                return;
            }
            string text = DevText.Text;
            if (string.IsNullOrEmpty(text)) return;
            CopyText(text, (state == CompareState.Folders ? "Details" : "Values") + " copied to the clipboard.");
        }

        /// <summary>Right-click Copy on a cell of the list (Name, Series/Files, Full path): the cell's text.</summary>
        void CellCopy_Click(object sender, RoutedEventArgs e)
        {
            var cell = ((sender as MenuItem)?.Parent as ContextMenu)?.PlacementTarget as TextBlock;
            if (cell == null || (cell.DataContext as BankItem)?.IsPlaceholder == true) return;
            string text = cell.Text;
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                Clipboard.SetText(text);
                SetStatus("Copied: " + text);
            }
            catch (Exception ex)
            {
                SetStatus("Could not copy to the clipboard: " + ex.Message);
            }
        }

        void CopyNames_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(namesPlainText)) return;
            try
            {
                Clipboard.SetText(namesPlainText);
                SetStatus(state == CompareState.Folders ? "File paths copied to the clipboard." : "Names copied to the clipboard.");
            }
            catch (Exception ex)
            {
                SetStatus("Could not copy to the clipboard: " + ex.Message);
            }
        }

        // ---------------------------------------------------------------- names tab: click, select whole names, plot

        // Where each name sits in the Names text (character offsets in namesPlainText), and the Runs it is made of,
        // so text positions and names can be mapped both ways. Set by SetNamesText.
        List<string> namesShown = new List<string>();
        int[] nameStarts = new int[0];
        int[] nameEnds = new int[0];
        readonly List<Run> nameRuns = new List<Run>();
        readonly List<int> nameRunStarts = new List<int>();
        readonly Dictionary<Run, int> nameRunStartOf = new Dictionary<Run, int>();

        bool[] nameIsRed = new bool[0];

        Point namesDownPoint;
        int namesDownClicks;
        bool namesDownHadSelection;  // a click that only ends a selection does nothing else
        int hoverName = -1;          // the name under the mouse (underlined, hand cursor), or -1
        NameUnderlineAdorner hoverAdorner;
        List<string> contextNames;      // what the context menu's Plot works on
        bool contextFromMouse;          // contextNames was set by a right-click (not the keyboard)
        MenuItem plotMenuItem;

        /// <summary>The context menu of the Names text: Plot, Copy and Select all. Called once, from the constructor.</summary>
        void BuildNamesContextMenu()
        {
            plotMenuItem = new MenuItem { Header = "Plot", FontWeight = FontWeights.SemiBold };
            plotMenuItem.Click += PlotNames_Click;
            var menu = new ContextMenu();
            menu.Items.Add(plotMenuItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = "Copy", Command = ApplicationCommands.Copy, CommandTarget = NamesText });
            menu.Items.Add(new MenuItem { Header = "Select all", Command = ApplicationCommands.SelectAll, CommandTarget = NamesText });
            NamesText.ContextMenu = menu;
        }

        int NamesTextLength => nameEnds.Length == 0 ? 0 : nameEnds[nameEnds.Length - 1];

        /// <summary>The character offset (in namesPlainText) of a position in the Names text.</summary>
        int OffsetOf(TextPointer p)
        {
            int start;
            var run = p.Parent as Run;
            if (run != null && nameRunStartOf.TryGetValue(run, out start)) return start + run.ContentStart.GetOffsetToPosition(p);
            // Between two Runs, or at the edge of the paragraph.
            var next = p.GetAdjacentElement(LogicalDirection.Forward) as Run;
            if (next != null && nameRunStartOf.TryGetValue(next, out start)) return start;
            var previous = p.GetAdjacentElement(LogicalDirection.Backward) as Run;
            if (previous != null && nameRunStartOf.TryGetValue(previous, out start)) return start + previous.Text.Length;
            if (nameRuns.Count == 0) return 0;
            return p.CompareTo(nameRuns[0].ContentStart) <= 0 ? 0 : NamesTextLength;
        }

        /// <summary>The position in the Names text at a character offset.</summary>
        TextPointer PointerAt(int offset)
        {
            if (nameRuns.Count == 0) return null;
            int k = nameRunStarts.BinarySearch(offset);
            if (k < 0) k = ~k - 1;
            k = Math.Max(0, Math.Min(k, nameRuns.Count - 1));
            Run run = nameRuns[k];
            int within = Math.Max(0, Math.Min(offset - nameRunStarts[k], run.Text.Length));
            return run.ContentStart.GetPositionAtOffset(within);
        }

        /// <summary>The name that character c belongs to, or -1 (a separator).</summary>
        int NameIndexAtChar(int c)
        {
            if (c < 0 || c >= NamesTextLength) return -1;
            int k = Array.BinarySearch(nameStarts, c);
            if (k < 0) k = ~k - 1;
            return k >= 0 && c < nameEnds[k] ? k : -1;
        }

        /// <summary>Whether the point (relative to NamesText) is on character c.</summary>
        bool PointOverChar(int c, Point pt)
        {
            if (c < 0 || c >= NamesTextLength) return false;
            TextPointer a = PointerAt(c), b = PointerAt(c + 1);
            if (a == null || b == null) return false;
            Rect left = a.GetCharacterRect(LogicalDirection.Forward);
            Rect right = b.GetCharacterRect(LogicalDirection.Backward);  // Backward: still on c's line when c ends a line
            if (left.IsEmpty || right.IsEmpty) return false;
            double x1 = Math.Min(left.Left, right.Left), x2 = Math.Max(left.Left, right.Left);
            return pt.Y >= left.Top && pt.Y <= left.Bottom && pt.X >= x1 - 0.5 && pt.X <= x2 + 0.5;
        }

        /// <summary>The name under the mouse (point relative to NamesText), or -1 (a separator, empty space, a scroll bar).</summary>
        int NameIndexAtPoint(Point pt)
        {
            if (namesShown.Count == 0) return -1;
            TextPointer p = NamesText.GetPositionFromPoint(pt, true);
            if (p == null) return -1;
            int offset = OffsetOf(p);
            for (int c = offset - 1; c <= offset; c++)
                if (PointOverChar(c, pt)) return NameIndexAtChar(c);
            return -1;
        }

        /// <summary>The names that the character range a..b (b excluded) touches, as first..last. False if none.</summary>
        bool NamesInRange(int a, int b, out int first, out int last)
        {
            first = 0;
            last = -1;
            if (namesShown.Count == 0 || a >= b) return false;
            first = Array.BinarySearch(nameEnds, a + 1);  // the first name ending after a
            if (first < 0) first = ~first;
            last = Array.BinarySearch(nameStarts, b - 1); // the last name starting before b
            if (last < 0) last = ~last - 1;
            return first <= last && first < namesShown.Count && last >= 0;
        }

        /// <summary>The selected names (whole names), or null when nothing is selected.</summary>
        List<string> SelectedNames(out int first, out int last)
        {
            first = 0;
            last = -1;
            TextSelection sel = NamesText.Selection;
            if (sel == null || sel.IsEmpty || namesShown.Count == 0) return null;
            if (!NamesInRange(OffsetOf(sel.Start), OffsetOf(sel.End), out first, out last)) return null;
            return namesShown.GetRange(first, last - first + 1);
        }

        void SelectNames(int first, int last)
        {
            TextPointer a = PointerAt(nameStarts[first]), b = PointerAt(nameEnds[last]);
            if (a != null && b != null) NamesText.Selection.Select(a, b);
        }

        /// <summary>A selection made with the mouse always covers whole names: "ab" in "abc[de,fg]" becomes all of it.</summary>
        void SnapNamesSelection()
        {
            TextSelection sel = NamesText.Selection;
            if (sel == null || sel.IsEmpty || namesShown.Count == 0) return;
            int first, last;
            if (NamesInRange(OffsetOf(sel.Start), OffsetOf(sel.End), out first, out last)) SelectNames(first, last);
            else sel.Select(sel.Start, sel.Start);  // only a separator: nothing
        }

        void NamesText_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            namesDownPoint = e.GetPosition(NamesText);
            namesDownClicks = e.ClickCount;
            namesDownHadSelection = NamesText.Selection != null && !NamesText.Selection.IsEmpty;
            HideNameHover();
            ClearBookmark();  // a click on a name sets it again (on the button up)
        }

        /// <summary>
        /// A plain click on a name (no drop, no Shift/Ctrl): jump to it in the Values tab. A plain click while names are
        /// selected only removes the selection. Otherwise (a drop) the selection is widened to whole names. Done after
        /// the RichTextBox has finished its own handling of the click.
        /// </summary>
        void NamesText_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (state != CompareState.Datafiles || namesShown.Count == 0) return;
            Point pt = e.GetPosition(NamesText);
            bool click = namesDownClicks == 1 && Keyboard.Modifiers == ModifierKeys.None && (pt - namesDownPoint).Length < 4;
            bool endsSelection = click && namesDownHadSelection;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (endsSelection)
                {
                    TextSelection sel = NamesText.Selection;
                    if (sel != null && !sel.IsEmpty) sel.Select(sel.Start, sel.Start);
                    UpdateNameHover(Mouse.GetPosition(NamesText));
                    return;
                }
                if (click && NamesText.Selection.IsEmpty)
                {
                    int k = NameIndexAtPoint(pt);
                    if (k >= 0)
                    {
                        SetBookmark(k);
                        JumpToName(namesShown[k]);
                        return;
                    }
                }
                SnapNamesSelection();
            }));
        }

        // ---- Hovering a name: underlined like a link (the hide/show links in the diagram), with a hand cursor.
        // Only while nothing is selected, since a click then only removes the selection.

        void NamesText_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            UpdateNameHover(e.GetPosition(NamesText));
        }

        void NamesText_MouseLeave(object sender, MouseEventArgs e)
        {
            HideNameHover();
        }

        void NamesText_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (hoverName < 0) return;
            HideNameHover();
            if (NamesText.IsMouseOver) UpdateNameHover(Mouse.GetPosition(NamesText));
        }

        void NamesText_QueryCursor(object sender, QueryCursorEventArgs e)
        {
            if (hoverName < 0) return;
            e.Cursor = Cursors.Hand;
            e.Handled = true;
        }

        void UpdateNameHover(Point pt)
        {
            bool canClick = state == CompareState.Datafiles && NamesText.IsVisible && namesShown.Count > 0
                            && Mouse.LeftButton != MouseButtonState.Pressed
                            && (NamesText.Selection == null || NamesText.Selection.IsEmpty);
            int k = canClick ? NameIndexAtPoint(pt) : -1;
            if (k == hoverName) return;
            hoverName = k;
            if (k < 0)
            {
                hoverAdorner?.HideLine();
                return;
            }
            if (hoverAdorner == null)
            {
                AdornerLayer layer = AdornerLayer.GetAdornerLayer(NamesText);
                if (layer == null) return;
                hoverAdorner = new NameUnderlineAdorner(NamesText);
                layer.Add(hoverAdorner);
            }
            hoverAdorner.ShowLine(NameSegments(k), nameIsRed[k] ? DeviatingNameBrush : NamesText.Foreground);
        }

        void HideNameHover()
        {
            hoverName = -1;
            hoverAdorner?.HideLine();
        }

        /// <summary>The name's character boxes, one rectangle per line it is on (relative to NamesText).</summary>
        List<Rect> NameSegments(int k)
        {
            var segments = new List<Rect>();
            for (int c = nameStarts[k]; c < nameEnds[k]; c++)
            {
                TextPointer a = PointerAt(c), b = PointerAt(c + 1);
                if (a == null || b == null) continue;
                Rect left = a.GetCharacterRect(LogicalDirection.Forward);
                Rect right = b.GetCharacterRect(LogicalDirection.Backward);
                if (left.IsEmpty || right.IsEmpty) continue;
                double x1 = Math.Min(left.Left, right.Left), x2 = Math.Max(left.Left, right.Left);
                int last = segments.Count - 1;
                if (last >= 0 && Math.Abs(segments[last].Top - left.Top) < 0.5)
                    segments[last] = new Rect(new Point(Math.Min(segments[last].Left, x1), segments[last].Top),
                                              new Point(Math.Max(segments[last].Right, x2), segments[last].Bottom));
                else segments.Add(new Rect(new Point(x1, left.Top), new Point(x2, left.Bottom)));
            }
            return segments;
        }

        /// <summary>The underline under the hovered name in the Names tab.</summary>
        sealed class NameUnderlineAdorner : Adorner
        {
            List<Rect> segments = new List<Rect>();
            Pen pen;

            public NameUnderlineAdorner(UIElement adornedElement) : base(adornedElement)
            {
                IsHitTestVisible = false;
            }

            public void ShowLine(List<Rect> lineSegments, Brush brush)
            {
                segments = lineSegments ?? new List<Rect>();
                pen = new Pen(brush, 1);
                pen.Freeze();
                InvalidateVisual();
            }

            public void HideLine()
            {
                if (segments.Count == 0) return;
                segments = new List<Rect>();
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext dc)
            {
                if (pen == null) return;
                // Just above the bottom of the line box, under the text's baseline; on whole pixels so it is sharp.
                foreach (Rect r in segments)
                {
                    double y = Math.Round(r.Bottom - 2) + 0.5;
                    dc.DrawLine(pen, new Point(r.Left, y), new Point(r.Right, y));
                }
            }
        }

        /// <summary>
        /// Right-click inside the selection: the context menu works on the selected names. Right-click on another name:
        /// that name is selected and the menu works on it alone (no need to mark a single name first).
        /// </summary>
        void NamesText_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            HideNameHover();
            ClearBookmark();
            contextFromMouse = true;
            contextNames = null;
            if (state != CompareState.Datafiles || namesShown.Count == 0) return;
            int first, last;
            List<string> selected = SelectedNames(out first, out last);
            int k = NameIndexAtPoint(e.GetPosition(NamesText));
            if (selected != null && (k < 0 || (k >= first && k <= last)))
            {
                contextNames = selected;
            }
            else if (k >= 0)
            {
                SelectNames(k, k);
                contextNames = new List<string> { namesShown[k] };
            }
            NamesText.Focus();
            e.Handled = true;  // the RichTextBox would move the caret and drop the selection; the menu still opens
        }

        void NamesText_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (!contextFromMouse)
            {
                // Opened with the keyboard (Shift+F10 or the menu key): the selection.
                int first, last;
                contextNames = SelectedNames(out first, out last);
            }
            contextFromMouse = false;
            int n = contextNames?.Count ?? 0;
            plotMenuItem.IsEnabled = n > 0 && state == CompareState.Datafiles;
            plotMenuItem.Header = n == 0 ? "Plot" : n == 1 ? "Plot " + contextNames[0] : "Plot " + n + " series";
        }

        void PlotNames_Click(object sender, RoutedEventArgs e)
        {
            if (contextNames == null || contextNames.Count == 0) return;
            // The period as shown in the boxes: typed (black), or the grey whole span. Null when there is none.
            string from = fromText ?? (autoFromText.Length > 0 ? autoFromText : null);
            string to = toText ?? (autoToText.Length > 0 ? autoToText : null);
            Plot(new List<string>(contextNames), from, to, selectedFreq);
        }

        /// <summary>
        /// TODO (Gekko): plot the series. Called from the context menu of the Names tab.
        ///   names: the names as listed in the Names tab: without the frequency (see CompareEngine.Freqpretty), and
        ///          without dimensions when "Ignore dimensions" is ticked.
        ///   from, to: the period as shown in the period boxes, in any frequency (e.g. "1990q3" and "2025"), or null.
        ///   freq: the selected frequency (the names are series of this frequency).
        /// The compared banks are current.Banks (slot order), and current.Active says which are shown.
        /// </summary>
        void Plot(List<string> names, string from, string to, EFreq? freq)
        {
            string list = string.Join(", ", names.Take(10)) + (names.Count > 10 ? ", ... (" + names.Count + " in all)" : "");
            SetStatus("NOTE: Plot " + list + " " + (from ?? "?") + "–" + (to ?? "?") + ": --> not implemented up yet."); //(WindowCompare.Plot)
        }

        /// <summary>
        /// Shows the Values tab with this series at the top. With "Ignore dimensions" the name is without dimensions:
        /// the first series with that name is shown.
        /// </summary>
        void JumpToName(string name)
        {
            HideNameHover();
            bool ignore = IgnoreDimsCheck.IsChecked == true;
            int index = navList.FindIndex(c =>
            {
                string shownName = CompareEngine.Freqpretty(c.Name);
                return string.Equals(ignore ? CompareEngine.StripDimensions(shownName) : shownName, name, StringComparison.OrdinalIgnoreCase);
            });
            if (index < 0) return;
            SeriesComparison target = navList[index];
            valuesTopName = target.Name;  // a Values text built now keeps it at the top
            if (!Equals(Tabs.SelectedItem, ValuesTab)) Tabs.SelectedItem = ValuesTab;
            else if (valuesDirty) BuildValuesText();
            int block = blockSeries.FindIndex(c => ReferenceEquals(c, target));
            if (block < 0) return;
            ScrollValuesToBlock(block);
        }

        // ---------------------------------------------------------------- values tab (Datafiles) / details tab (Folders)

        void ShowCurrentItem()
        {
            if (state == CompareState.Folders) ShowCurrentFile();
            else ShowValues();
        }

        /// <summary>Datafiles: the Values text can be long, so it is only built while its tab is shown.</summary>
        void ShowValues()
        {
            valuesDirty = true;
            if (Equals(Tabs.SelectedItem, ValuesTab)) BuildValuesText();
        }

        void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, Tabs)) return;  // ignore SelectionChanged bubbling from inside the tabs
            if (ready && state == CompareState.Datafiles && valuesDirty && Equals(Tabs.SelectedItem, ValuesTab)) BuildValuesText();
        }

        /// <summary>
        /// All series of the Names list, for the selected periods, in the order of the Names list. Per series only its
        /// table (see CompareEngine.FormatComparison and ValuesLayout), then an empty line. Nothing is formatted here:
        /// only the number of lines of each series is counted, and ValuesLineList makes the lines the list shows. So
        /// there is no limit on the number of series. The series that was at the top stays at the top.
        /// </summary>
        void BuildValuesText()
        {
            valuesDirty = false;
            string keep = valuesTopName;
            blockStarts.Clear();
            blockSeries.Clear();
            pendingValuesBlock = null;
            valuesBlock = -1;
            valuesOffset = double.NaN;
            if (selection == null || current == null || navList.Count == 0)
            {
                NavText.Text = "";
                LegendText.Text = "";
                ShowValuesMessage(devMessage);
                PrevButton.IsEnabled = false;
                NextButton.IsEnabled = false;
                return;
            }

            int from = PeriodFrom, to = PeriodTo;
            bool onlyFound = OnlyFoundCheck.IsChecked == true;
            CheckKind checkNow = check;
            int slotMask = selection.SlotMask;
            bool showRobust = ShowRobustCheck.IsChecked == true;
            DeviationSort sortBy = SortByDeviation ? SortChoice : DeviationSort.None;

            // The first column is as wide as the longest name shown (or period), so all the tables line up.
            int firstWidth = 0;
            if (from <= to)
            {
                IEnumerable<string> periods = Enumerable.Range(from, to - from + 1).Select(k => current.Axis.At(k).ToString());
                firstWidth = ValuesLayout.FirstColumnWidth(navList.Select(c => CompareEngine.Freqpretty(c.Name)), periods);
            }

            // Where each series starts: its name line, the rule, its periods and an empty line.
            var starts = new int[navList.Count + 1];
            int line = 0;
            for (int i = 0; i < navList.Count; i++)
            {
                SeriesComparison c = navList[i];
                starts[i] = line;
                blockStarts.Add(line);
                blockSeries.Add(c);
                line += CompareEngine.CountLines(c, from, to, checkNow, slotMask, onlyFound) + 1;  // + the empty line
            }
            starts[navList.Count] = line;

            Func<SeriesComparison, List<string>> format = c =>
            {
                List<string> lines = CompareEngine.FormatComparison(c, from, to, checkNow, slotMask, onlyFound,
                                                                    CompareEngine.Freqpretty(c.Name), firstWidth, settings,
                                                                    showRobust, sortBy).Lines;
                lines.Add("");
                return lines;
            };

            LegendText.Text = string.Join("   ", Enumerable.Range(0, current.SlotCount).Where(s => current.Active[s])
                                                          .Select(s => "(" + (s + 1) + ") " + current.Banks[s].Name));
            valuesLines = new ValuesLineList(new List<SeriesComparison>(navList), starts, format, ValuesLineWidth(firstWidth));
            SetAllValuesSelected(false);
            ValuesList.ItemsSource = valuesLines;
            ValuesList.Visibility = Visibility.Visible;
            DevText.Visibility = Visibility.Collapsed;
            DevText.Text = "";

            int target = 0;
            if (keep != null)
            {
                int i = blockSeries.FindIndex(c => string.Equals(c.Name, keep, StringComparison.OrdinalIgnoreCase));
                if (i >= 0) target = i;
            }
            ScrollValuesToBlock(target);
        }

        /// <summary>The text box instead of the list: a message (nothing selected), or the Details of the Folders state.</summary>
        void ShowValuesMessage(string text)
        {
            valuesLines = null;
            ValuesList.ItemsSource = null;
            ValuesList.Visibility = Visibility.Collapsed;
            FindBar.Visibility = Visibility.Collapsed;
            DevText.Visibility = Visibility.Visible;
            DevText.Text = text ?? "";
            DevText.Select(0, 0);
            DevText.ScrollToHome();
        }

        /// <summary>
        /// The width in pixels of the widest line the Values list can have with this first column: every line gets it,
        /// so the horizontal scrollbar stays the same while scrolling (a virtualizing list only measures the lines shown).
        /// </summary>
        double ValuesLineWidth(int firstWidth)
        {
            int chars = firstWidth
                        + 3 * (ValuesLayout.Level.Width + ValuesLayout.Level.Pad)
                        + ValuesLayout.Abs.Width + ValuesLayout.Abs.Pad
                        + ValuesLayout.Pct.Width + ValuesLayout.Pct.Pad
                        + ValuesLayout.Robust.Width
                        + ValuesLayout.MarkGap + 24;  // room for "+++" or "SORT = ..."
            var sample = new FormattedText("0000000000", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                                           new Typeface(ValuesList.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                                           ValuesList.FontSize, Brushes.Black);
            return Math.Ceiling(chars * sample.WidthIncludingTrailingWhitespace / 10);
        }

        /// <summary>The scroll viewer inside the Values list (null before it is laid out).</summary>
        ScrollViewer ValuesScroll => FindDescendant<ScrollViewer>(ValuesList);

        static T FindDescendant<T>(DependencyObject parent) where T : DependencyObject
        {
            int n = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < n; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                var found = child as T ?? FindDescendant<T>(child);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>Scrolls the Values list so that the series starts at the top (once the list is laid out).</summary>
        void ScrollValuesToBlock(int block)
        {
            pendingValuesBlock = block;
            valuesBlock = block;
            ShowValuesNav();
            if (ValuesList.IsVisible) ApplyPendingValuesScroll();
        }

        /// <summary>Scrolls so that this line is at the top (the list scrolls by whole lines: the offset is a line number).</summary>
        void ScrollValuesToLine(int line)
        {
            ValuesList.UpdateLayout();
            ScrollViewer sv = ValuesScroll;
            if (sv == null) return;
            sv.ScrollToVerticalOffset(Math.Max(0, line));
            ValuesList.UpdateLayout();
        }

        void ApplyPendingValuesScroll()
        {
            if (!pendingValuesBlock.HasValue || !ValuesList.IsVisible) return;
            if (blockStarts.Count == 0)
            {
                pendingValuesBlock = null;
                return;
            }
            applyingValuesScroll = true;
            try
            {
                ValuesList.UpdateLayout();
                ScrollViewer sv = ValuesScroll;
                if (sv == null) return;  // not laid out yet: ValuesList_IsVisibleChanged tries again
                int block = Math.Max(0, Math.Min(pendingValuesBlock.Value, blockStarts.Count - 1));
                pendingValuesBlock = null;
                // Near the end the list cannot scroll that far; valuesBlock still says which series was jumped to,
                // so Next keeps going.
                ScrollValuesToLine(blockStarts[block]);
                valuesBlock = block;
                valuesOffset = sv.VerticalOffset;
                ShowValuesNav();
            }
            finally
            {
                applyingValuesScroll = false;
            }
        }

        /// <summary>The line at the top of the Values list.</summary>
        int ValuesTopLine()
        {
            ScrollViewer sv = ValuesScroll;
            return sv != null ? Math.Max(0, (int)Math.Round(sv.VerticalOffset)) : 0;
        }

        bool valuesScrollScheduled;

        /// <summary>Applies the pending scroll after the current layout pass (never from inside one).</summary>
        void ScheduleValuesScroll()
        {
            if (valuesScrollScheduled) return;
            valuesScrollScheduled = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                valuesScrollScheduled = false;
                ApplyPendingValuesScroll();
            }));
        }

        void ValuesList_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (ValuesList.IsVisible && pendingValuesBlock.HasValue) ScheduleValuesScroll();
        }

        /// <summary>Scrolling by hand: the series at the top becomes the current one.</summary>
        void ValuesList_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (state != CompareState.Datafiles || blockStarts.Count == 0 || applyingValuesScroll) return;
            if (pendingValuesBlock.HasValue)
            {
                ScheduleValuesScroll();
                return;
            }
            ScrollViewer sv = ValuesScroll;
            if (sv == null || Math.Abs(sv.VerticalOffset - valuesOffset) < 0.5) return;  // still where the last jump put it
            valuesBlock = BlockAt(ValuesTopLine());
            valuesOffset = sv.VerticalOffset;
            ShowValuesNav();
        }

        /// <summary>The current series above the list, and whether Previous/Next can jump.</summary>
        void ShowValuesNav()
        {
            if (valuesBlock < 0 || valuesBlock >= blockStarts.Count) return;
            SeriesComparison c = blockSeries[valuesBlock];
            valuesTopName = c.Name;
            NavText.Text = CompareEngine.Freqpretty(c.Name) + "   (" + (valuesBlock + 1) + " of " + blockSeries.Count + ")";
            PrevButton.IsEnabled = valuesBlock > 0 || ValuesTopLine() > blockStarts[valuesBlock];
            NextButton.IsEnabled = valuesBlock < blockStarts.Count - 1;
        }

        /// <summary>The series whose lines include this line.</summary>
        int BlockAt(int line)
        {
            int i = blockStarts.BinarySearch(line);
            if (i < 0) i = ~i - 1;
            return Math.Max(0, Math.Min(i, blockStarts.Count - 1));
        }

        // ---- copying and finding in the Values list

        /// <summary>
        /// All lines selected (Ctrl+A). The ListBox's own Select all would make every line (1.7 million objects for
        /// 20,000 series), so instead the list's Tag says "All": every row shows as selected (a trigger in the row
        /// template), and copying takes all lines. A click or a key that moves in the list ends it.
        /// </summary>
        bool AllValuesSelected => ValuesList.Tag as string == "All";

        void SetAllValuesSelected(bool on)
        {
            if (on == AllValuesSelected) return;
            ValuesList.Tag = on ? "All" : null;
            if (on) ValuesList.UnselectAll();
        }

        /// <summary>Ctrl+C copies the selected lines (in their order); Ctrl+A selects all lines.</summary>
        void ValuesList_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (valuesLines == null) return;
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C)
            {
                CopySelectedValues();
                e.Handled = true;
            }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.A)
            {
                SetAllValuesSelected(true);
                SetStatus("All " + valuesLines.Count.ToString("N0", Inv) + " lines selected: Ctrl+C or right-click Copy copies them.");
                e.Handled = true;
            }
            else if (e.Key != Key.LeftCtrl && e.Key != Key.RightCtrl && e.Key != Key.LeftShift && e.Key != Key.RightShift)
                SetAllValuesSelected(false);
        }

        /// <summary>A click in the list ends "all selected" (and then selects as usual).</summary>
        void ValuesList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            SetAllValuesSelected(false);
        }

        /// <summary>
        /// A right-click on a line that is not selected selects it (the ListBox does that), so Copy copies what was
        /// clicked. With all lines selected it keeps them all.
        /// </summary>
        void ValuesList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (AllValuesSelected) e.Handled = true;  // the menu still opens
        }

        void ValuesCopySelected_Click(object sender, RoutedEventArgs e)
        {
            CopySelectedValues();
        }

        /// <summary>The selected lines in their order (all of them after Ctrl+A) to the clipboard.</summary>
        void CopySelectedValues()
        {
            if (valuesLines == null) return;
            if (AllValuesSelected)
            {
                string all;
                using (ShowBusy()) all = AllValuesText();
                CopyText(all, "All " + valuesLines.Count.ToString("N0", Inv) + " lines copied.");
                return;
            }
            List<ValuesLine> lines = ValuesList.SelectedItems.OfType<ValuesLine>().OrderBy(l => l.Index).ToList();
            if (lines.Count == 0)
            {
                SetStatus("Select the lines to copy first (click, Shift+click, Ctrl+click), or press Ctrl+A for all.");
                return;
            }
            CopyText(string.Join("\r\n", lines.Select(l => l.Text)), lines.Count == 1 ? "1 line copied." : lines.Count + " lines copied.");
        }

        /// <summary>All lines of the Values list as one text (for [Copy]); built only now.</summary>
        string AllValuesText()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < valuesLines.Count; i++) sb.Append(valuesLines.TextAt(i)).Append("\r\n");
            return sb.ToString();
        }

        void CopyText(string text, string done)
        {
            try
            {
                Clipboard.SetText(text);
                SetStatus(done);
            }
            catch (Exception ex)
            {
                SetStatus("Could not copy to the clipboard: " + ex.Message);
            }
        }

        /// <summary>Ctrl+F in the Values tab (Datafiles): shows the find bar.</summary>
        void OpenFindBar()
        {
            FindBar.Visibility = Visibility.Visible;
            FindResult.Text = "";
            FindBox.Focus();
            FindBox.SelectAll();
        }

        void FindBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                FindLine(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                FindClose_Click(sender, e);
                e.Handled = true;  // not closing the window
            }
        }

        void FindNext_Click(object sender, RoutedEventArgs e)
        {
            FindLine(1);
        }

        void FindPrevious_Click(object sender, RoutedEventArgs e)
        {
            FindLine(-1);
        }

        void FindClose_Click(object sender, RoutedEventArgs e)
        {
            FindBar.Visibility = Visibility.Collapsed;
            ValuesList.Focus();
        }

        /// <summary>
        /// The next (dir 1) or previous (-1) line containing the find text, not case-sensitive, from the selected line (or
        /// the top line), going round at the end. The line found is selected and scrolled into view a few lines from the
        /// top. Each series' lines are made once while searching (ValuesLineList caches them).
        /// </summary>
        void FindLine(int dir)
        {
            string what = FindBox.Text;
            if (valuesLines == null || string.IsNullOrEmpty(what) || valuesLines.Count == 0) return;
            int count = valuesLines.Count;
            int start = ValuesList.SelectedIndex >= 0 ? ValuesList.SelectedIndex : (dir > 0 ? ValuesTopLine() - 1 : ValuesTopLine());
            int found = -1;
            using (ShowBusy())
            {
                for (int n = 1; n <= count; n++)
                {
                    int line = ((start + dir * n) % count + count) % count;
                    if (valuesLines.TextAt(line).IndexOf(what, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        found = line;
                        break;
                    }
                }
            }
            if (found < 0)
            {
                FindResult.Text = "Not found";
                return;
            }
            bool wrapped = dir > 0 ? found <= start : found >= start;
            FindResult.Text = "Line " + (found + 1).ToString("N0", Inv) + " of " + count.ToString("N0", Inv)
                              + (!wrapped ? "" : dir > 0 ? " (from the top again)" : " (from the end again)");
            ScrollValuesToLine(found - 3);
            SetAllValuesSelected(false);
            ValuesList.SelectedIndex = found;
            valuesBlock = BlockAt(found);
            ShowValuesNav();
        }

        /// <summary>
        /// One file of the Files list: per folder its size, date, series and whether the check finds something; per
        /// pair of folders how they differ in the period. Useful to see what a threshold does.
        /// </summary>
        void ShowCurrentFile()
        {
            // The Values list of the Datafiles state is set up again when that state is shown.
            blockStarts.Clear();
            blockSeries.Clear();
            pendingValuesBlock = null;
            valuesBlock = -1;
            valuesDirty = true;
            ShowValuesMessage("");

            bool has = fileNavIndex >= 0 && fileNavIndex < fileNav.Count && folderResult != null;
            PrevButton.IsEnabled = has && fileNavIndex > 0;
            NextButton.IsEnabled = has && fileNavIndex < fileNav.Count - 1;
            if (!has)
            {
                NavText.Text = "";
                LegendText.Text = "";
                ShowValuesMessage(devMessage);
                return;
            }

            FileComparison f = fileNav[fileNavIndex];
            NavText.Text = f.RelativePath + "   (" + (fileNavIndex + 1) + " of " + fileNav.Count + ")";
            LegendText.Text = !f.IsReadable ? "The series of this file type are not read"
                            : f.IsComparison ? "Click the file in the Files tab to compare its series"
                            : "In one folder only. Click the file in the Files tab to look at its series";
            string foundWord = check == CheckKind.Missings ? "has M" : check == CheckKind.Zeroes ? "has zero" : "";
            var lines = new List<string>
            {
                "folder".PadRight(8) + "size (bytes)".PadLeft(14) + "   " + "modified".PadRight(21) + "series".PadLeft(8)
                + (foundWord.Length > 0 ? "   " + foundWord.PadRight(9) : "   ") + "path"
            };
            for (int s = 0; s < folderResult.SlotCount; s++)
            {
                int i = Array.IndexOf(f.Slots, s);
                string label = ("(" + (s + 1) + ")").PadRight(8);
                if (i < 0)
                {
                    lines.Add(label + "not in this folder".PadLeft(14));
                    continue;
                }
                CopyStats c = f.Copies[i];
                string series = c == null || c.Error != null ? "?" : c.NotRead ? "-" : c.SeriesCount.ToString(Inv);
                string flag = foundWord.Length == 0 ? "" : ((f.FoundInCopy != null && f.FoundInCopy[i]) ? "yes" : "no").PadRight(9) + "   ";
                lines.Add(label + f.Sizes[i].ToString("N0", Inv).PadLeft(14) + "   "
                          + f.Modified[i].ToString("yyyy-MM-dd HH:mm:ss", Inv).PadRight(21) + series.PadLeft(8) + "   "
                          + flag + f.FullPaths[i]
                          + (f.SameAs[i] != i ? "   (same data as folder " + (f.Slots[f.SameAs[i]] + 1) + ": "
                                                + FileComparison.SameText(f.HashKinds[i]) + ")" : ""));
            }
            if (f.IsComparison)
            {
                lines.Add("");
                lines.Add("folders".PadRight(10) + "same series".PadRight(13) + "largest abs. diff.".PadLeft(20) + "largest rel. diff.".PadLeft(20) + "   differ");
                for (int i = 0; i < f.Slots.Length; i++)
                    for (int j = i + 1; j < f.Slots.Length; j++)
                    {
                        PairStats p = f.Pairs[i, j];
                        string pair = ((f.Slots[i] + 1) + " and " + (f.Slots[j] + 1)).PadRight(10);
                        if (p.Error != null)
                        {
                            lines.Add(pair + "could not be read: " + p.Error);
                            continue;
                        }
                        if (p.ContentDiffers)
                        {
                            lines.Add(pair + "?".PadRight(13) + "?".PadLeft(20) + "?".PadLeft(20) + "   yes (the contents differ; the series are not read)");
                            continue;
                        }
                        double abs, rel;
                        p.Largest(period, out abs, out rel);
                        lines.Add(pair + (p.StructureDiffers ? "no" : "yes").PadRight(13)
                                  + FileComparison.FormatDiff(abs, false).PadLeft(20) + FileComparison.FormatDiff(rel, true).PadLeft(20)
                                  + "   " + (p.Differs(settings, period) ? "yes" : "no"));
                    }
            }
            lines.Add("");
            if (f.IsComparison)
            {
                // How the copies were compared (the content hash, as Dlink computes it).
                EDlinkHashKind? kind = f.HashKinds.FirstOrDefault(h => h.HasValue);
                lines.Add(kind == EDlinkHashKind.GbkDataHash ? "Copies compared by the data hash inside the .gbk file; copies that differ are compared series by series."
                        : kind == EDlinkHashKind.PxContentHash ? "Copies compared by their .px content (apart from the creation date)."
                        : f.IsReadable ? "Copies compared by their bytes (no data hash inside); copies that differ are compared series by series."
                        : "Copies compared by their bytes.");
            }
            string error = f.Error;
            if (error != null) lines.Add("Could not be read: " + error);
            else if (f.Found) lines.Add("Found by the " + check.ToString().ToLowerInvariant() + " check: " + f.Why + ".");
            else lines.Add("Not found by the " + check.ToString().ToLowerInvariant() + " check.");
            lines.Add(period.IsOpen
                ? "All frequencies and periods of the (filtered) series are checked."
                : "All frequencies of the (filtered) series are checked," + period.Suffix + " (in each frequency's own periods).");
            DevText.Text = string.Join("\r\n", lines);
            DevText.Select(0, 0);
            DevText.ScrollToHome();
        }

        /// <summary>Datafiles: jump to the next/previous series in the Values text. Folders: the next/previous file.</summary>
        void Navigate(int delta)
        {
            if (state == CompareState.Folders)
            {
                int k = fileNavIndex + delta;
                if (k < 0 || k >= fileNav.Count) return;
                fileNavIndex = k;
                ShowCurrentFile();
                return;
            }
            if (blockStarts.Count == 0) return;
            int top = ValuesTopLine();
            int block = valuesBlock >= 0 && valuesBlock < blockStarts.Count ? valuesBlock : BlockAt(top);
            // Previous: to the start of the current series if it was scrolled into, else to the one before it.
            int target = delta > 0 ? block + 1 : (top > blockStarts[block] ? block : block - 1);
            if (target < 0 || target >= blockStarts.Count) return;
            ScrollValuesToBlock(target);
        }

        int NavCount => state == CompareState.Folders ? fileNav.Count : blockStarts.Count;

        void PrevButton_Click(object sender, RoutedEventArgs e)
        {
            Navigate(-1);
        }

        void NextButton_Click(object sender, RoutedEventArgs e)
        {
            Navigate(1);
        }

        void OnlyFound_Changed(object sender, RoutedEventArgs e)
        {
            if (ready) ShowCurrentItem();
        }        

        /// <summary>
        /// Alt+1/2/3 focus on a bank/folder (again: show all). Ctrl+PgUp / Ctrl+PgDn jump between the series of the
        /// Values tab (the files of the Details tab); in the Values list PgUp/PgDn scroll a page and Ctrl+Up/Down a line;
        /// Ctrl+F finds a line; F11 or Alt+V hides or shows the list, diagram and controls
        /// (pressed again: shows them).
        /// </summary>
        void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {               
            // Check for F11 OR Alt + V
            bool isF11 = e.Key == Key.F11;
            bool isAltV = Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == Key.V;

            if (isF11 || isAltV)
            {
                ToggleDiagram();
                e.Handled = true;
                return;
            }

            if (Keyboard.Modifiers == ModifierKeys.Alt)
            {
                // With Alt held, WPF reports the key as Key.System and the real key in SystemKey.
                Key key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key == Key.V)
                {
                    ToggleDiagram();
                    e.Handled = true;
                    return;
                }
                int slot = key == Key.D1 || key == Key.NumPad1 ? 0
                         : key == Key.D2 || key == Key.NumPad2 ? 1
                         : key == Key.D3 || key == Key.NumPad3 ? 2 : -1;
                if (slot >= 0)
                {
                    ToggleFocus(slot);
                    e.Handled = true;
                }
                return;
            }
            // The Values list scrolls like an editor (VS Code): PgUp/PgDn a page, Ctrl+Up/Down a line, without moving
            // the selection. Not while typing in a box (the period, the filter, Find).
            bool valuesShown = state == CompareState.Datafiles && valuesLines != null && Equals(Tabs.SelectedItem, ValuesTab)
                               && ValuesList.IsVisible && !(Keyboard.FocusedElement is TextBoxBase);
            if (valuesShown && Keyboard.Modifiers == ModifierKeys.None && (e.Key == Key.PageUp || e.Key == Key.PageDown))
            {
                ScrollViewer sv = ValuesScroll;
                if (sv != null)
                {
                    if (e.Key == Key.PageDown) sv.PageDown();
                    else sv.PageUp();
                    e.Handled = true;
                }
                return;
            }

            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.F && state == CompareState.Datafiles && Equals(Tabs.SelectedItem, ValuesTab) && valuesLines != null)
            {
                OpenFindBar();
                e.Handled = true;
                return;
            }
            if (valuesShown && (e.Key == Key.Up || e.Key == Key.Down))
            {
                ScrollViewer sv = ValuesScroll;
                if (sv != null)
                {
                    if (e.Key == Key.Down) sv.LineDown();
                    else sv.LineUp();
                    e.Handled = true;
                }
                return;
            }

            // Ctrl+PgUp / Ctrl+PgDn: the previous / next series (Folders: file).
            if (e.Key != Key.PageUp && e.Key != Key.PageDown) return;
            if (!Equals(Tabs.SelectedItem, ValuesTab))
            {
                Tabs.SelectedItem = ValuesTab;  // first show where we are
                e.Handled = true;
                return;
            }
            e.Handled = true;  // also when there is nowhere to go (the tab control would switch tabs)
            if (NavCount == 0) return;
            Navigate(e.Key == Key.PageDown ? 1 : -1);
        }

        // ---------------------------------------------------------------- diagram toggle

        void DiagramToggle_Click(object sender, RoutedEventArgs e)
        {
            ToggleDiagram();
        }

        /// <summary>
        /// Hides (or shows again) the drop zone and list, the diagram and the controls, so the tabs get the room. The top
        /// line (the Folders | Datafiles switch and the frequency buttons) stays.
        /// </summary>
        void ToggleDiagram()
        {
            diagramHidden = !diagramHidden;
            if (diagramHidden)
            {
                savedVennHeight = VennRow.Height;
                VennRow.MinHeight = 0;
                VennRow.Height = new GridLength(0);
                VennSplitterRow.Height = new GridLength(0);
                DiagramArea.Visibility = Visibility.Collapsed;
                VennSplitter.Visibility = Visibility.Collapsed;

                savedBankListHeight = new GridLength(BankListRow.ActualHeight);
                BankListRow.MinHeight = 0;
                BankListRow.Height = new GridLength(0);
                BankListSplitterRow.Height = new GridLength(0);
                BankListArea.Visibility = Visibility.Collapsed;
                BankListSplitter.Visibility = Visibility.Collapsed;
            }
            else
            {
                BankListArea.Visibility = Visibility.Visible;
                BankListSplitter.Visibility = Visibility.Visible;
                BankListRow.Height = savedBankListHeight;
                BankListRow.MinHeight = 46;
                BankListSplitterRow.Height = new GridLength(8);

                DiagramArea.Visibility = Visibility.Visible;
                VennSplitter.Visibility = Visibility.Visible;
                VennRow.Height = savedVennHeight;
                VennRow.MinHeight = VennRowMinHeight;
                VennSplitterRow.Height = new GridLength(6);
                // "first 2" / "first 3" may have changed while the diagram was hidden.
                UpdateLayout();
                if (Model != null) FitVennRow(Model.SlotCount);
            }
            UpdateDiagramToggle();
        }

        /// <summary>
        /// The expand/collapse button to the right of the tabs: two diagonal arrows pointing out (expand the tabs: hide
        /// the list, diagram and controls) or pointing in (collapse the tabs again: show them).
        /// </summary>
        void UpdateDiagramToggle()
        {
            string data = diagramHidden
                ? "M11,1 L7,5 M7,1.5 L7,5 L10.5,5 M1,11 L5,7 M5,10.5 L5,7 L1.5,7"      // pointing in
                : "M7,5 L11,1 M7.5,1 L11,1 L11,4.5 M5,7 L1,11 M1,7.5 L1,11 L4.5,11";   // pointing out
            DiagramToggle.Content = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(data),
                Stroke = ToggleIconBrush,
                StrokeThickness = 1.4,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Width = 12,
                Height = 12
            };
            DiagramToggle.ToolTip = diagramHidden
                ? "Collapse the field (F11 or Alt+V)"
                : "Expand the field (F11 or Alt+V)";
        }

        // ---------------------------------------------------------------- controls

        /// <summary>"first 2" / "first 3" is shared by both states.</summary>
        void CompareMode_Changed(object sender, RoutedEventArgs e)
        {
            if (!ready || busy) return;
            compare3Choice = ReferenceEquals(sender, Compare3Radio);
            // The other state only changes if its list is long enough for "first 3" to matter.
            ObservableCollection<BankItem> otherList = state == CompareState.Datafiles ? folderItems : bankItems;
            if (otherList.Count >= 3) MarkDirty(state == CompareState.Datafiles ? CompareState.Folders : CompareState.Datafiles, DirtyList);
            BanksChanged();
        }

        /// <summary>Regex on/off applies at once (with what is typed in the filter box), with the busy circle.</summary>
        void RegexCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (!ready) return;
            UpdateFilterHint();  // the tooltips depend on the Regex choice
            if (loadingFilter) return;
            View.FilterRegex = RegexCheck.IsChecked == true;
            View.FilterText = FilterBox.Text;
            using (ShowBusy()) Recompute();
            UpdateEditLook(FilterBox);
        }

        void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        void SetStatus(string text)
        {
            StatusText.Text = text;
        }

        // ---------------------------------------------------------------- the busy circle

        BusyCircle busyCircle;
        bool busyCircleFailed;
        int busyCount;

        /// <summary>
        /// Shows the busy circle (right of the Folders | Datafiles switch) until the returned object is disposed:
        ///     using (ShowBusy()) { ... }
        /// Meant for the work that keeps the window busy for a while: reading databank files, comparing databanks,
        /// comparing folders. Not for quick refreshes (e.g. listing names). The circle is drawn by a thread of its own, so
        /// it keeps turning while this window's thread is busy; it only appears after a short delay, so quick work does
        /// not make it flash. Calls may be nested; the circle goes when the last one ends.
        /// </summary>
        IDisposable ShowBusy()
        {
            if (busyCount++ == 0)
            {
                EnsureBusyCircle();
                busyCircle?.Show();
            }
            return new BusyToken(this);
        }

        /// <summary>Creates the busy circle (once). Called when the window has been drawn, and by ShowBusy as a fallback.</summary>
        void EnsureBusyCircle()
        {
            if (busyCircle != null || busyCircleFailed) return;
            try
            {
                busyCircle = new BusyCircle(BusyHost);
            }
            catch (Exception)
            {
                busyCircleFailed = true;  // the circle is only a nicety: never fail the work because of it
            }
        }

        void EndBusy()
        {
            if (busyCount > 0 && --busyCount == 0) busyCircle?.Hide();
        }

        sealed class BusyToken : IDisposable
        {
            WindowCompare window;

            public BusyToken(WindowCompare w)
            {
                window = w;
            }

            public void Dispose()
            {
                WindowCompare w = window;
                window = null;  // ends the busy period once only
                w?.EndBusy();
            }
        }

        /// <summary>
        /// A small open circle with an arrowhead, turning clockwise. It lives on a thread of its own (HostVisual on this
        /// window's thread, VisualTarget on the circle's), so it is drawn and turns even while the window's thread is
        /// blocked. Show and Hide may be called from the window's thread; the rest runs on the circle's thread.
        /// </summary>
        sealed class BusyCircle
        {
            const int DelayMs = 150;   // shown only when the work takes longer than this
            const double Diameter = 16;
            readonly Dispatcher dispatcher;

            // Only touched on the circle's thread:
            FrameworkElement root;
            RotateTransform rotation;
            DispatcherTimer delay;
            bool wanted;   // Show has been called and Hide not yet
            bool turning;

            public BusyCircle(Border host)
            {
                var hostVisual = new HostVisual();
                host.Child = new VisualHostElement(hostVisual);
                Dispatcher started = null;
                Exception failure = null;
                using (var ready = new ManualResetEventSlim())
                {
                    var thread = new Thread(() =>
                    {
                        VisualTarget target = null;
                        try
                        {
                            target = new VisualTarget(hostVisual);
                            root = Build(out rotation);
                            root.Measure(new Size(Diameter, Diameter));
                            root.Arrange(new Rect(0, 0, Diameter, Diameter));
                            target.RootVisual = root;
                            delay = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher.CurrentDispatcher)
                            {
                                Interval = TimeSpan.FromMilliseconds(DelayMs)
                            };
                            delay.Tick += (o, e) =>
                            {
                                delay.Stop();
                                if (wanted) Start();
                            };
                            started = Dispatcher.CurrentDispatcher;
                        }
                        catch (Exception ex)
                        {
                            failure = ex;
                        }
                        finally
                        {
                            ready.Set();
                        }
                        if (started == null) return;
                        Dispatcher.Run();  // until Shutdown
                        target.Dispose();
                    });
                    thread.SetApartmentState(ApartmentState.STA);
                    thread.IsBackground = true;
                    thread.Name = "Compare window busy circle";
                    thread.Start();
                    ready.Wait();
                }
                if (started == null) throw failure ?? new InvalidOperationException("The busy circle could not be started.");
                dispatcher = started;
            }

            public void Show()
            {
                dispatcher.BeginInvoke(new Action(() =>
                {
                    wanted = true;
                    if (!turning) delay.Start();
                }));
            }

            public void Hide()
            {
                dispatcher.BeginInvoke(new Action(() =>
                {
                    wanted = false;
                    delay.Stop();
                    Stop();
                }));
            }

            public void Shutdown()
            {
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
            }

            void Start()
            {
                turning = true;
                root.Opacity = 1;
                var spin = new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(1))
                {
                    RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever
                };
                rotation.BeginAnimation(RotateTransform.AngleProperty, spin);
            }

            void Stop()
            {
                turning = false;
                rotation.BeginAnimation(RotateTransform.AngleProperty, null);
                root.Opacity = 0;  // Opacity, not Visibility: no layout is needed on the circle's thread
            }

            /// <summary>
            /// 300 degrees of a circle (radius 6 around 8,8), clockwise from the top, with an arrowhead at its end
            /// pointing on clockwise. Invisible until Start.
            /// </summary>
            static FrameworkElement Build(out RotateTransform rotation)
            {
                var brush = new SolidColorBrush(Color.FromRgb(0x2E, 0x6D, 0xB4));
                brush.Freeze();
                var arc = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M8,2 A6,6 0 1 1 2.8,5"),
                    Stroke = brush,
                    StrokeThickness = 1.7,
                    StrokeStartLineCap = PenLineCap.Round
                };
                var head = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M4,2.9 L4.2,6.5 L0.8,4.5 Z"),
                    Fill = brush
                };
                rotation = new RotateTransform(0, Diameter / 2, Diameter / 2);
                var grid = new Grid { Width = Diameter, Height = Diameter, Opacity = 0, RenderTransform = rotation };
                grid.Children.Add(arc);
                grid.Children.Add(head);
                return grid;
            }
        }

        /// <summary>Puts a visual (here the busy circle's HostVisual) into this window's element tree.</summary>
        sealed class VisualHostElement : FrameworkElement
        {
            readonly Visual child;

            public VisualHostElement(Visual child)
            {
                this.child = child;
                AddVisualChild(child);
            }

            protected override int VisualChildrenCount => 1;

            protected override Visual GetVisualChild(int index)
            {
                return child;
            }
        }

        // ---------------------------------------------------------------- dropping files and folders

        // What the dragged paths can do in the current state (worked out once per drop, see DropEffectFor).
        object dragData;
        DragDropEffects dragEffect;

        /// <summary>
        /// Datafiles: databank files can be dropped (not while folders are selected). Folders: folders can be dropped.
        /// Anything else gets the "no" cursor.
        /// </summary>
        DragDropEffects DropEffectFor(DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return DragDropEffects.None;
            if (ReferenceEquals(e.Data, dragData)) return dragEffect;
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            bool ok;
            if (paths == null) ok = false;
            else if (state == CompareState.Folders) ok = paths.Any(Directory.Exists);
            else ok = !DatafilesLocked && paths.Any(path => !Directory.Exists(path));
            dragData = e.Data;
            dragEffect = ok ? DragDropEffects.Copy : DragDropEffects.None;
            if (!ok) SetStatus(DropRefusal());
            return dragEffect;
        }

        string DropRefusal()
        {
            if (state == CompareState.Folders) return "Only folders can be dropped here. Click Datafiles (top left) to compare datafiles.";
            if (DatafilesLocked) return "Folders are selected: open a datafile from the Files tab of the Folders view, or remove the folders to compare datafiles of your own.";
            return "Only datafiles can be dropped here. Click Folders (top left) to compare folders.";
        }

        void DropZone_DragEnter(object sender, DragEventArgs e)
        {
            RemoveInsertionLine();
            if (DropEffectFor(e) != DragDropEffects.None) DropZoneBorder.Stroke = DropHighlight;
        }

        void DropZone_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = DropEffectFor(e);
            e.Handled = true;
        }

        void DropZone_DragLeave(object sender, DragEventArgs e)
        {
            DropZoneBorder.Stroke = DropNormal;
        }

        void DropZone_Drop(object sender, DragEventArgs e)
        {
            DropZoneBorder.Stroke = DropNormal;
            dragData = null;
            HandleDrop(e.Data.GetData(DataFormats.FileDrop) as string[], banks.Count);
        }

        /// <summary>
        /// Datafiles: the dropped databank files are added (folders are left out). Folders: the dropped folders are
        /// added (files are left out). insertAt is the position in the list.
        /// </summary>
        void HandleDrop(string[] paths, int insertAt)
        {
            if (paths == null || paths.Length == 0) return;
            string[] dirs = paths.Where(Directory.Exists).ToArray();
            string[] files = paths.Where(path => !Directory.Exists(path)).ToArray();
            if (state == CompareState.Folders)
            {
                if (dirs.Length == 0)
                {
                    SetStatus(DropRefusal());
                    return;
                }
                AddFolders(dirs, insertAt);
                if (files.Length > 0) SetStatus(StatusText.Text + " Files were left out: only folders are compared here.");
            }
            else
            {
                if (DatafilesLocked || files.Length == 0)
                {
                    SetStatus(DropRefusal());
                    return;
                }
                AddFiles(files, insertAt);
                if (dirs.Length > 0) SetStatus(StatusText.Text + " Folders were left out: click Folders (top left) to compare folders.");
            }
        }

        /// <summary>Loads the databank files and inserts them in the Datafiles list at position insertAt (0-based).</summary>
        void AddFiles(string[] paths, int insertAt)
        {
            if (paths == null || paths.Length == 0) return;
            if (DatafilesLocked)
            {
                SetStatus(DropRefusal());
                return;
            }
            int at = Math.Max(0, Math.Min(insertAt, bankItems.Count));
            int added = 0;
            var skipped = new List<string>();
            string failure = null;
            using (ShowBusy())
            {
                foreach (string path in paths)
                {
                    if (Directory.Exists(path) || IsIn(bankItems, path))
                    {
                        skipped.Add(System.IO.Path.GetFileName(path));
                        continue;
                    }
                    try
                    {
                        bankItems.Insert(at++, new BankItem(LoadBank(path)));
                        TouchRecent(false, path);
                        added++;
                    }
                    catch (Exception ex)
                    {
                        failure = "Could not read " + System.IO.Path.GetFileName(path) + ": " + ex.Message;
                    }
                }
                if (added > 0)
                {
                    openedFrom = null;
                    if (state == CompareState.Datafiles) BanksChanged();
                    else MarkDirty(CompareState.Datafiles, DirtyList);
                    UpdateOpenedFromText();
                }
            }

            string status = added == 1 ? "1 datafile added." : added + " datafiles added.";
            if (skipped.Count > 0) status += " Skipped datafiles already in the list: " + string.Join(", ", skipped) + ".";
            if (failure != null) status += " " + failure;
            SetStatus(status);
        }

        /// <summary>Inserts folders in the Folders list at position insertAt (0-based).</summary>
        void AddFolders(string[] paths, int insertAt)
        {
            if (paths == null || paths.Length == 0) return;
            int at = Math.Max(0, Math.Min(insertAt, folderItems.Count));
            int added = 0;
            var skipped = new List<string>();
            foreach (string path in paths)
            {
                if (IsIn(folderItems, path))
                {
                    skipped.Add(FolderResult.FolderName(path));
                    continue;
                }
                folderItems.Insert(at++, BankItem.ForFolder(path));
                TouchRecent(true, path);
                added++;
            }
            if (added > 0)
            {
                ResetDatafiles();  // the Datafiles state waits for a file to be opened from the folders
                if (state == CompareState.Folders) BanksChanged();
                else MarkDirty(CompareState.Folders, DirtyList);
            }
            string status = added == 1 ? "1 folder added." : added + " folders added.";
            if (skipped.Count > 0) status += " Skipped folders already in the list: " + string.Join(", ", skipped) + ".";
            if (!folderComputing) SetStatus(status);
        }

        void RemoveBank_Click(object sender, RoutedEventArgs e)
        {
            var item = (sender as FrameworkElement)?.Tag as BankItem;
            if (item != null && !item.IsPlaceholder && !item.Locked) RemoveBank(item);
        }

        void BankList_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Delete) return;
            var item = BankList.SelectedItem as BankItem;
            if (item == null || item.IsPlaceholder || item.Locked) return;
            RemoveBank(item);
            e.Handled = true;
        }

        void RemoveBank(BankItem item)
        {
            banks.Remove(item);
            if (state == CompareState.Datafiles) openedFrom = null;
            else ResetDatafiles();  // the folder list changed
            UpdateOpenedFromText();
            BanksChanged();
            SetStatus(item.Name + " removed.");
        }

        // ---------------------------------------------------------------- reordering the list

        void BankList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            dragCandidate = null;
            var source = e.OriginalSource as DependencyObject;
            if (FindAncestor<Button>(source) != null) return;
            var row = FindAncestor<ListViewItem>(source);
            if (row == null) return;
            dragCandidate = row.DataContext as BankItem;
            // The empty row, and the copies of a folder file (numbered as their folders), cannot be dragged.
            if (dragCandidate != null && (dragCandidate.IsPlaceholder || dragCandidate.Locked)) dragCandidate = null;
            dragStart = e.GetPosition(BankList);
        }

        void BankList_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (dragCandidate == null || e.LeftButton != MouseButtonState.Pressed) return;
            Vector moved = e.GetPosition(BankList) - dragStart;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            BankItem item = dragCandidate;
            dragCandidate = null;
            item.IsDragging = true;
            try
            {
                DragDrop.DoDragDrop(BankList, new DataObject(DragFormat, item), DragDropEffects.Move);
            }
            finally
            {
                item.IsDragging = false;
                RemoveInsertionLine();
            }
        }

        void BankList_DragOver(object sender, DragEventArgs e)
        {
            bool isRow = e.Data.GetDataPresent(DragFormat);
            e.Effects = isRow ? DragDropEffects.Move : DropEffectFor(e);
            if (e.Effects != DragDropEffects.None) ShowInsertionLine(InsertionIndex(e.GetPosition(BankList)));
            else RemoveInsertionLine();
            e.Handled = true;
        }

        void BankList_DragLeave(object sender, DragEventArgs e)
        {
            // DragLeave also arrives when moving between rows; only remove the line when really leaving the list.
            Point p = e.GetPosition(BankList);
            if (p.X <= 1 || p.Y <= 1 || p.X >= BankList.ActualWidth - 1 || p.Y >= BankList.ActualHeight - 1) RemoveInsertionLine();
        }

        void BankList_Drop(object sender, DragEventArgs e)
        {
            int gap = InsertionIndex(e.GetPosition(BankList));
            RemoveInsertionLine();
            e.Handled = true;
            if (e.Data.GetDataPresent(DragFormat))
            {
                var item = e.Data.GetData(DragFormat) as BankItem;
                int from = banks.IndexOf(item);
                if (item == null || from < 0) return;
                int to = gap > from ? gap - 1 : gap;
                if (to == from) return;
                banks.Move(from, to);
                BankList.SelectedItem = item;
                if (state == CompareState.Folders) ResetDatafiles();  // the folder numbers changed
                BanksChanged();
                SetStatus(item.Name + " moved to position " + (to + 1) + ".");
            }
            else if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                dragData = null;
                HandleDrop(e.Data.GetData(DataFormats.FileDrop) as string[], gap);
            }
        }

        /// <summary>0..Count: the dragged row lands before the row with this index (Count = at the end).</summary>
        int InsertionIndex(Point position)
        {
            for (int i = 0; i < banks.Count; i++)
            {
                var row = BankList.ItemContainerGenerator.ContainerFromIndex(i) as ListViewItem;
                if (row == null) continue;
                Point top = row.TranslatePoint(new Point(0, 0), BankList);
                if (position.Y < top.Y + row.ActualHeight / 2) return i;
            }
            return banks.Count;
        }

        void ShowInsertionLine(int gap)
        {
            if (insertionLine == null)
            {
                var layer = AdornerLayer.GetAdornerLayer(BankList);
                if (layer == null) return;
                insertionLine = new InsertionLineAdorner(BankList);
                layer.Add(insertionLine);
            }

            bool below = gap >= banks.Count;
            int index = below ? banks.Count - 1 : gap;
            var row = index >= 0 ? BankList.ItemContainerGenerator.ContainerFromIndex(index) as ListViewItem : null;
            if (row == null)
            {
                insertionLine.HideLine();
                return;
            }
            Point top = row.TranslatePoint(new Point(0, 0), BankList);
            double y = below ? top.Y + row.ActualHeight : top.Y;
            double left = Math.Max(3, top.X);
            double right = Math.Min(BankList.ActualWidth - 3, top.X + row.ActualWidth);
            insertionLine.ShowLine(y, left, right);
        }

        void RemoveInsertionLine()
        {
            if (insertionLine == null) return;
            var layer = AdornerLayer.GetAdornerLayer(BankList);
            if (layer != null) layer.Remove(insertionLine);
            insertionLine = null;
        }

        static T FindAncestor<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null && !(d is T))
            {
                d = d is Visual || d is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(d)
                    : LogicalTreeHelper.GetParent(d);
            }
            return d as T;
        }

        //private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        //{
        //    if (e.Key == System.Windows.Input.Key.Escape)
        //    {
        //        this.Close();
        //    }
        //}

        /// <summary>
        /// Esc closes the window. This is the bubbling KeyDown, so Esc that something else uses first (closing a menu,
        /// undoing typing in a period box, cancelling a splitter drop) does not close it.
        /// </summary>
        void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            Close();
        }
    }

    // ============================== VENN STUFF
    // ============================== VENN STUFF
    // ============================== VENN STUFF    

    public static class BankColors
    {
        static readonly Color[] Palette =
        {
            Color.FromRgb(0x3D, 0x8C, 0x4E),  // bank/folder 1 (top left): green
            Color.FromRgb(0x2E, 0x6D, 0xB4),  // bank/folder 2 (top right): blue
            Color.FromRgb(0xC9, 0x6A, 0x1E)   // bank/folder 3 (bottom): amber (red is used for what the check finds)
        };
        static readonly Color Grey = Color.FromRgb(0xA6, 0xA6, 0xA6);

        /// <summary>Dark red of the "found" numbers, also used for found names/files in the Names/Files tab.</summary>
        public static readonly Brush DeviationText = FromRgb(0xB0, 0x30, 0x30);

        public static Color ColorOf(int slot)
        {
            return slot >= 0 && slot < Palette.Length ? Palette[slot] : Grey;
        }

        public static Brush Solid(int slot)
        {
            return Frozen(new SolidColorBrush(ColorOf(slot)));
        }

        public static Brush Translucent(int slot, byte alpha)
        {
            Color c = ColorOf(slot);
            return Frozen(new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B)));
        }

        public static Brush FromRgb(byte r, byte g, byte b)
        {
            return Frozen(new SolidColorBrush(Color.FromRgb(r, g, b)));
        }

        public static Brush FromArgb(byte a, byte r, byte g, byte b)
        {
            return Frozen(new SolidColorBrush(Color.FromArgb(a, r, g, b)));
        }

        static Brush Frozen(SolidColorBrush brush)
        {
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>What was clicked in an area: the area itself, or one of its two numbers.</summary>
    public enum AreaClickKind { Area, Total, Deviating }

    /// <summary>
    /// Venn diagram for 1, 2 or 3 banks or folders (anything implementing IVennModel). Slot 1 is top-left,
    /// slot 2 top-right, slot 3 at the bottom. The 2-slot diagram is the 3-slot diagram without the bottom
    /// circle: same positions, same size, but without the vertical room the bottom circle needs (the window
    /// gives that room to the tabs). A single bank or folder is one circle in the middle, as high as two.
    ///
    /// Each area shows two numbers:
    ///   black: all items (series or files) in the area,
    ///   red:   the items found by the current check (e.g. series that differ, files that differ).
    ///
    /// Clicks (the window turns them into drill-down filters):
    ///   inside an area                     -> AreaClicked(mask, Area, ctrl)
    ///   black / red number                 -> AreaClicked(mask, Total / Deviating, ctrl)
    ///   a box (bank or folder)             -> BankSelected(slot): the whole bank/folder
    ///   the hide/show link in a box        -> HideClicked(slot)
    /// (A focus on one bank/folder is set with Alt+1/2/3 in the window; the diagram only shows it.)
    ///
    /// The boxes are measured first, and the circles leave just enough room for the widest one at the sides.
    /// </summary>
    public sealed class VennView : Canvas
    {
        public event Action<int, AreaClickKind, bool> AreaClicked;
        public event Action<int> BankSelected;
        public event Action<int> HideClicked;

        // Circle geometry in units of the radius, centered on the centroid of the circle centers.
        const double H3 = 0.288675;  // 1 / (2 * sqrt 3)
        const double T3 = 0.577350;  // 1 / sqrt 3

        // A little air above and below the circles (the caption below them is switched off, so it needs no room).
        // The room for the boxes on the left and right (sideMargin) follows the widest box.
        const double TopMargin = 4, BottomMargin = 4;
        const double DefaultSideMargin = 200;

        /// <summary>
        /// Bank and folder names, on top in the boxes, wrap at the width of the columns under them (at least
        /// NameMinWidth pixels) onto at most MaxNameLines lines, preferably
        /// after _ . - \ / (BreakableName), so e.g. "makrobk_2024.gbk" becomes "makrobk_" and "2024.gbk". A name
        /// longer than MaxNameLength characters is first shortened (middle replaced by "..."), and if it still needs
        /// more lines (wide letters), the last line ends with "...". The full name is in the box's tooltip.
        /// Narrow, so that the boxes do not run into the circles.
        /// </summary>
        public const int MaxNameLength = 45;
        const double NameMinWidth = 90;

        /// <summary>The fine line between the two columns of a box.</summary>
        static readonly Brush SeparatorBrush = BankColors.FromRgb(0xD6, 0xD6, 0xD6);
        const int MaxNameLines = 3;

        /// <summary>Gap between the bottom (third) circle and its box, in radii (keeps the box clear of the top-right circle).</summary>
        const double BottomBoxGap = 0.3;

        /// <summary>How far below the bottom circle's center the middle of its box is, in radii.</summary>
        const double BottomBoxDrop = 0.45;

        static readonly Brush HoverFill = BankColors.FromArgb(0x2A, 0, 0, 0);
        static readonly Brush SelectedFill = BankColors.FromArgb(0x16, 0, 0, 0);
        static readonly Brush SelectedStroke = BankColors.FromArgb(0x50, 0x33, 0x33, 0x33);
        static readonly Brush HiddenFill = BankColors.FromArgb(0x14, 0x80, 0x80, 0x80);
        static readonly Brush HiddenStroke = BankColors.FromRgb(0xB4, 0xB4, 0xB4);
        static readonly Brush HiddenLine = BankColors.FromArgb(0x70, 0xB4, 0xB4, 0xB4);
        static readonly Brush TotalBrush = BankColors.FromRgb(0x1F, 0x4E, 0x79);
        static readonly Brush NumberBrush = Brushes.Black;
        static readonly Brush DeviationBrush = BankColors.DeviationText;
        static readonly Brush MutedBrush = BankColors.FromRgb(0x88, 0x88, 0x88);
        static readonly Brush TextBrush = BankColors.FromRgb(0x44, 0x44, 0x44);
        static readonly Brush LinkBrush = BankColors.FromRgb(0x2E, 0x6D, 0xB4);

        IVennModel model;
        double sideMargin = DefaultSideMargin;
        string emptyMessage = "";
        int selectedMask;
        int selectedBank = -1;
        FlagFilter foundFilter;
        int focusSlot = -1;
        readonly Dictionary<int, System.Windows.Shapes.Path> areaPaths = new Dictionary<int, System.Windows.Shapes.Path>();
        Ellipse[] circleShapes = new Ellipse[0];
        TextBlock caption;
        string idleCaption = "";

        public VennView()
        {
            Background = Brushes.Transparent;
            ClipToBounds = true;
            SizeChanged += (s, e) => Rebuild();
        }

        /// <summary>
        /// Everything the diagram shows, in one call (one redraw). The selection is either an area (mask != 0)
        /// or a whole bank/folder (bank >= 0). The found filter decides which number of the selected area is bold.
        /// </summary>
        public void SetState(IVennModel newModel, string messageWhenEmpty, int mask, int bank, FlagFilter found, int focus)
        {
            model = newModel;
            emptyMessage = messageWhenEmpty ?? "";
            selectedMask = mask;
            selectedBank = bank;
            foundFilter = found;
            focusSlot = focus;
            Rebuild();
        }

        // ---------------------------------------------------------------- geometry (public for the window)

        // Banks 1 and 2 are the top circles, bank 3 the bottom circle.
        const double YMin = -(H3 + 1);

        /// <summary>Bottom of the diagram in radius units: the bottom circle (3 banks) or the top circles (2 banks).</summary>
        static double YMax(int slotCount)
        {
            return slotCount == 3 ? T3 + 1 : 1 - H3;
        }

        /// <summary>
        /// The circle radius the diagram uses for a canvas of this size (with the room the boxes took in the last drawing).
        /// </summary>
        public double RadiusFor(double width, double height, int slotCount)
        {
            double r = Math.Min((width - 2 * sideMargin) / 3.0, (height - TopMargin - BottomMargin) / (YMax(slotCount) - YMin));
            return Math.Max(40, Math.Min(r, 200));
        }

        /// <summary>
        /// At most maxLength characters: a longer name keeps its start and end, with "..." in the middle
        /// (e.g. "forecast_base_scen...ision_2025.gbk").
        /// </summary>
        /// <summary>
        /// The name with a line-break opportunity (a zero-width space) after each _ . - \ / in it, so a
        /// wrapped name breaks between its parts rather than at a random letter. Display only (not for copying).
        /// </summary>
        static string BreakableName(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            var sb = new StringBuilder(name.Length + 8);
            for (int i = 0; i < name.Length; i++)
            {
                char ch = name[i];
                sb.Append(ch);
                if ((ch == '_' || ch == '.' || ch == '-' || ch == '\\' || ch == '/') && i < name.Length - 1) sb.Append('\u200B');
            }
            return sb.ToString();
        }

        public static string ShortName(string name, int maxLength = MaxNameLength)
        {
            if (name == null) return "";
            if (name.Length <= maxLength || maxLength < 5) return name;
            int keep = maxLength - 3;
            int head = (keep + 1) / 2;
            return name.Substring(0, head) + "..." + name.Substring(name.Length - (keep - head));
        }

        /// <summary>
        /// The height the diagram needs at this width when the circles are as big as the width allows (as RadiusFor
        /// computes it, with the room the boxes took in the last drawing), with its top and bottom margins.
        /// </summary>
        public double HeightFor(double width, int slotCount)
        {
            double r = Math.Max(40, Math.Min((width - 2 * sideMargin) / 3.0, 200));
            return (YMax(slotCount) - YMin) * r + TopMargin + BottomMargin;
        }

        /// <summary>Vertical room that the bottom (third) circle adds to the diagram, for a given radius.</summary>
        public static double ThirdCircleHeight(double radius)
        {
            return (YMax(3) - YMax(2)) * radius;
        }

        // ---------------------------------------------------------------- drawing

        void Rebuild()
        {
            Children.Clear();
            areaPaths.Clear();
            circleShapes = new Ellipse[0];
            caption = null;

            double width = ActualWidth, height = ActualHeight;
            if (width < 120 || height < 120) return;
            if (model == null)
            {
                AddCenteredMessage(emptyMessage, width, height);
                return;
            }

            // The boxes first: the widest one decides how much room the circles leave at the sides.
            var tags = new Border[model.SlotCount];
            double widest = 0;
            for (int s = 0; s < model.SlotCount; s++)
            {
                tags[s] = BuildBankTag(s);
                tags[s].Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                widest = Math.Max(widest, tags[s].DesiredSize.Width);
            }
            sideMargin = widest + 14;

            // Horizontally the layout is always the 3-circle layout, so circles keep their size and place in 2-bank mode.
            Point[] unit3 = { new Point(-0.5, -H3), new Point(0.5, -H3), new Point(0, T3) };
            Point[] unit = model.SlotCount == 1 ? new[] { new Point(0, -H3) } : unit3.Take(model.SlotCount).ToArray();
            double yMax = YMax(model.SlotCount);

            double r = RadiusFor(width, height, model.SlotCount);
            double ox = width / 2;
            double oy = TopMargin + ((height - TopMargin - BottomMargin) - (yMax - YMin) * r) / 2 - YMin * r;
            Func<Point, Point> toPixel = p => new Point(ox + p.X * r, oy + p.Y * r);
            Point[] centers = unit.Select(toPixel).ToArray();

            // Circles. A selected whole bank gets a solid, thicker outline in its color.
            circleShapes = new Ellipse[model.SlotCount];
            for (int s = 0; s < model.SlotCount; s++)
            {
                bool on = model.Active[s];
                var circle = new Ellipse
                {
                    Width = 2 * r,
                    Height = 2 * r,
                    Fill = on ? BankColors.Translucent(s, 0x30) : HiddenFill,
                    IsHitTestVisible = false
                };
                if (on) SetCircleOutline(circle, s, s == selectedBank);
                else
                {
                    circle.Stroke = HiddenLine;
                    circle.StrokeThickness = 1;
                    circle.StrokeDashArray = new DoubleCollection { 4, 3 };
                }
                circleShapes[s] = circle;
                Add(circle, centers[s].X - r, centers[s].Y - r);
            }

            // Areas as exact shapes, so hovering shows precisely which region a number belongs to.
            Geometry[] circles = centers.Select(c => (Geometry)new EllipseGeometry(c, r, r)).ToArray();
            foreach (int areaMask in model.AreaMasks)
            {
                int mask = areaMask;
                bool selected = mask == selectedMask;
                var path = new System.Windows.Shapes.Path
                {
                    Data = AreaGeometry(mask, circles),
                    Fill = selected ? SelectedFill : Brushes.Transparent,
                    Stroke = selected ? SelectedStroke : null,
                    StrokeThickness = 1.5,
                    Cursor = Cursors.Hand
                };
                path.MouseEnter += (o, e) => Hover(mask, true);
                path.MouseLeave += (o, e) => Hover(mask, false);
                path.MouseLeftButtonUp += (o, e) => { e.Handled = true; RaiseArea(mask, AreaClickKind.Area); };
                areaPaths[mask] = path;
                Children.Add(path);
            }

            // Numbers
            foreach (int mask in model.AreaMasks)
            {
                Point p = toPixel(LabelPoint(model.SlotCount, mask));
                FrameworkElement label = BuildAreaLabel(mask);
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Add(label, p.X - label.DesiredSize.Width / 2, p.Y - label.DesiredSize.Height / 2);
            }

            // Boxes (banks or folders) with the hide/show link
            double topRightBottom = double.NegativeInfinity;
            for (int s = 0; s < model.SlotCount; s++) PlaceBankTag(tags[s], s, centers[s], r, width, height, ref topRightBottom);

            //string word = model.SlotWord;
            //idleCaption = focusSlot >= 0 && focusSlot < model.SlotCount
            //    ? "Focus on " + word + " " + (focusSlot + 1) + ": the other " + word + "s are greyed out. Press Alt+" + (focusSlot + 1) + " again to show them."
            //    : "Black: all " + model.ItemWord + ". Red: " + model.FoundPhrase + ". Click a number or an area. Click a " + word + "'s box for the whole " + word + ".";
            //caption = new TextBlock { FontSize = 12, Foreground = TextBrush, TextTrimming = TextTrimming.CharacterEllipsis, Width = width - 4 };
            //caption.Text = SelectionCaption() ?? idleCaption;
            //Add(caption, 2, height - 20);
        }

        void RaiseArea(int mask, AreaClickKind kind)
        {
            bool add = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            AreaClicked?.Invoke(mask, kind, add);
        }

        static void SetCircleOutline(Ellipse circle, int slot, bool strong)
        {
            circle.Stroke = strong ? BankColors.Solid(slot) : BankColors.Translucent(slot, 0x60);
            circle.StrokeThickness = strong ? 2.5 : 1;
        }

        Geometry AreaGeometry(int mask, Geometry[] circles)
        {
            Geometry g = null;
            for (int s = 0; s < circles.Length; s++)
            {
                if ((mask & (1 << s)) == 0) continue;
                g = g == null ? circles[s] : new CombinedGeometry(GeometryCombineMode.Intersect, g, circles[s]);
            }
            for (int s = 0; s < circles.Length; s++)
            {
                if ((mask & (1 << s)) != 0 || !model.Active[s]) continue;
                g = new CombinedGeometry(GeometryCombineMode.Exclude, g, circles[s]);
            }
            return g;
        }

        /// <summary>
        /// Label position of each area, in radius units relative to the centroid.
        /// Mask bits: 1 = bank 1 (top left), 2 = bank 2 (top right), 4 = bank 3 (bottom).
        /// </summary>
        static Point LabelPoint(int slotCount, int mask)
        {
            if (slotCount == 1) return new Point(0, -H3);
            if (slotCount == 2)
            {
                switch (mask)
                {
                    case 1: return new Point(-1.0, -H3);
                    case 2: return new Point(1.0, -H3);
                    default: return new Point(0, -H3);
                }
            }
            switch (mask)
            {
                case 1: return new Point(-0.935, -0.54);
                case 2: return new Point(0.935, -0.54);
                case 4: return new Point(0, 1.08);
                case 3: return new Point(0, -0.78);
                case 5: return new Point(-0.675, 0.39);
                case 6: return new Point(0.675, 0.39);
                default: return new Point(0, -0.02);
            }
        }

        /// <summary>
        /// Black number on top; below it the red number in parentheses (what the current check finds; not shown
        /// where the check has nothing to look at, e.g. differences in a one-bank area).
        /// Numbers are normal weight; in the selected area the number matching the found filter is bold.
        /// </summary>
        /// <summary>Font size of the numbers in the circles (the window's default is 12).</summary>
        const double AreaNumberFontSize = 11;

        FrameworkElement BuildAreaLabel(int mask)
        {
            bool selected = mask == selectedMask;
            AreaCounts counts = model.AreaCountsOf(mask);

            var panel = new StackPanel { Background = Brushes.Transparent, Cursor = Cursors.Hand };

            var totalText = new TextBlock
            {
                Text = counts.Total.ToString(CultureInfo.InvariantCulture),
                FontSize = AreaNumberFontSize,
                FontWeight = selected && foundFilter != FlagFilter.Yes ? FontWeights.Bold : FontWeights.Normal,
                Foreground = NumberBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(4, 0, 4, 0),
                ToolTip = counts.Total + " " + model.ItemWord + ". Click to list all of them."
            };
            MakeClickable(totalText, () => RaiseArea(mask, AreaClickKind.Total));
            panel.Children.Add(totalText);

            if (model.ShowsFound(mask))
            {
                var foundText = new TextBlock
                {
                    Text = "(" + counts.Found.ToString(CultureInfo.InvariantCulture) + ")",
                    FontSize = AreaNumberFontSize,
                    FontWeight = selected && foundFilter == FlagFilter.Yes ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = counts.Found > 0 ? DeviationBrush : MutedBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Padding = new Thickness(4, 0, 4, 1),
                    ToolTip = model.FoundText(counts) + ". Click to list only these."
                };
                MakeClickable(foundText, () => RaiseArea(mask, AreaClickKind.Deviating));
                panel.Children.Add(foundText);
            }

            panel.MouseEnter += (o, e) => Hover(mask, true);
            panel.MouseLeave += (o, e) => Hover(mask, false);
            panel.MouseLeftButtonUp += (o, e) => { e.Handled = true; RaiseArea(mask, AreaClickKind.Area); };
            return panel;
        }

        static void MakeClickable(TextBlock text, Action onClick)
        {
            text.Cursor = Cursors.Hand;
            text.MouseEnter += (o, e) => text.TextDecorations = TextDecorations.Underline;
            text.MouseLeave += (o, e) => text.TextDecorations = null;
            text.MouseLeftButtonUp += (o, e) => { e.Handled = true; onClick(); };
        }

        // ---------------------------------------------------------------- bank labels

        /// <summary>
        /// A box: on top the name (wrapped onto at most MaxNameLines lines, see MaxNameLength); under it, on the left the
        /// number badge with the hide/show link under it, a fine line, and on the right the model's info lines (e.g. "1990–2025" and
        /// "260 series", or "812 data files").
        /// </summary>
        Border BuildBankTag(int s)
        {
            bool on = model.Active[s];
            bool focused = focusSlot == s;
            bool anyFocus = focusSlot >= 0;
            string word = model.SlotWord;
            int slot = s;

            var badge = new Border
            {
                Width = 20,
                Height = 20,
                CornerRadius = new CornerRadius(10),
                Background = on ? BankColors.Solid(s) : HiddenStroke,
                HorizontalAlignment = HorizontalAlignment.Center,  // centered over the hide/show link
                Margin = new Thickness(0, 4, 0, 0),                // a little down; the link moves up as much, so it stays put
                Child = new TextBlock
                {
                    Text = (s + 1).ToString(CultureInfo.InvariantCulture),
                    Foreground = Brushes.White,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            var nameText = new TextBlock
            {
                Text = BreakableName(ShortName(model.SlotName(s))),
                FontWeight = FontWeights.SemiBold,
                Foreground = on ? TotalBrush : MutedBrush,
                TextWrapping = TextWrapping.Wrap,          // at the break points of BreakableName; a part too long for a line is broken too
                TextTrimming = TextTrimming.CharacterEllipsis,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                Margin = new Thickness(0, 0, 0, 3)
            };
            nameText.LineHeight = Math.Ceiling(nameText.FontSize * 1.3);
            nameText.MaxHeight = nameText.LineHeight * MaxNameLines;  // more lines: cut, the last one ends with "..."

            var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            string info = model.SlotInfo(s);
            if (!string.IsNullOrEmpty(info))
            {
                // One TextBlock per line ("\n" separates them), so every line has the same spacing.
                foreach (string line in info.Split('\n'))
                    lines.Children.Add(new TextBlock { Text = line, FontSize = 11, Foreground = MutedBrush });
            }
            //if (!on)
            //{
            //    lines.Children.Add(new TextBlock
            //    {
            //        Text = anyFocus ? "greyed out by the focus" : "hidden",
            //        FontSize = 11,
            //        FontStyle = FontStyles.Italic,
            //        Foreground = MutedBrush
            //    });
            //}

            // hide/show this bank (a focus is set and ended with Alt+1/2/3)
            string hideTip;
            bool hideWorks;
            if (!on)
            {
                hideTip = anyFocus ? "Show this " + word + " again (ends the focus)" : "Show this " + word + " again";
                hideWorks = true;
            }
            else if (focused)
            {
                hideTip = "This " + word + " is in focus. Press Alt+" + (s + 1) + " to show the other " + word + "s again.";
                hideWorks = false;
            }
            else if (model.ActiveCount > 1)
            {
                hideTip = "Hide this " + word;
                hideWorks = true;
            }
            else
            {
                hideTip = "This is the only " + word + " shown, so it cannot be hidden";
                hideWorks = false;
            }
            // Left column: the badge with the hide/show link centered under it, a little apart.
            TextBlock hideLink = Link(on ? "hide" : "show", hideTip, hideWorks ? LinkBrush : MutedBrush,
                                      () => HideClicked?.Invoke(slot));
            hideLink.HorizontalAlignment = HorizontalAlignment.Center;
            hideLink.Margin = new Thickness(0, 2, 0, 0);
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(badge);
            left.Children.Add(hideLink);

            // The box: the name on top (up to MaxNameLines lines), under it two columns, the badge and link on the
            // left and the info lines on the right, with a fine grey line between them.
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(left);
            row.Children.Add(new Border { Width = 1, Background = SeparatorBrush, Margin = new Thickness(7, 1, 7, 1) });
            row.Children.Add(lines);

            // The name wraps at the width of the columns (at least NameMinWidth), so a long name does not make the box
            // wider than the others.
            row.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            nameText.MaxWidth = Math.Max(NameMinWidth, row.DesiredSize.Width);

            var content = new StackPanel();
            content.Children.Add(nameText);
            content.Children.Add(row);

            var tag = new Border
            {
                Child = content,
                Padding = new Thickness(6, 4, 8, 4),
                CornerRadius = new CornerRadius(3),
                BorderThickness = new Thickness(focused ? 2 : 1),
                BorderBrush = on ? BankColors.Solid(s) : HiddenStroke,
                Background = Brushes.White
            };

            string tip = model.SlotName(s) + "\n" + model.SlotTip(s);
            if (on)
            {
                tip += "\nClick to select the whole " + word + ".";
                tag.Cursor = Cursors.Hand;
                tag.MouseEnter += (o, e) => HoverBank(slot, true);
                tag.MouseLeave += (o, e) => HoverBank(slot, false);
                tag.MouseLeftButtonUp += (o, e) => { e.Handled = true; BankSelected?.Invoke(slot); };
            }
            else
            {
                tip += "\nClick show to show this " + word + " again.";
            }
            tag.ToolTip = tip;
            return tag;
        }

        /// <summary>
        /// Box 1 left of the top-left circle, box 2 right of the top-right circle, box 3 right of the bottom circle,
        /// BottomBoxGap radii away from it and BottomBoxDrop radii down (and never on top of box 2). topRightBottom is
        /// the bottom edge of box 2.
        /// </summary>
        void PlaceBankTag(Border tag, int s, Point center, double r, double canvasWidth, double canvasHeight, ref double topRightBottom)
        {
            Size size = tag.DesiredSize;
            double left, topPos;
            if (s == 0)
            {
                left = center.X - r - 10 - size.Width;
                topPos = center.Y - 0.45 * r - size.Height / 2;
            }
            else if (s == 1)
            {
                left = center.X + r + 10;
                topPos = center.Y - 0.45 * r - size.Height / 2;
            }
            else
            {
                left = center.X + (1 + BottomBoxGap) * r;
                topPos = center.Y + BottomBoxDrop * r - size.Height / 2;
                topPos = Math.Min(topPos, canvasHeight - BottomMargin - size.Height - 2);  // above the caption
            }
            left = Math.Max(2, Math.Min(left, canvasWidth - size.Width - 2));
            topPos = Math.Max(2, topPos);
            if (s == 2) topPos = Math.Max(topPos, topRightBottom + 6);
            if (s == 1) topRightBottom = topPos + size.Height;
            Add(tag, left, topPos);
        }

        /// <summary>A small text link. Its click does not also count as a click on the box.</summary>
        static TextBlock Link(string text, string tip, Brush foreground, Action onClick)
        {
            var link = new TextBlock
            {
                Text = text,
                FontSize = 10.5,
                Foreground = foreground,
                Background = Brushes.Transparent,  // the whole text is clickable, not only the strokes
                Cursor = Cursors.Hand,
                ToolTip = tip
            };
            link.MouseEnter += (o, e) => link.TextDecorations = TextDecorations.Underline;
            link.MouseLeave += (o, e) => link.TextDecorations = null;
            link.MouseLeftButtonUp += (o, e) => { e.Handled = true; onClick(); };
            return link;
        }

        // ---------------------------------------------------------------- hover and captions

        void Hover(int mask, bool entering)
        {
            System.Windows.Shapes.Path path;
            if (!areaPaths.TryGetValue(mask, out path)) return;
            path.Fill = entering ? HoverFill : (mask == selectedMask ? SelectedFill : Brushes.Transparent);
            if (caption != null) caption.Text = entering ? model.Summarize(mask) : (SelectionCaption() ?? idleCaption);
        }

        /// <summary>Hovering a box previews the whole-bank/folder outline.</summary>
        void HoverBank(int slot, bool entering)
        {
            if (slot >= circleShapes.Length || !model.Active[slot]) return;
            SetCircleOutline(circleShapes[slot], slot, entering || slot == selectedBank);
            if (caption != null) caption.Text = entering ? BankCaption(slot) : (SelectionCaption() ?? idleCaption);
        }

        string BankCaption(int slot)
        {
            return model.SummarizeWhole(slot);
        }

        string SelectionCaption()
        {
            if (model == null) return null;
            if (selectedBank >= 0 && selectedBank < model.SlotCount && model.Active[selectedBank])
                return "Selected: " + BankCaption(selectedBank);
            if (selectedMask == 0 || !model.AreaMasks.Contains(selectedMask)) return null;
            return "Selected: " + model.Summarize(selectedMask);
        }

        void AddCenteredMessage(string text, double width, double height)
        {
            var message = new TextBlock
            {
                Text = text,
                FontSize = 14,
                Foreground = MutedBrush,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Width = Math.Max(50, width - 40)
            };
            message.Measure(new Size(message.Width, double.PositiveInfinity));
            Add(message, 20, (height - message.DesiredSize.Height) / 2);
        }

        void Add(UIElement element, double left, double top)
        {
            SetLeft(element, left);
            SetTop(element, top);
            Children.Add(element);
        }
    }

    // ======================= HISTOGRAM
    // ======================= HISTOGRAM
    // ======================= HISTOGRAM

    /// <summary>Colours shared by the histogram and the Values tab.</summary>
    public static class CompareColors
    {
        /// <summary>Series with data (blue histogram bars): a muted blue.</summary>
        public static readonly Brush DataBlue = BankColors.FromRgb(0x4F, 0x73, 0x96);
        public static readonly Brush DataBlueHover = BankColors.FromRgb(0x34, 0x52, 0x6F);

        /// <summary>What the check finds (red histogram bars) and the +++ marks of the Values tab.</summary>
        public static readonly Brush FoundRed = BankColors.FromRgb(0xB8, 0x45, 0x3C);
        public static readonly Brush FoundRedHover = BankColors.FromRgb(0x7A, 0x22, 0x1C);
    }

    /// <summary>
    /// One line of the Values tab, made on demand by ValuesLineList. Main is the text, Mark the "+++" of a found period
    /// (drawn in red), Weight and Brush bold and blue for the name line (the blue of the series name above the list).
    /// Equal when it is the same line of the same list, so the ListBox keeps its selection although a line object is
    /// made anew each time it is asked for.
    /// </summary>
    public sealed class ValuesLine
    {
        /// <summary>The name lines: the blue of the series name above the Values list (NavText).</summary>
        public static readonly Brush NameBrush = BankColors.FromRgb(0x1F, 0x4E, 0x79);

        public ValuesLine(ValuesLineList owner, int index, string main, string mark, FontWeight weight, double width)
        {
            Owner = owner;
            Index = index;
            Main = main;
            Mark = mark;
            Weight = weight;
            Width = width;
            Brush = weight == FontWeights.Bold ? NameBrush : Brushes.Black;
        }

        public Brush Brush { get; }

        public ValuesLineList Owner { get; }
        public int Index { get; }
        public string Main { get; }
        public string Mark { get; }
        public FontWeight Weight { get; }
        public Brush MarkBrush => CompareColors.FoundRed;

        /// <summary>The width of the widest line, so the horizontal scrollbar does not change while scrolling.</summary>
        public double Width { get; }

        public string Text => Main + Mark;

        public override bool Equals(object obj)
        {
            var other = obj as ValuesLine;
            return other != null && other.Index == Index && ReferenceEquals(other.Owner, Owner);
        }

        public override int GetHashCode()
        {
            return Index;
        }
    }

    /// <summary>
    /// The lines of the Values tab as a read-only list that makes each line only when it is asked for: the ListBox is
    /// virtualizing, so it only asks for the lines on screen. No text is built for the whole tab, so 20,000 series of 80
    /// periods (about 1.7 million lines) scroll as easily as a few.
    ///
    /// Per series: the header line (name), the rule, its periods, an empty line. starts[i] is the first line of series i
    /// (and starts[n] the number of lines), counted beforehand without formatting (CompareEngine.CountShownPeriods). A
    /// series' lines are formatted together when one of them is needed (format: CompareEngine.FormatComparison) and
    /// kept in a small cache, so scrolling and searching format each series once.
    /// </summary>
    public sealed class ValuesLineList : IList
    {
        readonly List<SeriesComparison> series;
        readonly int[] starts;
        readonly Func<SeriesComparison, List<string>> format;
        readonly double width;
        readonly Dictionary<int, List<string>> cache = new Dictionary<int, List<string>>();
        const int CacheSize = 256;  // series

        public ValuesLineList(List<SeriesComparison> series, int[] starts, Func<SeriesComparison, List<string>> format, double width)
        {
            this.series = series;
            this.starts = starts;
            this.format = format;
            this.width = width;
        }

        public int Count => starts[series.Count];

        /// <summary>The series (its index) whose lines include this line.</summary>
        public int SeriesAt(int line)
        {
            int i = Array.BinarySearch(starts, 0, series.Count, line);
            if (i < 0) i = ~i - 1;
            return Math.Max(0, Math.Min(i, series.Count - 1));
        }

        /// <summary>The first line of series i.</summary>
        public int StartOf(int i)
        {
            return starts[i];
        }

        List<string> LinesOf(int i)
        {
            List<string> lines;
            if (cache.TryGetValue(i, out lines)) return lines;
            if (cache.Count >= CacheSize) cache.Clear();
            lines = format(series[i]);
            cache[i] = lines;
            return lines;
        }

        /// <summary>The text of a line (for searching and copying).</summary>
        public string TextAt(int line)
        {
            int i = SeriesAt(line);
            List<string> lines = LinesOf(i);
            int k = line - starts[i];
            return k >= 0 && k < lines.Count ? lines[k] : "";
        }

        public ValuesLine LineAt(int line)
        {
            int i = SeriesAt(line);
            int k = line - starts[i];
            int last = starts[i + 1] - starts[i] - 1;  // the empty line
            string text = TextAt(line);
            if (k == 0)  // the name line
                return new ValuesLine(this, line, text, "", FontWeights.Bold, width);
            if (k > 1 && k < last && text.EndsWith(ValuesLayout.Mark, StringComparison.Ordinal))
                return new ValuesLine(this, line, text.Substring(0, text.Length - ValuesLayout.Mark.Length), ValuesLayout.Mark,
                                      FontWeights.Normal, width);
            return new ValuesLine(this, line, text, "", FontWeights.Normal, width);
        }

        // ---- IList (read-only)

        public object this[int index]
        {
            get { return LineAt(index); }
            set { throw new NotSupportedException(); }
        }

        public bool IsReadOnly => true;
        public bool IsFixedSize => true;
        public object SyncRoot => this;
        public bool IsSynchronized => false;

        public int IndexOf(object value)
        {
            var line = value as ValuesLine;
            return line != null && ReferenceEquals(line.Owner, this) && line.Index < Count ? line.Index : -1;
        }

        public bool Contains(object value)
        {
            return IndexOf(value) >= 0;
        }

        public void CopyTo(Array array, int index)
        {
            for (int i = 0; i < Count; i++) array.SetValue(LineAt(i), index + i);
        }

        public IEnumerator GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return LineAt(i);
        }

        public int Add(object value) { throw new NotSupportedException(); }
        public void Clear() { throw new NotSupportedException(); }
        public void Insert(int index, object value) { throw new NotSupportedException(); }
        public void Remove(object value) { throw new NotSupportedException(); }
        public void RemoveAt(int index) { throw new NotSupportedException(); }
    }

    /// <summary>
    /// Bar chart per period: the number of series found by the current check (series that differ, with missing
    /// values, or with zeroes), in red; or (dataBars) the number of series with data, in dark blue. Only the periods first..last of the axis are shown (the period filter; the whole
    /// universal period when there is none). Bar k is the period axis.At(k).
    /// Click a bar: BarClicked(k, modifiers). Double-click: BarDoubleClicked(k). k is the offset on the whole axis.
    /// </summary>
    public sealed class HistogramView : Canvas
    {
        public event Action<int, ModifierKeys> BarClicked;
        public event Action<int> BarDoubleClicked;

        static readonly Brush DevBrush = CompareColors.FoundRed;
        static readonly Brush DevHoverBrush = CompareColors.FoundRedHover;
        static readonly Brush DataBrush = CompareColors.DataBlue;
        static readonly Brush DataHoverBrush = CompareColors.DataBlueHover;
        static readonly Brush AxisBrush = BankColors.FromRgb(0x88, 0x88, 0x88);
        static readonly Brush GridBrush = BankColors.FromRgb(0xE6, 0xE6, 0xE6);
        static readonly Brush TextBrush = BankColors.FromRgb(0x44, 0x44, 0x44);
        static readonly Brush MutedBrush = BankColors.FromRgb(0x88, 0x88, 0x88);

        /// <summary>Fewer bars than this are drawn with the width and spacing they would have with this many.</summary>
        const int MinSlots = 20;

        string title = "";
        PeriodAxis axis;
        int[] counts;
        string itemPhrase = "series";
        bool dataBars;  // dark blue bars: series with data (no comparison)
        Func<int, string> extraTip;
        int first;   // the first and last offset on the axis that are shown
        int last;
        string message = "Click a number, an area or a datafile in the diagram.";

        public HistogramView()
        {
            Background = Brushes.Transparent;
            ClipToBounds = true;
            SizeChanged += (s, e) => Rebuild();
        }

        /// <summary>
        /// counts[k] belongs to the period periods.At(k). phrase: what a bar counts, e.g. "series with missing values"
        /// (for tooltips). tip (may be null) adds a line to a bar's tooltip, given k. from/to: the periods to show,
        /// as offsets on the axis (the period filter), or null for all of them. data: dark blue bars (series with
        /// data, no comparison) instead of red ones (what the check finds).
        /// </summary>
        public void SetData(string newTitle, PeriodAxis periods, int[] newCounts, string phrase,
                            Func<int, string> tip, int? from, int? to, bool data = false)
        {
            itemPhrase = phrase ?? "series";
            dataBars = data;
            title = newTitle ?? "";
            axis = periods;
            counts = newCounts;
            extraTip = tip;
            int length = counts == null ? 0 : counts.Length;
            first = from.HasValue ? Math.Max(0, from.Value) : 0;
            last = to.HasValue ? Math.Min(length - 1, to.Value) : length - 1;
            Rebuild();
        }

        public void ShowMessage(string text)
        {
            counts = null;
            message = text ?? "";
            Rebuild();
        }

        void Rebuild()
        {
            Children.Clear();
            double width = ActualWidth, height = ActualHeight;
            if (width < 100 || height < 80) return;

            if (counts == null || counts.Length == 0 || axis == null || axis.Length != counts.Length || first > last)
            {
                AddCenteredText(message, 13, 20, width - 40, height / 2);
                return;
            }

            const double left = 52, right = 16, top = 30, bottom = 30;
            double pw = width - left - right, ph = height - top - bottom;
            if (pw < 40 || ph < 30) return;

            Add(new TextBlock
            {
                Text = title,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Width = width - left
            }, left, 4);

            int n = last - first + 1;   // the bars shown: offsets first..last on the axis
            // With few bars, space and size them as if there were MinSlots (from the left), so they do not get too broad.
            double slot = pw / Math.Max(n, MinSlots);
            int maxCount = 0;
            for (int k = first; k <= last; k++) maxCount = Math.Max(maxCount, counts[k]);

            if (maxCount == 0)
            {
                double baseY = Math.Round(top + ph) + 0.5;
                Children.Add(new Line { X1 = left, X2 = left + pw, Y1 = baseY, Y2 = baseY, Stroke = AxisBrush, StrokeThickness = 1 });
                AddCenteredText("No " + itemPhrase + " in this selection.", 12, left, pw, top + ph / 2);
                DrawYears(left, top, ph, slot, n);
                return;
            }

            // Y axis: series count. The top grid line is always above the highest bar (one more line when the
            // highest bar would end exactly on a line).
            int max = Math.Max(1, maxCount);
            double step = Math.Max(1, NiceStep(max / 5.0));
            double yMax = (Math.Floor(max / step) + 1) * step;
            for (double v = 0; v <= yMax + 1e-9; v += step)
            {
                double y = Math.Round(top + ph - v / yMax * ph) + 0.5;
                Children.Add(new Line { X1 = left, X2 = left + pw, Y1 = y, Y2 = y, Stroke = v == 0 ? AxisBrush : GridBrush, StrokeThickness = 1 });
                Add(new TextBlock
                {
                    Text = v.ToString("0", CultureInfo.InvariantCulture),
                    FontSize = 11,
                    Foreground = MutedBrush,
                    Width = left - 8,
                    TextAlignment = TextAlignment.Right
                }, 0, y - 8);
            }

            // Bars. A transparent full-height column per period makes thin (monthly) bars easy to hit.
            double barWidth = slot >= 4 ? slot * 0.75 : Math.Max(1, slot);
            Brush hover = dataBars ? DataHoverBrush : DevHoverBrush;
            Brush normal = dataBars ? DataBrush : DevBrush;
            for (int i = 0; i < n; i++)
            {
                int k = first + i;   // the offset on the whole axis
                Rectangle bar = null;
                if (counts[k] > 0)
                {
                    double h = counts[k] / yMax * ph;
                    bar = new Rectangle { Width = barWidth, Height = Math.Max(1, h), Fill = normal, IsHitTestVisible = false };
                    Add(bar, left + i * slot + (slot - barWidth) / 2, top + ph - h);
                }

                string tip = axis.At(k) + ": " + counts[k] + " " + itemPhrase;
                string more = extraTip?.Invoke(k);
                if (!string.IsNullOrEmpty(more)) tip += "\n" + more;
                tip += "\nClick: select this period (Shift: extend, Ctrl: add to the filter). Double-click: list the names.";

                var column = new Rectangle
                {
                    Width = Math.Max(1, slot),
                    Height = ph,
                    Fill = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    ToolTip = tip
                };
                if (bar != null)
                {
                    Rectangle b = bar;
                    column.MouseEnter += (o, e) => b.Fill = hover;
                    column.MouseLeave += (o, e) => b.Fill = normal;
                }
                column.MouseLeftButtonDown += (o, e) =>
                {
                    if (e.ClickCount != 2) return;
                    e.Handled = true;
                    BarDoubleClicked?.Invoke(k);
                };
                column.MouseLeftButtonUp += (o, e) => { e.Handled = true; BarClicked?.Invoke(k, Keyboard.Modifiers); };
                Add(column, left + i * slot, top);
            }

            DrawYears(left, top, ph, slot, n);
        }

        /// <summary>
        /// X axis: a tick and label where a new year starts (GekkoTime.super), thinned so labels do not overlap.
        /// One period per year (annual, undated): the label sits under the middle of the bar.
        /// </summary>
        /// <summary>
        /// The year labels under the bars. Annual: a tick and the year under the middle of its bar. Quarterly, monthly
        /// etc.: the ticks mark the year boundaries (between 2020q4 and 2021q1), and the year stands in the middle of
        /// its periods: | 2020q1 2020q2 2020q3 2020q4 | 2021q1 ... with "2020" centred under the first four. Every
        /// boundary gets a tick unless the years are very narrow; the years are labelled every yearStep years.
        /// </summary>
        void DrawYears(double left, double top, double ph, double slot, int n)
        {
            int firstYear = axis.At(first).super, lastYear = axis.At(first + n - 1).super;
            double periodsPerYear = Math.Max(1.0, n / (double)Math.Max(1, lastYear - firstYear + 1));
            bool onePerYear = n == lastYear - firstYear + 1;
            int yearStep = NiceInt((int)Math.Ceiling(44 / (slot * periodsPerYear)));

            if (onePerYear)
            {
                for (int k = 0; k < n; k++)
                {
                    int year = axis.At(first + k).super;
                    if (year % yearStep != 0) continue;
                    double x = Math.Round(left + k * slot + slot / 2) + 0.5;
                    AddTick(x, top + ph);
                    AddYearLabel(year, x, top + ph);
                }
                return;
            }

            // Sub-annual: the runs of periods of each year (the first and last may be part of a year).
            bool tickEveryYear = slot * periodsPerYear >= 5;
            int start = 0;
            while (start < n)
            {
                int year = axis.At(first + start).super;
                int end = start;
                while (end + 1 < n && axis.At(first + end + 1).super == year) end++;
                double x0 = left + start * slot, x1 = left + (end + 1) * slot;
                bool labelled = year % yearStep == 0;

                // The boundary before the year: not at the left edge when the year is cut there (it starts mid-year).
                bool startsYear = start > 0 || axis.At(first).sub == 1;
                if (startsYear && (tickEveryYear || labelled)) AddTick(Math.Round(x0) + 0.5, top + ph);

                // The boundary after the last year shown, if it ends there (the next period on the axis is a new year).
                if (end == n - 1 && first + n < axis.Length && axis.At(first + n).super != year && (tickEveryYear || labelled))
                    AddTick(Math.Round(x1) + 0.5, top + ph);

                if (labelled) AddYearLabel(year, (x0 + x1) / 2, top + ph);
                start = end + 1;
            }
        }

        void AddTick(double x, double y)
        {
            Children.Add(new Line { X1 = x, X2 = x, Y1 = y, Y2 = y + 4, Stroke = AxisBrush, StrokeThickness = 1 });
        }

        void AddYearLabel(int year, double centerX, double y)
        {
            Add(new TextBlock
            {
                Text = year.ToString(CultureInfo.InvariantCulture),
                FontSize = 11,
                Foreground = MutedBrush,
                Width = 50,
                TextAlignment = TextAlignment.Center
            }, centerX - 25, y + 5);
        }

        void AddCenteredText(string text, double fontSize, double left, double width, double centerY)
        {
            var info = new TextBlock
            {
                Text = text,
                FontSize = fontSize,
                Foreground = MutedBrush,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Width = Math.Max(20, width),
                IsHitTestVisible = false
            };
            info.Measure(new Size(info.Width, double.PositiveInfinity));
            Add(info, left, centerY - info.DesiredSize.Height / 2);
        }

        internal static double NiceStep(double raw)
        {
            double magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
            double f = raw / magnitude;
            double nice = f <= 1 ? 1 : f <= 2 ? 2 : f <= 5 ? 5 : 10;
            return nice * magnitude;
        }

        internal static int NiceInt(int k)
        {
            foreach (int c in new[] { 1, 2, 5, 10, 20, 25, 50, 100 })
                if (c >= k) return c;
            return k;
        }

        void Add(UIElement element, double left, double top)
        {
            SetLeft(element, left);
            SetTop(element, top);
            Children.Add(element);
        }
    }

    // =========================== ADORNER =========================================

    public sealed class InsertionLineAdorner : Adorner
    {
        static readonly Brush LineBrush = BankColors.FromRgb(0x1F, 0x4E, 0x79);
        static readonly Pen LinePen = CreatePen();

        bool visible;
        double y, x1, x2;

        public InsertionLineAdorner(UIElement adornedElement) : base(adornedElement)
        {
            IsHitTestVisible = false;
        }

        public void ShowLine(double lineY, double left, double right)
        {
            y = lineY;
            x1 = left;
            x2 = right;
            visible = true;
            InvalidateVisual();
        }

        public void HideLine()
        {
            if (!visible) return;
            visible = false;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (!visible || x2 - x1 < 16) return;
            dc.DrawLine(LinePen, new Point(x1, y), new Point(x2, y));

            var arrows = new StreamGeometry();
            using (StreamGeometryContext ctx = arrows.Open())
            {
                ctx.BeginFigure(new Point(x1, y - 5), true, true);
                ctx.LineTo(new Point(x1 + 6, y), true, false);
                ctx.LineTo(new Point(x1, y + 5), true, false);
                ctx.BeginFigure(new Point(x2, y - 5), true, true);
                ctx.LineTo(new Point(x2 - 6, y), true, false);
                ctx.LineTo(new Point(x2, y + 5), true, false);
            }
            arrows.Freeze();
            dc.DrawGeometry(LineBrush, null, arrows);
        }

        static Pen CreatePen()
        {
            var pen = new Pen(LineBrush, 2.5);
            pen.Freeze();
            return pen;
        }
    }
}
