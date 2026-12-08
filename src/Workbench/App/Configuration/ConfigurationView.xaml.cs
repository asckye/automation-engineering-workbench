extern alias PlcRendering;
using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Threading;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using TiaOpenness.Gui;
using TiaOpenness.Gui.ViewModels;
using TiaOpenness.Gui.Views;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TiaMcp.Versioning;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Controls;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Common;
using System.Windows.Controls.Primitives;
using TiaOpenness.Shared;
using ToolUsageCatalog = PlcRendering::TiaOpenness.Shared.ToolUsageCatalog;

namespace TiaMcpConfigurator
{
    public sealed partial class ConfigurationView : UserControl, IDisposable
    {
        public Window Window { get; private set; }
        internal ClientsView Clients { get; } = new();
        private readonly string root;
        private readonly string? serverStateDirectory;
        public event EventHandler? ServiceStateChanged;
        public event EventHandler? ReleaseChanged;
        private readonly ConfigurationPreview? preview;
        private CancellationTokenSource? scanCancellation;
        private Dictionary<string, KeyValuePair<string?, string>>? releaseDetections;
        private string? pendingTiaPathRelease;
        internal Task InstallationScanTask { get; private set; } = Task.CompletedTask;
        private int assemblyStatusRequest;
        private string clientInstructions = "";
        private string activityLog = "";
        internal string ActivityLogText => activityLog;
        private bool DisplayRunning => preview?.Running ?? HasRunningServer;
        public bool HasRunningServer { get { return server != null && !server.HasExited; } }
        public bool LocksRelease { get { return busy || HasRunningServer; } }
        public string ServiceStateKey { get { return !Remote ? "Config.Local" : DisplayRunning ? "Config.Running" : "Config.Idle"; } }
        public string ServiceEndpoint
        {
            get
            {
                string address = AddressText;
                return !Remote ? Loc.Current["Config.LocalAddress"] : address.Length == 0 ? Loc.Current["Config.NoAddress"]
                    : "http://" + EndpointHost(address) + ":" + PortText + "/mcp";
            }
        }
        private static string EndpointHost(string address) => IPAddress.TryParse(address, out var ip)
            && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "[" + ip + "]" : address;

        public string SelectedReleaseKey
        {
            get { return SelectedVersion; }
            set { Model.ReleaseKey = TiaVersionCatalog.RequireRunnable(value).Key; }
        }
        public void SetReleaseEnabled(bool enabled) { Model.ReleaseEnabled = enabled && !LocksRelease; }
        public Func<bool>? CanUpdate { get; set; }
        private Process? server;
        private int listeningPort;
        private int logEntries;
        private readonly ConcurrentQueue<string> pendingLog = new();
        private int logQueued;
        private bool tiaDetected;
        private string? lastTestResult;
        private bool lastTestFailed;
        private bool busy, closing;
        private bool updatingClientSwitch;
        internal ConfigurationViewModel Model { get; }
        // The update and package lines live on the owner's settings page.
        private readonly SettingsView settingsPage;
        private readonly AsyncCommand stopServiceThenClose;
        private readonly bool loadExistingServer;
        private string AddressText => Model.Address.Trim();
        private string PortText => Model.Port.Trim();
        private string TiaPathText => Model.TiaPath.Trim();
        private string SelectedVersion
        {
            get
            {
                var selected = Model.SelectedRelease;
                if (selected == null) throw new InvalidOperationException(Loc.Current["Config.SelectRelease"]);
                return TiaVersionCatalog.RequireRunnable(selected.Key).Key;
            }
        }
        private string StatePath => Path.Combine(serverStateDirectory ?? ConfigCore.StateDirectory, "http-v" + SelectedVersion + ".json");
        // Both transports use the same configuration page.
        private bool Remote => Model.IsRemote;

        public ConfigurationView(Window owner, string bundleRoot, bool loadExisting = true)
            : this(owner, bundleRoot, loadExisting, null) { }

