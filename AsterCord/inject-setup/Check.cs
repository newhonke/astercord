// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AsterInject {
    internal static class Check {
        static int Passed = 0;

        static void Assert(bool cond, string msg) {
            if (!cond) throw new Exception("ASSERT FAILED: " + msg);
            Passed++;
        }

        static void AssertThrows(Action act, string msg) {
            bool threw = false;
            try { act(); } catch (InvalidOperationException) { threw = true; }
            Assert(threw, msg);
        }

        static double MeasureText(string text, Button btn) {
            var ft = new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(btn.FontFamily, btn.FontStyle, btn.FontWeight, btn.FontStretch),
                btn.FontSize,
                Brushes.White,
                1.0);
            return ft.WidthIncludingTrailingWhitespace;
        }

        static void LayoutWindow(Window win, double w, double h) {
            win.Width = w;
            win.Height = h;
            var root = win.Content as FrameworkElement;
            if (root != null) {
                double cw = Math.Max(360, w - 16);
                double ch = h - 39;
                root.Measure(new Size(cw, ch));
                root.Arrange(new Rect(0, 0, cw, ch));
                root.UpdateLayout();
            }
        }

        const string Notice = "※ Phoenix のアクセス権がないアカウントでは導入後に開けません。誤って導入した場合は「解除」で元に戻してください。";

        static void CheckNotice(InjectSetupWindow ui) {
            var root = (FrameworkElement)ui.Window.Content;
            var note = ui.Find<TextBlock>("PhoenixNotice");
            var bounds = note.TransformToAncestor(root).TransformBounds(new Rect(note.RenderSize));
            var button = ui.Find<Button>("BtnInstall").TranslatePoint(new Point(), root);
            var expected = new TextBlock {
                Text = note.Text, FontFamily = note.FontFamily, FontSize = note.FontSize,
                FontWeight = note.FontWeight, UseLayoutRounding = true
            };
            TextOptions.SetTextFormattingMode(expected, TextOptions.GetTextFormattingMode(note));
            expected.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert(note.Text.Replace("\r", "").Replace("\n", "") == Notice &&
                note.Visibility == Visibility.Visible && note.Opacity > 0 && note.TextTrimming == TextTrimming.None &&
                bounds.Width >= expected.DesiredSize.Width && bounds.Height >= expected.DesiredSize.Height &&
                new Rect(root.RenderSize).Contains(bounds) && bounds.Bottom <= button.Y &&
                button.Y + ui.Find<Button>("BtnInstall").ActualHeight <= root.ActualHeight,
                "Phoenix notice and actions visible without clipping at " + ui.Window.Width + ": " + bounds);
        }

        static void CheckDefaults(InjectSetupWindow ui, bool hasVencord) {
            Assert(!ui.Find<Expander>("AdvancedExpander").IsExpanded, "Advanced settings start collapsed");
            foreach (string name in new[] { "OptIntegrateShortcuts", "OptAutoClose", "OptAutostart",
                    "OptLaunchAfter", "OptWasm", "OptIntegrateUri" })
                Assert(ui.Find<CheckBox>(name).IsChecked == true, name + " defaults on");
            var migrate = ui.Find<CheckBox>("OptMigrate");
            Assert(migrate.IsChecked == hasVencord && migrate.IsEnabled == hasVencord &&
                migrate.Visibility == (hasVencord ? Visibility.Visible : Visibility.Collapsed),
                "Migration availability matches settings file: " + hasVencord);
        }

        static void CheckUri(InstallOutcome result, DetectedClient primary, string command) {
            string expected = Engine.QuoteArg(Path.Combine(result.InstallDir, Engine.CliExe)) +
                " launch --channel " + primary.Channel + " --client " + Engine.QuoteArg(primary.ClientDirArg);
            Assert(result.IntegratedUri && command == expected, "URI launches " + primary.TargetId);
        }

        static ProcessOps EmptyProcessOps() {
            return new ProcessOps {
                CurrentPid = () => 1,
                CurrentSessionId = () => 1,
                ListMatching = names => new List<ProcessSnapshot>(),
                RequestCloseMainWindow = pid => { },
                KillProcess = pid => { },
                SleepMs = ms => { }
            };
        }

        static ShortcutInfo ReadFakeLnk(string path) {
            if (!File.Exists(path)) return null;
            var lines = File.ReadAllLines(path, Encoding.UTF8);
            if (lines.Length < 4) return null;
            return new ShortcutInfo {
                TargetPath = lines[0],
                Arguments = lines[1],
                WorkingDirectory = lines[2],
                IconLocation = lines[3]
            };
        }

        static void WriteFakeLnk(string path, ShortcutInfo info) {
            File.WriteAllLines(path, new[] {
                info.TargetPath ?? "",
                info.Arguments ?? "",
                info.WorkingDirectory ?? "",
                info.IconLocation ?? ""
            }, new UTF8Encoding(false));
        }

        static string previews;
        static void Render(Window window,int width,int height,string name) {
            var root=(FrameworkElement)window.Content;
            root.Measure(new Size(width,height));
            root.Arrange(new Rect(0,0,width,height));
            root.UpdateLayout();
            var image=new System.Windows.Media.Imaging.RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            image.Render(root);
            var pixels=new byte[width*height*4];
            image.CopyPixels(pixels,width*4,0);
            Assert(Enumerable.Range(0,width*height).Count(i=>pixels[i*4]>165)>240,name+" has rendered content");
            if(String.IsNullOrEmpty(previews)) return;
            Directory.CreateDirectory(previews);
            var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
            using(var stream=File.Create(Path.Combine(previews,name+"-v050.png"))) encoder.Save(stream);
        }

        static void UpdateChecks(string sandbox) {
            string root=Path.Combine(sandbox,"upgrade");
            string updates=Path.Combine(sandbox,"updates");
            string electron=Path.Combine(sandbox,"Electron");
            foreach(string dir in new[]{root,updates,electron,Path.Combine(root,"loader"),Path.Combine(root,"signatures")}) Directory.CreateDirectory(dir);
            string cli=Path.Combine(root,"phoecord.exe"),dll=Path.Combine(root,"loader","version.dll"),target=Path.Combine(electron,"version.dll");
            string manifest=Path.Combine(root,Engine.ManifestFile), state=Path.Combine(updates,"state.json");
            string zip=Path.Combine(updates,"AsterCord-update-0.5.1-win-x64.zip");
            string exe=Path.Combine(electron,"Discord.exe");
            foreach(string f in new[]{cli,dll,target,exe,Path.Combine(root,"signatures","discord.json")}) File.WriteAllText(f,"old");
            File.WriteAllText(manifest,"version=0.5.0\nprimary_target=stable:stable\n");
            Engine.SaveTargetsAtomic(Path.Combine(root,Engine.TargetsFile),new List<InstalledTargetRecord>{
                new InstalledTargetRecord {TargetId="stable:stable",RootDir=electron,ExePath=exe,Channel="stable",Family="stable"}
            });
            Action<string> create=extra=>{
                using(var stream=File.Create(zip))
                using(var z=new System.IO.Compression.ZipArchive(stream,System.IO.Compression.ZipArchiveMode.Create)) {
                    foreach(var n in new[]{"phoecord.exe","loader/version.dll","signatures/discord.json","updater-manifest.json",extra}) {
                        if(n==null) continue;
                        var entry=z.CreateEntry(n);
                        if(n=="signatures/link") entry.ExternalAttributes=unchecked((int)0xA0000000);
                        using(var writer=new StreamWriter(entry.Open())) writer.Write(n=="updater-manifest.json"?"{\"version\":\"0.5.1\"}":"new");
                    }
                }
                var hash=Engine.HashFile(zip);
                File.WriteAllText(state,new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new {
                    pending=new {version="0.5.1",file=Path.GetFileName(zip),sha256=hash},
                    verified_sha256=hash,degraded_build="2.0.101652",release_page=""
                }));
            };
            bool good=true,fail=false;
            var stopped=new List<string>();
            Action apply=()=>Engine.ApplyUpdate(Engine.ReadUpdate(root,state),delegate {},u=>good,file=>{
                stopped.Add(file);return file==exe;
            },(file,args)=>{
                if(fail && File.ReadAllText(file)=="new") throw new Exception("simulated crash");
            });
            Action<string> refused=label=>{
                bool caught=false;
                try {apply();}catch{caught=true;}
                Assert(caught && File.ReadAllText(cli)=="old" && File.ReadAllText(target)=="old" && File.ReadAllText(dll)=="old" &&
                    File.ReadAllText(manifest).Contains("version=0.5.0"),label);
            };
            foreach(var entry in new[]{"../outside","signatures/../bad","C:/bad","/bad","signatures\\..\\escape","signatures/link","signatures/CON","other.exe"}) {
                create(entry);refused("Refused "+entry);
            }
            create(null);
            File.AppendAllText(zip,"tamper");
            refused("Bad SHA-256");
            create(null);
            good=false;refused("Bad signature");
            Assert(stopped.Count==0,"No process changes before validation");
            good=true;
            using(var held=new FileStream(dll,FileMode.Open,FileAccess.Read,FileShare.Read)) {
                refused("Rollback after sharing violation during replacement");
            }
            fail=true;refused("Rollback after launch failure");
            fail=false;
            var shown=Engine.ReadUpdate(root,state);
            var prompt=Dialog.Prompt(shown);
            Render(prompt,380,195,"updater");
            Assert(((Button)prompt.FindName("Apply")).ActualWidth>86,"Prompt button visible");
            apply();
            Assert(File.ReadAllText(target)=="new" && File.ReadAllText(cli)=="new" && File.ReadAllText(dll)=="new","Atomic replacement and Electron sync");
            Assert(File.ReadAllText(manifest).Contains("version=0.5.1") && File.ReadAllText(state).Contains("\"applied\""),"Applied receipt");
            Assert(stopped.All(f=>f==exe||f==cli),"Only managed paths");
            Assert(File.ReadAllText(Path.Combine(root,"_backup","0.5.0","phoecord.exe"))=="old","Original backup preserved");

            bool replay=false;
            try {Engine.ReadUpdate(root,state);} catch {replay=true;}
            Assert(replay,"Completed state cannot be replayed");
            create(null);
            AssertThrows(()=>Engine.ReadUpdate(root,state),"Equal update refused");
            File.WriteAllText(manifest,"version=0.5.2");
            AssertThrows(()=>Engine.ReadUpdate(root,state),"Downgrade refused");
            File.WriteAllText(manifest,"version=0.5.0");
            File.WriteAllText(target,"foreign");
            apply();
            Assert(File.ReadAllText(target)=="foreign","Foreign Electron DLL retained");
        }

        [STAThread]
        public static int Main(string[] args) {
            previews=args.Length>1?args[1]:null;
            string baseRoot = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.GetTempPath();
            Directory.CreateDirectory(baseRoot);
            string sandbox = Path.Combine(baseRoot, "aster-inject-run-" + Guid.NewGuid().ToString("N").Substring(0, 10));
            Directory.CreateDirectory(sandbox);
            try {
                RunAll(sandbox);
                Console.WriteLine("PASS: " + Passed + " checks succeeded in isolated sandbox.");
                return 0;
            } catch (Exception ex) {
                Console.Error.WriteLine("FAIL: " + ex);
                return 1;
            } finally {
                try { if (Directory.Exists(sandbox)) Directory.Delete(sandbox, true); } catch { }
            }
        }

        static void RunAll(string sandbox) {
            // 1. Bundled WASM payload check
            var wasmPkgs = InjectFiles.All.Where(a => a.IsWasmPlugin)
                .Select(a => a.RelPath.Split('\\')[0]).Distinct().OrderBy(s => s).ToArray();
            Assert(wasmPkgs.Length == 2 && wasmPkgs[0] == "aster_server_info" && wasmPkgs[1] == "aster_toolbox",
                "Expected exactly aster_server_info and aster_toolbox WASM");

            // 2. One standard row per family, with Electron as the fallback.
            string fakeLocal = Path.Combine(sandbox, "LocalAppData");
            string fakeRoaming = Path.Combine(sandbox, "RoamingAppData");
            foreach (var build in new[] { "app-1.0.9273", "app-1.0.9274" }) {
                var dir = Directory.CreateDirectory(Path.Combine(fakeLocal, "Discord", build));
                File.WriteAllText(Path.Combine(dir.FullName, "Discord.exe"), "classic");
            }
            var stableElectron = Engine.DiscoverClients(fakeLocal).Single();
            Assert(stableElectron.DisplayName == "Discord" && stableElectron.TargetId == "stable:stable" &&
                stableElectron.Version == "1.0.9274", "Electron-only discovery uses the newest app-*");
            foreach (var build in new[] { "phoenix-2.0.99999", "phoenix-2.0.101652" }) {
                var dir = Directory.CreateDirectory(Path.Combine(fakeLocal, "Discord", build));
                File.WriteAllText(Path.Combine(dir.FullName, "Discord.exe"), "stable-phoenix");
            }
            var preferred = Engine.DiscoverClients(fakeLocal).Single();
            Assert(preferred.DisplayName == "Discord" && preferred.Channel == "phoenix" && preferred.Version == "2.0.101652",
                "Dual builds use only the newest Phoenix build");
            Directory.CreateDirectory(Path.Combine(fakeLocal, "DiscordPTB", "phoenix-2.0.101505"));
            File.WriteAllText(Path.Combine(fakeLocal, "DiscordPTB", "phoenix-2.0.101505", "DiscordPTB.exe"), "ptb-phoenix");
            Directory.CreateDirectory(Path.Combine(fakeLocal, "DiscordPTB", "app-1.0.1239"));
            File.WriteAllText(Path.Combine(fakeLocal, "DiscordPTB", "app-1.0.1239", "DiscordPTB.exe"), "ptb-electron");
            Directory.CreateDirectory(Path.Combine(fakeLocal, "DiscordCanary", "phoenix-2.0.101729"));
            File.WriteAllText(Path.Combine(fakeLocal, "DiscordCanary", "phoenix-2.0.101729", "DiscordCanary.exe"), "canary-phoenix");
            Directory.CreateDirectory(Path.Combine(fakeLocal, "DiscordCanary", "app-1.0.1425"));
            File.WriteAllText(Path.Combine(fakeLocal, "DiscordCanary", "app-1.0.1425", "DiscordCanary.exe"), "canary-electron");

            var clients = Engine.DiscoverClients(fakeLocal);
            Assert(clients.Select(c => c.DisplayName).SequenceEqual(new[] { "Discord", "Discord PTB", "Discord Canary" }),
                "One clean row per family in stable, PTB, Canary order");
            var stablePhoenix = clients[0];
            var ptbPhoenix = clients[1];
            var canaryPhoenix = clients[2];
            Assert(stablePhoenix.TargetId == "phoenix:stable" && ptbPhoenix.TargetId == "phoenix:ptb" && canaryPhoenix.TargetId == "phoenix:canary",
                "Stable TargetIds assigned per channel:family");

            // 3. Multi-target simultaneous install: Stable Phoenix + PTB Phoenix + Canary Phoenix all at once!
            string parentDir = Path.Combine(sandbox, "InstallParent");
            string phoeCfg = Path.Combine(fakeRoaming, "phoecord");
            string fakeDesktop = Path.Combine(sandbox, "Desktop");
            string fakeStart = Path.Combine(sandbox, "StartMenu");
            Directory.CreateDirectory(parentDir);
            Directory.CreateDirectory(fakeDesktop);
            Directory.CreateDirectory(fakeStart);

            string stableLnk = Path.Combine(fakeDesktop, "Discord.lnk");
            string ptbLnk = Path.Combine(fakeDesktop, "Discord PTB.lnk");
            string canaryLnk = Path.Combine(fakeDesktop, "Discord Canary.lnk");
            WriteFakeLnk(stableLnk, new ShortcutInfo { TargetPath = @"C:\Users\Test\AppData\Local\Discord\Discord.exe", Arguments = "--processStart Discord.exe", WorkingDirectory = @"C:\Users\Test\AppData\Local\Discord", IconLocation = "stable.ico,0" });
            WriteFakeLnk(ptbLnk, new ShortcutInfo { TargetPath = @"C:\Users\Test\AppData\Local\DiscordPTB\DiscordPTB.exe", Arguments = "--processStart DiscordPTB.exe", WorkingDirectory = @"C:\Users\Test\AppData\Local\DiscordPTB", IconLocation = "ptb.ico,0" });
            WriteFakeLnk(canaryLnk, new ShortcutInfo { TargetPath = @"C:\Users\Test\AppData\Local\DiscordCanary\DiscordCanary.exe", Arguments = "--processStart DiscordCanary.exe", WorkingDirectory = @"C:\Users\Test\AppData\Local\DiscordCanary", IconLocation = "canary.ico,0" });

            bool uriExists = true;
            string fakeUriValue = "\"C:\\Users\\Test\\AppData\\Local\\DiscordPhoenix\\phoecord-builds\\2.0.101652\\Discord.exe\" --url -- \"%1\"";
            string originalUri = fakeUriValue;
            var fakeUriOps = new UriHandlerOps {
                ReadCommandStrict = () => new UriReadResult { Exists = uriExists, Value = fakeUriValue },
                WriteCommand = v => { uriExists = true; fakeUriValue = v; },
                DeleteDefaultValue = () => { uriExists = false; fakeUriValue = null; }
            };

            var cmds = new List<string>();
            var multiOpts = new InstallOptions {
                Mode = InstallMode.InstallOrUpdate,
                ParentDir = parentDir,
                Clients = new List<DetectedClient> { ptbPhoenix, stablePhoenix, canaryPhoenix },
                RunPhoecordSetup = true,
                DiscordAutostart = true,
                IntegrateShortcuts = true,
                IntegrateUri = true,
                AutoCloseClients = true,
                InstallWasmPlugins = true,
                PhoecordConfigDir = phoeCfg,
                PhoecordDataDir = phoeCfg,
                DesktopDir = fakeDesktop,
                StartMenuProgramsDir = fakeStart,
                ProcessOps = EmptyProcessOps(),
                UriOps = fakeUriOps,
                CommandRunner = (e, a, t) => { cmds.Add(Path.GetFileName(e) + " " + a); return new CommandResult(0, "OK", ""); },
                ShortcutCreator = (lnk, target, scArgs, ico) => WriteFakeLnk(lnk, new ShortcutInfo { TargetPath = target, Arguments = scArgs, WorkingDirectory = Path.GetDirectoryName(target), IconLocation = ico }),
                ShortcutInfoReader = ReadFakeLnk,
                ShortcutInfoWriter = WriteFakeLnk
            };

            var ins = Engine.InstallOrUpdate(multiOpts, null);
            CheckUri(ins, stablePhoenix, fakeUriValue);
            Assert(ins.InstalledTargetNames.Count == 3, "All 3 targets installed simultaneously");
            Assert(ins.IntegratedShortcuts.Count == 3, "All 3 normal shortcuts (Discord, PTB, Canary) integrated");
            Assert(ins.ShortcutPaths.Count == 3 && ins.RecoveryShortcutPaths.Count == 3, "3 dedicated + 3 recovery shortcuts created");
            Assert(cmds.Count(c => c.Contains("--keep-discord-autostart")) == 2, "Non-primary targets pass --keep-discord-autostart so primary autostart stays intact");
            Assert(cmds.Any(c => c.Contains("phoenix-2.0.101652") && !c.Contains("--keep-discord-autostart")), "Stable Phoenix chosen as primary target for autostart & URI");
            Assert(ReadFakeLnk(stableLnk).Arguments.Contains("phoenix-2.0.101652"), "Discord.lnk points to Stable Phoenix");
            Assert(ReadFakeLnk(ptbLnk).Arguments.Contains("phoenix-2.0.101505"), "Discord PTB.lnk points to PTB Phoenix");
            Assert(ReadFakeLnk(canaryLnk).Arguments.Contains("phoenix-2.0.101729"), "Discord Canary.lnk points to Canary Phoenix");

            var stAfterMulti = Engine.InspectInstallState(parentDir, phoeCfg);
            Assert(stAfterMulti.InstalledTargets.Count == 3, "InspectInstallState reports all 3 installed targets");

            // 4. Selective Uninstall: remove ONLY Canary Phoenix! Stable Phoenix & PTB Phoenix MUST remain 100% intact!
            var closedDuringPartial = new List<string>();
            var partialOps = new ProcessOps {
                CurrentPid = () => 1,
                CurrentSessionId = () => 1,
                ListMatching = names => {
                    var list = new List<ProcessSnapshot>();
                    if (names.Contains("DiscordCanary") && !closedDuringPartial.Contains("DiscordCanary"))
                        list.Add(new ProcessSnapshot { Pid = 901, SessionId = 1, Name = "DiscordCanary", MainModulePath = canaryPhoenix.ExePath, HasMainWindow = true });
                    if (names.Contains("Discord"))
                        list.Add(new ProcessSnapshot { Pid = 902, SessionId = 1, Name = "Discord", MainModulePath = stablePhoenix.ExePath, HasMainWindow = true });
                    return list;
                },
                RequestCloseMainWindow = pid => { if (pid == 901) closedDuringPartial.Add("DiscordCanary"); else closedDuringPartial.Add("WRONG:" + pid); },
                KillProcess = pid => { closedDuringPartial.Add("KILL:" + pid); },
                SleepMs = ms => { }
            };
            bool ranGlobalUninstall = false;
            bool ranTargetUninstall = false;
            var retPartial = Engine.RetireTargets(parentDir, phoeCfg, new[] { canaryPhoenix.TargetId }, true, false,
                partialOps, (e, a, t) => {
                    if (a == "uninstall") ranGlobalUninstall = true;
                    if (a.StartsWith("uninstall-target ", StringComparison.Ordinal)) ranTargetUninstall = true;
                    return new CommandResult(0, "", "");
                },
                ReadFakeLnk, WriteFakeLnk, fakeUriOps, null);
            Assert(retPartial.WasPartial && retPartial.RemainingTargetsCount == 2, "Partial uninstall removed Canary and kept 2 remaining targets");
            Assert(!ranGlobalUninstall && ranTargetUninstall, "Partial uninstall called uninstall-target ONLY (NOT global uninstall)");
            Assert(closedDuringPartial.Contains("DiscordCanary") && !closedDuringPartial.Any(x => x.StartsWith("WRONG")), "Partial uninstall closed ONLY DiscordCanary, leaving Stable Discord running!");
            Assert(ReadFakeLnk(canaryLnk).TargetPath.EndsWith("DiscordCanary.exe"), "Discord Canary.lnk restored to official Canary");
            Assert(ReadFakeLnk(stableLnk).TargetPath.EndsWith("phoecord.exe"), "Discord.lnk STILL integrated for Stable Phoenix!");
            Assert(ReadFakeLnk(ptbLnk).TargetPath.EndsWith("phoecord.exe"), "Discord PTB.lnk STILL integrated for PTB Phoenix!");
            Assert(Directory.Exists(ins.InstallDir), "Shared AsterCord-Inject directory kept alive for remaining targets");
            CheckUri(ins, stablePhoenix, fakeUriValue);
            Assert(!retPartial.RestoredIntegrations.Contains("discord:// URI"), "Removing Canary keeps Stable URI");

            // 5. High #1, #2, #3, #4 regression: Add Stable Electron while Stable Phoenix ALREADY owns Discord.lnk & autostart!
            //    - Stable Electron MUST pass --keep-discord-autostart (does NOT disable Stable Phoenix autostart!)
            //    - Stable Electron MUST NOT steal Discord.lnk ownership from Stable Phoenix!
            //    - Selective uninstall of Stable Electron MUST call `uninstall-target --channel stable`,
            //      close ONLY `app-1.0.9274\Discord.exe` (NOT `phoenix-2.0.101652\Discord.exe`),
            //      remove hash-verified version.dll, AND keep Stable Phoenix's Discord.lnk intact!
            var addElecCmds = new List<string>();
            var addElecOpts = new InstallOptions {
                Mode = InstallMode.InstallOrUpdate,
                ParentDir = parentDir,
                Clients = new List<DetectedClient> { stableElectron },
                RunPhoecordSetup = true,
                DiscordAutostart = false,
                IntegrateShortcuts = true,
                AutoCloseClients = true,
                InstallWasmPlugins = false,
                PhoecordDataDir = phoeCfg,
                DesktopDir = fakeDesktop,
                StartMenuProgramsDir = fakeStart,
                ProcessOps = EmptyProcessOps(),
                CommandRunner = (e, a, t) => {
                    addElecCmds.Add(a);
                    File.Copy(Path.Combine(ins.InstallDir, Engine.LoaderRelPath), Path.Combine(stableElectron.RootDir, "version.dll"), true);
                    return new CommandResult(0, "ELEC OK", "");
                },
                ShortcutCreator = (lnk, target, scArgs, ico) => WriteFakeLnk(lnk, new ShortcutInfo { TargetPath = target, Arguments = scArgs }),
                ShortcutInfoReader = ReadFakeLnk,
                ShortcutInfoWriter = WriteFakeLnk
            };
            Engine.InstallOrUpdate(addElecOpts, null);
            Assert(addElecCmds.Any(a => a.Contains("--keep-discord-autostart")), "Adding Stable Electron keeps existing Stable Phoenix autostart untouched (High #2)");
            Assert(ReadFakeLnk(stableLnk).Arguments.Contains("phoenix-2.0.101652"), "Stable Electron did NOT steal Discord.lnk from Stable Phoenix (High #3)");

            var closedSameChan = new List<int>();
            var sameChanOps = new ProcessOps {
                CurrentPid = () => 1,
                CurrentSessionId = () => 1,
                ListMatching = names => {
                    var list = new List<ProcessSnapshot>();
                    if (names.Contains("Discord")) {
                        if (!closedSameChan.Contains(801))
                            list.Add(new ProcessSnapshot { Pid = 801, SessionId = 1, Name = "Discord", MainModulePath = stableElectron.ExePath, HasMainWindow = true });
                        list.Add(new ProcessSnapshot { Pid = 802, SessionId = 1, Name = "Discord", MainModulePath = stablePhoenix.ExePath, HasMainWindow = true });
                    }
                    return list;
                },
                RequestCloseMainWindow = pid => { closedSameChan.Add(pid); },
                KillProcess = pid => { closedSameChan.Add(pid); },
                SleepMs = ms => { }
            };
            var elecUninstCmds = new List<string>();
            var retElec = Engine.RetireTargets(parentDir, phoeCfg, new[] { stableElectron.TargetId }, true, false,
                sameChanOps, (e, a, t) => { elecUninstCmds.Add(a); return new CommandResult(0, "TARGET UNINST OK", ""); },
                ReadFakeLnk, WriteFakeLnk, fakeUriOps, null);
            Assert(retElec.WasPartial && retElec.RemainingTargetsCount == 2 && retElec.RemovedElectronDlls.Count == 1 && !File.Exists(Path.Combine(stableElectron.RootDir, "version.dll")),
                "Selective Electron uninstall removed hash-verified version.dll");
            Assert(elecUninstCmds.Any(a => a.StartsWith("uninstall-target --channel stable")), "Selective Electron uninstall called Rust uninstall-target (High #1 + Medium #5)");
            Assert(closedSameChan.Contains(801) && !closedSameChan.Contains(802), "Closing Stable Electron app-* did NOT touch running Stable Phoenix phoenix-* (High #4)");
            Assert(ReadFakeLnk(stableLnk).Arguments.Contains("phoenix-2.0.101652"), "Stable Phoenix Discord.lnk remained intact after uninstalling Stable Electron (High #3)");

            // 5b. High #2: Partial uninstall of PRIMARY target (Stable Phoenix) while PTB Phoenix stays -> reassigns autostart to PTB Phoenix!
            Engine.InstallOrUpdate(addElecOpts, null);
            var dual = new InjectSetupWindow(parentDir, fakeLocal, fakeRoaming, EmptyProcessOps(), fakeUriOps);
            dual.SetAllChecked(false);
            dual.SetTargetChecked(stablePhoenix.TargetId, true);
            var dualIds = dual.GetCheckedRemovalTargets().Select(t => t.TargetId).ToList();
            Assert(dual.Find<StackPanel>("ClientCards").Children.Count == 3 && dualIds.Count == 2 &&
                dualIds.Contains(stableElectron.TargetId) && dualIds.Contains(stablePhoenix.TargetId),
                "One checked Stable row covers both legacy IDs without PTB");
            var primRemoveCmds = new List<string>();
            var retPrim = Engine.RetireTargets(parentDir, phoeCfg, dualIds, true, false,
                EmptyProcessOps(), (e, a, t) => { primRemoveCmds.Add(a); return new CommandResult(0, "REASSIGN OK", ""); },
                ReadFakeLnk, WriteFakeLnk, fakeUriOps, null);
            Assert(retPrim.WasPartial && retPrim.RemainingTargetsCount == 1, "Primary Stable Phoenix removed while PTB Phoenix remains");
            Assert(uriExists && fakeUriValue == originalUri && retPrim.RestoredIntegrations.Contains("discord:// URI") &&
                retPrim.FailedRestores.Count == 0 && !retPrim.SkippedManualIntegrations.Contains("discord:// URI"),
                "Primary removal restores exact previous URI command");
            Assert(retPrim.RemovedElectronDlls.Count == 1 && !File.Exists(Path.Combine(stableElectron.RootDir, "version.dll")) &&
                Engine.InspectInstallState(parentDir, phoeCfg).InstalledTargets.Single().TargetId == ptbPhoenix.TargetId,
                "Family removal cleans legacy Electron DLL and keeps PTB");
            Assert(primRemoveCmds.Any(a => a.StartsWith("uninstall-target --channel phoenix") && a.Contains("phoenix-2.0.101652")), "uninstall-target called for Stable Phoenix");
            Assert(primRemoveCmds.Any(a => a.StartsWith("autostart discord on --channel phoenix") && a.Contains("phoenix-2.0.101505")), "Autostart reassigned to remaining PTB Phoenix (High #2)");
            Assert(ReadFakeLnk(stableLnk).TargetPath.EndsWith("Discord.exe"), "Discord.lnk restored to official Stable");

            // 6. Full Retire of last remaining target (PTB Phoenix, with manual icon edit protection!)
            var ptbEdited = ReadFakeLnk(ptbLnk);
            ptbEdited.IconLocation = @"C:\Custom\my-ptb.ico,0";
            WriteFakeLnk(ptbLnk, ptbEdited);

            bool fullUninstCalled = false;
            var retFull = Engine.RetireTargets(parentDir, phoeCfg, new[] { ptbPhoenix.TargetId }, true, false,
                EmptyProcessOps(), (e, a, t) => { fullUninstCalled = (a == "uninstall"); return new CommandResult(0, "FULL UNINST", ""); },
                ReadFakeLnk, WriteFakeLnk, fakeUriOps, null);
            Assert(!retFull.WasPartial && fullUninstCalled && !Directory.Exists(ins.InstallDir) && Directory.Exists(retFull.RetiredDir),
                "Removing last target runs global uninstall and retires AsterCord-Inject non-destructively");
            Assert(ReadFakeLnk(ptbLnk).IconLocation == @"C:\Custom\my-ptb.ico,0" && retFull.SkippedManualIntegrations.Count == 1,
                "Manually icon-edited PTB shortcut strictly protected on full retire");
            Assert(uriExists && fakeUriValue == originalUri, "Final retire keeps the previous URI handler");

            // 6b. Medium #8: Persisted custom target whose folder was deleted STILL appears in fresh UI for selective uninstall!
            string goneParent = Path.Combine(sandbox, "GoneCustomParent");
            string goneDiscord = Path.Combine(sandbox, "GoneCustomDiscord", "phoenix-2.0.108888");
            Directory.CreateDirectory(goneParent);
            Directory.CreateDirectory(goneDiscord);
            File.WriteAllText(Path.Combine(goneDiscord, "DiscordCanary.exe"), "gone");
            DetectedClient goneClient;
            string goneErr;
            Assert(Engine.TryInspectCustomClient(goneDiscord, out goneClient, out goneErr), "Custom client created: "+goneErr);
            Engine.InstallOrUpdate(new InstallOptions {
                Mode = InstallMode.InstallOrUpdate,
                ParentDir = goneParent,
                Clients = new List<DetectedClient> { goneClient },
                RunPhoecordSetup = false,
                IntegrateShortcuts = false,
                InstallWasmPlugins = false,
                ProcessOps = EmptyProcessOps(),
                ShortcutCreator = (l, t, a, i) => WriteFakeLnk(l, new ShortcutInfo { TargetPath = t, Arguments = a })
            }, null);
            Directory.Delete(goneDiscord, true); // Simulate user deleting custom Discord folder!

            // 6c. Regression tests for v0.4.6 Astra 6.3 audit fixes (High #2, High #3, Medium #1)
            {
                // Medium #1: Custom folder validation matches Rust CLI rules
                string badPh = Path.Combine(sandbox, "BadCustom", "phoenix-bad");
                Directory.CreateDirectory(badPh);
                File.WriteAllText(Path.Combine(badPh, "Discord.exe"), "bad");
                DetectedClient dcBad;
                string errBad;
                Assert(!Engine.TryInspectCustomClient(badPh, out dcBad, out errBad), "phoenix-bad rejected (Medium #1)");

                string badApp = Path.Combine(sandbox, "RandomParent", "app-1.2.3");
                Directory.CreateDirectory(badApp);
                File.WriteAllText(Path.Combine(badApp, "Discord.exe"), "bad");
                Assert(!Engine.TryInspectCustomClient(badApp, out dcBad, out errBad), "app-1.2.3 under arbitrary parent rejected (Medium #1)");

                string goodApp = Path.Combine(sandbox, "GoodElectron", "DiscordPTB", "app-1.0.1239");
                Directory.CreateDirectory(goodApp);
                File.WriteAllText(Path.Combine(goodApp, "DiscordPTB.exe"), "ok");
                Assert(Engine.TryInspectCustomClient(goodApp, out dcBad, out errBad) && dcBad.Channel == "ptb", "DiscordPTB\\app-1.0.1239 accepted (Medium #1)");

                // High #3: Fresh install fails at autostart after setup -> SetupRan already true -> rollback runs `uninstall`
                string rbParent = Path.Combine(sandbox, "RbAutostartParent");
                string rbPhoeData = Path.Combine(sandbox, "RbAutostartData");
                Directory.CreateDirectory(rbParent);
                Directory.CreateDirectory(rbPhoeData);
                File.WriteAllText(Path.Combine(rbPhoeData, "no-discord-autostart"), "");
                var rbCalls = new List<string>();
                bool rbThrew = false;
                try {
                    Engine.InstallOrUpdate(new InstallOptions {
                        Mode = InstallMode.InstallOrUpdate,
                        ParentDir = rbParent,
                        Clients = new List<DetectedClient> { stablePhoenix },
                        RunPhoecordSetup = true,
                        DiscordAutostart = true,
                        IntegrateShortcuts = false,
                        InstallWasmPlugins = false,
                        PhoecordDataDir = rbPhoeData,
                        ProcessOps = EmptyProcessOps(),
                        ShortcutCreator = (l, t, a, i) => WriteFakeLnk(l, new ShortcutInfo { TargetPath = t, Arguments = a }),
                        CommandRunner = (exe, args, timeout) => {
                            rbCalls.Add(args);
                            if (args.StartsWith("autostart discord on")) return new CommandResult(1, "", "autostart boom");
                            return new CommandResult(0, "ok", "");
                        }
                    }, null);
                } catch (InvalidOperationException) {
                    rbThrew = true;
                }
                Assert(rbThrew && rbCalls.Any(a => a == "uninstall"), "Fresh install failing at autostart triggers phoecord uninstall rollback (High #3)");

                // High #2: Partial uninstall CLI failure keeps target in targets-state.tsv and throws
                string pfParent = Path.Combine(sandbox, "PartialFailParent");
                Directory.CreateDirectory(pfParent);
                Engine.InstallOrUpdate(new InstallOptions {
                    Mode = InstallMode.InstallOrUpdate,
                    ParentDir = pfParent,
                    Clients = new List<DetectedClient> { stablePhoenix, ptbPhoenix },
                    RunPhoecordSetup = true,
                    DiscordAutostart = false,
                    IntegrateShortcuts = false,
                    InstallWasmPlugins = false,
                    ProcessOps = EmptyProcessOps(),
                    ShortcutCreator = (l, t, a, i) => WriteFakeLnk(l, new ShortcutInfo { TargetPath = t, Arguments = a }),
                    CommandRunner = (e, a, t) => new CommandResult(0, "ok", "")
                }, null);
                bool partialFailedThrew = false;
                try {
                    Engine.RetireTargets(pfParent, phoeCfg, new[] { ptbPhoenix.TargetId }, true, false,
                        EmptyProcessOps(), (e, a, t) => new CommandResult(1, "", "cli uninstall-target failed"),
                        ReadFakeLnk, WriteFakeLnk, fakeUriOps, null);
                } catch (InvalidOperationException) {
                    partialFailedThrew = true;
                }
                var pfState = Engine.InspectInstallState(pfParent, phoeCfg);
                Assert(partialFailedThrew && pfState.InstalledTargets.Count == 2 &&
                    pfState.InstalledTargets.Any(x => x.TargetId == ptbPhoenix.TargetId),
                    "Failed uninstall-target throws and preserves target for retry (High #2)");
            }

            // 7. WPF Multi-Select UI test at 460, 520, 680 widths + zero clipping!
            var app = new Application();
            try {
                addElecOpts.Clients = new List<DetectedClient> { stableElectron, stablePhoenix };
                Engine.InstallOrUpdate(addElecOpts, null);
                var last = new InjectSetupWindow(parentDir, fakeLocal, fakeRoaming, EmptyProcessOps(), fakeUriOps);
                var lastIds = last.GetCheckedRemovalTargets().Select(t => t.TargetId).ToList();
                string existingPickError;
                last.SetAllChecked(false);
                Assert(last.TryAddCustomClient(stableElectron.RootDir, out existingPickError) &&
                    last.GetCheckedRemovalTargets().Single().TargetId == stableElectron.TargetId,
                    "Picking an installed Electron folder reuses its legacy ID");
                last.SetAllChecked(false);
                last.SetTargetChecked(stablePhoenix.TargetId, true);
                Assert(last.GetCheckedRemovalTargets().Single().TargetId == stablePhoenix.TargetId,
                    "Explicitly exposed Electron remains independent when unchecked");
                var electronOnly = Engine.InspectInstallState(parentDir, phoeCfg).InstalledTargets.Where(t => t.Channel == "stable").ToList();
                var retired = Engine.RetireTargets(parentDir, phoeCfg, lastIds, true, false, EmptyProcessOps(),
                    (e, a, t) => new CommandResult(0, "OK", ""), ReadFakeLnk, WriteFakeLnk, fakeUriOps, null);
                Assert(lastIds.Count == 2 && !retired.WasPartial && retired.RemovedElectronDlls.Count == 1 &&
                    !File.Exists(Path.Combine(stableElectron.RootDir, "version.dll")), "Full dual retirement cleans the Electron DLL");

                string oldParent = Path.Combine(sandbox, "Old");
                string oldDir = Directory.CreateDirectory(Path.Combine(oldParent, Engine.FolderName)).FullName;
                electronOnly.Single().SetupRan = false;
                Engine.SaveTargetsAtomic(Path.Combine(oldDir, Engine.TargetsFile), electronOnly);
                var old = new InjectSetupWindow(oldParent, fakeLocal, fakeRoaming, EmptyProcessOps(), fakeUriOps);
                Assert(old.Find<Button>("BtnUninstall").IsEnabled && !old.Find<Button>("BtnLaunch").IsEnabled &&
                    old.GetCheckedRemovalTargets().Single().TargetId == stableElectron.TargetId,
                    "A legacy-only Electron record can be removed without claiming Phoenix is installed");
                string foreign = Path.Combine(stableElectron.RootDir, "version.dll");
                File.WriteAllText(foreign, "foreign");
                Engine.RetireTargets(oldParent, phoeCfg, new[] { stableElectron.TargetId }, true, false, EmptyProcessOps(),
                    (e, a, t) => new CommandResult(0, "OK", ""), ReadFakeLnk, WriteFakeLnk, fakeUriOps, null);
                Assert(File.ReadAllText(foreign) == "foreign", "Full retirement preserves unrelated DLLs");

                // An older, explicitly chosen app-* in this family is a separate installation.
                Directory.CreateDirectory(oldDir);
                File.Copy(Path.Combine(retired.RetiredDir, Engine.CliExe), Path.Combine(oldDir, Engine.CliExe));
                DetectedClient customApp;
                string customPath = Path.Combine(fakeLocal, "Discord", "app-1.0.9273");
                Assert(Engine.TryInspectCustomClient(customPath, out customApp, out existingPickError), "Older app-* can be picked");
                electronOnly.Add(new InstalledTargetRecord {
                    TargetId = customApp.TargetId, Channel = customApp.Channel, Family = customApp.Family,
                    RootDir = customPath, ClientDirArg = customPath, ExePath = customApp.ExePath, DisplayName = customApp.DisplayName
                });
                Engine.SaveTargetsAtomic(Path.Combine(oldDir, Engine.TargetsFile), electronOnly);
                old = new InjectSetupWindow(oldParent, fakeLocal, fakeRoaming, EmptyProcessOps(), fakeUriOps);
                old.SetAllChecked(false);
                old.SetTargetChecked(stablePhoenix.TargetId, true);
                var scopedIds = old.GetCheckedRemovalTargets().Select(t => t.TargetId).ToList();
                Assert(scopedIds.Single() == stableElectron.TargetId, "Standard removal excludes a custom app-* in the same family");
                var scopedCmds = new List<string>();
                Engine.RetireTargets(oldParent, phoeCfg, scopedIds, true, false, EmptyProcessOps(),
                    (e, a, t) => { scopedCmds.Add(a); return new CommandResult(0, "OK", ""); },
                    ReadFakeLnk, WriteFakeLnk, fakeUriOps, null);
                Assert(scopedCmds.Any(a => a.StartsWith("uninstall-target --channel stable --client ") && a.Contains(stableElectron.RootDir)) &&
                    Engine.InspectInstallState(oldParent, phoeCfg).InstalledTargets.Single().TargetId == customApp.TargetId,
                    "Legacy removal limits CLI to its own app-* and preserves custom state");

                foreach (double w in new[] { 460.0, 520.0, 680.0 }) {
                    var ui = new InjectSetupWindow(parentDir, fakeLocal, fakeRoaming, EmptyProcessOps(), fakeUriOps);
                    LayoutWindow(ui.Window, w, ui.Window.Height);
                    CheckNotice(ui);

                    Assert(ui.Find<StackPanel>("ClientCards").Children.Count == 3, "3 CheckBox client cards rendered");
                    ui.SetAllChecked(true);
                    Assert(ui.GetCheckedClients().Count == 3, "SelectAll checks all 3 targets");
                    Assert(ui.Find<Button>("BtnInstall").Content.ToString() == "導入 (3)", "Install button reflects multi-selection count");
                    ui.SetAllChecked(false);
                    Assert(!ui.Find<Button>("BtnInstall").IsEnabled, "Install disabled when 0 targets checked");
                    ui.SetTargetChecked(stablePhoenix.TargetId, true);
                    ui.SetTargetChecked(canaryPhoenix.TargetId, true);
                    Assert(ui.GetCheckedClients().Count == 2, "2 targets checked simultaneously");
                    LayoutWindow(ui.Window, w, ui.Window.Height);

                    foreach (var bName in new[] { "BtnInstall", "BtnRepair", "BtnUninstall", "BtnLaunch", "BtnPickCustomClient", "BtnRefresh" }) {
                        var b = ui.Find<Button>(bName);
                        double tw = MeasureText(b.Content.ToString(), b);
                        Assert(b.ActualWidth >= tw + 12, "Button clipped at width " + w + ": " + bName + " (" + b.ActualWidth + " vs " + tw + ")");
                    }
                }
                fakeUriValue = @"C:\DiscordPhoenix\phoecord-builds\2.0.101652\Discord.exe";
                var legacy = new InjectSetupWindow(parentDir, fakeLocal, fakeRoaming, EmptyProcessOps(), fakeUriOps);
                Assert(legacy.Find<TextBlock>("UriHint").Visibility == Visibility.Visible, "Alternate Phoenix build path still warns");
                LayoutWindow(legacy.Window,460,legacy.Window.Height);
                CheckNotice(legacy);
                Assert(legacy.Find<ScrollViewer>("ClientScroll").ScrollableHeight == 0,"Warning does not crowd out standard rows");
                fakeUriValue = @"C:\Discord\phoenix-2.0.101652\Discord.exe";
                var stable = new InjectSetupWindow(parentDir, fakeLocal, fakeRoaming, EmptyProcessOps(), fakeUriOps);
                Assert(stable.Find<TextBlock>("UriHint").Visibility == Visibility.Collapsed, "Stable 2.0.101652 is not an old build");
                Assert(stable.Find<TextBlock>("VersionText").Text == Engine.VersionText, "Version text matches payload");
                Assert(Engine.FindCoreAsset("aster-updater.exe").Length<300000,"Standalone updater embedded without payload");
                LayoutWindow(stable.Window, 460, stable.Window.Height);
                var scroll = stable.Find<ScrollViewer>("ClientScroll");
                Assert(scroll.ViewportHeight >= 126 && scroll.ScrollableHeight == 0, "All standard rows fit without scrolling");
                Render(stable.Window,444,(int)stable.Window.Height-39,"installer");
                CheckNotice(stable);
                CheckDefaults(stable, false);

                // Exercise the actual initial selection, then the first-selected fallback without Stable.
                foreach (bool single in new[] { true, false }) {
                    var previous = single ? fakeUriValue : null;
                    uriExists = single;
                    fakeUriValue = previous;
                    if (!single) {
                        stable.SetAllChecked(true);
                        stable.SetTargetChecked(stablePhoenix.TargetId, false);
                    }
                    multiOpts.ParentDir = Directory.CreateDirectory(Path.Combine(sandbox, single ? "Single URI" : "PTB URI")).FullName;
                    multiOpts.Clients = stable.GetCheckedClients();
                    multiOpts.IntegrateUri = stable.Find<CheckBox>("OptIntegrateUri").IsChecked == true;
                    Assert(multiOpts.Clients.Count == (single ? 1 : 2), "Expected selected client count");
                    var installed = Engine.InstallOrUpdate(multiOpts, null);
                    CheckUri(installed, single ? stablePhoenix : ptbPhoenix, fakeUriValue);
                    var bound = new InjectSetupWindow(multiOpts.ParentDir, fakeLocal, fakeRoaming, EmptyProcessOps(), fakeUriOps);
                    Assert(bound.Find<TextBlock>("UriHint").Visibility == Visibility.Collapsed, "Integrated URI has no warning");
                    var removed = Engine.RetireTargets(multiOpts.ParentDir, phoeCfg,
                        multiOpts.Clients.Select(c => c.TargetId).ToList(), true, false, EmptyProcessOps(),
                        multiOpts.CommandRunner, ReadFakeLnk, WriteFakeLnk, fakeUriOps, null);
                    Assert(!removed.WasPartial && removed.RestoredIntegrations.Contains("discord:// URI") &&
                        removed.FailedRestores.Count == 0 && removed.SkippedManualIntegrations.Count == 0 &&
                        uriExists == single && fakeUriValue == previous, "Full retire restores previous URI presence and value");
                }

                string settings = Path.Combine(fakeRoaming, "Vencord", "settings", "settings.json");
                Directory.CreateDirectory(Path.GetDirectoryName(settings));
                File.WriteAllText(settings, "{}");
                var migration = new InjectSetupWindow(parentDir, fakeLocal, fakeRoaming, EmptyProcessOps(), fakeUriOps);
                CheckDefaults(migration, true);
                migration.Find<CheckBox>("OptMigrate").IsChecked = false;
                migration.SetAllChecked(true);
                Assert(migration.Find<CheckBox>("OptMigrate").IsChecked == false, "Client changes preserve migration opt-out");
                stable.RefreshUiState();
                CheckDefaults(stable, true);
                File.Delete(settings);
                stable.RefreshUiState();
                CheckDefaults(stable, false);
                string pickError;
                stable.SetAllChecked(false);
                Assert(stable.TryAddCustomClient(stableElectron.RootDir, out pickError) &&
                    stable.GetCheckedClients().Single().IsCustom && stable.GetCheckedClients().Single().Channel == "stable" &&
                    stable.GetCheckedClients().Single().Version == "1.0.9274", "Explicit app-1.0.9274 selection: " + pickError);
                Assert(stable.TryAddCustomClient(stablePhoenix.RootDir, out pickError) && stable.GetCheckedClients().Count == 2 &&
                    stable.GetCheckedClients().Any(c => c.RootDir == stablePhoenix.RootDir), "Explicit Phoenix selection reuses its row");
                var advanced=stable.Find<Expander>("AdvancedExpander");
                advanced.IsExpanded=true;
                LayoutWindow(stable.Window,460,stable.Window.Height);
                CheckNotice(stable);
                Assert(stable.Find<TextBox>("Folder").ActualWidth>220 && stable.Find<Button>("BtnRepair").ActualHeight>=32,"Expanded controls available");
                UpdateChecks(sandbox);
                var uiGone = new InjectSetupWindow(goneParent, fakeLocal, fakeRoaming, EmptyProcessOps(), fakeUriOps);
                Assert(uiGone.Find<StackPanel>("ClientCards").Children.Count == 4 && uiGone.GetCheckedInstalledClients().Count == 1,
                    "Deleted custom installed target STILL shown and selectable for uninstall (Medium #8)");
            } finally {
                app.Shutdown();
            }
        }
    }
}
