using System.Windows;
using System.Windows.Threading;

namespace MoyuReader;

/// <summary>
/// WPF 应用程序入口：全局未捕获异常处理。
/// 由 App.xaml 的 ShutdownMode="OnMainWindowClose" 接管退出逻辑。
/// </summary>
public partial class App : Application
{
    public App()
    {
        // 主线程（UI 线程）未处理异常
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        // 其他线程的未捕获异常
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var ex = e.ExceptionObject as Exception;
            MessageBox.Show("发生未处理异常（后台线程）：" + (ex?.Message ?? "未知错误"),
                "MoyuReader", MessageBoxButton.OK, MessageBoxImage.Error);
        };
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            // 写入 exe 目录 error.log，便于定位根因
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(AppContext.BaseDirectory, "error.log"),
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n" + e.Exception + "\n\n");
        }
        catch { }
        MessageBox.Show("发生未处理异常：\n" + e.Exception,
            "MoyuReader", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true; // 防止程序直接崩溃，尽量让用户继续使用
    }
}