        internal ConfigurationView(Window owner, string bundleRoot, bool loadExisting, ConfigurationPreview? preview, string? serverStateDirectory = null)
        {
            this.preview = preview;
            this.serverStateDirectory = serverStateDirectory;
            Window = owner;
            root = preview == null ? TiaOpenness.Shared.BundleLayout.RequireWorkbenchRoot(AppContext.BaseDirectory, bundleRoot) : bundleRoot;
            loadExistingServer = loadExisting && preview == null;
            settingsPage = Window.FindName("SettingsContent") as SettingsView
                ?? throw new InvalidOperationException("The configuration page needs its owner's settings page.");
            Model = new ConfigurationViewModel
            {
                ReleaseKey = preview?.ReleaseKey ?? (owner.DataContext as MainViewModel)?.SelectedReleaseKey
                    ?? TiaOpenness.Core.Environment.WorkbenchReleaseSelection.DefaultKey(root, Array.Empty<string>()),
                TestConnection = Command(OnTestClient),
                CopyEndpoint = Command(() => CopyConnection(ServiceEndpoint)),
                CopyStdio = Command(() => CopyConnection(StdioCommand.Text)),
                CopyClientJson = Command(() => {
                    CopyClientText(Clients.JsonText.Text);
                    Notify(ToastKind.Success, LocalizedText.Key("Config.FormatCopied", PreviewFormatName), "copy");
                }),
                WriteClients = Command(() => SaveClients(Remote)),
                SaveConnection = Command(OnSaveBoth),
                StartService = Command(OnStartServer),
                StopService = Command(OnStopServer),
                ConfigureNetwork = Command(OnNetwork),
                BrowseInstallation = Command(BrowseInstallation),
                DetectInstallation = Command(() => StartInstallationScan(explicitRequest: true)),
                ClearLog = Command(ClearActivityLog),
                RefreshHosts = Command(RefreshHostListAsync),
                CheckUpdate = Command(() => OnCheckUpdate(true)),
                RunUpdate = Command(OnRunUpdate),
                OpenReleases = Command(OpenReleasePage),
                OpenProjectPage = Command(() => OpenPage("https://github.com/" + UpdateCheck.Repository)),
            };
            stopServiceThenClose = Command(StopServiceThenClose);
            // Set before the XAML loads, so its bindings attach to the model while the page is built.
            DataContext = Model;
            InitializeComponent();
            var versions = Version;
            versions.ItemsSource = TiaVersionCatalog.Runnable.ToList();
            ((INotifyCollectionChanged)HostList.Items).CollectionChanged += (_, _) => UpdateHostsCard();
            InitializeHosts(loadExistingServer);
            InitializeReleaseTiles();
            InitializeClients();
            Model.PropertyChanged += OnModelChanged;
            Run(BrowseTia, Model.BrowseInstallation);
            Run(DetectTia, Model.DetectInstallation);
            Run(CopyEndpoint, Model.CopyEndpoint);
            Run(CopyStdio, Model.CopyStdio);
            Run(SaveBoth, Model.SaveConnection);
            Run(StartServer, Model.StartService);
            Run(StopServer, Model.StopService);
            Run(Network, Model.ConfigureNetwork);
            Run(TestClient, Model.TestConnection);
            Run(ClearLog, Model.ClearLog);
            Run(settingsPage.CheckUpdate, Model.CheckUpdate);
            Run(settingsPage.RunUpdate, Model.RunUpdate);
            Run(settingsPage.OpenReleases, Model.OpenReleases);
            Run(settingsPage.OpenProjectPage, Model.OpenProjectPage);
            ShowInstalledVersion();
            if (loadExistingServer)
            {
                var workArea = MainWindow.StartupWorkArea();
                Window.Width = MainWindow.ClampStartupDimension(Window.Width, Window.MinWidth, workArea.Width);
                Window.Height = MainWindow.ClampStartupDimension(Window.Height, Window.MinHeight, workArea.Height);
                Guard(delegate { LoadServer(true); });
                if (AddressText.Length == 0) Guard(LoadClient);
                if (AddressText.Length == 0) Model.IsRemote = false;
                var ignored = OnCheckUpdate(false);   // background; the band reports the outcome, nothing blocks
            }
            else if (preview == null) {
                Model.TiaPath = Path
                    .Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles), "Siemens", "Automation", TiaVersionCatalog
                        .Get(SelectedVersion).InstallFolder);
                DetectTiaPath(false);
            }
            else
            {
                Model.TiaPath = preview.InstallPath;
                Model.Address = preview.Address;
                listeningPort = int.Parse(Model.Port, System.Globalization.CultureInfo.InvariantCulture);
                StopServer.IsEnabled = preview.Running;
                Model.IsRemote = !preview.Local;
            }
            InstallDetails.IsExpanded = false;
            UpdateLanguage();
            Loc.Current.LanguageChanged += OnLanguageChanged;
            Append(Loc.Current["Config.Ready"]);
            Window.Closing += OnClosing;
            if (preview != null)
            {
                activityLog = preview.Log;
                ActivityLog.LogText = activityLog;
                logEntries = activityLog.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
                UpdateLogCount();
            }
            if (preview == null || preview.InstallationScan != null)
                StartInstallationScan(explicitRequest: false, waitForResults: !loadExisting && preview == null);
        }

        private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(ConfigurationViewModel.IsRemote):
                    // RemoteNav binds IsRemote; its group partner follows here, because two two-way bindings in one
                    // radio group overwrite each other while the group updates.
                    LocalNav.IsChecked = !Model.IsRemote;
                    Mode(Model.IsRemote);
                    break;
                case nameof(ConfigurationViewModel.Address) or nameof(ConfigurationViewModel.Port):
                    OnEndpointChanged();
                    break;
                case nameof(ConfigurationViewModel.TiaPath):
                    pendingTiaPathRelease = null;
                    UpdateAssemblyStatus(); UpdateStdioCommand(); UpdateJsonPreview();
                    break;
                case nameof(ConfigurationViewModel.ReleaseKey):
                    Guard(delegate { LoadServer(loadExistingServer); });
                    UpdateReleaseSelection();
                    UpdateLink();
                    ReleaseChanged?.Invoke(this, EventArgs.Empty);
                    break;
            }
        }

        private void BrowseInstallation()
        {
            using var dialog = new System.Windows.Forms.FolderBrowserDialog {
                Description = Loc.Current.T("Config.BrowseTiaDescription", SelectedVersion), SelectedPath = TiaPathText };
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) Model.TiaPath = dialog.SelectedPath;
        }

        private void ClearActivityLog()
        {
            while (pendingLog.TryDequeue(out _)) { }
            activityLog = ""; ActivityLog.LogText = ""; logEntries = 0; UpdateLogCount();
            Notify(ToastKind.Success, LocalizedText.Key("Toast.Cleared"), "configuration-log");
        }

        private static void OpenPage(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        private void OpenReleasePage() => OpenPage(Model.LatestUpdate?.ReleaseUrl ?? UpdateCheck.ReleasePageUrl(UpdateCheck.Repository));

        private void OnLanguageChanged(object? sender, EventArgs e) { UpdateLanguage(); }
        private void UpdateLanguage()
        {
            Mode(Remote); UpdateInstructions(); UpdateDetectionLabel(); UpdateReleaseCounts(); UpdateLastTest(); UpdateLogCount();
            foreach (var update in localizedText.Values) update();
        }

        // Retain format arguments for current labels; activity-log history stays as written.
        private readonly Dictionary<string, Action> localizedText = new Dictionary<string, Action>();
        private void SetLocalizedText(string name, DependencyProperty property, string key, params object[] args)
        {
            var element = SettingsItem(name);
            Action update = delegate { element.SetValue(property, Loc.Current.T(key, args)); };
            localizedText[name] = update;
            update();
        }

        // Localized lines this page writes on the settings page, by element name.
        private FrameworkElement SettingsItem(string name) => name switch
        {
            nameof(SettingsView.UpdateStateItem) => settingsPage.UpdateStateItem,
            nameof(SettingsView.UpdateInstalledItem) => settingsPage.UpdateInstalledItem,
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };

        private void UpdateDetectionLabel()
        {
            int count = ReleaseTiles.Children.Cast<RadioButton>().Count(tile => Equals(tile.Tag, true));
            ReleaseSummary.Text = Loc.Current["Config.ReleaseHint"];
            ReleaseSummary.ToolTip = Loc.Current.T(count == 1 ? "Config.OneRelease" : "Config.ReleaseCount", count);
            UpdateAssemblyStatus();
            UpdateDetectionChip();
        }

        private void UpdateDetectionChip()
        {
            DetectionSource.Text = Loc.Current[scanCancellation != null ? "Config.Detecting" : tiaDetected ? "Config.Detected" : "Config.NotDetected"];
            DetectionChip.Tag = scanCancellation == null && tiaDetected ? FeatureTone.Accent : FeatureTone.Muted;
        }

        private static readonly ConcurrentDictionary<string, (int Lite, int Tools)> ReleaseCounts = new();

        private void UpdateReleaseCounts()
        {
            var counts = ReleaseCounts.GetOrAdd(SelectedVersion, static key => {
                var entries = ToolUsageCatalog.ProfileEntries(key);
                return (entries.Count(entry => entry!["profiles"]!.AsArray().Any(profile => (string?)profile == "lite")), entries.Count);
            });
            LiteCount.Text = counts.Lite + " lite";
            ToolCount.Text = counts.Tools + " tools";
            LiteCount.ToolTip = Loc.Current.T("Config.LiteCount", counts.Lite);
            ToolCount.ToolTip = Loc.Current.T("Config.ToolCount", counts.Tools);
        }

        private void UpdateAssemblyStatus()
        {
            var release = TiaVersionCatalog.Get(SelectedVersion);
            var path = TiaPathText;
            int request = ++assemblyStatusRequest;
            bool verified = path.Equals(DetectedReleasePath(release.Key), StringComparison.OrdinalIgnoreCase);
            SetAssemblyStatus(verified);
            if (preview == null && !verified && path.Length > 0) _ = VerifyAssemblyPath(release, path, request);
        }

        private async Task VerifyAssemblyPath(TiaVersionDescriptor release, string path, int request)
        {
            bool verified = await Task.Run(() => release.FindApiDirectory(path) != null).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() =>
            {
                if (!closing && request == assemblyStatusRequest) SetAssemblyStatus(verified);
            });
        }

        private void SetAssemblyStatus(bool verified)
        {
            AssemblyStatus.Text = Loc.Current[verified ? "Config.AssembliesReady" : "Config.AssembliesMissing"];
            AssemblyStatus.SetResourceReference(TextBlock.ForegroundProperty, verified ? "Primer.ok" : "Primer.textFaint");
        }

        private void InitializeReleaseTiles()
        {
            ReleaseTiles.SizeChanged += (_, e) => ReleaseTiles.Columns = e.NewSize.Width >= 640 ? 8 : 4;
            foreach (var release in TiaVersionCatalog.All.Where(release => release.IsRunnable))
            {
                var tile = new RadioButton {
                    Content = release, ContentTemplate = (DataTemplate)FindResource("Configuration.Release"),
                    Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(6, 8, 6, 8), MinHeight = 52
                };
                ContrastSelection.SetActive(tile, false);
                AutomationProperties.SetName(tile, release.DisplayName);
                tile.Checked += (_, _) => Model.ReleaseKey = release.Key;
                ReleaseTiles.Children.Add(tile);
            }
            RefreshReleaseDetections();
            UpdateReleaseSelection();
        }

        private void RefreshReleaseDetections()
        {
            foreach (RadioButton tile in ReleaseTiles.Children)
            {
                var release = (TiaVersionDescriptor)tile.Content;
                SetTileDetection(tile, DetectedReleasePath(release.Key) != null);
            }
        }

        private string? DetectedReleasePath(string key) =>
            preview is { InstallationScan: null, Detected: true } && preview.ReleaseKey == key
                ? preview.InstallPath : releaseDetections?.GetValueOrDefault(key).Key;

        internal static Task<Dictionary<string, KeyValuePair<string?, string>>> ScanInstallations(List<ClientProfile>? cards,
            Action<ClientProfile, CancellationToken> detectClient, Func<string, KeyValuePair<string?, string>> detectRelease,
            CancellationToken token) => Task.Run(() =>
        {
            if (cards != null)
                foreach (var card in cards) { token.ThrowIfCancellationRequested(); detectClient(card, token); }
            var found = new Dictionary<string, KeyValuePair<string?, string>>();
            foreach (var release in TiaVersionCatalog.Runnable)
            {
                token.ThrowIfCancellationRequested();
                found.Add(release.Key, detectRelease(release.Key));
            }
            return found;
        }, token);

        private void StartInstallationScan(bool explicitRequest, bool waitForResults = false)
        {
            if (closing) return;
            if (preview is { InstallationScan: null })
            {
                RefreshReleaseDetections();
                UpdateReleaseSelection();
                return;
            }
            scanCancellation?.Cancel();
            InstallationScanTask = RunInstallationScan(explicitRequest, waitForResults);
        }

        private async Task RunInstallationScan(bool explicitRequest, bool waitForResults)
        {
            using var stop = new CancellationTokenSource();
            scanCancellation = stop;
            DetectTia.IsEnabled = false;
            UpdateSelectDetectedButton();
            UpdateDetectionChip();
            try
            {
                var cards = explicitRequest ? null : UndetectedClients();
                var scan = ScanInstallations(cards, preview?.InstallationScan?.DetectClient ?? ((card, _) => ClientProfiles.Detect(card)),
                    preview?.InstallationScan?.DetectRelease ?? ConfigCore.DetectTia, stop.Token);
                // Hosts opening without saved settings can consume or replace the client list as soon as construction returns.
                // Only wait for the worker in that mode. Asynchronous completion needs the WPF dispatcher context.
                if (!waitForResults) await Dispatcher.Yield(DispatcherPriority.Normal);
                var found = waitForResults ? scan.GetAwaiter().GetResult() : await scan;
                if (stop.IsCancellationRequested || closing) return;
                releaseDetections = found;
                if (cards != null) ApplyClientDetection(cards);
                RefreshReleaseDetections();
                UpdateReleaseSelection();
                if (explicitRequest || pendingTiaPathRelease == SelectedVersion)
                    PresentDetection(found[SelectedVersion], explicitRequest);
                pendingTiaPathRelease = null;
            }
            catch (Exception ex)
            {
                if (!stop.IsCancellationRequested && !closing) Report(ex);
            }
            finally
            {
                if (scanCancellation == stop)
                {
                    scanCancellation = null;
                    if (!closing)
                    {
                        DetectTia.IsEnabled = !busy;
                        UpdateSelectDetectedButton();
                        UpdateDetectionChip();
                    }
                }
            }
        }

        private static void SetTileDetection(RadioButton tile, bool installed)
        {
            tile.Tag = installed;
            UpdateReleaseTileSurface(tile);
            tile.SetResourceReference(StyleProperty, installed ? "Primer.Tile" : "Primer.Tile.Muted");
            tile.SetBinding(AutomationProperties.HelpTextProperty, TrExtension.CreateBinding(installed ? "Config.Detected" : "Config.NotDetected"));
        }

        private static void UpdateReleaseTileSurface(RadioButton tile)
        {
            bool selected = tile.IsChecked == true;
            tile.BorderThickness = new Thickness(selected ? 2 : 1);
            tile.SetResourceReference(Control.BackgroundProperty, selected || Equals(tile.Tag, true) ? "Primer.card" : "Primer.sidebar");
            tile.SetResourceReference(Control.ForegroundProperty, "Primer.text");
        }

        private RadioButton SelectedReleaseTile => ReleaseTiles.Children.Cast<RadioButton>()
            .Single(tile => ((TiaVersionDescriptor)tile.Content).Key == SelectedVersion);

        private void UpdateReleaseSelection()
        {
            var tile = SelectedReleaseTile;
            tile.IsChecked = true;
            foreach (RadioButton item in ReleaseTiles.Children) UpdateReleaseTileSurface(item);
            tiaDetected = (bool)tile.Tag;
            UpdateDetectionLabel();
            UpdateReleaseCounts();
        }

        private void UpdateLastTest()
        {
            HealthResult.Text = Loc.Current[lastTestFailed ? "Config.TestFailed" : lastTestResult == null ? "Config.NoProbe" : "Config.ProbeOk"];
            HealthResult.SetResourceReference(TextBlock.ForegroundProperty, lastTestFailed ? "Primer.destructiveText" :
                lastTestResult == null ? "Primer.textFaint" : "Primer.ok");
            TestClient.ToolTip = Loc.Current.T("Config.LastTest", lastTestResult ?? Loc.Current[lastTestFailed ? "Config.TestFailed" : "Config.TestNotRun"]);
            AutomationProperties.SetHelpText(TestClient, Loc.Current.T("Config.LastTest",
                lastTestResult ?? Loc.Current[lastTestFailed ? "Config.TestFailed" : "Mcp.TestNotRun"]));
        }
        private void UpdateLogCount()
        {
            LogCount.Text = Loc.Current.T(logEntries == 1 ? "Config.Entry" : "Config.Entries", logEntries);
        }

        // Buttons run their command from Click, so a raised Click event (UI Automation, tests) behaves like a press.
        private static void Run(ButtonBase button, AsyncCommand command) => button.Click += (_, _) => command.Execute(null);
        private AsyncCommand Command(Func<Task> action) => new(action, reportError: Report);
        private AsyncCommand Command(Action action) => new(() => { action(); return Task.CompletedTask; }, reportError: Report);
        private void Guard(Action action) { try { action(); } catch (Exception ex) { Report(ex); } }
        internal void SetStatus(string key, params object[] args) => Notify(
            key is "Config.Testing" or "Config.ConfiguringNetwork" ? ToastKind.Info : ToastKind.Success, LocalizedText.Key(key, args));
        private void Notify(ToastKind kind, LocalizedText text, string source = "configuration", LocalizedText title = default)
            => (Window as MainWindow)?.ShowToast(kind, text, source, title: title);
        private void ServiceStatus(bool active)
        {
            UpdateLink();
            if (ServiceStateChanged != null) ServiceStateChanged(this, EventArgs.Empty);
        }
        // Mode changes only presentation; existing configuration values stay in place.
        private void Mode(bool remote)
        {
            Clients.RelayNote.Visibility = remote ? Visibility.Visible : Visibility.Collapsed;
            Clients.RelayNote.ToolTip = remote ? Loc.Current["Config.RelayMode"] : null;
            UpdateHostsCard();
            AddressRow.IsEnabled = remote;
            ServerActions.IsEnabled = remote;
            TestClient.IsEnabled = remote;
            SaveBoth.IsEnabled = remote && !busy;
            UpdateLink();
        }
        private void UpdateHostsCard()
        {
            bool hasHosts = HostList.HasItems;
            NoHosts.Visibility = hasHosts ? Visibility.Collapsed : Visibility.Visible;
            HostList.Visibility = hasHosts ? Visibility.Visible : Visibility.Collapsed;
        }

        internal Func<ClientProfile, bool>? ConfirmClientSelection { get; set; }
        private void Append(string message)
        {
            if (closing) return;
            pendingLog.Enqueue(DateTime.Now.ToString("HH:mm:ss") + "   " + message + Environment.NewLine);
            while (pendingLog.Count > 1000) pendingLog.TryDequeue(out _);
            if (Interlocked.Exchange(ref logQueued, 1) == 0)
                Window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(FlushLog));
        }
        private void FlushLog()
        {
            Interlocked.Exchange(ref logQueued, 0);
            if (closing) return;
            var batch = new StringBuilder();
            while (pendingLog.TryDequeue(out var line)) batch.Append(line);
            string message = batch.ToString();
            activityLog += message;
            if (activityLog.Length > 40000)
            {
                int start = activityLog.IndexOf('\n', activityLog.Length - 40000);
                activityLog = start < 0 ? "" : activityLog[(start + 1)..];
            }
            ActivityLog.LogText = activityLog;
            logEntries = activityLog.Count(c => c == '\n'); UpdateLogCount();
        }
        private void OnEndpointChanged()
        {
            ProbeMetrics.Text = "";
            lastTestResult = null;
            lastTestFailed = false;
            UpdateLastTest();
            EndpointError.Text = "";
            EndpointError.Visibility = Visibility.Collapsed;
            UpdateLink();
        }

        private string ReadEndpoint(out int port, bool bind = false)
        {
            try
            {
                port = int.Parse(PortText, System.Globalization.CultureInfo.InvariantCulture);
                string address = AddressText;
                return bind ? ConfigCore.Prefix(address, port) : ConfigCore.EndpointPrefix(address, port);
            }
            catch (Exception error) when (error is FormatException or OverflowException or ArgumentException)
            {
                EndpointError.SetBinding(TextBlock.TextProperty, TrExtension.CreateBinding("Config.InvalidEndpoint"));
                EndpointError.Visibility = Visibility.Visible;
                throw;
            }
        }

        private void Report(Exception ex)
        {
            string message = ex.GetBaseException().Message;
            var http = ex as HttpListenerException;
            if (http != null) message = Loc.Current.T("Config.HttpListenFailed", http.NativeErrorCode, message);
            var web = ex as WebException;
            if (web != null)
            {
                var response = web.Response as HttpWebResponse;
                message = Loc.Current.T("Config.ConnectionFailed", message);
                if (response != null) response.Close();
            }
            Append(message);
            Notify(ToastKind.Error, LocalizedText.Literal(message), title: LocalizedText.Key("Config.NeedsAttention"));
        }
        // A path edit or another settings load supersedes an automatic request waiting for the first scan.
        private void DetectTiaPath(bool explicitRequest)
        {
            if (releaseDetections != null) PresentDetection(releaseDetections[SelectedVersion], explicitRequest);
            else if (!explicitRequest) pendingTiaPathRelease = SelectedVersion;
        }

        internal void PresentDetection(KeyValuePair<string?, string> found, bool explicitRequest)
        {
            tiaDetected = found.Key != null;
            SetTileDetection(SelectedReleaseTile, tiaDetected);
            UpdateDetectionLabel();
            DetectionSource.ToolTip = found.Value;
            if (found.Key != null) {
                Model.TiaPath = found.Key; Append(Loc.Current.T("Config.TiaDetected", SelectedVersion, found.Value, found.Key)); }
            if (explicitRequest)
            {
                var text = found.Key != null ? LocalizedText.Key("Config.TiaDetected", SelectedVersion, found.Value, found.Key)
                    : LocalizedText.Key("Config.TiaNotDetected", found.Value, SelectedVersion);
                if (found.Key == null) Append(text.Resolve());
                Notify(found.Key == null ? ToastKind.Warning : ToastKind.Success, text, "detect");
            }
        }
        private void SetBusy(bool value)
        {
            busy = value;
            Panes.IsEnabled = Clients.IsEnabled = !value;
            DetectTia.IsEnabled = !value && scanCancellation == null;
            SaveBoth.IsEnabled = !value && Remote;
            SetReleaseEnabled(CanUpdate?.Invoke() ?? true);
            if (ServiceStateChanged != null) ServiceStateChanged(this, EventArgs.Empty);
        }
        public void CapturePage(string path, int mode, bool scrollToBottom = false)
        {
            Model.IsRemote = mode == 0;
            Window.Show(); Window.UpdateLayout(); Window.Dispatcher.Invoke(new Action(delegate { }), DispatcherPriority.Render);
            if (scrollToBottom) ActivityLog.ScrollToEnd();
            // Render() draws the panel at its layout offset, so the bitmap must also cover the margin on
            // both sides — sizing it from ActualWidth alone cut the right edge (and the status pill with it).
            var content = (FrameworkElement)Window.Content;
            int width = (int)Math.Ceiling(content.ActualWidth + content.Margin.Left + content.Margin.Right);
            int height = (int)Math.Ceiling(content.ActualHeight + content.Margin.Top + content.Margin.Bottom);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(content);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(path)) encoder.Save(stream);
        }
        public void Dispose()
        {
            hostTimer.Stop(); hostTimer.Tick -= RefreshHostsTick;
            Model.PropertyChanged -= OnModelChanged;
            Window.Closing -= OnClosing;
            Loc.Current.LanguageChanged -= OnLanguageChanged;
            CancelOnClose();
            if (server != null && server.HasExited) { server.Dispose(); server = null; }
        }

        private void CancelOnClose()
        {
            closing = true;
            scanCancellation?.Cancel();
        }
    }

}
