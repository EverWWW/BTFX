using System.IO;
using System.Windows;
using System.Windows.Threading;
using BTFX.Common;
using BTFX.Data;
using BTFX.Helpers;
using BTFX.Services.Implementations;
using BTFX.Services.Interfaces;
using BTFX.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ToolHelper.LoggingDiagnostics.Abstractions;
using ToolHelper.LoggingDiagnostics.Configuration;
using ToolHelper.LoggingDiagnostics.Logging;

namespace BTFX;

/// <summary>
/// App.xaml 的交互逻辑
/// </summary>
public partial class App : Application
{
    private static Mutex? _mutex;
    private static ILogHelper? _logHelper;
    private static volatile bool _isShuttingDown;

    /// <summary>
    /// 应用程序是否正在关闭
    /// </summary>
    public static bool IsShuttingDown => _isShuttingDown;

    /// <summary>
    /// 服务提供者
    /// </summary>
    public static IServiceProvider Services { get; private set; } = null!;

    /// <summary>
    /// 应用程序启动
    /// </summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 1. 单实例检测
        if (!CheckSingleInstance())
        {
            AppDialog.Show(
                Localize("ProgramAlreadyRunning", "The program is already running."),
                Localize("AppName", Constants.APP_DISPLAY_NAME),
                AppDialogButtons.Ok,
                AppDialogIcon.Information);
            Shutdown();
            return;
        }

        // 2. 注册全局异常处理
        RegisterExceptionHandlers();

        // 3. 初始化目录结构
        InitializeDirectories();

        // 4. 初始化日志框架
        InitializeLogging();

        // 4.1 应用上次请求的数据库恢复（必须早于数据库初始化）
        if (!ApplyPendingRestore())
        {
            Shutdown();
            return;
        }

        // 5. 初始化数据库
        InitializeDatabase();

        // 6. 配置依赖注入
        var services = new ServiceCollection();
        ConfigureServices(services);
        Services = services.BuildServiceProvider();

        // 7. 加载配置
        var settingsService = Services.GetRequiredService<ISettingsService>();
        settingsService.LoadSettings();
        Services.GetRequiredService<IFourGInterconnectionService>().Start();

        // 7.1 修复历史分析结果与测量状态、报告关联的不一致。
        Services.GetRequiredService<AnalysisConsistencyRepairService>()
            .RepairAsync()
            .GetAwaiter()
            .GetResult();

        // 8. 应用主题
        var themeService = Services.GetRequiredService<IThemeService>();
        themeService.ApplyTheme(settingsService.CurrentSettings.Application.Theme);

        // 8.1 应用保存的主题色
        var savedColor = settingsService.CurrentSettings.Application.PrimaryColor;
        if (!string.IsNullOrWhiteSpace(savedColor))
        {
            try
            {
                var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(savedColor);
                themeService.SetPrimaryColor(color);
            }
            catch
            {
                // 颜色解析失败时使用默认颜色
            }
        }

        // 9. 应用语言
        var localizationService = Services.GetRequiredService<ILocalizationService>();
        localizationService.ApplyLanguage(settingsService.CurrentSettings.Application.Language);

        // 10. 显示主窗口
        var mainWindow = Services.GetRequiredService<MainWindow>();
        mainWindow.Show();

