using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Forms;

namespace MoyuReader.Core;

/// <summary>
/// 应用配置，序列化为 exe 同目录 config.json；损坏时回退默认值。
/// </summary>
public sealed class AppConfig
{
    // ---- 外观 ----
    public int FontSize { get; set; } = 14;
    public string FontFamily { get; set; } = "微软雅黑";
    public string BackColor { get; set; } = "#FFFFFF";   // 默认纯白
    public string ForeColor { get; set; } = "#1A1A1A";
    public double Opacity { get; set; } = 1.0;           // 0.2 - 1.0
    public bool TransparentBack { get; set; } = false;   // 背景透明：仅文字悬浮在桌面上（TransparencyKey 镂空）
    public double LineSpacing { get; set; } = 1.0;       // 行间距倍数 0.5 - 3.0
    public bool WheelPageScroll { get; set; } = false;   // 滚轮方式：false=连续滚动 true=翻页滚动

    // ---- 窗口 ----
    public int WinX { get; set; } = int.MinValue;
    public int WinY { get; set; } = int.MinValue;
    public int WinW { get; set; } = 520;
    public int WinH { get; set; } = 360;
    public bool TopMost { get; set; } = false;
    public bool Borderless { get; set; } = true;         // 默认悬浮文本框形态
    public bool ShowInTaskbar { get; set; } = true;
    public bool ShowToc { get; set; } = true;
    public bool ShowStatusBar { get; set; } = true;      // 状态栏可隐藏
    public bool HoverBorder { get; set; } = true;        // 鼠标移入红色描边提示
    public string FakeTitle { get; set; } = "便笺";

    // ---- 图标：IconIndex 0-3 内置方案；-1 表示使用 IconPath 自定义文件 ----
    public int IconIndex { get; set; } = 0;
    public string IconPath { get; set; } = "";

    // ---- 全局热键（Mod: 1=Alt 2=Ctrl 4=Shift；Key 为虚拟键码；默认 WKReader 同款 Alt+小键盘）----
    public int HkOpenMod { get; set; } = 1; public int HkOpenKey { get; set; } = (int)Keys.NumPad0;
    public int HkNextMod { get; set; } = 1; public int HkNextKey { get; set; } = (int)Keys.NumPad3;
    public int HkPrevMod { get; set; } = 1; public int HkPrevKey { get; set; } = (int)Keys.NumPad1;
    public int HkHideMod { get; set; } = 1; public int HkHideKey { get; set; } = (int)Keys.NumPad2;
    public int HkShowMod { get; set; } = 1; public int HkShowKey { get; set; } = (int)Keys.NumPad5;
    public int HkTocMod { get; set; } = 1; public int HkTocKey { get; set; } = (int)Keys.NumPad4;
    public int HkJumpMod { get; set; } = 1; public int HkJumpKey { get; set; } = (int)Keys.NumPad7;
    public int HkFlashMod { get; set; } = 1; public int HkFlashKey { get; set; } = (int)Keys.NumPad8;
    public int HkSetMod { get; set; } = 1; public int HkSetKey { get; set; } = (int)Keys.Decimal;
    public int HkHelpMod { get; set; } = 0; public int HkHelpKey { get; set; } = (int)Keys.F1;

    // ---- 阅读进度：路径 → 字符偏移 ----
    public string LastBook { get; set; } = "";
    public Dictionary<string, int> Progress { get; set; } = new();

    [JsonIgnore]
    public static string ConfigPath =>
        Path.Combine(AppContext.BaseDirectory, "config.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath), JsonOpts);
                if (cfg != null)
                {
                    cfg.Sanitize();
                    return cfg;
                }
            }
        }
        catch { /* JSON 损坏则回退默认值 */ }
        return new AppConfig();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, JsonOpts));
        }
        catch { /* 只读目录等场景静默失败，不影响阅读 */ }
    }

    private void Sanitize()
    {
        FontSize = Math.Clamp(FontSize, 8, 96);
        Opacity = Math.Clamp(Opacity, 0.2, 1.0);
        LineSpacing = Math.Clamp(LineSpacing, 0.5, 3.0);
        if (string.IsNullOrWhiteSpace(FontFamily)) FontFamily = "微软雅黑";
        if (string.IsNullOrWhiteSpace(FakeTitle)) FakeTitle = "便笺";
        IconIndex = Math.Clamp(IconIndex, -1, 3);
        Progress ??= new Dictionary<string, int>();
    }

    public static Color ParseColor(string hex, Color fallback)
    {
        try { return ColorTranslator.FromHtml(hex); }
        catch { return fallback; }
    }

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}
