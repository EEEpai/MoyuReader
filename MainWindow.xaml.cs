using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MoyuReader.Core;
using WF = System.Windows.Forms;

namespace MoyuReader;

/// <summary>
/// 主窗口（WPF 版，替代原 MainForm）。
/// 文字渲染：TextBlock + LineHeight + BlockLineHeight 精确支持 < 1.0 行间距；
/// 行-字符映射用 FormattedText 预排版（与 TextBlock 同一排版引擎，断行一致）。
/// </summary>
public partial class MainWindow : Window
{
    // ---------- Win32 ----------
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int WM_NCHITTEST = 0x0084;
    private const int HTCLIENT = 1;
    private const int HTCAPTION = 0x0002;
    private const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13,
                      HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000;
    private const int WM_GETMINMAXINFO = 0x0024;
    private const int WM_EXITSIZEMOVE = 0x0232;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize;
    }

    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int idx);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int idx, int val);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObj);

    // ---------- 状态 ----------
    private readonly AppConfig _cfg;
    private HotkeyManager _hk;
    private bool _hkGlobalOk;
    private bool _hidden;
    private bool _mouseThrough;
    private bool _hover;
    private bool _hoverDismissed;   // 本次移入红框已隐藏过，避免隐藏后立即重新显示
    private DateTime _hoverShowTime;
    private Rect _savedBounds;
    private bool _savedTopMost;

    private string _text = "";
    private string _bookPath = "";
    private List<Chapter> _chapters = new();
    private int _chapIdx = -1;
    private int _winStart, _winEnd;
    private const int SliceSize = 60000;
    private bool _tocGuard;

    // ---------- 排版（GDI 测量断行 + ListBox 虚拟化渲染；行高 = 字号 × 行间距） ----------
    private sealed class LineInfo
    {
        public string Text { get; set; }
        public int CharOffset { get; set; }
        public double Y { get; set; }
        public double LineHeight { get; set; }
    }
    private readonly List<LineInfo> _lines = new();
    private string _sliceText = "";
    private double _readerWidth;    // 文本可用宽度（视口 - 内边距）
    private double _lineHeight;     // fontSize * lineSpacing
    private double _pixelsPerDip = 1.0;
    private Typeface _typeface;

    // ---------- ListBox 内部虚拟化滚动器 ----------
    private ScrollViewer _scroller;
    private double ScrollOffset => _scroller?.VerticalOffset ?? 0;
    private void ScrollTo(double v) => _scroller?.ScrollToVerticalOffset(v);
    private double ScrollableH => _scroller?.ScrollableHeight ?? 0;
    private double ViewportH => _scroller?.ViewportHeight ?? 0;

    private static T FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) return t;
            var found = FindVisualChild<T>(child);
            if (found != null) return found;
        }
        return null;
    }

    // ---------- 控件 ----------
    private WF.NotifyIcon _tray;
    private SettingsWindow _settings;
    private Window _help;
    private readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly DispatcherTimer _flashTimer = new() { Interval = TimeSpan.FromMilliseconds(260) };

    // ---------- 自绘滚动指示条 ----------
    private readonly DispatcherTimer _hintFade = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private DateTime _lastHintPoke = DateTime.MinValue;
    private double _hintAlpha;
    private double _tocWidth = 190;

    public AppConfig Config => _cfg;

    public MainWindow()
    {
        InitializeComponent();
        _cfg = AppConfig.Load();
        RestoreWindowBounds();   // 恢复上次保存的窗口位置/大小（须在 Show 前）

        BuildMenu();
        _hoverTimer.Tick += (_, _) => HoverTick();
        _flashTimer.Tick += (_, _) => { _flashTimer.Stop(); if (!_hidden && !IsVisible) Show(); };
        _hintFade.Tick += (_, _) => HintStep();
        SizeChanged += (_, _) => UpdateCompactVisibility();

        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    // ==================== 生命周期 ====================
    /// <summary>恢复窗口位置/大小：无边框窗口由 config 决定初始尺寸，越出屏幕则居中。</summary>
    private void RestoreWindowBounds()
    {
        var work = SystemParameters.WorkArea;
        double w = Math.Max(_cfg.WinW, 40);
        double h = Math.Max(_cfg.WinH, 24);
        double x = _cfg.WinX, y = _cfg.WinY;
        if (x < work.Left - w + 60 || x > work.Right - 60 || y < work.Top - 20 || y > work.Bottom - 60)
        {
            x = work.Left + (work.Width - w) / 2;
            y = work.Top + (work.Height - h) / 2;
        }
        Left = x; Top = y;
        Width = w; Height = h;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        EnsureTypeface();
        _readerWidth = ReaderLines.ActualWidth - 16;   // 每行 TextBlock 左右 Padding 各 8

        ApplyLineMetrics();
        ApplyAppearance();
        ApplyWindowOptions();
        ApplyIcon();

        // ListBox 内部 ScrollViewer 在模板应用后可用，延迟获取并挂滚动事件
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _scroller = FindVisualChild<ScrollViewer>(ReaderLines);
            if (_scroller != null) _scroller.ScrollChanged += ReaderScroll_ScrollChanged;
        }));

        var helper = new WindowInteropHelper(this);
        _hk = new HotkeyManager(helper.Handle);
        ApplyHotkeys(silent: true);
        HwndSource.FromHwnd(helper.Handle).AddHook(WndProc);

        _hoverTimer.Start();
        if (!string.IsNullOrEmpty(_cfg.LastBook) && File.Exists(_cfg.LastBook))
            Dispatcher.BeginInvoke(new Action(() => LoadBook(_cfg.LastBook)));
    }

    private void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        SaveProgress();
        var rb = WindowState == WindowState.Normal
            ? new Rect(Left, Top, ActualWidth, ActualHeight)
            : RestoreBounds;
        _cfg.WinX = (int)Math.Round(rb.X);
        _cfg.WinY = (int)Math.Round(rb.Y);
        _cfg.WinW = (int)Math.Round(rb.Width);
        _cfg.WinH = (int)Math.Round(rb.Height);
        _cfg.Save();
        _hoverTimer.Stop();
        _flashTimer.Stop();
        _hintFade.Stop();
        _hk?.Dispose();
        _hk = null;
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
    }

    // ==================== WndProc：无边框缩放 / 全局热键 ====================
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_GETMINMAXINFO)
        {
            var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            mmi.ptMinTrackSize = new POINT { x = 1, y = 1 };
            Marshal.StructureToPtr(mmi, lParam, true);
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == WM_EXITSIZEMOVE)
        {
            // 缩放/移动结束：立即保存窗口位置与大小，避免异常退出（未走 OnClosing）丢失
            _cfg.WinX = (int)Math.Round(Left);
            _cfg.WinY = (int)Math.Round(Top);
            _cfg.WinW = (int)Math.Round(ActualWidth);
            _cfg.WinH = (int)Math.Round(ActualHeight);
            _cfg.Save();
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == WM_NCHITTEST && _cfg.Borderless && !_mouseThrough)
        {
            int absX = unchecked((short)(long)lParam);
            int absY = unchecked((short)((long)lParam >> 16));
            var clientPt = PointFromScreen(new System.Windows.Point(absX, absY));
            int ht = HitTestEdge(clientPt);
            if (ht != HTCLIENT)
            {
                handled = true;
                return (IntPtr)ht;
            }
            // HTCLIENT：交给 WPF 处理
            handled = false;
            return IntPtr.Zero;
        }

        if (msg == HotkeyManager.WM_HOTKEY)
        {
            HandleHotkey(wParam.ToInt32());
            handled = true;
            return IntPtr.Zero;
        }

        return IntPtr.Zero;
    }

    /// <summary>无边框模式边缘命中测试：6px 边、12px 角。</summary>
    private int HitTestEdge(System.Windows.Point p)
    {
        const double g = 6, c = 12;
        double w = ActualWidth, h = ActualHeight;
        if (p.X < c && p.Y < c) return HTTOPLEFT;
        if (p.X >= w - c && p.Y < c) return HTTOPRIGHT;
        if (p.X < c && p.Y >= h - c) return HTBOTTOMLEFT;
        if (p.X >= w - c && p.Y >= h - c) return HTBOTTOMRIGHT;
        if (p.Y < g) return HTTOP;
        if (p.Y >= h - g) return HTBOTTOM;
        if (p.X < g) return HTLEFT;
        if (p.X >= w - g) return HTRIGHT;
        return HTCLIENT;
    }

    private void HandleHotkey(int id)
    {
        switch (id)
        {
            case HotkeyManager.ID_OPEN: if (_hidden) ShowWindowBack(); OpenFile(); break;
            case HotkeyManager.ID_NEXT: if (!_hidden) NextPage(); break;
            case HotkeyManager.ID_PREV: if (!_hidden) PrevPage(); break;
            case HotkeyManager.ID_HIDE: HideWindow(); break;
            case HotkeyManager.ID_SHOW: ShowWindowBack(); break;
            case HotkeyManager.ID_TOC: if (!_hidden) ToggleToc(); break;
            case HotkeyManager.ID_JUMP: if (!_hidden) JumpToPercent(); break;
            case HotkeyManager.ID_FLASH: FlashOnce(); break;
            case HotkeyManager.ID_SET: if (!_hidden) OpenSettings(); break;
            case HotkeyManager.ID_HELP: if (!_hidden) ShowHelp(); break;
            case HotkeyManager.ID_MOUSE: if (_mouseThrough) ToggleMouseThrough(); break;
        }
    }

    // ==================== 右键菜单（只保留功能操作，选项全部移入设置面板） ====================
    private void BuildMenu()
    {
        var menu = new ContextMenu();

        var miOpen = new MenuItem { Header = "打开 TXT…\tCtrl+O" };
        miOpen.Click += (_, _) => OpenFile();
        var miToc = new MenuItem { Header = "章节目录" };
        miToc.Click += (_, _) => ToggleToc();
        var miJump = new MenuItem { Header = "跳转到百分比…" };
        miJump.Click += (_, _) => JumpToPercent();
        var miHide = new MenuItem { Header = "隐藏窗口" };
        miHide.Click += (_, _) => HideWindow();
        var miFlash = new MenuItem { Header = "窗口闪烁" };
        miFlash.Click += (_, _) => FlashOnce();
        var miHelp = new MenuItem { Header = "快捷键表\tF1" };
        miHelp.Click += (_, _) => ShowHelp();
        var miSettings = new MenuItem { Header = "设置…" };
        miSettings.Click += (_, _) => OpenSettings();
        var miExit = new MenuItem { Header = "退出" };
        miExit.Click += (_, _) => Close();

        menu.Items.Add(miOpen);
        menu.Items.Add(miToc);
        menu.Items.Add(miJump);
        menu.Items.Add(new Separator());
        menu.Items.Add(miHide);
        menu.Items.Add(miFlash);
        menu.Items.Add(new Separator());
        menu.Items.Add(miHelp);
        menu.Items.Add(miSettings);
        menu.Items.Add(miExit);
        ContextMenu = menu;
    }

    // ==================== 键盘 ====================
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (!_hkGlobalOk)
        {
            int mod = 0;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) mod |= 1;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) mod |= 2;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) mod |= 4;
            int vk = key == Key.None ? 0 : KeyInterop.VirtualKeyFromKey(key);

            if (MatchHk(mod, vk, _cfg.HkOpenMod, _cfg.HkOpenKey)) { OpenFile(); e.Handled = true; return; }
            if (MatchHk(mod, vk, _cfg.HkNextMod, _cfg.HkNextKey)) { NextPage(); e.Handled = true; return; }
            if (MatchHk(mod, vk, _cfg.HkPrevMod, _cfg.HkPrevKey)) { PrevPage(); e.Handled = true; return; }
            if (MatchHk(mod, vk, _cfg.HkHideMod, _cfg.HkHideKey)) { HideWindow(); e.Handled = true; return; }
            if (MatchHk(mod, vk, _cfg.HkTocMod, _cfg.HkTocKey)) { ToggleToc(); e.Handled = true; return; }
            if (MatchHk(mod, vk, _cfg.HkJumpMod, _cfg.HkJumpKey)) { JumpToPercent(); e.Handled = true; return; }
            if (MatchHk(mod, vk, _cfg.HkFlashMod, _cfg.HkFlashKey)) { FlashOnce(); e.Handled = true; return; }
            if (MatchHk(mod, vk, _cfg.HkSetMod, _cfg.HkSetKey)) { OpenSettings(); e.Handled = true; return; }
            if (MatchHk(mod, vk, _cfg.HkHelpMod, _cfg.HkHelpKey)) { ShowHelp(); e.Handled = true; return; }
        }

        if (Keyboard.Modifiers == ModifierKeys.Control && key == Key.O) { OpenFile(); e.Handled = true; return; }
        if (key == Key.F1) { ShowHelp(); e.Handled = true; return; }

        switch (key)
        {
            case Key.PageDown:
            case Key.Right:
            case Key.Space: NextPage(); e.Handled = true; return;
            case Key.PageUp:
            case Key.Left: PrevPage(); e.Handled = true; return;
            case Key.Down: HideWindow(); e.Handled = true; return;
            case Key.Up:
                ScrollTo(ScrollOffset - 1);
                PokeHint(); e.Handled = true; return;
        }
    }

    private static bool MatchHk(int mod, int vk, int needMod, int needKey) => mod == needMod && vk == needKey;

    // ==================== 滚轮（Window 级统一处理） ====================
    /// <summary>
    /// 滚轮统一挂在 Window 上：鼠标在窗口内任意位置（含边缘、状态栏）滚动都作用于阅读区。
    /// 鼠标在章节目录上时让目录自行滚动；Ctrl+滚轮调字号；到顶/到底切换章节。
    /// </summary>
    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        // 鼠标在章节目录上 → 不拦截，让 ListBox 自己滚动
        if (TocList.Visibility == Visibility.Visible &&
            new Rect(0, 0, TocList.ActualWidth, TocList.ActualHeight).Contains(e.GetPosition(TocList)))
            return;

        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            SetFontSize(_cfg.FontSize + (e.Delta > 0 ? 1 : -1));
            _settings?.SyncFontSize();
            e.Handled = true;
            return;
        }
        if (_cfg.WheelPageScroll)
        {
            if (e.Delta < 0) NextPage(); else if (e.Delta > 0) PrevPage();
            e.Handled = true;
            return;
        }

        // 连续滚动：每格滚 3 行；已在顶部/底部则切换章节
        double scrollable = ScrollableH;
        if (e.Delta < 0)
        {
            if (ScrollOffset >= scrollable - 1) NextChunk();
            else ScrollTo(Math.Min(ScrollOffset + 3, scrollable));   // 每格 3 行（逻辑单位）
        }
        else
        {
            if (ScrollOffset <= 0.001) PrevChunk();
            else ScrollTo(Math.Max(ScrollOffset - 3, 0));
        }
        PokeHint();
        e.Handled = true;
    }

    /// <summary>
    /// 鼠标移入窗口即激活。
    /// 原因：WM_MOUSEWHEEL（滚轮）只发给拥有键盘焦点的窗口；悬浮/透明模式下用户
    /// 通常不点击直接滚动，若不激活则滚轮消息会发给其他应用，表现为"滚动没反应"。
    /// </summary>
    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        if (!IsActive) Activate();
    }

    // ==================== 拖拽窗口 ====================
    private void DragWindow()
    {
        if (WindowState == WindowState.Normal)
        {
            ReleaseCapture();
            SendMessage(new WindowInteropHelper(this).Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        }
    }

    private void ReaderText_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && _cfg.Borderless) DragWindow();
    }

    private void StatusBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && _cfg.Borderless) DragWindow();
    }

    // ==================== 拖拽打开文件 ====================
    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (files is { Length: > 0 }) LoadBook(files[0]);
        }
    }

    // ==================== 翻页 ====================
    private bool AtBottom() => ScrollOffset >= ScrollableH - 1;
    private bool AtTop() => ScrollOffset <= 0.001;

    // 逻辑滚动下 VerticalOffset 常带"顶部半行"的像素偏移，且一屏行数多为小数；
    // 直接 "offset + 页行数" 会把半行误差累积到取整边界，偶发吞掉底下一行。
    // 下一页取 floor()、上一页取 ceiling()，统一看作"按整数行移动"，避免丢行。
    public void NextPage()
    {
        if (_text.Length == 0) return;
        if (AtBottom()) NextChunk();
        else { ScrollTo(Math.Floor(ScrollOffset + LinesPerPage())); PokeHint(); }
    }

    public void PrevPage()
    {
        if (_text.Length == 0) return;
        if (AtTop()) PrevChunk();
        else { ScrollTo(Math.Ceiling(ScrollOffset - LinesPerPage())); PokeHint(); }
    }

    /// <summary>
    /// 一屏可见行数（翻页逻辑单位 = 行数）。
    /// 注意：ListBox 为 CanContentScroll=True 的逻辑滚动时，ScrollViewer.ViewportHeight
    /// 返回的是"可见行数"（逻辑单位）而非像素，不能除以像素行高。
    /// 这里用 ListBox 像素高度 ÷ 像素行高计算，保证翻一屏 = 滚动一屏行数。
    /// </summary>
    private double LinesPerPage() => Math.Max(1, ReaderLines.ActualHeight / _lineHeight);

    private void NextChunk()
    {
        if (_chapIdx < 0) return;
        var ch = _chapters[_chapIdx];
        if (_winEnd < ch.End) ShowAt(_winEnd, ScrollMode.Top);
        else if (_chapIdx + 1 < _chapters.Count) ShowAt(_chapters[_chapIdx + 1].Start, ScrollMode.Top);
    }

    private void PrevChunk()
    {
        if (_chapIdx < 0) return;
        var ch = _chapters[_chapIdx];
        if (_winStart > ch.Start) ShowAt(_winStart - 1, ScrollMode.Bottom);
        else if (_chapIdx > 0) ShowAt(_chapters[_chapIdx - 1].End - 1, ScrollMode.Bottom);
    }

    // ==================== 加载 / 渲染 ====================
    private enum ScrollMode { Top, Bottom, Offset }

    public void OpenFile()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
            Title = "打开"
        };
        if (dlg.ShowDialog(this) == true) LoadBook(dlg.FileName);
    }

    public void LoadBook(string path)
    {
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            SaveProgress();

            string raw = TextLoader.Load(path);
            _text = raw.Replace("\r\n", "\n").Replace('\r', '\n');
            _bookPath = path;
            _chapters = ChapterParser.Parse(_text);
            _cfg.LastBook = path;

            _tocGuard = true;
            TocList.Items.Clear();
            foreach (var c in _chapters) TocList.Items.Add(c);
            _tocGuard = false;

            int offset = _cfg.Progress.TryGetValue(path, out int p) ? Math.Clamp(p, 0, Math.Max(_text.Length - 1, 0)) : 0;
            _chapIdx = -1;
            ShowAt(offset, offset == 0 ? ScrollMode.Top : ScrollMode.Offset);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "打开失败：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { Mouse.OverrideCursor = null; }
    }

    /// <summary>按字符偏移定位：找章节 → 找切片窗口 → 渲染。</summary>
    private void ShowAt(int offset, ScrollMode mode)
    {
        if (_text.Length == 0 || _chapters.Count == 0) return;
        offset = Math.Clamp(offset, 0, Math.Max(_text.Length - 1, 0));

        int idx = FindChapter(offset);
        var ch = _chapters[idx];
        int rel = offset - ch.Start;
        int ws = ch.Start + rel / SliceSize * SliceSize;
        int we = Math.Min(ws + SliceSize, ch.End);

        if (idx != _chapIdx || ws != _winStart || we != _winEnd)
        {
            _chapIdx = idx; _winStart = ws; _winEnd = we;
            _sliceText = _text.Substring(ws, we - ws);
            _tocGuard = true;
            TocList.SelectedIndex = idx;
            _tocGuard = false;
            // 异步排版：大文本二分测量耗时，避免阻塞 UI 线程
            RequestRender(mode, offset - ws);
        }
        else
        {
            switch (mode)
            {
                case ScrollMode.Top: ScrollTo(0); break;
                case ScrollMode.Bottom: ScrollTo(9999999); break;
                case ScrollMode.Offset: ScrollToChar(offset - ws); break;
            }
            UpdateStatus();
        }
    }

    private int FindChapter(int offset)
    {
        int lo = 0, hi = _chapters.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (_chapters[mid].Start <= offset) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    private int CurrentOffset()
    {
        if (_text.Length == 0 || _chapIdx < 0) return 0;
        return Math.Clamp(_winStart + GetVisibleCharOffset(), 0, _text.Length - 1);
    }

    private void SaveProgress()
    {
        if (string.IsNullOrEmpty(_bookPath)) return;
        _cfg.Progress[_bookPath] = CurrentOffset();
    }

    private void UpdateStatus()
    {
        if (_chapIdx < 0 || _text.Length == 0)
        {
            ChapterLabel.Text = "右键菜单 / Ctrl+O / 拖入文件 打开 TXT，F1 查看快捷键";
            PercentLabel.Text = "";
            return;
        }
        double pct = (CurrentOffset() + 1) * 100.0 / _text.Length;
        ChapterLabel.Text = _chapters[_chapIdx].Title;
        PercentLabel.Text = pct.ToString("0.0") + "%";
    }

    // ==================== 文字渲染（核心改造点） ====================
    private void EnsureTypeface()
    {
        try
        {
            _typeface = new Typeface(new FontFamily(_cfg.FontFamily), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        }
        catch
        {
            _typeface = new Typeface(new FontFamily("微软雅黑"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        }
    }

    private void ApplyLineMetrics()
    {
        _lineHeight = GetBaseLineHeight() * _cfg.LineSpacing;   // 行高 = 文字实际高 × 行间距
        ReaderLines.FontSize = _cfg.FontSize;
        ReaderLines.FontFamily = _typeface.FontFamily;
    }

    /// <summary>文字实际渲染高度（GDI 测量，作为行高基准，消除行内空隙）。</summary>
    private double GetBaseLineHeight()
    {
        try
        {
            using var font = new System.Drawing.Font(_typeface.FontFamily.Source,
                (float)(_cfg.FontSize * _pixelsPerDip), System.Drawing.GraphicsUnit.Pixel);
            int h = System.Windows.Forms.TextRenderer.MeasureText("测试文字gy", font,
                new System.Drawing.Size(int.MaxValue, int.MaxValue),
                System.Windows.Forms.TextFormatFlags.SingleLine | System.Windows.Forms.TextFormatFlags.NoPadding).Height;
            return Math.Max(1, h / _pixelsPerDip);
        }
        catch { return _cfg.FontSize; }
    }

    /// <summary>
    /// 二分法排版（后台线程）+ 虚拟化渲染。
    /// 排版结果作为 ItemsControl.ItemsSource，VirtualizingStackPanel 只实例化可见行，
    /// 章节跳转不重建任何可视化元素，几万行滚动也流畅。
    /// </summary>
    private int _renderVersion;

    private void RequestRender(ScrollMode? mode = null, int? relOffset = null)
    {
        if (_sliceText.Length == 0)
        {
            _lines.Clear();
            ReaderLines.ItemsSource = null;
            return;
        }
        int version = ++_renderVersion;
        string text = _sliceText;
        double width = _readerWidth;
        double em = _cfg.FontSize;
        string fontSource = _typeface.FontFamily.Source;
        double ppd = _pixelsPerDip;
        double spacing = _cfg.LineSpacing;

        Task.Run(() => LayoutLines(text, width, em, fontSource, ppd, spacing))
            .ContinueWith(t => ApplyRenderResult(t, version, mode, relOffset),
                TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void ApplyRenderResult(Task<List<LineInfo>> t, int version, ScrollMode? mode, int? relOffset)
    {
        if (version != _renderVersion) return;   // 已有更新的排版请求，本次结果过期丢弃

        List<LineInfo> lines;
        if (t.IsFaulted)
        {
            // 后台排版异常（罕见，如文本引擎线程问题）：回退主线程同步排版
            lines = LayoutLines(_sliceText, _readerWidth, _cfg.FontSize,
                _typeface.FontFamily.Source, _pixelsPerDip, _cfg.LineSpacing);
        }
        else lines = t.Result;

        _lines.Clear();
        _lines.AddRange(lines);

        // 延迟到当前布局 pass 完成后更新 ItemsSource：
        // 直接在布局期间（如打开目录触发列宽变化）替换 ItemsSource 会与虚拟化面板
        // 的容器状态冲突，抛 "ItemsControl is inconsistent with its items source"。
        // 先置 null 再赋值，强制 ItemsControl 完整重建容器。
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (version != _renderVersion) return;   // 期间已有更新的排版请求则丢弃
            ReaderLines.ItemsSource = null;
            ReaderLines.ItemsSource = _lines;

            if (mode == ScrollMode.Top) ScrollTo(0);
            else if (mode == ScrollMode.Bottom) ScrollTo(9999999);
            else if (mode == ScrollMode.Offset && relOffset.HasValue) ScrollToChar(relOffset.Value);

            UpdateStatus();
        }));
    }

    /// <summary>
    /// 后台线程排版：GDI TextRenderer 测量（比 FormattedText 快 5-10 倍，接近记事本秒开）。
    /// 渲染用逐行 NoWrap TextBlock，断行由我们决定，因此 GDI 测量与渲染完全一致。
    /// </summary>
    private static List<LineInfo> LayoutLines(string text, double width, double em,
        string fontSource, double ppd, double spacing)
    {
        var result = new List<LineInfo>();
        if (text.Length == 0 || width <= 0) return result;
        using var font = new System.Drawing.Font(fontSource, (float)(em * ppd), System.Drawing.GraphicsUnit.Pixel);
        // 以文字实际渲染高度为行高基准（而非字号），消除行内空隙/"行间空白行"
        int renderHPx = System.Windows.Forms.TextRenderer.MeasureText("测试文字gy", font,
            new System.Drawing.Size(int.MaxValue, int.MaxValue),
            System.Windows.Forms.TextFormatFlags.SingleLine | System.Windows.Forms.TextFormatFlags.NoPadding).Height;
        double lineH = Math.Max(1, renderHPx / ppd * spacing);
        var paragraphs = text.Split('\n');
        int charOff = 0;
        double y = 0;
        for (int p = 0; p < paragraphs.Length; p++)
        {
            var para = paragraphs[p];
            if (para.Length == 0)
            {
                charOff++;   // 跳过空行：完全去掉段落间空行，段落直接接续
                continue;
            }
            int idx = 0;
            while (idx < para.Length)
            {
                int lo = 1, hi = para.Length - idx;
                while (lo < hi)
                {
                    int mid = (lo + hi + 1) / 2;
                    int wPx = System.Windows.Forms.TextRenderer.MeasureText(para.Substring(idx, mid), font,
                        new System.Drawing.Size(int.MaxValue, int.MaxValue),
                        System.Windows.Forms.TextFormatFlags.SingleLine | System.Windows.Forms.TextFormatFlags.NoPadding).Width;
                    if (wPx / ppd <= width - 2) lo = mid; else hi = mid - 1;   // 留 2px 余量防渲染截断
                }
                result.Add(new LineInfo { Text = para.Substring(idx, lo), CharOffset = charOff, Y = y, LineHeight = lineH });
                y += lineH;
                idx += lo;
                charOff += lo;
            }
            charOff++; // \n
        }
        return result;
    }

    private void ScrollToTop() => ScrollTo(0);
    private void ScrollToBottom() => ScrollTo(9999999);

    /// <summary>根据字符偏移滚动到对应行（该行置顶）。</summary>
    private void ScrollToChar(int charOffset)
    {
        if (_lines.Count == 0) return;
        if (_lines[^1].CharOffset < charOffset) { ScrollToBottom(); return; }
        int lo = 0, hi = _lines.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (_lines[mid].CharOffset >= charOffset) hi = mid; else lo = mid + 1;
        }
        ScrollTo(lo);   // 虚拟化：逻辑单位 = 行索引
    }

    /// <summary>根据滚动位置估算当前可见字符偏移（行映射二分）。</summary>
    private int GetVisibleCharOffset()
    {
        if (_lines.Count == 0) return 0;
        int idx = (int)Math.Floor(ScrollOffset);   // 虚拟化：逻辑单位 = 行索引
        idx = Math.Clamp(idx, 0, _lines.Count - 1);
        return _lines[idx].CharOffset;
    }

    // ==================== 目录 / 状态栏可见性 ====================
    private void Toc_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_tocGuard || TocList.SelectedIndex < 0) return;
        ShowAt(_chapters[TocList.SelectedIndex].Start, ScrollMode.Top);
    }

    private void TocSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        _tocWidth = Math.Max(40, TocColumn.ActualWidth);
    }

    private void ToggleToc()
    {
        if (_cfg.ShowToc) _tocWidth = Math.Max(40, TocColumn.ActualWidth);
        _cfg.ShowToc = !_cfg.ShowToc;
        ApplyTocVisibility();
    }

    private void ApplyTocVisibility()
    {
        bool toc = _cfg.ShowToc && ActualWidth >= 220;
        TocList.Visibility = toc ? Visibility.Visible : Visibility.Collapsed;
        TocSplitter.Visibility = toc ? Visibility.Visible : Visibility.Collapsed;
        TocColumn.Width = toc ? new GridLength(_tocWidth) : new GridLength(0);
    }

    private void UpdateCompactVisibility()
    {
        if (_cfg == null) return;
        bool tooShort = ActualHeight < 56;
        bool tooNarrow = ActualWidth < 220;
        bool status = _cfg.ShowStatusBar && !tooShort;
        StatusBar.Visibility = status ? Visibility.Visible : Visibility.Collapsed;
        if (!tooNarrow) ApplyTocVisibility();
    }

    private void JumpToPercent()
    {
        if (_text.Length == 0) return;
        double current = (CurrentOffset() + 1) * 100.0 / _text.Length;
        var dlg = new Window
        {
            Title = "跳转", WindowStyle = WindowStyle.ToolWindow,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this,
            ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize, Topmost = Topmost,
            Width = 230, SizeToContent = SizeToContent.Height
        };
        var panel = new StackPanel { Margin = new Thickness(12) };
        var row = new DockPanel();
        var num = new System.Windows.Controls.TextBox
        {
            Text = current.ToString("0.0"), Width = 130, VerticalContentAlignment = VerticalAlignment.Center
        };
        var lb = new TextBlock { Text = "%", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(num); row.Children.Add(lb);
        DockPanel.SetDock(num, Dock.Left);
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        var ok = new Button { Content = "跳转", Width = 95, IsDefault = true };
        var cancel = new Button { Content = "取消", Width = 95, Margin = new Thickness(10, 0, 0, 0), IsCancel = true };
        btns.Children.Add(ok); btns.Children.Add(cancel);
        panel.Children.Add(row); panel.Children.Add(btns);
        dlg.Content = panel;
        num.Focus();

        bool done = false;
        ok.Click += (_, _) => { if (double.TryParse(num.Text.Trim(), out double pct) && pct >= 0 && pct <= 100) { dlg.DialogResult = true; done = true; } };
        if (dlg.ShowDialog() == true && done)
        {
            double pct = double.Parse(num.Text.Trim());
            ShowAt((int)(pct / 100.0 * (_text.Length - 1)), ScrollMode.Offset);
        }
    }

    // ==================== 外观 / 窗口选项 ====================
    private static Color Blend(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static Color ParseMediaColor(string hex, Color fallback)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch { return fallback; }
    }

    public void ApplyAppearance()
    {
        string oldFontSource = _typeface?.FontFamily.Source;
        EnsureTypeface();   // 重新创建 Typeface，使字体修改立即生效

        var back = ParseMediaColor(_cfg.BackColor, Color.FromRgb(0xFF, 0xFF, 0xFF));
        var fore = ParseMediaColor(_cfg.ForeColor, Color.FromRgb(0x1A, 0x1A, 0x1A));
        bool trans = _cfg.TransparentBack;

        // 透明背景：用 alpha=1 的近乎透明画刷（而非 alpha=0 纯透明）。
        // WPF 分层窗口（AllowsTransparency）对完全透明像素做 per-pixel 命中测试，
        // 点击会穿透到底层窗口；alpha=1 视觉上完全透明，但窗口整面可接收鼠标。
        var vis = trans
            ? (Brush)new SolidColorBrush(Color.FromArgb(1, 0xFF, 0xFF, 0xFF))
            : new SolidColorBrush(back);
        Background = vis;
        ContentGrid.Background = vis;
        ReaderLines.Background = vis;
        TocList.Background = vis;
        StatusBar.Background = vis;

        ReaderLines.Foreground = new SolidColorBrush(fore);
        TocList.Foreground = new SolidColorBrush(trans ? fore : Blend(fore, back, 0.25));
        var dim = trans ? fore : Blend(fore, back, 0.45);
        ChapterLabel.Foreground = new SolidColorBrush(dim);
        PercentLabel.Foreground = new SolidColorBrush(dim);
        ScrollHintThumb.Background = new SolidColorBrush(trans ? fore : Blend(fore, back, 0.2));

        double prevLineH = _lineHeight;
        ApplyLineMetrics();
        // 字号/行间距/字体变化时需重新排版（换行宽度依赖字体）
        bool fontChanged = _typeface.FontFamily.Source != oldFontSource;
        if (Math.Abs(_lineHeight - prevLineH) > 0.001 || fontChanged) RequestRender();

        Opacity = Math.Clamp(_cfg.Opacity, 0.2, 1.0);
        Title = _cfg.FakeTitle;
        if (_tray != null) _tray.Text = _cfg.FakeTitle;
    }

    public void SetFontSize(int size)
    {
        _cfg.FontSize = Math.Clamp(size, 8, 96);
        EnsureTypeface();
        ApplyLineMetrics();
        RequestRender();
    }

    public void SetLineSpacing(double multiple)
    {
        _cfg.LineSpacing = Math.Clamp(multiple, 0.5, 3.0);
        ApplyLineMetrics();
        RequestRender();
    }

    public void ApplyWindowOptions()
    {
        Topmost = _cfg.TopMost;
        ShowInTaskbar = _cfg.ShowInTaskbar;
        Title = _cfg.FakeTitle;
        ApplyTocVisibility();
        UpdateCompactVisibility();
    }

    // ==================== 热键 ====================
    public string ApplyHotkeys(bool silent = false)
    {
        if (_hk == null) return null;
        var fail = new List<string>();
        void Reg(int id, string name, int mod, int key)
        {
            if (!_hk.Register(id, mod, key))
                fail.Add(name + " " + HotkeyManager.Describe(mod, key));
        }
        Reg(HotkeyManager.ID_OPEN, "打开文件", _cfg.HkOpenMod, _cfg.HkOpenKey);
        Reg(HotkeyManager.ID_NEXT, "下一页", _cfg.HkNextMod, _cfg.HkNextKey);
        Reg(HotkeyManager.ID_PREV, "上一页", _cfg.HkPrevMod, _cfg.HkPrevKey);
        Reg(HotkeyManager.ID_HIDE, "隐藏窗口", _cfg.HkHideMod, _cfg.HkHideKey);
        Reg(HotkeyManager.ID_SHOW, "显示窗口", _cfg.HkShowMod, _cfg.HkShowKey);
        Reg(HotkeyManager.ID_TOC, "显示目录", _cfg.HkTocMod, _cfg.HkTocKey);
        Reg(HotkeyManager.ID_JUMP, "跳转页码", _cfg.HkJumpMod, _cfg.HkJumpKey);
        Reg(HotkeyManager.ID_FLASH, "窗口闪烁", _cfg.HkFlashMod, _cfg.HkFlashKey);
        Reg(HotkeyManager.ID_SET, "设置", _cfg.HkSetMod, _cfg.HkSetKey);
        Reg(HotkeyManager.ID_HELP, "显示帮助", _cfg.HkHelpMod, _cfg.HkHelpKey);

        _hkGlobalOk = fail.Count == 0;
        string msg = _hkGlobalOk ? null :
            "以下全局热键注册失败（可能被占用或 NumLock 未开启），已降级为窗口内热键：\n" + string.Join("\n", fail);
        if (msg != null && !silent)
            MessageBox.Show(this, msg, "热键", MessageBoxButton.OK, MessageBoxImage.Warning);
        return msg;
    }

    // ==================== 隐藏 / 显示 / 闪烁 ====================
    public void HideWindow()
    {
        if (_hidden) return;
        _savedBounds = new Rect(Left, Top, ActualWidth, ActualHeight);
        _savedTopMost = Topmost;
        SaveProgress();
        _cfg.Save();
        Hide();
        _hidden = true;
        if (!_hkGlobalOk)
        {
            _tray = new WF.NotifyIcon { Text = _cfg.FakeTitle, Visible = true };
            ApplyIcon();
            _tray.DoubleClick += (_, _) => ShowWindowBack();
        }
    }

    public void ShowWindowBack()
    {
        if (!_hidden) return;
        _hidden = false;
        Left = _savedBounds.X; Top = _savedBounds.Y;
        Width = _savedBounds.Width; Height = _savedBounds.Height;
        Topmost = _savedTopMost;
        Show();
        Activate();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
    }

    public void FlashOnce()
    {
        if (_hidden || _flashTimer.IsEnabled) return;
        Hide();
        _flashTimer.Start();
    }

    // ==================== 鼠标穿透 ====================
    public bool MouseThrough => _mouseThrough;

    public void ToggleMouseThrough()
    {
        if (!_mouseThrough)
        {
            if (_hk == null || !_hk.Register(HotkeyManager.ID_MOUSE, 3, (int)WF.Keys.M))
            {
                MessageBox.Show(this, "无法注册 Ctrl+Alt+M（关闭穿透的热键被占用），已取消开启穿透。",
                    "鼠标穿透", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _mouseThrough = true;
            if (Opacity > 0.85) Opacity = 0.7;
            ApplyThroughStyle(true);
        }
        else
        {
            _mouseThrough = false;
            _hk?.Unregister(HotkeyManager.ID_MOUSE);
            ApplyThroughStyle(false);
            Opacity = Math.Clamp(_cfg.Opacity, 0.2, 1.0);
        }
    }

    private void ApplyThroughStyle(bool on)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        ex = on ? ex | WS_EX_TRANSPARENT | WS_EX_LAYERED : ex & ~WS_EX_TRANSPARENT;
        SetWindowLong(hwnd, GWL_EXSTYLE, ex);
    }

    // ==================== 悬停红框 / 闪烁 ====================
    private void HoverTick()
    {
        bool over = _cfg.Borderless && _cfg.HoverBorder && IsVisible && !_mouseThrough
                    && new Rect(0, 0, ActualWidth, ActualHeight).Contains(Mouse.GetPosition(this));
        if (over)
        {
            if (_hover)
            {
                // 显示中：0.5 秒后自动隐藏（鼠标仍在窗口内也不再显示）
                if ((DateTime.Now - _hoverShowTime).TotalMilliseconds > 500)
                {
                    _hover = false;
                    _hoverDismissed = true;
                    HoverBorder.Visibility = Visibility.Collapsed;
                }
            }
            else if (!_hoverDismissed)
            {
                // 首次移入：显示红框提示窗口位置
                _hover = true;
                _hoverShowTime = DateTime.Now;
                HoverBorder.Visibility = Visibility.Visible;
            }
        }
        else
        {
            // 移出窗口：立即隐藏，并重置状态使下次移入可再次提示
            _hover = false;
            _hoverDismissed = false;
            HoverBorder.Visibility = Visibility.Collapsed;
        }
    }

    // ==================== 图标（任务栏 + 托盘） ====================
    // 摸鱼软件：内置图标全部低调化（灰蓝/蓝/绿/灰普通应用色，无文字）
    private static System.Drawing.Color IconColor(int index) => index switch
    {
        1 => System.Drawing.Color.FromArgb(255, 58, 110, 165),   // 蓝
        2 => System.Drawing.Color.FromArgb(255, 74, 122, 91),    // 绿
        3 => System.Drawing.Color.FromArgb(255, 122, 122, 122),  // 灰
        _ => System.Drawing.Color.FromArgb(255, 91, 107, 122),   // 灰蓝（默认）
    };

    /// <summary>渲染 32x32 图标位图：自定义文件 &gt; 内置颜色方案。</summary>
    private System.Drawing.Bitmap RenderIconBitmap()
    {
        if (_cfg.IconIndex < 0 && !string.IsNullOrEmpty(_cfg.IconPath) && File.Exists(_cfg.IconPath))
        {
            try
            {
                using var ic = new System.Drawing.Icon(_cfg.IconPath);
                return ic.ToBitmap();
            }
            catch { }
        }
        var back = IconColor(_cfg.IconIndex);
        var bmp = new System.Drawing.Bitmap(32, 32);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(System.Drawing.Color.Transparent);
            using var brush = new System.Drawing.SolidBrush(back);
            g.FillEllipse(brush, 1, 1, 30, 30);
            // 低调：无文字，仅在右上角一个半透明白色小圆点，伪装成普通办公应用
            using var dot = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(200, 255, 255, 255));
            g.FillEllipse(dot, 21, 5, 5, 5);
        }
        return bmp;
    }

    private ImageSource BitmapToImageSource(System.Drawing.Bitmap bmp)
    {
        IntPtr hbmp = bmp.GetHbitmap();
        try
        {
            return Imaging.CreateBitmapSourceFromHBitmap(hbmp, IntPtr.Zero, Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
        }
        finally { DeleteObject(hbmp); }
    }

    /// <summary>应用图标：设置任务栏图标，并同步托盘图标。设置变化时调用。</summary>
    public void ApplyIcon()
    {
        try
        {
            using var bmp = RenderIconBitmap();
            Icon = BitmapToImageSource(bmp);   // 任务栏 / 窗口图标
            if (_tray != null)
            {
                var old = _tray.Icon;
                _tray.Icon = System.Drawing.Icon.FromHandle(bmp.GetHicon());
                if (old != null && old != System.Drawing.SystemIcons.Application) old.Dispose();
            }
        }
        catch { }
    }

    // ==================== 设置 / 帮助 ====================
    private void OpenSettings()
    {
        if (_settings is { IsVisible: true }) { _settings.Activate(); return; }
        _settings = new SettingsWindow(this) { Owner = this };
        _settings.Show();
    }

    public void ShowHelp()
    {
        if (_help is { IsVisible: true }) { _help.Activate(); return; }
        _help = new Window
        {
            Title = "快捷键表", WindowStyle = WindowStyle.ToolWindow,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this,
            Width = 430, Height = 470, ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize, Topmost = Topmost
        };
        var tb = new System.Windows.Controls.TextBox
        {
            IsReadOnly = true, IsReadOnlyCaretVisible = false,
            Background = Brushes.White, Foreground = Brushes.Black,
            FontFamily = new FontFamily("微软雅黑"), FontSize = 13,
            BorderThickness = new Thickness(0), Padding = new Thickness(10),
            AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = false, Text = BuildHelpText()
        };
        _help.Content = tb;
        _help.Show();
    }

    private string BuildHelpText()
    {
        string G(int mod, int key) => HotkeyManager.Describe(mod, key);
        return
            "功能\t\t全局\t\t软件内\n" +
            "────────────────────────────\n" +
            $"打开文件\t{G(_cfg.HkOpenMod, _cfg.HkOpenKey)}\tCtrl+O\n" +
            $"下一页\t\t{G(_cfg.HkNextMod, _cfg.HkNextKey)}\t→ / 空格 / PgDn\n" +
            $"上一页\t\t{G(_cfg.HkPrevMod, _cfg.HkPrevKey)}\t← / PgUp\n" +
            $"隐藏窗口\t{G(_cfg.HkHideMod, _cfg.HkHideKey)}\t↓\n" +
            $"显示窗口\t{G(_cfg.HkShowMod, _cfg.HkShowKey)}\n" +
            $"显示目录\t{G(_cfg.HkTocMod, _cfg.HkTocKey)}\n" +
            $"跳转页码\t{G(_cfg.HkJumpMod, _cfg.HkJumpKey)}\n" +
            $"窗口闪烁\t{G(_cfg.HkFlashMod, _cfg.HkFlashKey)}\n" +
            $"设置\t\t{G(_cfg.HkSetMod, _cfg.HkSetKey)}\n" +
            $"显示帮助\t{G(_cfg.HkHelpMod, _cfg.HkHelpKey)}\n" +
            "关闭鼠标穿透\tCtrl+Alt+M\n" +
            "逐行滚动\t\t\t↑\n" +
            "字号 ±1\t\t\tCtrl+滚轮\n" +
            "\n" +
            "提示：如果全局快捷键失灵，请先确认小键盘是否可以输入数字，\n" +
            "若不行，按一下 NumLock 键（小键盘左上角）。仍无法解决，可能\n" +
            "是由于其它软件导致快捷键冲突，可关闭其它软件再试，或在\n" +
            "\"设置\"中改键。\n" +
            "\n" +
            "无边框模式：按住正文或状态栏拖动窗口；窗口边缘 4px 细条可\n" +
            "八方向拉伸调整大小。";
    }

    // ==================== 滚动指示条 ====================
    private void ReaderScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (ScrollHintCanvas.Visibility == Visibility.Visible) UpdateHint();
    }

    private void ReaderScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = e.NewSize.Width - 16;   // 每行 TextBlock 左右 Padding 各 8
        if (w > 0 && Math.Abs(w - _readerWidth) > 0.5)
        {
            _readerWidth = w;
            RequestRender();
            UpdateStatus();
        }
    }

    private void PokeHint()
    {
        _lastHintPoke = DateTime.Now;
        _hintAlpha = 170;
        ScrollHintCanvas.Visibility = Visibility.Visible;
        _hintFade.Start();
        UpdateHint();
    }

    private void HintStep()
    {
        if ((DateTime.Now - _lastHintPoke).TotalMilliseconds < 700) return;
        _hintAlpha -= 22;
        if (_hintAlpha <= 0)
        {
            _hintAlpha = 0;
            _hintFade.Stop();
            ScrollHintCanvas.Visibility = Visibility.Collapsed;
            return;
        }
        UpdateHint();
    }

    private void UpdateHint()
    {
        double max = _lines.Count * _lineHeight;                       // 内容总高（像素）
        double page = ViewportH;
        double pos = ScrollOffset * _lineHeight;        // 逻辑单位 → 像素
        if (max <= 0 || page <= 0 || page >= max)
        {
            ScrollHintThumb.Visibility = Visibility.Collapsed;
            return;
        }
        double h = Math.Max(24, page / max * ScrollHintCanvas.ActualHeight);
        double y = (ScrollHintCanvas.ActualHeight - h) * pos / Math.Max(1, max - page);
        ScrollHintThumb.Height = h;
        Canvas.SetTop(ScrollHintThumb, y);
        ScrollHintThumb.Visibility = Visibility.Visible;
        ScrollHintThumb.Opacity = _hintAlpha / 255.0;
    }
}
