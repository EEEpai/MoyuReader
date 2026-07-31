using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MoyuReader.Core;

/// <summary>
/// 全局热键管理：RegisterHotKey / WM_HOTKEY。
/// 注册失败时由调用方降级为窗口内快捷键。
/// </summary>
public sealed class HotkeyManager : IDisposable
{
    public const int WM_HOTKEY = 0x0312;

    public const int ID_OPEN = 1;    // 打开文件
    public const int ID_NEXT = 2;    // 下一页
    public const int ID_PREV = 3;    // 上一页
    public const int ID_HIDE = 4;    // 隐藏窗口
    public const int ID_SHOW = 5;    // 显示窗口
    public const int ID_TOC = 6;     // 显示/隐藏目录
    public const int ID_JUMP = 7;    // 跳转页码
    public const int ID_FLASH = 8;   // 窗口闪烁
    public const int ID_SET = 9;     // 设置
    public const int ID_HELP = 10;   // 快捷键表
    public const int ID_MOUSE = 11;  // 关闭鼠标穿透 Ctrl+Alt+M

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly IntPtr _hWnd;
    private readonly HashSet<int> _registered = new();

    public HotkeyManager(IntPtr hWnd) => _hWnd = hWnd;

    /// <summary>注册热键，返回是否成功。mod: 1=Alt 2=Ctrl 4=Shift 8=Win。</summary>
    public bool Register(int id, int mod, int key)
    {
        Unregister(id);
        // MOD_NOREPEAT(0x4000) 防按住连发
        if (RegisterHotKey(_hWnd, id, (uint)(mod | 0x4000), (uint)key))
        {
            _registered.Add(id);
            return true;
        }
        return false;
    }

    public void Unregister(int id)
    {
        if (_registered.Remove(id))
            UnregisterHotKey(_hWnd, id);
    }

    public void Dispose()
    {
        foreach (int id in _registered)
            UnregisterHotKey(_hWnd, id);
        _registered.Clear();
    }

    public static string Describe(int mod, int key)
    {
        string s = "";
        if ((mod & 2) != 0) s += "Ctrl+";
        if ((mod & 1) != 0) s += "Alt+";
        if ((mod & 4) != 0) s += "Shift+";
        if ((mod & 8) != 0) s += "Win+";
        return s + KeyName(key);
    }

    /// <summary>虚拟键码的友好名称（小键盘/方向键中文化）。</summary>
    public static string KeyName(int key)
    {
        if (key >= (int)Keys.NumPad0 && key <= (int)Keys.NumPad9)
            return "小键盘" + (key - (int)Keys.NumPad0);
        return (Keys)key switch
        {
            Keys.Decimal => "小键盘.",
            Keys.Left => "←",
            Keys.Right => "→",
            Keys.Up => "↑",
            Keys.Down => "↓",
            Keys.Space => "空格",
            _ => ((Keys)key).ToString()
        };
    }
}
