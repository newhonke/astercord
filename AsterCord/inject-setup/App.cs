// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("AsterCord Installer")]
[assembly: AssemblyProduct("AsterCord")]
[assembly: AssemblyDescription("既存 Discord Phoenix / PTB / Canary / Electron 複数同時対応 AsterCord Vencord 風インストーラー")]

namespace AsterInject {
    internal sealed class InjectSetupWindow {
        internal readonly Window Window;
        internal T Find<T>(string name) where T : class { return (T)Window.FindName(name); }

        readonly StackPanel clientCards;
        readonly RoutedEventHandler resize;
        const int RowHeight = 42;
        readonly CheckBox optIntegrateShortcuts, optAutoClose, optAutostart, optLaunchAfter, optMigrate, optIntegrateUri, optWasm;
        readonly Expander advancedExpander, detailsExpander;
        readonly TextBox folder, result;
        readonly TextBlock integrateShortcutLabel, uriHint, target, status, outcomeSummary;
        readonly Button btnRefresh, btnPickCustomClient, pick;
        readonly Button btnInstall, btnRepair, btnUninstall, btnLaunch, copyPath;
        readonly ProgressBar bar;

        readonly string localAppData, roamingAppData, vencordPath, phoecordConfigDir, phoecordDataDir;
        readonly string desktopDir, startMenuProgramsDir;
        readonly ProcessOps processOps;
        readonly UriHandlerOps uriOps;
        readonly Brush neutralBrush, warnBrush, accentBrush, okBrush;

        readonly List<DetectedClient> customClients = new List<DetectedClient>();
        readonly HashSet<string> checkedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, CheckBox> cardCheckBoxes = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);
        List<DetectedClient> clients = new List<DetectedClient>();
        InstallState currentState = new InstallState();
        bool busy, lastWasRetire, initializedSelection;
        string completedPath;

        static Brush Ink(byte r, byte g, byte b) {
            return new SolidColorBrush(Color.FromRgb(r, g, b));
        }

        internal InjectSetupWindow(string defaultParent, string localApp, string roamingApp)
            : this(defaultParent, localApp, roamingApp, null, null) { }

        internal InjectSetupWindow(string defaultParent, string localApp, string roamingApp, ProcessOps customOps)
            : this(defaultParent, localApp, roamingApp, customOps, null) { }

