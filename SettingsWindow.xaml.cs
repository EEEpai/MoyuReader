using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;
using MoyuReader.Core;
using Media = System.Windows.Media;
using WF = System.Windows.Forms;

namespace MoyuReader;

/// <summary>
/// 设置窗口（WPF 版，替代原 SettingsForm）。
/// 布局用 Grid 两列（标签 / 控件），逐行代码添加。
/// 字号/行间距用轻量 NumericUpDown，颜色用 ColorDialog + 吸管取色。
/// </summary>
public sealed partial class SettingsWindow : Window
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")]
    private static extern int GetPixel(IntPtr hDC, int x, int y);

    private readonly MainWindow _main;
    private readonly AppConfig _cfg;

    private MiniNumericUpDown _numSize;
    private MiniNumericUpDown _numLineSpacing;
    private ComboBox _cbFont;
    private Slider _tbOpacity;
    private TextBlock _lbOpacity;
    private TextBox _txtTitle;
    private CheckBox _chkTaskbar, _chkStatus, _chkHover, _chkTransparent, _chkPageScroll,
        _chkTop, _chkBorderless, _chkMouseThrough;
    private HotkeyBox _hkOpen, _hkNext, _hkPrev, _hkHide, _hkShow, _hkToc, _hkJump, _hkFlash, _hkSet, _hkHelp;

    public SettingsWindow(MainWindow main)
    {
        InitializeComponent();
        _main = main;
        _cfg = main.Config;
        Closed += (_, _) => _cfg.Save();   // 关闭设置窗口即保存所有设置
        Build();
    }

    private void Build()
    {
        var grid = new Grid { Margin = new Thickness(12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Content = grid;

        // ---- 字号 ----
        _numSize = new MiniNumericUpDown
        {
            Minimum = 8, Maximum = 96, Increment = 1, DecimalPlaces = 0,
            Value = _cfg.FontSize, Width = 90
        };
        _numSize.ValueChanged += (_, _) => _main.SetFontSize((int)_numSize.Value);
        AddRow(grid, "字号 (8-96)", _numSize);

        // ---- 行间距 ----
        _numLineSpacing = new MiniNumericUpDown
        {
            Minimum = 0.5, Maximum = 3.0, Increment = 0.1, DecimalPlaces = 1,
            Value = _cfg.LineSpacing, Width = 90
        };
        _numLineSpacing.ValueChanged += (_, _) => _main.SetLineSpacing(_numLineSpacing.Value);
        AddRow(grid, "行间距 (0.5-3.0)", _numLineSpacing);

        // ---- 字体 ----
        _cbFont = new ComboBox { Width = 220, IsEditable = false };
        foreach (string name in EnumFonts()) _cbFont.Items.Add(name);
        if (_cbFont.Items.Contains(_cfg.FontFamily)) _cbFont.SelectedItem = _cfg.FontFamily;
        else if (_cbFont.Items.Count > 0) _cbFont.SelectedIndex = 0;
        _cbFont.SelectionChanged += (_, _) =>
        {
            if (_cbFont.SelectedItem is string s)
            {
                _cfg.FontFamily = s;
                _main.ApplyAppearance();
            }
        };
        AddRow(grid, "字体", _cbFont);

        // ---- 颜色（按钮 + 吸管取色）----
        var colorFlow = NewFlow();
        colorFlow.Children.Add(MakeButton("背景色…", (_, _) => PickColor(true)));
        var bgEye = new EyedropperButton();
        bgEye.ColorPicked += c => { _cfg.BackColor = AppConfig.ToHex(c); _main.ApplyAppearance(); };
        colorFlow.Children.Add(bgEye);
        colorFlow.Children.Add(MakeButton("文字色…", (_, _) => PickColor(false)));
        var fgEye = new EyedropperButton();
        fgEye.ColorPicked += c => { _cfg.ForeColor = AppConfig.ToHex(c); _main.ApplyAppearance(); };
        colorFlow.Children.Add(fgEye);
        AddRow(grid, "颜色", colorFlow);

        // ---- 预设主题 ----
        var themes = new (string Name, string Back, string Fore)[]
        {
            ("纯白", "#FFFFFF", "#1A1A1A"),
            ("护眼绿", "#C7EDCC", "#1A1A1A"),
            ("羊皮纸", "#F5F1E8", "#3A2E20"),
            ("夜间黑", "#1E1E1E", "#C8C8C8"),
        };
        var themeFlow = NewFlow();
        foreach (var t in themes)
        {
            var b = MakeButton(t.Name, null);
            b.Background = new SolidColorBrush(ParseMediaColor(t.Back, Colors.White));
            b.Foreground = new SolidColorBrush(ParseMediaColor(t.Fore, Colors.Black));
            var (back, fore) = (t.Back, t.Fore);
            b.Click += (_, _) => { _cfg.BackColor = back; _cfg.ForeColor = fore; _main.ApplyAppearance(); };
            themeFlow.Children.Add(b);
        }
        AddRow(grid, "预设主题", themeFlow);

        // ---- 透明度 ----
        var opacityFlow = NewFlow();
        _tbOpacity = new Slider
        {
            Minimum = 20, Maximum = 100, TickFrequency = 10, IsSnapToTickEnabled = true,
            Value = (int)Math.Round(_cfg.Opacity * 100), Width = 180, VerticalAlignment = VerticalAlignment.Center
        };
        _lbOpacity = new TextBlock { Text = _tbOpacity.Value + "%", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _tbOpacity.ValueChanged += (_, _) =>
        {
            _cfg.Opacity = _tbOpacity.Value / 100.0;
            _lbOpacity.Text = _tbOpacity.Value + "%";
            _main.ApplyAppearance();
        };
        opacityFlow.Children.Add(_tbOpacity);
        opacityFlow.Children.Add(_lbOpacity);
        AddRow(grid, "透明度", opacityFlow);

        // ---- 伪装标题 ----
        _txtTitle = new TextBox { Text = _cfg.FakeTitle, Width = 220, VerticalContentAlignment = VerticalAlignment.Center };
        _txtTitle.TextChanged += (_, _) =>
        {
            _cfg.FakeTitle = string.IsNullOrWhiteSpace(_txtTitle.Text) ? "便笺" : _txtTitle.Text.Trim();
            _main.ApplyAppearance();
        };
        AddRow(grid, "窗口标题伪装", _txtTitle);

        // ---- 图标（内置颜色方案 + 自定义文件）----
        var iconFlow = NewFlow();
        var iconDefs = new (int Index, System.Drawing.Color Color)[]
        {
            (0, System.Drawing.Color.FromArgb(255, 91, 107, 122)),
            (1, System.Drawing.Color.FromArgb(255, 58, 110, 165)),
            (2, System.Drawing.Color.FromArgb(255, 74, 122, 91)),
            (3, System.Drawing.Color.FromArgb(255, 122, 122, 122)),
        };
        foreach (var (idx, col) in iconDefs)
        {
            var b = new Button
            {
                Width = 26, Height = 26, Padding = new Thickness(0),
                Background = new SolidColorBrush(ParseMediaColor(AppConfig.ToHex(col), Colors.Gray)),
                ToolTip = "内置图标 " + (idx + 1),
                Margin = new Thickness(0, 0, 6, 0)
            };
            b.Click += (_, _) => { _cfg.IconIndex = idx; _main.ApplyIcon(); };
            iconFlow.Children.Add(b);
        }
        iconFlow.Children.Add(MakeButton("自定义图标…", (_, _) => PickIcon()));
        AddRow(grid, "图标", iconFlow);

        // ---- 显示选项 ----
        var optPanel = new StackPanel();
        _chkTaskbar = MakeCheck("在任务栏显示图标", _cfg.ShowInTaskbar, v => { _cfg.ShowInTaskbar = v; _main.ApplyWindowOptions(); });
        _chkStatus = MakeCheck("显示底部状态栏", _cfg.ShowStatusBar, v => { _cfg.ShowStatusBar = v; _main.ApplyWindowOptions(); });
        _chkHover = MakeCheck("鼠标移入显示红色边框（无边框模式）", _cfg.HoverBorder, v => _cfg.HoverBorder = v);
        _chkTransparent = MakeCheck("背景透明（仅显文字悬浮在桌面，字体可能略有差异）", _cfg.TransparentBack, v => { _cfg.TransparentBack = v; _main.ApplyAppearance(); });
        _chkPageScroll = MakeCheck("滚轮翻页滚动（否则连续滚动）", _cfg.WheelPageScroll, v => _cfg.WheelPageScroll = v);
        _chkTop = MakeCheck("窗口置顶", _cfg.TopMost, v => { _cfg.TopMost = v; _main.ApplyWindowOptions(); });
        _chkBorderless = MakeCheck("无边框悬浮模式", _cfg.Borderless, v => { _cfg.Borderless = v; _main.ApplyWindowOptions(); });
        _chkMouseThrough = MakeCheck("鼠标穿透（开启后窗口不可点击，用本项或 Ctrl+Alt+M 关闭）", _main.MouseThrough, null);
        _chkMouseThrough.Checked += (_, _) => { if (!_main.MouseThrough) _main.ToggleMouseThrough(); if (!_main.MouseThrough) _chkMouseThrough.IsChecked = false; };
        _chkMouseThrough.Unchecked += (_, _) => { if (_main.MouseThrough) _main.ToggleMouseThrough(); if (_main.MouseThrough) _chkMouseThrough.IsChecked = true; };
        optPanel.Children.Add(_chkTaskbar);
        optPanel.Children.Add(_chkStatus);
        optPanel.Children.Add(_chkHover);
        optPanel.Children.Add(_chkTransparent);
        optPanel.Children.Add(_chkPageScroll);
        optPanel.Children.Add(_chkTop);
        optPanel.Children.Add(_chkBorderless);
        optPanel.Children.Add(_chkMouseThrough);
        AddRow(grid, "显示选项", optPanel);

        // ---- 全局热键改键 ----
        AddRow(grid, "全局热键", new TextBlock
        {
            Text = "点击输入框后直接按新组合键，再点\"应用热键\"生效",
            Foreground = Brushes.Gray
        });
        _hkOpen = AddHotkey(grid, "打开文件", _cfg.HkOpenMod, _cfg.HkOpenKey);
        _hkNext = AddHotkey(grid, "下一页", _cfg.HkNextMod, _cfg.HkNextKey);
        _hkPrev = AddHotkey(grid, "上一页", _cfg.HkPrevMod, _cfg.HkPrevKey);
        _hkHide = AddHotkey(grid, "隐藏窗口", _cfg.HkHideMod, _cfg.HkHideKey);
        _hkShow = AddHotkey(grid, "显示窗口", _cfg.HkShowMod, _cfg.HkShowKey);
        _hkToc = AddHotkey(grid, "显示目录", _cfg.HkTocMod, _cfg.HkTocKey);
        _hkJump = AddHotkey(grid, "跳转页码", _cfg.HkJumpMod, _cfg.HkJumpKey);
        _hkFlash = AddHotkey(grid, "窗口闪烁", _cfg.HkFlashMod, _cfg.HkFlashKey);
        _hkSet = AddHotkey(grid, "设置", _cfg.HkSetMod, _cfg.HkSetKey);
        _hkHelp = AddHotkey(grid, "显示帮助", _cfg.HkHelpMod, _cfg.HkHelpKey);

        // ---- 应用按钮 + NumLock 提示 ----
        var btnApplyHk = MakeButton("应用热键", (_, _) => ApplyHotkeys());
        btnApplyHk.Padding = new Thickness(10, 3, 10, 3);
        AddRow(grid, "", btnApplyHk);
        AddRow(grid, "", new TextBlock
        {
            Text = "提示：Alt+小键盘热键失灵时请检查 NumLock 是否开启",
            Foreground = Brushes.Gray
        });

        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    // ---------- 布局辅助 ----------
    private static void AddRow(Grid grid, string label, FrameworkElement ctl)
    {
        var row = new RowDefinition { Height = GridLength.Auto };
        grid.RowDefinitions.Add(row);
        int r = grid.RowDefinitions.Count - 1;

        var lb = new TextBlock
        {
            Text = label, Margin = new Thickness(0, 7, 12, 4),
            VerticalAlignment = VerticalAlignment.Top
        };
        Grid.SetRow(lb, r); Grid.SetColumn(lb, 0);
        grid.Children.Add(lb);

        ctl.Margin = new Thickness(0, 4, 0, 4);
        Grid.SetRow(ctl, r); Grid.SetColumn(ctl, 1);
        grid.Children.Add(ctl);
    }

    private static StackPanel NewFlow() => new() { Orientation = Orientation.Horizontal };

    private static Button MakeButton(string text, RoutedEventHandler onClick)
    {
        var b = new Button
        {
            Content = text, Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 0, 6, 0)
        };
        if (onClick != null) b.Click += onClick;
        return b;
    }

    private static CheckBox MakeCheck(string text, bool value, Action<bool> onChange)
    {
        var c = new CheckBox { Content = text, IsChecked = value, Margin = new Thickness(0, 2, 0, 2) };
        if (onChange != null)
        {
            c.Checked += (_, _) => onChange(true);
            c.Unchecked += (_, _) => onChange(false);
        }
        return c;
    }

    private HotkeyBox AddHotkey(Grid grid, string label, int mod, int key)
    {
        var box = new HotkeyBox(mod, key) { Width = 180 };
        AddRow(grid, label, box);
        return box;
    }

    /// <summary>
    /// 系统字体枚举（GDI InstalledFontCollection，与 WinForms 版一致）。
    /// 保证包含全部中文字体；中文字体按拼音排最前面，英文次之。
    /// </summary>
    private static List<string> EnumFonts()
    {
        using var col = new InstalledFontCollection();
        var zh = new List<string>();
        var en = new List<string>();
        foreach (var f in col.Families)
        {
            if (string.IsNullOrEmpty(f.Name)) continue;
            bool hasCjk = f.Name.Any(c => c >= 0x4E00 && c <= 0x9FFF);
            (hasCjk ? zh : en).Add(f.Name);
        }
        zh.Sort(StringComparer.Create(CultureInfo.GetCultureInfo("zh-CN"), false));
        en.Sort(StringComparer.OrdinalIgnoreCase);
        zh.AddRange(en);
        return zh;
    }

    private static System.Drawing.Color ParseDrawingColor(string hex, System.Drawing.Color fallback)
    {
        try { return AppConfig.ParseColor(hex, fallback); }
        catch { return fallback; }
    }

    private static Media.Color ParseMediaColor(string hex, Media.Color fallback)
    {
        try { return (Media.Color)Media.ColorConverter.ConvertFromString(hex); }
        catch { return fallback; }
    }

    private void PickColor(bool back)
    {
        using var dlg = new WF.ColorDialog
        {
            FullOpen = true,
            Color = ParseDrawingColor(back ? _cfg.BackColor : _cfg.ForeColor, System.Drawing.Color.White)
        };
        if (dlg.ShowDialog(new Win32Window(this)) == WF.DialogResult.OK)
        {
            if (back) _cfg.BackColor = AppConfig.ToHex(dlg.Color);
            else _cfg.ForeColor = AppConfig.ToHex(dlg.Color);
            _main.ApplyAppearance();
        }
    }

    private void PickIcon()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "图标文件 (*.ico;*.png;*.bmp)|*.ico;*.png;*.bmp|所有文件 (*.*)|*.*",
            Title = "选择图标"
        };
        if (dlg.ShowDialog(this) == true)
        {
            _cfg.IconIndex = -1;
            _cfg.IconPath = dlg.FileName;
            _main.ApplyIcon();
        }
    }

    private void ApplyHotkeys()
    {
        var boxes = new[] { _hkOpen, _hkNext, _hkPrev, _hkHide, _hkShow, _hkToc, _hkJump, _hkFlash, _hkSet, _hkHelp };
        if (boxes.Any(b => !b.IsValid))
        {
            MessageBox.Show(this, "热键必须包含 Ctrl/Alt/Shift 中至少一个修饰键（F1-F12 功能键可单独使用）。",
                "热键", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _cfg.HkOpenMod = _hkOpen.Mod; _cfg.HkOpenKey = _hkOpen.KeyCode;
        _cfg.HkNextMod = _hkNext.Mod; _cfg.HkNextKey = _hkNext.KeyCode;
        _cfg.HkPrevMod = _hkPrev.Mod; _cfg.HkPrevKey = _hkPrev.KeyCode;
        _cfg.HkHideMod = _hkHide.Mod; _cfg.HkHideKey = _hkHide.KeyCode;
        _cfg.HkShowMod = _hkShow.Mod; _cfg.HkShowKey = _hkShow.KeyCode;
        _cfg.HkTocMod = _hkToc.Mod; _cfg.HkTocKey = _hkToc.KeyCode;
        _cfg.HkJumpMod = _hkJump.Mod; _cfg.HkJumpKey = _hkJump.KeyCode;
        _cfg.HkFlashMod = _hkFlash.Mod; _cfg.HkFlashKey = _hkFlash.KeyCode;
        _cfg.HkSetMod = _hkSet.Mod; _cfg.HkSetKey = _hkSet.KeyCode;
        _cfg.HkHelpMod = _hkHelp.Mod; _cfg.HkHelpKey = _hkHelp.KeyCode;
        string fail = _main.ApplyHotkeys(silent: true);
        MessageBox.Show(this, fail ?? "全局热键已生效。", "热键",
            MessageBoxButton.OK, fail == null ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    public void SyncFontSize()
    {
        if (Math.Abs(_numSize.Value - _cfg.FontSize) > 0.001)
            _numSize.Value = Math.Clamp(_cfg.FontSize, 8, 96);
    }

    /// <summary>让 WPF 窗口作为 WinForms 对话框的所有者。</summary>
    private sealed class Win32Window : WF.IWin32Window
    {
        private readonly IntPtr _hwnd;
        public Win32Window(System.Windows.Window w) => _hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        public IntPtr Handle => _hwnd;
    }

    // ---------- 轻量 NumericUpDown（TextBox + 上下按钮） ----------
    private sealed class MiniNumericUpDown : System.Windows.Controls.UserControl
    {
        private readonly System.Windows.Controls.TextBox _text;
        private readonly Button _up, _down;

        public double Minimum { get; set; } = 0;
        public double Maximum { get; set; } = 100;
        public double Increment { get; set; } = 1;
        public int DecimalPlaces { get; set; } = 0;
        public event EventHandler ValueChanged;

        private double _value;
        public double Value
        {
            get => _value;
            set
            {
                double v = Math.Clamp(value, Minimum, Maximum);
                if (Math.Abs(v - _value) < 0.0001) return;
                _value = v;
                _text.Text = v.ToString("F" + DecimalPlaces);
                ValueChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public new double Width { get => base.Width; set => base.Width = value; }

        public MiniNumericUpDown()
        {
            var dock = new DockPanel();
            _up = new Button { Content = "▲", Width = 22, Padding = new Thickness(0) };
            _down = new Button { Content = "▼", Width = 22, Padding = new Thickness(0) };
            var btnCol = new StackPanel { Orientation = Orientation.Vertical };
            btnCol.Children.Add(_up);
            btnCol.Children.Add(_down);
            _text = new System.Windows.Controls.TextBox
            {
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Right,
                Text = "0"
            };
            DockPanel.SetDock(_text, Dock.Left);
            DockPanel.SetDock(btnCol, Dock.Right);
            dock.Children.Add(btnCol);
            dock.Children.Add(_text);
            Content = dock;

            _up.Click += (_, _) => Step(+Increment);
            _down.Click += (_, _) => Step(-Increment);
            _text.LostFocus += (_, _) => ParseText();
            _text.KeyDown += (_, e) => { if (e.Key == Key.Enter) ParseText(); };
        }

        private void Step(double delta) => Value = Math.Round((Value + delta) / Math.Max(Increment, 0.0001)) * Increment;

        private void ParseText()
        {
            if (double.TryParse(_text.Text.Trim(), out double v))
                Value = v;
            _text.Text = Value.ToString("F" + DecimalPlaces);
        }

        protected override void OnInitialized(EventArgs e)
        {
            base.OnInitialized(e);
            _text.Text = _value.ToString("F" + DecimalPlaces);
        }
    }

    // ---------- 热键输入框 ----------
    private sealed class HotkeyBox : System.Windows.Controls.TextBox
    {
        public int Mod { get; private set; }
        public int KeyCode { get; private set; }
        public bool IsValid => KeyCode != 0 && (Mod != 0 || IsFuncKey(KeyCode));

        private static bool IsFuncKey(int key) => key >= (int)WF.Keys.F1 && key <= (int)WF.Keys.F24;

        public HotkeyBox(int mod, int key)
        {
            IsReadOnly = true;
            Cursor = Cursors.Hand;
            Mod = mod; KeyCode = key;
            Render();
            PreviewKeyDown += HotkeyBox_PreviewKeyDown;
        }

        private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            e.Handled = true;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
                or Key.LeftShift or Key.RightShift or Key.None) return;

            int mod = 0;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) mod |= 1;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) mod |= 2;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) mod |= 4;

            int vk = KeyInterop.VirtualKeyFromKey(key);
            if (mod == 0 && !IsFuncKey(vk)) return; // 非功能键必须带修饰键
            Mod = mod; KeyCode = vk;
            Render();
        }

        private void Render() => Text = HotkeyManager.Describe(Mod, KeyCode);
    }

    // ---------- 吸管取色按钮 ----------
    private sealed class EyedropperButton : Button
    {
        public event Action<System.Drawing.Color> ColorPicked;

        public EyedropperButton()
        {
            Content = "🎨 吸管";
            Cursor = Cursors.Cross;
            Margin = new Thickness(0, 0, 6, 0);
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.ChangedButton != MouseButton.Left) return;
            var pos = WF.Cursor.Position;
            IntPtr hdc = GetDC(IntPtr.Zero);
            try
            {
                int pixel = GetPixel(hdc, pos.X, pos.Y);
                if (pixel != -1)
                {
                    int r = pixel & 0xFF;
                    int g = (pixel >> 8) & 0xFF;
                    int b = (pixel >> 16) & 0xFF;
                    ColorPicked?.Invoke(System.Drawing.Color.FromArgb(r, g, b));
                }
            }
            finally { ReleaseDC(IntPtr.Zero, hdc); }
        }
    }
}
