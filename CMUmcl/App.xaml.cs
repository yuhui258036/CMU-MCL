using System;
using System.Windows;
using System.Threading;
using CMUmcl.Update;
using CMUmcl.Auth;
using CMUmcl.Content;
using CMUmcl.Launch;

namespace CMUmcl
{
    public partial class App : Application
    {
        private YggdrasilClient? _client;
        private AuthStore? _store;
        private ResourceManifestClient? _manifestClient;
        private PackInstaller? _installer;
        private InstalledStateStore? _installedState;
        private SettingsStore? _settingsStore;
        private LaunchService? _launchService;
        private LocalInstanceService? _localInstanceService;
        private Mutex? _installGate;
        private bool _ownsInstallGate;
        private SchematicOpenChannel? _openChannel;

        protected override void OnStartup(StartupEventArgs e)
        {
            AppDomain.CurrentDomain.UnhandledException += (_, ev) => { if(ev.ExceptionObject is Exception ex) System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "sandbox-error.log"), ex.GetType().FullName + "\n" + ex.StackTrace); };
            base.OnStartup(e);
            CMUmcl.Appearance.DpiWindowBehavior.Initialize();
            LauncherPaths.RootOverride = System.IO.Path.Combine(AppContext.BaseDirectory, "sandbox-data");

            string? schematic = null;
            if (e.Args.Length == 1 && SchematicFile.IsSupportedPath(e.Args[0]))
            {
                schematic = e.Args[0];
            }
            else if (e.Args.Length != 0)
            {
                // An explicit data root is never forwarded to another launcher.
                if (e.Args.Length != 2 || e.Args[0] != "--data-directory" || !Compat.IsPathFullyQualified(e.Args[1]))
                {
                    MessageBox.Show("请选择单个本机 .litematic 投影文件，或使用 --data-directory <绝对路径>。", "CMUmcl");
                    Shutdown();
                    return;
                }
                LauncherPaths.RootOverride = e.Args[1];
            }

            _installGate = new Mutex(false, UpdateProtocol.InstallLockName(AppContext.BaseDirectory));
            try { _ownsInstallGate = _installGate.WaitOne(0); }
            catch (AbandonedMutexException) { _ownsInstallGate = true; }
            if (!_ownsInstallGate)
            {
                if (e.Args.Length > 1 || !SchematicOpenChannel.TrySend(schematic))
                    MessageBox.Show("此目录的客户端已在运行或正在更新，请稍后再打开。", "CMUmcl");
                Shutdown();
                return;
            }

            _openChannel = new SchematicOpenChannel(OpenRequest);
            _settingsStore = new SettingsStore();
            _settingsStore.Load();
            CMUmcl.Network.LauncherProxy.Initialize();
            CMUmcl.Appearance.AppearanceManager.Initialize(SettingsStore.Current);
            OpenRequest(schematic);
        }

        private void OpenRequest(string? schematic)
        {
            if (schematic != null)
            {
                // A file-only launch needs no account, game instance, or login dialog.
                SchematicPreviewWindow.Open(schematic);
                if (_client == null) ExitUnlessPreviewing();
                return;
            }

            Window? existing = Windows.OfType<LoginWindow>().FirstOrDefault();
            existing ??= Windows.OfType<MainWindow>().FirstOrDefault();
            if (existing != null)
            {
                if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
                existing.Activate();
                return;
            }

            LauncherPaths.EnsureDirectories();
            _client ??= new YggdrasilClient();
            _store ??= new AuthStore();
            _manifestClient ??= new ResourceManifestClient();
            _installedState ??= new InstalledStateStore();
            _installer ??= new PackInstaller(_installedState);
            _launchService ??= new LaunchService(_client, _store, _installedState, _settingsStore!);
            _localInstanceService ??= new LocalInstanceService(_installedState);

            // A saved session opens the main window at once; the skin site is asked in the
            // background, so a slow or unreachable server never holds up startup. Launching a
            // game validates the session again regardless.
            AuthSession? session = LoadSavedSession();
            if (session == null) ShowLoginGate();
            else ShowMainWindow(session, verified: false);
        }

        /// <summary>Reads the saved session without contacting the skin site.</summary>
        private AuthSession? LoadSavedSession()
        {
            var saved = _store!.LoadSession();
            if (saved == null)
                return null;

            // Ensure the clientToken is stable even if the file predates it.
            if (string.IsNullOrWhiteSpace(saved.ClientToken))
            {
                saved.ClientToken = _store.GetOrCreateClientToken();
            }

            try { AuthSessionGate.RequireComplete(saved); }
            catch (YggdrasilException)
            {
                _store.ClearSession();
                return null;
            }
            return saved;
        }

        private LoginWindow CreateLogin() => new(_client!, _store!)
        {
            Title = $"CMUmcl — NET48 {LauncherUpdateClient.CurrentVersion} 登录"
        };

        // A modal startup dialog would disable an already-open standalone preview.
        private void ShowLoginGate()
        {
            var login = CreateLogin();
            login.IsLauncherWindow = true;
            login.Closed += (_, _) =>
            {
                if (login.ResultSession != null) ShowMainWindow(login.ResultSession);
                else ExitUnlessPreviewing();
            };
            MainWindow = login;
            login.Show();
        }

        private void ExitUnlessPreviewing()
        {
            var viewer = Windows.OfType<SchematicPreviewWindow>().FirstOrDefault();
            if (viewer == null) { Shutdown(); return; }
            MainWindow = viewer;
            // The user can open the launcher again while this preview is still visible.
            viewer.Closed -= LastPreviewClosed;
            viewer.Closed += LastPreviewClosed;
        }

        private void LastPreviewClosed(object? sender, EventArgs e)
        {
            if (!Windows.OfType<Window>().Any(w => w is CMUmcl.MainWindow or LoginWindow)) Shutdown();
        }

        /// <summary>Shows the main window; on logout, returns to the login gate.</summary>
        private void ShowMainWindow(AuthSession session, bool verified = true)
        {
            var main = new MainWindow(session, _store!, _manifestClient!, _installer!, _installedState!, _launchService!, _settingsStore!, _localInstanceService!);
            main.ReauthenticateForLaunch = () =>
            {
                var login = CreateLogin();
                login.Owner = main;
                return Task.FromResult(login.ShowDialog() == true ? login.ResultSession : null);
            };
            bool loggingOut = false;

            main.Title = "CMUmcl \u2014 NET48 " + CMUmcl.Update.LauncherUpdateClient.CurrentVersion.ToString();
            main.LogoutRequested += () => loggingOut = true;

            main.Closed += (_, _) =>
            {
                if (loggingOut) ShowLoginGate();
                else ExitUnlessPreviewing();
            };

            MainWindow = main;
            main.Show();
            if (!verified) _ = main.VerifyRestoredSessionAsync((saved, ct) => _launchService!.EnsureValidSessionAsync(saved, ct));
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _openChannel?.Dispose();
            _client?.Dispose();
            _manifestClient?.Dispose();
            _installer?.Dispose();
            _launchService?.Dispose();
            if (_ownsInstallGate) _installGate?.ReleaseMutex();
            _installGate?.Dispose();
            CMUmcl.Network.LauncherProxy.Shutdown();
            base.OnExit(e);
        }
    }
}