        // 11. 注册视图映射
        var navigationService = Services.GetRequiredService<INavigationService>() as NavigationService;
        if (navigationService != null)
        {
            navigationService.RegisterView<LoginViewModel, Views.LoginView>();
            navigationService.RegisterView<ActivationViewModel, Views.ActivationView>();
            navigationService.RegisterView<PatientSelectionViewModel, Views.PatientSelectionView>();
            navigationService.RegisterView<MainContainerViewModel, Views.MainContainerView>();
            navigationService.RegisterView<ViewModels.Measurement.MeasurementViewModel, Views.Measurement.MeasurementView>();
            navigationService.RegisterView<DataManagementViewModel, Views.DataManagementView>();
            // TODO: Register other sub-views (Report, Settings)

            var activationService = Services.GetRequiredService<IActivationService>();
            if (activationService.IsActivated)
            {
                navigationService.NavigateTo<LoginViewModel>();
                _ = Services.GetRequiredService<IAppUpdateService>().CheckForUpdatesAsync();
            }
            else
            {
                navigationService.NavigateTo<ActivationViewModel>();
            }
        }
    }

    /// <summary>
    /// 应用程序退出
    /// </summary>
    protected override void OnExit(ExitEventArgs e)
    {
        // 立即设置关闭标志，这是最高优先级
        _isShuttingDown = true;

        try
        {
            // 处理 Dispatcher 中的待处理消息，防止关闭时触发新的 UI 操作
            try
            {
                // 处理所有待处理的 Dispatcher 消息
                if (Current?.Dispatcher != null && !Current.Dispatcher.HasShutdownStarted)
                {
                    Current.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                }
            }
            catch { }

            // 等待异步操作检测到关闭标志
            Thread.Sleep(100);

            // 记录关闭日志
            try
            {
                _logHelper?.Information($"{Constants.APP_DISPLAY_NAME} 正在关闭");
            }
            catch { }

            // 保存配置
            try
            {
                var settingsService = Services?.GetService<ISettingsService>();
                settingsService?.SaveSettings();
            }
            catch { }

            // 释放日志资源（设置超时避免卡住）
            try
            {
                var flushTask = _logHelper?.FlushAsync();
                flushTask?.Wait(TimeSpan.FromSeconds(1));
            }
            catch { }

            // 释放 Mutex
            try
            {
                _mutex?.ReleaseMutex();
                _mutex?.Dispose();
                _mutex = null;
            }
            catch { }

            // 释放服务提供者 - 这会触发所有 IDisposable 服务的 Dispose
            // 注意：这可能会触发 ViewModel 的属性变更
            try
            {
                if (Services is IDisposable disposable)
                {
                    disposable.Dispose();
                }
            }
            catch { }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"OnExit error: {ex.Message}");
        }

        // 调用基类的 OnExit
        base.OnExit(e);

        // 不使用 Environment.Exit(0)，让应用程序自然退出
        // 如果应用仍然无法退出，可能是因为有后台线程在运行
        // 在这种情况下，可以考虑使用延迟的强制退出
        Task.Run(async () =>
        {
            await Task.Delay(2000); // 等待 2 秒
            if (!Environment.HasShutdownStarted)
            {
                // 如果 2 秒后应用仍未退出，强制退出
                Environment.Exit(0);
            }
        });
    }

    /// <summary>
    /// 检查单实例
    /// </summary>
    private static bool CheckSingleInstance()
    {
        _mutex = new Mutex(true, Constants.MUTEX_NAME, out var createdNew);
        return createdNew;
    }

    /// <summary>
    /// 注册全局异常处理
    /// </summary>
    private void RegisterExceptionHandlers()
    {
        // UI线程异常
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        // 非UI线程异常
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

        // Task异常
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    /// <summary>
    /// UI线程异常处理
    /// </summary>
    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // 如果应用正在关闭，标记异常已处理并返回
        if (_isShuttingDown)
        {
            e.Handled = true;
            return;
        }
        HandleException(e.Exception, "UI线程异常");
        e.Handled = true;
    }

    /// <summary>
    /// 非UI线程异常处理
    /// </summary>
    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        // 如果应用正在关闭，不处理
        if (_isShuttingDown) 
            return;

        if (e.ExceptionObject is Exception ex)
        {
            HandleException(ex, "应用程序异常");
        }
    }

    /// <summary>
    /// Task异常处理
    /// </summary>
    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        // 始终标记为已观察，防止应用崩溃
        e.SetObserved();

        // 如果应用正在关闭，不处理
        if (_isShuttingDown) return;

        // 忽略取消异常
        if (e.Exception?.InnerException is TaskCanceledException ||
            e.Exception?.InnerException is OperationCanceledException)
        {
            return;
        }

        HandleException(e.Exception!, "Task异常");
    }

    /// <summary>
    /// 处理异常
    /// </summary>
    private static void HandleException(Exception ex, string source)
    {
        // 如果应用正在关闭，不显示错误弹窗
        if (_isShuttingDown)
        {
            try
            {
                System.Diagnostics.Debug.WriteLine($"[Shutdown Exception] [{source}] {ex.GetType().Name}: {ex.Message}");
            }
            catch { }
            return;
        }

        // 处理 TargetInvocationException，获取真实的内部异常
        var actualException = ex;
        if (ex is System.Reflection.TargetInvocationException tie && tie.InnerException != null)
        {
            actualException = tie.InnerException;
        }

        // 忽略取消操作产生的异常
        if (actualException is TaskCanceledException || actualException is OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine($"[Cancelled] [{source}] {actualException.Message}");
            return;
        }

        // 忽略跨线程访问异常（在关闭时常见）
        if (actualException is InvalidOperationException ioe && 
            ioe.Message.Contains("调用线程无法访问此对象"))
        {
            System.Diagnostics.Debug.WriteLine($"[Cross-thread] [{source}] {actualException.Message}");
            return;
        }

        // 检查内部异常是否为取消异常
        if (actualException.InnerException is TaskCanceledException || actualException.InnerException is OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine($"[Cancelled Inner] [{source}] {actualException.InnerException.Message}");
            return;
        }

        // 记录日志
        try
        {
            _logHelper?.Error($"[{source}] 应用程序异常", ex, new Dictionary<string, object>
            {
                ["Source"] = source,
                ["ExceptionType"] = ex.GetType().Name,
                ["StackTrace"] = ex.StackTrace ?? "No stack trace"
            });
        }
        catch
        {
            System.Diagnostics.Debug.WriteLine($"[{source}] {ex.Message}");
            System.Diagnostics.Debug.WriteLine(ex.StackTrace);
        }

        // 显示友好提示
        try
        {
            // 再次检查关闭状态，防止竞态条件
            if (_isShuttingDown) return;

            var message = string.IsNullOrWhiteSpace(ex.Message)
                ? Localize("App.UnhandledError.Unknown", "An unknown application error occurred.")
                : Localize(
                    "App.UnhandledError.Format",
                    "An application error occurred. Please contact technical support.\n\nError: {0}",
                    ex.Message);

            AppDialog.Show(
                message,
                Localize("Error", "Error"),
                AppDialogButtons.Ok,
                AppDialogIcon.Error);
        }
        catch
        {
            // 如果显示 MessageBox 失败，忽略
        }
    }

    /// <summary>
    /// 初始化目录结构
    /// </summary>
    private static void InitializeDirectories()
    {
        var baseDir = AppDomain.CurrentDomain.BaseDirectory;
        var directories = new[]
        {
            Constants.DATABASE_DIRECTORY,
            Constants.BACKUP_DIRECTORY,
            Constants.LOG_DIRECTORY,
            Constants.REPORT_DIRECTORY,
            Constants.VIDEO_DIRECTORY,
            Constants.TEMP_DIRECTORY,
            Constants.CONFIG_DIRECTORY
        };

        foreach (var dir in directories)
        {
            var fullPath = Path.Combine(baseDir, dir);
            if (!Directory.Exists(fullPath))
            {
                Directory.CreateDirectory(fullPath);
            }
        }
    }

    /// <summary>
    /// 初始化日志框架
    /// </summary>
    private static void InitializeLogging()
    {
        try
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var logDirectory = Path.Combine(baseDir, Constants.LOG_DIRECTORY);

            // 配置日志选项
            var logOptions = Options.Create(new LogOptions
            {
                MinimumLevel = ToolHelper.LoggingDiagnostics.Abstractions.LogLevel.Information,
                LogDirectory = logDirectory,
                EnableConsoleOutput = false, // WPF应用不需要控制台输出
                SeparateFileByLevel = true,  // 按日志级别分文件
                EnableAsyncWrite = true,     // 启用异步写入
                BufferSize = 100,            // 缓冲区大小
                FlushIntervalMs = 1000,      // 刷新间隔1秒
                ArchiveAfterDays = Constants.LOG_RETENTION_DAYS,
                //MessageTemplate = "[{timestamp:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}"
                MessageTemplate = "[{timestamp}] [{level}] {message}",
                TimestampFormat = "yyyy-MM-dd HH:mm:ss.fff"
            });

            // 创建 LogHelper 实例
            _logHelper = new LogHelper(logOptions, Constants.APP_NAME);

            // 记录启动日志
            _logHelper.Information($"{Constants.APP_DISPLAY_NAME} {Constants.VERSION_FULL} 启动", new Dictionary<string, object>
            {
                ["Version"] = Constants.VERSION_FULL,
                ["StartTime"] = DateTime.Now,
                ["OSVersion"] = Environment.OSVersion.ToString(),
                ["MachineName"] = Environment.MachineName
            });
        }
        catch (Exception ex)
        {
            // 如果日志初始化失败，输出到调试窗口
            System.Diagnostics.Debug.WriteLine($"日志初始化失败: {ex.Message}");
            System.Diagnostics.Debug.WriteLine(ex.StackTrace);
        }
    }

    /// <summary>
    /// 初始化数据库
    /// </summary>
    private static void InitializeDatabase()
    {
        try
        {
            _logHelper?.Information("开始初始化数据库...");

            var dbInitializer = new DatabaseInitializer(_logHelper);

            // 同步执行数据库初始化（启动时必须完成）
            dbInitializer.InitializeAsync().GetAwaiter().GetResult();

            _logHelper?.Information("数据库初始化完成");
        }
        catch (Exception ex)
        {
            _logHelper?.Error("数据库初始化失败", ex);
            System.Diagnostics.Debug.WriteLine($"数据库初始化失败: {ex.Message}");
            System.Diagnostics.Debug.WriteLine(ex.StackTrace);

            // 数据库初始化失败是致命错误，显示错误并退出
            AppDialog.Show(
                Localize(
                    "App.DatabaseInitializationFailedFormat",
                    "Database initialization failed: {0}\n\nThe application will exit.",
                    ex.Message),
                Localize("AppName", Constants.APP_DISPLAY_NAME),
                AppDialogButtons.Ok,
                AppDialogIcon.Error);
            Environment.Exit(1);
        }
    }

    private static bool ApplyPendingRestore()
    {
        try
        {
            var baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
            var manager = new PendingRestoreManager(
                DatabaseFactory.DatabasePath,
                Path.Combine(baseDirectory, Constants.CONFIG_DIRECTORY),
                Path.Combine(baseDirectory, "Data", "Temp", "PendingRestore"),
                new SqliteSnapshotService());
            var restored = manager.ApplyIfPresentAsync().GetAwaiter().GetResult();
            if (restored)
            {
                _logHelper?.Information("待恢复备份已成功应用");
            }

            return true;
        }
        catch (Exception ex)
        {
            _logHelper?.Error("应用待恢复备份失败", ex);
            AppDialog.Show(
                Localize(
                    "App.PendingRestoreFailedFormat",
                    "Backup restoration failed. The original database has been preserved.\n\n{0}",
                    ex.Message),
                Localize("AppName", Constants.APP_DISPLAY_NAME),
                AppDialogButtons.Ok,
                AppDialogIcon.Error);
            return false;
        }
    }

    private static string Localize(string key, string fallback, params object[] args)
    {
        var template = Current?.TryFindResource(key)?.ToString();
        if (string.IsNullOrWhiteSpace(template))
        {
            template = fallback;
        }

        return args.Length == 0 ? template : string.Format(template, args);
    }

    /// <summary>
    /// 配置服务
    /// </summary>
    private static void ConfigureServices(IServiceCollection services)
    {
        // ========== Singleton 服务 ==========
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<ISessionService, SessionService>();
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<ILocalizationService, LocalizationService>();
        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<IAuthenticationService, AuthenticationService>();
        services.AddSingleton<IBackupService, BackupService>();
        services.AddSingleton<IActivationService, ActivationService>();
        services.AddSingleton<IAppUpdateService, AppUpdateService>();
        services.AddSingleton<IReportReferenceRangeService, ReportReferenceRangeService>();
        services.AddSingleton<IFourGInterconnectionService>(provider =>
            new FourGInterconnectionService(provider.GetRequiredService<ISettingsService>(), _logHelper));

        // ========== Transient 服务 ==========
        services.AddTransient<IPatientService, PatientService>();
        services.AddTransient<IMeasurementService, MeasurementService>();
        services.AddTransient<IReportService, ReportService>();
        services.AddSingleton<AnalysisCompletionPersistenceService>();
        services.AddSingleton<AnalysisConsistencyRepairService>();
        services.AddTransient<AnalysisReportCoordinator>();
        services.AddTransient<IUserService, UserService>();
        services.AddTransient<IExportImportService, ExportImportService>();
        services.AddTransient<IDepartmentService, DepartmentService>();
        services.AddTransient<IAnalysisOutputReader, AnalysisOutputReader>();
        services.AddTransient<IAnalysisPackageService, AnalysisPackageService>();
        services.AddTransient<IMeasurementVideoValidationService, MeasurementVideoValidationService>();
        services.AddTransient<IMeasurementWorkflowResumeService, MeasurementWorkflowResumeService>();
        services.AddSingleton<IMeasurementWorkflowCoordinator, MeasurementWorkflowCoordinator>();
        services.AddSingleton<IGaitAnalysisService, GaitAnalysisService>();
        services.AddTransient<IChartService, ChartService>();
        services.AddTransient<FfmpegCameraRecordingService>();
        services.AddSingleton<DahengCameraRuntime>();
        services.AddTransient<IDameTriggerService, DameE3014NhTriggerService>();
        services.AddSingleton<IRuntimeDependencyPreflightService, RuntimeDependencyPreflightService>();
        services.AddTransient<DahengCameraRecordingService>();
        services.AddTransient<ICameraRecordingService, CameraRecordingServiceSelector>();
        services.AddSingleton<ICameraCaptureSettingsService, CameraCaptureSettingsService>();

        // ========== ViewModel 注册 ==========
        services.AddTransient<MainWindowViewModel>();
        services.AddTransient<AboutDialogViewModel>();
        services.AddTransient<ActivationViewModel>();
        services.AddTransient<LoginViewModel>();
        services.AddTransient<PatientSelectionViewModel>();
        services.AddTransient<PatientEditViewModel>();
        services.AddTransient<MainContainerViewModel>();
        services.AddTransient<DataManagementViewModel>();
        services.AddTransient<MeasurementDetailViewModel>();
        services.AddTransient<GaitAnalysisDetailViewModel>();
        services.AddTransient<ReportPreviewDialogViewModel>();
        services.AddTransient<ReportViewModel>();
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<CameraCaptureDialogViewModel>();
        services.AddTransient<DahengCameraTestDialogViewModel>();

        // Settings 子 ViewModel
        services.AddTransient<ViewModels.Settings.GeneralSettingsViewModel>();
        services.AddTransient<ViewModels.Settings.UserManagementViewModel>();
        services.AddTransient<ViewModels.Settings.DepartmentManagementViewModel>();
        services.AddTransient<ViewModels.Settings.UnitSettingsViewModel>();
        services.AddTransient<ViewModels.Settings.DataManagementSettingsViewModel>();
        services.AddTransient<ViewModels.Settings.SystemInfoViewModel>();

        // Measurement 模块 ViewModel
        services.AddSingleton<ViewModels.Measurement.Step4AnalyzeViewModel>();
        services.AddSingleton<ViewModels.Measurement.MeasurementViewModel>();


        // ========== View 注册 ==========
        services.AddTransient<MainWindow>();
        services.AddTransient<Views.ActivationView>();
        services.AddTransient<Views.LoginView>();
        services.AddTransient<Views.PatientSelectionView>();
        services.AddTransient<Views.Dialogs.PatientEditDialog>();
        services.AddTransient<Views.MainContainerView>();
        services.AddTransient<Views.DataManagementView>();
        services.AddTransient<Views.ReportView>();
        services.AddTransient<Views.SettingsView>();
        services.AddTransient<Views.Dialogs.MeasurementDetailDialog>();
        services.AddTransient<Views.Dialogs.ReportPreviewDialog>();
        services.AddTransient<Views.Dialogs.ConfirmDialog>();
        services.AddTransient<Views.Dialogs.AboutDialog>();
        services.AddTransient<Views.Dialogs.CameraCaptureDialog>();
        services.AddTransient<Views.Dialogs.DahengCameraTestDialog>();

        // Measurement 模块 View
        services.AddTransient<Views.Measurement.MeasurementView>();

    }
}

