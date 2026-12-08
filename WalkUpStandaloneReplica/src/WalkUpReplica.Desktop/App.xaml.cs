using System.Windows;
using System.Security.Principal;
using System.IO;

namespace WalkUpReplica.Desktop;

public partial class App : Application
{
    private Mutex? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var userId = WindowsIdentity.GetCurrent().User?.Value
            ?? throw new InvalidOperationException("无法确定当前 Windows 用户。");
        _instance = new Mutex(true, $@"Global\WalkUpReplica-Standalone-{userId}", out var ownsMutex);
        if (!ownsMutex)
        {
            MessageBox.Show("程序已在当前会话中运行。", "单机工作台", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown();
            return;
        }

        try
        {
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            MessageBox.Show($"无法读取本地数据，未修改原文件：\n{ex.Message}", "单机工作台", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }
}

