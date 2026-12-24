using System.IO;
using System.IO.Pipes;
using System.Windows;
using System.Windows.Media.Animation;
using HOYORedirectX.App.Cli;
using HOYORedirectX.App.Services;
using HOYORedirectX.App.ViewModels;
using HOYORedirectX.App.Views;
using HOYORedirectX.Core;
using HOYORedirectX.Core.Config;
using HOYORedirectX.Core.Logging;
using HOYORedirectX.Core.Redirect;
using Microsoft.Extensions.DependencyInjection;
using Wpf.Ui.Appearance;

namespace HOYORedirectX.App;

public sealed partial class App : System.Windows.Application, IDisposable
{
    static App()
    {
        Timeline.DesiredFrameRateProperty.OverrideMetadata(
            typeof(Timeline),
            new FrameworkPropertyMetadata { DefaultValue = 120 });
    }

    private Mutex? _singleInstanceMutex;
    private CancellationTokenSource? _ipcCts;
    private ServiceProvider? _services;

    protected override void OnStartup(StartupEventArgs e)
    {
        AppLog.Init();

        if (CliHandler.IsCliInvocation(e.Args))
        {
            int code = CliHandler.Run(e.Args);
            Shutdown(code);
            return;
        }

        _singleInstanceMutex = new Mutex(true, AppInfo.SingleInstanceMutex, out bool createdNew);
        if (!createdNew)
        {
            CliHandler.NotifyRunningGui("SHOW");
            Shutdown(0);
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            AppLog.Error("UI 未处理异常", args.Exception);
            System.Windows.MessageBox.Show(
                $"发生未预期的错误，已记录到日志：\n{args.Exception.Message}",
                AppInfo.ProductName, MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                AppLog.Error("后台线程未处理异常", ex);
        };

        base.OnStartup(e);

        string stubPath = Path.Combine(AppContext.BaseDirectory.TrimEnd('\\'), AppInfo.StubExe);
        PendingKey.RecoverAll(stubPath);

        var sc = new ServiceCollection();
        sc.AddSingleton(_ =>
        {
            var cfg = new ConfigService();
            cfg.Load();
            return cfg;
        });
        sc.AddSingleton<IDialogService, WpfDialogService>();
        sc.AddSingleton<TrayService>();
        sc.AddSingleton<MainViewModel>();
        sc.AddSingleton<MainWindow>();
        _services = sc.BuildServiceProvider();

        ConfigService configService = _services.GetRequiredService<ConfigService>();
        ApplyTheme(configService.Data.ThemeMode);
        LocalizationService.Apply(configService.Data.Language);
        MotionHelper.InstallGlobalBehaviors();

        bool startInTray = e.Args.Any(CliHandler.IsSilentTrayStartupArg);

        MainWindow mainWindow = _services.GetRequiredService<MainWindow>();
        MainWindow = mainWindow;
        if (startInTray)
            mainWindow.StartHiddenInTray();
        else
            mainWindow.Show();

        StartIpcServer(mainWindow, _services.GetRequiredService<MainViewModel>());
    }

    public static void ApplyTheme(string mode)
    {
        ApplicationTheme theme = mode?.ToLowerInvariant() switch
        {
            "light" => ApplicationTheme.Light,
            "dark" => ApplicationTheme.Dark,
            _ => SystemThemeManager.GetCachedSystemTheme() is SystemTheme.Light or SystemTheme.HCWhite
                ? ApplicationTheme.Light
                : ApplicationTheme.Dark
        };
        ApplicationThemeManager.Apply(theme, Wpf.Ui.Controls.WindowBackdropType.Mica, updateAccent: true);
    }

    private void StartIpcServer(MainWindow window, MainViewModel vm)
    {
        _ipcCts = new CancellationTokenSource();
        CancellationToken ct = _ipcCts.Token;

        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        AppInfo.PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    using var reader = new StreamReader(server);
                    string? msg = await reader.ReadLineAsync(ct).ConfigureAwait(false);

                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (string.Equals(msg, "RELOAD", StringComparison.OrdinalIgnoreCase))
                        {
                            vm.ReloadFromDisk();
                        }
                        else if (string.Equals(msg, "SHOW", StringComparison.OrdinalIgnoreCase))
                        {
                            window.RestoreFromTrayOrMinimized();
                        }
                    });
                }
                catch (OperationCanceledException) { break; }
                catch { await Task.Delay(250, ct).ConfigureAwait(false); }
            }
        }, ct);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Dispose();
        base.OnExit(e);
    }

    public void Dispose()
    {
        try { _ipcCts?.Cancel(); } catch (ObjectDisposedException) { }
        _ipcCts?.Dispose();
        _ipcCts = null;
        _services?.Dispose();
        _services = null;
        if (_singleInstanceMutex is not null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }
        GC.SuppressFinalize(this);
    }
}