        internal InjectSetupWindow(string defaultParent, string localApp, string roamingApp, ProcessOps customOps, UriHandlerOps customUriOps) {
            localAppData = localApp ?? "";
            roamingAppData = roamingApp ?? "";
            processOps = customOps;
            uriOps = customUriOps;
            vencordPath = Path.Combine(roamingAppData, "Vencord", "settings", "settings.json");
            phoecordConfigDir = Path.Combine(roamingAppData, "phoecord");
            phoecordDataDir = Path.Combine(roamingAppData, "phoecord");
            desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            startMenuProgramsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs));

            var asm = Assembly.GetExecutingAssembly();
            Window = Dialog.Load("form");
            Find<TextBlock>("VersionText").Text=Engine.VersionText;
            using (var mark = asm.GetManifestResourceStream("brand")) {
                if (mark != null) {
                    var icon = new IconBitmapDecoder(mark, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    var best = icon.Frames[0];
                    foreach (var frame in icon.Frames)
                        if (frame.PixelWidth <= 128 && (best.PixelWidth > 128 || frame.PixelWidth > best.PixelWidth))
                            best = frame;
                    Window.Icon = best;
                    var img = Find<Image>("Mark");
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    img.Source = best;
                }
            }

            var work = SystemParameters.WorkArea;
            Window.Height = Math.Min(Window.Height, work.Height - 16);
            Window.Width = Math.Min(Window.Width, work.Width - 16);

            clientCards = Find<StackPanel>("ClientCards");
            optIntegrateShortcuts = Find<CheckBox>("OptIntegrateShortcuts");
            optAutoClose = Find<CheckBox>("OptAutoClose");
            optAutostart = Find<CheckBox>("OptAutostart");
            optLaunchAfter = Find<CheckBox>("OptLaunchAfter");
            optMigrate = Find<CheckBox>("OptMigrate");
            optIntegrateUri = Find<CheckBox>("OptIntegrateUri");
            optWasm = Find<CheckBox>("OptWasm");
            advancedExpander = Find<Expander>("AdvancedExpander");
            detailsExpander = Find<Expander>("DetailsExpander");
            folder = Find<TextBox>("Folder");
            result = Find<TextBox>("Result");
            integrateShortcutLabel = Find<TextBlock>("IntegrateShortcutLabel");
            uriHint = Find<TextBlock>("UriHint");
            target = Find<TextBlock>("Target");
            status = Find<TextBlock>("Status");
            outcomeSummary = Find<TextBlock>("OutcomeSummary");
            btnRefresh = Find<Button>("BtnRefresh");
            btnPickCustomClient = Find<Button>("BtnPickCustomClient");
            pick = Find<Button>("Pick");
            btnInstall = Find<Button>("BtnInstall");
            btnRepair = Find<Button>("BtnRepair");
            btnUninstall = Find<Button>("BtnUninstall");
            btnLaunch = Find<Button>("BtnLaunch");
            copyPath = Find<Button>("CopyPath");
            bar = Find<ProgressBar>("Bar");

            neutralBrush = status.Foreground;
            warnBrush = Ink(222, 170, 170);
            accentBrush = okBrush = Ink(210, 210, 210);
            status.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding("Text"){Source=status});
            double compact=Window.Height;
            resize=delegate {
                int unusedRows = Math.Max(0, 3 - Math.Max(1, clients.Count));
                Window.Height=Math.Min(work.Height-16,compact-unusedRows*RowHeight
                    +(uriHint.Visibility==Visibility.Visible ? 20 : 0)+(advancedExpander.IsExpanded ? 184 : 0)
                    +(detailsExpander.Visibility==Visibility.Visible ? 30 : 0)+(detailsExpander.IsExpanded ? 215 : 0));
            };
            advancedExpander.Expanded+=resize;
            advancedExpander.Collapsed+=resize;
            detailsExpander.Expanded+=resize;
            detailsExpander.Collapsed+=resize;
            detailsExpander.IsVisibleChanged+=delegate {resize(null,null);};
            Window.PreviewKeyDown+= (sender,e)=>{
                if (!busy && !folder.IsKeyboardFocusWithin && !result.IsKeyboardFocusWithin && e.Key==Key.A &&
                    (Keyboard.Modifiers & ModifierKeys.Control)!=0) {
                    SetAllChecked((Keyboard.Modifiers & ModifierKeys.Shift)==0);
                    e.Handled=true;
                }
            };
            folder.Text = defaultParent ?? "";

            btnRefresh.Click += delegate { if (!busy) ReloadClientsAndState(); };
            btnPickCustomClient.Click += delegate { BrowseCustomClient(); };
            pick.Click += delegate { BrowseInstallParent(); };
            folder.TextChanged += delegate { if (!busy) RefreshUiState(); };
            btnInstall.Click += delegate { StartInstall(InstallMode.InstallOrUpdate); };
            btnRepair.Click += delegate { StartInstall(InstallMode.Repair); };
            btnUninstall.Click += delegate { StartUninstall(); };
            btnLaunch.Click += delegate { StartLaunchMany(GetCheckedInstalledClients()); };
            copyPath.Click += delegate { CopyCompletedPath(); };

            Window.PreviewKeyDown += (s, e) => {
                if (e.Key == Key.Escape) {
                    e.Handled = true;
                    if (!busy) Window.Close();
                }
            };
            Window.Closing += (s, e) => { if (busy) e.Cancel = true; };

            ReloadClientsAndState();
        }

        internal void SetAllChecked(bool isChecked) {
            checkedIds.Clear();
            if (isChecked) {
                foreach (var c in clients) checkedIds.Add(c.TargetId);
            }
            foreach (var kv in cardCheckBoxes) kv.Value.IsChecked = isChecked;
            RefreshUiState();
        }

        internal void SetTargetChecked(string targetId, bool isChecked) {
            if (isChecked) checkedIds.Add(targetId);
            else checkedIds.Remove(targetId);
            CheckBox cb;
            if (cardCheckBoxes.TryGetValue(targetId, out cb)) cb.IsChecked = isChecked;
            RefreshUiState();
        }

        internal List<DetectedClient> GetCheckedClients() {
            return clients.Where(c => checkedIds.Contains(c.TargetId)).ToList();
        }

        internal List<DetectedClient> GetCheckedInstalledClients() {
            return clients.Where(c => checkedIds.Contains(c.TargetId) && IsTargetInstalled(c)).ToList();
        }

        internal bool TryAddCustomClient(string rawFolder, out string error) {
            DetectedClient custom;
            if (!Engine.TryInspectCustomClient(rawFolder, out custom, out error))
                return false;
            var visible = clients.FirstOrDefault(c => String.Equals(c.RootDir, custom.RootDir, StringComparison.OrdinalIgnoreCase));
            if (visible != null) {
                SetTargetChecked(visible.TargetId, true);
                return true;
            }
            // An explicitly picked, previously hidden standard build keeps its ledger identity.
            var installed = currentState.InstalledTargets.FirstOrDefault(t =>
                String.Equals(t.RootDir, custom.RootDir, StringComparison.OrdinalIgnoreCase) &&
                t.TargetId == DetectedClient.MakeTargetId(custom.Channel, custom.Family, custom.RootDir, false));
            if (installed != null)
                custom = new DetectedClient(custom.Channel, custom.Family, custom.DisplayName, custom.Version,
                    custom.RootDir, custom.ExePath, custom.ClientDirArg, custom.BaseShortcutName, custom.ProcessName, false);
            customClients.RemoveAll(c => c.TargetId.Equals(custom.TargetId, StringComparison.OrdinalIgnoreCase));
            customClients.Add(custom);
            checkedIds.Add(custom.TargetId);
            initializedSelection = true;
            ReloadClientsAndState();
            return true;
        }

        void BrowseCustomClient() {
            if (busy) return;
            using (var dlg = new Forms.FolderBrowserDialog()) {
                dlg.ShowNewFolderButton = false;
                dlg.Description = "導入先の Discord フォルダー（DiscordCanary / DiscordPTB / phoenix-* / app-* 等）を選択してください。";
                if (!String.IsNullOrEmpty(localAppData) && Directory.Exists(localAppData))
                    dlg.SelectedPath = localAppData;
                if (dlg.ShowDialog() == Forms.DialogResult.OK) {
                    string err;
                    if (!TryAddCustomClient(dlg.SelectedPath, out err)) {
                        status.Foreground = warnBrush;
                        status.Text = err;
                    } else {
                        status.Foreground = accentBrush;
                        status.Text = "導入先を追加してチェックしました（複数選択可能）。";
                    }
                }
            }
        }

        bool IsTargetInstalled(DetectedClient c) {
            if (!currentState.IsInstalled && !currentState.IsLegacyOnly) return false;
            return currentState.InstalledTargets.Any(t => t.TargetId.Equals(c.TargetId, StringComparison.OrdinalIgnoreCase));
        }

        // Only removal groups sibling standard builds. Launch and repair still
        // require the actual target, and custom installations stay independent.
        static DetectedClient RemovalRow(List<DetectedClient> rows, InstalledTargetRecord t) {
            var exact = rows.FirstOrDefault(c => c.TargetId.Equals(t.TargetId, StringComparison.OrdinalIgnoreCase));
            if (exact != null || t.TargetId.StartsWith("custom:", StringComparison.OrdinalIgnoreCase)) return exact;
            return rows.FirstOrDefault(c => !c.IsCustom && c.Family == t.Family);
        }

        internal List<InstalledTargetRecord> GetCheckedRemovalTargets() {
            var selected = GetCheckedClients();
            return currentState.InstalledTargets.Where(t => selected.Contains(RemovalRow(clients, t))).ToList();
        }

        internal void ReloadClientsAndState() {
            currentState = Engine.InspectInstallState(folder.Text, phoecordDataDir);
            var discovered = Engine.DiscoverClients(localAppData);
            foreach (var cc in customClients) {
                if (!discovered.Any(d => d.TargetId.Equals(cc.TargetId, StringComparison.OrdinalIgnoreCase)))
                    discovered.Add(cc);
            }
            // Retain deleted/custom builds unless a standard row already covers them.
            foreach (var inst in currentState.InstalledTargets) {
                if (RemovalRow(discovered, inst) == null) {
                    bool isCustom = inst.TargetId.StartsWith("custom:", StringComparison.OrdinalIgnoreCase);
                    try {
                        var synth = new DetectedClient(
                            inst.Channel,
                            inst.Family,
                            !String.IsNullOrEmpty(inst.DisplayName) ? inst.DisplayName : (inst.Channel + " (" + inst.Family + ")"),
                            inst.Version,
                            inst.RootDir,
                            inst.ExePath,
                            inst.ClientDirArg,
                            inst.BaseShortcutName,
                            inst.ProcessName,
                            isCustom);
                        discovered.Add(synth);
                    } catch { }
                }
            }
            clients = discovered;
            var runningProcs = Engine.DetectRunningProcessNames(processOps);

            // Initial default check: all currently installed targets, or first detected client if none installed
            if (!initializedSelection && clients.Count > 0) {
                initializedSelection = true;
                checkedIds.Clear();
                foreach (var c in clients) {
                    if (currentState.InstalledTargets.Any(t => RemovalRow(clients, t) == c)) checkedIds.Add(c.TargetId);
                }
                if (checkedIds.Count == 0) checkedIds.Add(clients[0].TargetId);
            }

            clientCards.Children.Clear();
            cardCheckBoxes.Clear();
            if (clients.Count==0) {
                clientCards.Children.Add(new TextBlock {Text="「場所を指定」から Discord を追加できます。",Margin=new Thickness(14),Foreground=neutralBrush});
            }
            foreach (var c in clients) {
                string tip=(c.Channel == "phoenix" ? "Phoenix" : "Electron") + "\n" + c.ExePath;
                if (!File.Exists(c.ExePath)) tip+="\n本体なし";
                else if (runningProcs.Contains(c.ProcessName)) tip+="\n起動中";
                var siblings = currentState.InstalledTargets.Where(t => RemovalRow(clients, t) == c && t.TargetId != c.TargetId).ToList();
                foreach (var t in siblings) tip += "\n解除対象: " + t.ExePath;
                var cb=new CheckBox {
                    IsChecked=checkedIds.Contains(c.TargetId),Height=RowHeight,Padding=new Thickness(12,0,12,0),
                    BorderThickness=new Thickness(0,clientCards.Children.Count==0?0:1,0,0),ToolTip=tip
                };
                var line=new DockPanel();
                var stateText=new TextBlock {Text=IsTargetInstalled(c)?"導入済":siblings.Count>0?"別版導入済":"",Foreground=neutralBrush,FontSize=12,VerticalAlignment=VerticalAlignment.Center};
                DockPanel.SetDock(stateText,Dock.Right);
                line.Children.Add(stateText);
                line.Children.Add(new TextBlock {Text=c.DisplayName,MaxWidth=211,TextTrimming=TextTrimming.CharacterEllipsis});
                line.Children.Add(new TextBlock {Text=c.Version,Foreground=neutralBrush,FontSize=12,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0)});
                cb.Content=line;
                cb.Checked+=delegate {checkedIds.Add(c.TargetId);RefreshUiState();};
                cb.Unchecked+=delegate {checkedIds.Remove(c.TargetId);RefreshUiState();};
                cardCheckBoxes[c.TargetId]=cb;
                clientCards.Children.Add(cb);
            }

            string curUri = Engine.ReadDiscordUriCommandBestEffort(uriOps);
            if (!String.IsNullOrEmpty(curUri) &&
                curUri.IndexOf("phoecord-builds", StringComparison.OrdinalIgnoreCase) >= 0) {
                uriHint.Text = "検出: 現在の discord:// が古い別ビルドを指しています（" + curUri + "）";
                uriHint.Visibility = Visibility.Visible;
            } else {
                uriHint.Visibility = Visibility.Collapsed;
            }

            resize(null, null);
            RefreshUiState();
        }

        internal void RefreshUiState() {
            string dest, pathErr;
            bool pathOk = Engine.TryBuildDisplayTarget(folder.Text, out dest, out pathErr);
            if (!pathOk) {
                target.Text = pathErr;
                target.Foreground = warnBrush;
                currentState = new InstallState();
            } else {
                target.Text = "配置先: " + dest;
                target.Foreground = neutralBrush;
                currentState = Engine.InspectInstallState(folder.Text, phoecordDataDir);
            }

            var sel = GetCheckedClients();
            var selInstalled = GetCheckedInstalledClients();
            int selCount = sel.Count;
            int selInstCount = selInstalled.Count;

            bool anyShortcutCapable = sel.Any(c => !String.IsNullOrEmpty(c.BaseShortcutName));
            optIntegrateShortcuts.IsEnabled = !busy && anyShortcutCapable;
            if (selCount == 1 && anyShortcutCapable) {
                string plainName = Path.GetFileNameWithoutExtension(sel[0].BaseShortcutName);
                integrateShortcutLabel.Text = "「" + plainName + "」ショートカットを統合（解除で復元）";
            } else if (selCount > 1 && anyShortcutCapable) {
                integrateShortcutLabel.Text = "選択した " + selCount + " 件のショートカットを統合（解除で復元）";
            } else {
                integrateShortcutLabel.Text = "通常ショートカットを統合（解除で復元）";
            }

            bool hasVencord = File.Exists(vencordPath);
            // Apply the default on detection, preserving a user's opt-out across UI refreshes.
            if (!hasVencord || optMigrate.Visibility != Visibility.Visible)
                optMigrate.IsChecked = hasVencord;
            optMigrate.Visibility = hasVencord ? Visibility.Visible : Visibility.Collapsed;
            optMigrate.IsEnabled = !busy && hasVencord;

            if (selCount == 0) {
                btnInstall.Content = "導入";
            } else if (selInstCount == selCount) {
                btnInstall.Content = selCount > 1 ? ("更新 (" + selCount + ")") : "更新";
            } else if (selInstCount > 0) {
                btnInstall.Content = "導入 / 更新 (" + selCount + ")";
            } else {
                btnInstall.Content = selCount > 1 ? ("導入 (" + selCount + ")") : "導入";
            }

            btnInstall.IsEnabled = !busy && pathOk && selCount > 0;
            btnRepair.IsEnabled = !busy && pathOk && currentState.IsInstalled && selInstCount > 0;

            bool canUninstallLegacy = currentState.IsLegacyOnly && !currentState.IsInstalled;
            int removeCount = GetCheckedRemovalTargets().Count;
            bool canUninstallSelected = currentState.IsInstalled && (removeCount > 0 || currentState.InstalledTargets.Count == 0);
            btnUninstall.IsEnabled = !busy && pathOk && (canUninstallSelected || canUninstallLegacy);
            if (currentState.IsInstalled && removeCount > 0 && removeCount < currentState.InstalledTargets.Count) {
                btnUninstall.Content = "解除 (" + removeCount + ")";
            } else {
                btnUninstall.Content = "解除";
            }

            btnLaunch.IsEnabled = !busy && pathOk && currentState.IsInstalled && currentState.CliIntact && selInstCount > 0;
            btnLaunch.Content = selInstCount > 1 ? ("起動 (" + selInstCount + ")") : "起動";
        }

        void SetBusy(bool state) {
            busy = state;
            btnRefresh.IsEnabled = !state;
            btnPickCustomClient.IsEnabled = !state;
            clientCards.IsEnabled = !state;
            optIntegrateShortcuts.IsEnabled = !state;
            optAutoClose.IsEnabled = !state;
            optAutostart.IsEnabled = !state;
            optLaunchAfter.IsEnabled = !state;
            optIntegrateUri.IsEnabled = !state;
            optMigrate.IsEnabled = !state && File.Exists(vencordPath);
            optWasm.IsEnabled = !state;
            folder.IsEnabled = !state;
            pick.IsEnabled = !state;
            bar.Visibility = state ? Visibility.Visible : Visibility.Collapsed;
            RefreshUiState();
        }

        void BrowseInstallParent() {
            if (busy) return;
            using (var dlg = new Forms.FolderBrowserDialog()) {
                dlg.ShowNewFolderButton = false;
                dlg.Description = "AsterCord 本体を配置する親フォルダーを選択してください。";
                string sanitized = Engine.SanitizeInputPath(folder.Text);
                if (!String.IsNullOrEmpty(sanitized)) {
                    try { if (Directory.Exists(sanitized)) dlg.SelectedPath = sanitized; } catch { }
                }
                if (dlg.ShowDialog() == Forms.DialogResult.OK) {
                    folder.Text = dlg.SelectedPath;
                    ReloadClientsAndState();
                }
            }
        }

        void CopyCompletedPath() {
            if (String.IsNullOrEmpty(completedPath)) return;
            try {
                Clipboard.SetText(completedPath);
                status.Foreground = accentBrush;
                status.Text = lastWasRetire ? "退避先パスをコピーしました。" : "導入先パスをコピーしました。";
            } catch (System.Runtime.InteropServices.ExternalException) {
                status.Foreground = warnBrush;
                status.Text = "コピーできませんでした。詳細ログから Ctrl+C でコピーしてください。";
            }
        }

        void StartInstall(InstallMode mode) {
            if (busy) return;
            string destPath, pathErr;
            if (!Engine.TryBuildDisplayTarget(folder.Text, out destPath, out pathErr)) {
                status.Foreground = warnBrush;
                status.Text = pathErr;
                return;
            }
            var selected = GetCheckedClients();
            if (selected.Count == 0) {
                status.Foreground = warnBrush;
                status.Text = "導入したい Discord に 1 つ以上チェックを入れてください。";
                return;
            }

            string parent = Engine.SanitizeInputPath(folder.Text);
            bool integrateShortcuts = optIntegrateShortcuts.IsEnabled && optIntegrateShortcuts.IsChecked == true;
            bool integrateUri = optIntegrateUri.IsChecked == true;
            bool autoClose = optAutoClose.IsChecked == true;
            bool autostart = optAutostart.IsChecked == true;
            bool launchAfter = optLaunchAfter.IsChecked == true;
            bool doWasm = optWasm.IsChecked == true;
            bool doMigrate = optMigrate.Visibility == Visibility.Visible && optMigrate.IsChecked == true && File.Exists(vencordPath);

            if (doMigrate) {
                try {
                    string existingCfg = Path.Combine(phoecordConfigDir, "config.toml");
                    string preview = Engine.PreviewVencordFromEmbedded(vencordPath, existingCfg, null);
                    string msg = "旧 Vencord 設定（原本は変更しません）から以下を引き継ぎます：\n\n"
                        + (String.IsNullOrEmpty(preview) ? "（新規引き継ぎ対象なし）" : preview)
                        + "\n\nこのまま導入を続行しますか？";
                    if (MessageBox.Show(Window, msg, "Vencord 設定引き継ぎの確認",
                            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) != MessageBoxResult.Yes) {
                        return;
                    }
                } catch (Exception ex) {
                    ShowError("旧 Vencord 設定の確認に失敗しました", ex.Message);
                    return;
                }
            }

            SetBusy(true);
            detailsExpander.IsExpanded = false;
            detailsExpander.Visibility = Visibility.Collapsed;
            bar.Value = 5;
            status.Foreground = neutralBrush;
            status.Text = (mode == InstallMode.Repair ? "修復" : "導入") + "を実行しています（" + selected.Count + " 件）…";

            var bg = new BackgroundWorker { WorkerReportsProgress = true };
            bg.DoWork += (s, e) => {
                Action<int, string> report = (pct, msg) => bg.ReportProgress(pct, msg);
                var opts = new InstallOptions {
                    Mode = mode,
                    ParentDir = parent,
                    Clients = selected,
                    RunPhoecordSetup = true,
                    DiscordAutostart = autostart,
                    IntegrateShortcuts = integrateShortcuts,
                    IntegrateUri = integrateUri,
                    AutoCloseClients = autoClose,
                    InstallWasmPlugins = doWasm,
                    MigrateVencord = doMigrate,
                    VencordSettingsPath = vencordPath,
                    PhoecordConfigDir = phoecordConfigDir,
                    PhoecordDataDir = phoecordDataDir,
                    DesktopDir = desktopDir,
                    StartMenuProgramsDir = startMenuProgramsDir,
                    SkipProcessCheck = false,
                    ProcessOps = processOps,
                    UriOps = uriOps
                };
                var ins = Engine.InstallOrUpdate(opts, report);
                int launchedCount = 0;
                if (launchAfter) {
                    foreach (var c in selected) {
                        report(97, c.DisplayName + " を起動しています…");
                        Engine.LaunchAsterCord(ins.InstallDir, c.Channel, c.ClientDirArg, c.ExePath, c.ProcessName, false, processOps, null, null);
                        launchedCount++;
                    }
                }
                e.Result = Tuple.Create(ins, launchedCount);
            };
            bg.ProgressChanged += (s, e) => {
                bar.Value = e.ProgressPercentage;
                if (e.UserState != null) status.Text = e.UserState.ToString();
            };
            bg.RunWorkerCompleted += (s, e) => {
                bg.Dispose();
                SetBusy(false);
                ReloadClientsAndState();
                if (e.Error != null) {
                    ShowError(mode == InstallMode.Repair ? "修復に失敗しました" : "導入に失敗しました", e.Error.Message);
                    return;
                }
                var pair = (Tuple<InstallOutcome, int>)e.Result;
                var ins = pair.Item1;
                int launchedCount = pair.Item2;
                lastWasRetire = false;
                completedPath = ins.InstallDir;

                var sb = new StringBuilder();
                sb.AppendLine("導入先: " + ins.InstallDir);
                if (ins.InstalledTargetNames.Count > 0)
                    sb.AppendLine("導入・更新した対象 (" + ins.InstalledTargetNames.Count + "件):\n  - " + String.Join("\n  - ", ins.InstalledTargetNames));
                if (ins.IntegratedShortcuts.Count > 0)
                    sb.AppendLine("統合した通常ショートカット (" + ins.IntegratedShortcuts.Count + "件):\n  - " + String.Join("\n  - ", ins.IntegratedShortcuts));
                if (ins.SkippedManualShortcuts.Count > 0)
                    sb.AppendLine("手動編集を保護したショートカット (" + ins.SkippedManualShortcuts.Count + "件):\n  - " + String.Join("\n  - ", ins.SkippedManualShortcuts));
                if (ins.IntegratedUri)
                    sb.AppendLine("discord:// リンクを主対象へ統合しました（解除で復元可能）。");
                if (ins.RecoveryShortcutPaths.Count > 0)
                    sb.AppendLine("素の公式 Discord 復旧用ショートカット:\n  - " + String.Join("\n  - ", ins.RecoveryShortcutPaths));
                if (ins.ShortcutPaths.Count > 0)
                    sb.AppendLine("専用起動ショートカット:\n  - " + String.Join("\n  - ", ins.ShortcutPaths));
                if (ins.CleanedDuplicateAsterTools)
                    sb.AppendLine("重複していた旧 aster_tools WASM を退避整理しました。");
                if (ins.InstalledWasm.Count > 0)
                    sb.AppendLine("配置した追加 WASM: " + String.Join(", ", ins.InstalledWasm));
                if (ins.SkippedWasm.Count > 0)
                    sb.AppendLine("既存を保持した WASM: " + String.Join(", ", ins.SkippedWasm));
                if (!String.IsNullOrEmpty(ins.MigratedLegacyDir))
                    sb.AppendLine("旧 0.4.0 フォルダー退避先: " + ins.MigratedLegacyDir);
                if (!String.IsNullOrEmpty(ins.PreservedBackupDir))
                    sb.AppendLine("ユーザー変更ファイル退避先: " + ins.PreservedBackupDir);
                if (!String.IsNullOrEmpty(ins.MigrationSummary))
                    sb.AppendLine("旧 Vencord 設定引き継ぎ: " + ins.MigrationSummary);
                if (!String.IsNullOrEmpty(ins.SetupOutput))
                    sb.AppendLine("\n[セットアップ出力]\n" + ins.SetupOutput);

                status.Foreground = okBrush;
                status.Text = launchedCount > 0
                    ? ("導入完了・" + launchedCount + " 件の AsterCord ランチャーを起動しました")
                    : (mode == InstallMode.Repair ? "修復が完了しました" : "導入が完了しました（" + ins.InstalledTargetNames.Count + " 件）");
                string pinHint = ins.IntegratedShortcuts.Count > 0
                    ? "各アイコンから個別に起動できます（タスクバー既存ピンは 1 回付け直すと反映されます）。"
                    : "対象を選んで「起動」を押すか、専用ショートカットを使えます。";
                bool hasTrialPhoenix = selected.Any(c => c.Channel == "phoenix" && c.Version != "2.0.101652");
                string compatHint = hasTrialPhoenix
                    ? "注意: PTB / Canary 等の最新 Phoenix ビルドでは一部フックや設定画面が未対応の場合があります。"
                    : "Discord が開いたら、左下の歯車 → AsterCord から設定できます。";
                outcomeSummary.Text = compatHint + "\n" + pinHint;
                detailsExpander.IsExpanded = false;
                result.Text = sb.ToString().Trim();
                copyPath.Content = "導入先パスをコピー";
                detailsExpander.Visibility = Visibility.Visible;

                status.Foreground = okBrush;
            };
            bg.RunWorkerAsync();
        }

        void StartUninstall() {
            if (busy) return;
            string destPath, pathErr;
            if (!Engine.TryBuildDisplayTarget(folder.Text, out destPath, out pathErr)) {
                status.Foreground = warnBrush;
                status.Text = pathErr;
                return;
            }
            string parent = Engine.SanitizeInputPath(folder.Text);
            bool autoClose = optAutoClose.IsChecked == true;
            var selInstalled = GetCheckedRemovalTargets();
            if (selInstalled.Count == 0 && currentState.InstalledTargets.Count != 0) return;
            List<string> idsToRemove = selInstalled.Count > 0
                ? selInstalled.Select(c => c.TargetId).ToList()
                : null;
            bool willBePartial = currentState.IsInstalled && idsToRemove != null &&
                idsToRemove.Count < currentState.InstalledTargets.Count;

            string msg;
            string names = String.Join("、", selInstalled.Select(t => t.DisplayName + " (" +
                (t.Channel == "phoenix" ? "Phoenix" : "Electron") + ")"));
            if (willBePartial) {
                msg = "チェックした " + selInstalled.Count + " 件の Discord から AsterCord を個別解除します。\n\n"
                    + "・対象: " + names + "\n"
                    + "・他の導入済み Discord（残り " + (currentState.InstalledTargets.Count - selInstalled.Count) + " 件）には一切影響しません。\n"
                    + "・統合したショートカットはハッシュ照合のうえ元へ復元します。\n\n"
                    + "続行しますか？";
            } else {
                msg = "AsterCord インジェクト版を完全解除します。\n\n"
                    + (names.Length > 0 ? "・対象: " + names + "\n" : "")
                    + "・対象の起動中 Discord を終了し、統合した通常ショートカット・自動起動・ローカル証明書等を元に戻します。\n"
                    + "・導入後に手動変更された項目は上書きせず保護します。\n"
                    + "・導入フォルダーは削除せず、別名フォルダーへ退避します。\n\n"
                    + "続行しますか？";
            }
            if (MessageBox.Show(Window, msg, "AsterCord 解除の確認",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) {
                return;
            }

            SetBusy(true);
            detailsExpander.IsExpanded = false;
            detailsExpander.Visibility = Visibility.Collapsed;
            bar.Value = 5;
            status.Foreground = neutralBrush;
            status.Text = willBePartial ? "選択した対象を個別解除しています…" : "完全解除を実行しています…";

            var bg = new BackgroundWorker { WorkerReportsProgress = true };
            bg.DoWork += (s, e) => {
                Action<int, string> report = (pct, m) => bg.ReportProgress(pct, m);
                e.Result = Engine.RetireTargets(parent, phoecordDataDir, idsToRemove, autoClose, false,
                    processOps, null, null, null, uriOps, report);
            };
            bg.ProgressChanged += (s, e) => {
                bar.Value = e.ProgressPercentage;
                if (e.UserState != null) status.Text = e.UserState.ToString();
            };
            bg.RunWorkerCompleted += (s, e) => {
                bg.Dispose();
                SetBusy(false);
                ReloadClientsAndState();
                if (e.Error != null) {
                    ShowError("解除に失敗しました", e.Error.Message);
                    return;
                }
                var ret = (RetireOutcome)e.Result;
                lastWasRetire = !ret.WasPartial;
                completedPath = ret.WasPartial ? currentState.ActiveDir : ret.RetiredDir;

                var sb = new StringBuilder();
                if (ret.RemovedTargetNames.Count > 0)
                    sb.AppendLine("解除した対象:\n  - " + String.Join("\n  - ", ret.RemovedTargetNames));
                if (ret.WasPartial)
                    sb.AppendLine("残りの導入済み Discord: " + ret.RemainingTargetsCount + " 件（そのまま利用可能）");
                else if (!String.IsNullOrEmpty(ret.RetiredDir))
                    sb.AppendLine("退避先: " + ret.RetiredDir);
                if (ret.RestoredIntegrations.Count > 0)
                    sb.AppendLine("元へ復元した入口 (" + ret.RestoredIntegrations.Count + "件):\n  - " + String.Join("\n  - ", ret.RestoredIntegrations));
                if (ret.SkippedManualIntegrations.Count > 0)
                    sb.AppendLine("手動変更を保護した入口 (" + ret.SkippedManualIntegrations.Count + "件):\n  - " + String.Join("\n  - ", ret.SkippedManualIntegrations));
                if (ret.RemovedElectronDlls.Count > 0)
                    sb.AppendLine("ハッシュ照合のうえ削除した Electron DLL:\n  - " + String.Join("\n  - ", ret.RemovedElectronDlls));
                if (ret.ManifestMissing)
                    sb.AppendLine("注記: 導入マニフェストが見つかりませんでした（install.log の有無から判定）。");
                if (ret.UninstallSkippedTampered)
                    sb.AppendLine("警告: phoecord.exe が変更または欠損していたため、安全のため実行せず退避のみ行いました。");
                else if (ret.HadUserChanges)
                    sb.AppendLine("注記: 導入後に変更されたファイルは退避フォルダー内に保護されています。");
                sb.AppendLine("注記: %APPDATA%\\phoecord 内のユーザー設定は保持されています。");
                if (!String.IsNullOrEmpty(ret.UninstallOutput))
                    sb.AppendLine("\n[解除出力]\n" + ret.UninstallOutput);

                status.Foreground = ret.UninstallSkippedTampered ? warnBrush : accentBrush;
                if (ret.WasPartial) {
                    status.Text = "選択した対象の個別解除が完了しました";
                    outcomeSummary.Text = "選択した Discord は通常の状態へ戻り、残りの " + ret.RemainingTargetsCount + " 件はそのまま利用できます。";
                } else {
                    status.Text = ret.UninstallSkippedTampered
                        ? "安全のため実行を省略し、フォルダーを退避しました"
                        : "完全解除と原本への復元が完了しました";
                    outcomeSummary.Text = ret.UninstallSkippedTampered
                        ? "phoecord.exe の変更または欠損を検知したため自動解除を省略しました。証明書やショートカットが残っていないか手動で確認してください。"
                        : "通常の Discord に戻っています。導入フォルダーは削除せず退避先に残しています。";
                }
                detailsExpander.IsExpanded = false;
                result.Text = sb.ToString().Trim();
                copyPath.Content = ret.WasPartial ? "導入先パスをコピー" : "退避先パスをコピー";
                detailsExpander.Visibility = Visibility.Visible;

                status.Foreground = accentBrush;
            };
            bg.RunWorkerAsync();
        }

        void StartLaunchMany(List<DetectedClient> targets) {
            if (busy || targets == null || targets.Count == 0 || !currentState.IsInstalled) return;
            string activeDir = currentState.ActiveDir;
            bool autoClose = optAutoClose.IsChecked == true;

            SetBusy(true);
            bar.Value = 20;
            status.Foreground = neutralBrush;
            status.Text = "AsterCord ランチャーを起動しています（" + targets.Count + " 件）…";

            var bg = new BackgroundWorker { WorkerReportsProgress = true };
            bg.DoWork += (s, e) => {
                foreach (var c in targets) {
                    Engine.LaunchAsterCord(activeDir, c.Channel, c.ClientDirArg, c.ExePath, c.ProcessName, autoClose, processOps, null,
                        msg => bg.ReportProgress(60, msg));
                }
            };
            bg.ProgressChanged += (s, e) => {
                bar.Value = e.ProgressPercentage;
                if (e.UserState != null) status.Text = e.UserState.ToString();
            };
            bg.RunWorkerCompleted += (s, e) => {
                bg.Dispose();
                SetBusy(false);
                ReloadClientsAndState();
                if (e.Error != null) {
                    ShowError("起動に失敗しました", e.Error.Message);
                    return;
                }
                status.Foreground = okBrush;
                status.Text = targets.Count + " 件を起動しました。";
            };
            bg.RunWorkerAsync();
        }

        void ShowError(string title, string detail) {
            outcomeSummary.Text = "下の詳細ログを確認してください。";
            result.Text = detail ?? "";
            detailsExpander.IsExpanded = true;
            detailsExpander.Visibility = Visibility.Visible;
            status.Foreground = warnBrush;
            status.Text = title;
        }

        [STAThread]
        public static void Main() {
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string roamingApp = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            try {
                var app = new Application();
                var win = new InjectSetupWindow(localApp, localApp, roamingApp);
                app.Run(win.Window);
            } catch (Exception ex) {
                MessageBox.Show("インストーラーを起動できませんでした。\n" + ex.Message, "AsterCord インストーラー");
            }
        }
    }
}
