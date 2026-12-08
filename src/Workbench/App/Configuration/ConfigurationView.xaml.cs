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
                string address = Text("ServerAddress");
                return !Remote ? Loc.Current["Config.LocalAddress"] : address.Length == 0 ? Loc.Current["Config.NoAddress"]
                    : "http://" + EndpointHost(address) + ":" + Text("ServerPort") + "/mcp";
            }
        }
        private static string EndpointHost(string address) => IPAddress.TryParse(address, out var ip)
            && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "[" + ip + "]" : address;

        public string SelectedReleaseKey
        {
            get { return SelectedVersion; }
            set { Find<ComboBox>("Version").SelectedValue = TiaVersionCatalog.RequireRunnable(value).Key; }
        }
        public void SetReleaseEnabled(bool enabled) { Find<ComboBox>("Version").IsEnabled = enabled && !LocksRelease; }
        public Func<bool>? CanUpdate { get; set; }
        private Process? server;
        private int listeningPort;
        private UpdateInfo? latest;   // last successful update check
        private int logEntries;
        private readonly ConcurrentQueue<string> pendingLog = new();
        private int logQueued;
        private bool tiaDetected;
        private string? lastTestResult;
        private bool lastTestFailed;
        private bool busy, closing;
        private bool updatingClientSwitch;
        private T Find<T>(string name) where T : FrameworkElement {
            return (T)(FindName(name) ?? Window.FindName(name) ?? ((TiaOpenness.Gui.Views.SettingsView)Window.FindName("SettingsContent")).FindName(name)); }
        private string Text(string name) { return Find<TextBox>(name).Text.Trim(); }
        private string SelectedVersion
        {
            get
            {
                var selected = Find<ComboBox>("Version").SelectedItem as TiaVersionDescriptor;
                if (selected == null) throw new InvalidOperationException(Loc.Current["Config.SelectRelease"]);
                return TiaVersionCatalog.RequireRunnable(selected.Key).Key;
            }
        }
        private string StatePath => Path.Combine(serverStateDirectory ?? ConfigCore.StateDirectory, "http-v" + SelectedVersion + ".json");
        // Both transports use the same configuration page.
        private bool Remote { get { return Find<RadioButton>("RemoteNav").IsChecked == true; } }

        public ConfigurationView(Window owner, string bundleRoot, bool loadExisting = true)
            : this(owner, bundleRoot, loadExisting, null) { }

        internal ConfigurationView(Window owner, string bundleRoot, bool loadExisting, ConfigurationPreview? preview, string? serverStateDirectory = null)
        {
            this.preview = preview;
            this.serverStateDirectory = serverStateDirectory;
            Window = owner;
            root = preview == null ? TiaOpenness.Shared.BundleLayout.RequireWorkbenchRoot(AppContext.BaseDirectory, bundleRoot) : bundleRoot;
            InitializeComponent();
            ((INotifyCollectionChanged)HostList.Items).CollectionChanged += (_, _) => UpdateHostsCard();
            InitializeHosts(loadExisting && preview == null);
            var versions = Find<ComboBox>("Version");
            versions.ItemsSource = TiaVersionCatalog.Runnable.ToList();
            versions.SelectedValue = preview?.ReleaseKey ?? (owner.DataContext as MainViewModel)?.SelectedReleaseKey
                ?? TiaOpenness.Core.Environment.WorkbenchReleaseSelection.DefaultKey(root, Array.Empty<string>());
            InitializeReleaseTiles();
            InitializeClients();
            RemoteNav.Checked += delegate { Mode(true); };
            LocalNav.Checked += delegate { Mode(false); };
            ServerAddress.TextChanged += OnEndpointChanged;
            ServerPort.TextChanged += OnEndpointChanged;
            Click("BrowseTia", delegate {
                using (var dialog = new System.Windows.Forms.FolderBrowserDialog {
                        Description = Loc.Current.T("Config.BrowseTiaDescription", SelectedVersion), SelectedPath = Text("TiaPath") })
                    if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) Find<TextBox>("TiaPath").Text = dialog.SelectedPath;
            });
            Click("DetectTia", () => StartInstallationScan(explicitRequest: true));
            TiaPath.TextChanged += (_, _) =>
            {
                pendingTiaPathRelease = null;
                UpdateAssemblyStatus(); UpdateStdioCommand(); UpdateJsonPreview();
            };
            Click("CopyEndpoint", () => CopyConnection(ServiceEndpoint));
            Click("CopyStdio", () => CopyConnection(StdioCommand.Text));
            Click("SaveBoth", OnSaveBoth);
            Click("StartServer", OnStartServer);
            ClickAsync("StopServer", OnStopServer);
            ClickAsync("Network", OnNetwork);
            ClickAsync("TestClient", OnTestClient);
            Click("ClearLog", delegate
            {
                while (pendingLog.TryDequeue(out _)) { }
                activityLog = ""; ActivityLog.LogText = ""; logEntries = 0; UpdateLogCount();
                Notify(ToastKind.Success, LocalizedText.Key("Toast.Cleared"), "configuration-log");
            });
            ClickAsync("CheckUpdate", () => OnCheckUpdate(true));
            Click("RunUpdate", OnRunUpdate);
            Click("OpenReleases", delegate {
                    Process
                        .Start(new ProcessStartInfo(latest != null && latest.ReleaseUrl != null ? latest.ReleaseUrl : UpdateCheck
                                .ReleasePageUrl(UpdateCheck.Repository)) {
                            UseShellExecute = true });
                });
            Click("OpenProjectPage", delegate { Process.Start(new ProcessStartInfo("https://github.com/" + UpdateCheck.Repository) { UseShellExecute = true });
                });
            ShowInstalledVersion();
            Version.SelectionChanged += delegate {
                Guard(delegate { LoadServer(loadExisting && preview == null); });
                UpdateReleaseSelection();
                UpdateLink();
                ReleaseChanged?.Invoke(this, EventArgs.Empty);
            };
            if (loadExisting && preview == null)
            {
                var workArea = MainWindow.StartupWorkArea();
                Window.Width = MainWindow.ClampStartupDimension(Window.Width, Window.MinWidth, workArea.Width);
                Window.Height = MainWindow.ClampStartupDimension(Window.Height, Window.MinHeight, workArea.Height);
                Guard(delegate { LoadServer(true); });
                if (Text("ServerAddress").Length == 0) Guard(LoadClient);
                if (Text("ServerAddress").Length == 0) LocalNav.IsChecked = true;
                var ignored = OnCheckUpdate(false);   // background; the band reports the outcome, nothing blocks
            }
            else if (preview == null) {
                Find<TextBox>("TiaPath").Text = Path
                    .Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles), "Siemens", "Automation", TiaVersionCatalog
                        .Get(SelectedVersion).InstallFolder);
                DetectTiaPath(false);
            }
            else
            {
                TiaPath.Text = preview.InstallPath;
                ServerAddress.Text = preview.Address;
                listeningPort = int.Parse(ServerPort.Text, System.Globalization.CultureInfo.InvariantCulture);
                StopServer.IsEnabled = preview.Running;
                LocalNav.IsChecked = preview.Local;
                RemoteNav.IsChecked = !preview.Local;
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
            Action update = delegate { Find<FrameworkElement>(name).SetValue(property, Loc.Current.T(key, args)); };
            localizedText[name] = update;
            update();
        }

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
            var release = (TiaVersionDescriptor)Version.SelectedItem;
            var path = TiaPath.Text.Trim();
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
                tile.Checked += (_, _) => Version.SelectedValue = release.Key;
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

        private RadioButton SelectedReleaseTile => ReleaseTiles.Children.Cast<RadioButton>().Single(tile => Equals(tile.Content, Version.SelectedItem));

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

        private void Click(string name, Action action) { Find<Button>(name).Click += delegate { Guard(action); }; }
        private void ClickAsync(string name, Func<Task> action) {
            Find<Button>(name).Click += async (_, _) => { try { await action(); } catch (Exception ex) { Report(ex); } }; }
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
            Find<TextBlock>("Transport").Text = remote ? "HTTP" : "stdio";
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
        private void OnEndpointChanged(object sender, TextChangedEventArgs e)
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
                port = int.Parse(Text("ServerPort"), System.Globalization.CultureInfo.InvariantCulture);
                string address = Text("ServerAddress");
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
            Find<TextBlock>("DetectionSource").ToolTip = found.Value;
            if (found.Key != null) {
                Find<TextBox>("TiaPath").Text = found.Key; Append(Loc.Current.T("Config.TiaDetected", SelectedVersion, found.Value, found.Key)); }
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
            Find<RadioButton>(mode == 0 ? "RemoteNav" : "LocalNav").IsChecked = true;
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
