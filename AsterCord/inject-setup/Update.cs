using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace AsterInject {
    using Json = Dictionary<string,object>;

    internal sealed class Update {
        internal string Root, FilePath, Old, Next, Zip, Hash;
        internal Json State;
        internal string Read(string key) {
            object value;
            return State.TryGetValue(key,out value) ? value as string : null;
        }
    }

    internal static partial class Engine {
        static Version Stable(string value) {
            Need(value!=null && Regex.IsMatch(value,@"\A(0|[1-9]\d{0,8})\.(0|[1-9]\d{0,8})\.(0|[1-9]\d{0,8})\z"),"バージョンが不正です。");
            return Version.Parse(value);
        }

        internal static Update ReadUpdate(string root,string file) {
            var u=new Update { Root=EnsureSafeLocalPath(root,true), FilePath=Path.GetFullPath(file) };
            CheckNoReparsePoint(u.FilePath);
            Need(Path.GetFileName(u.FilePath)=="state.json" && new FileInfo(file).Length<2*1024*1024,"更新情報が不正です。");
            u.State=new JavaScriptSerializer().Deserialize<Json>(File.ReadAllText(file));
            var pending=(Json)u.State["pending"];
            u.Next=(string)pending["version"];
            u.Old=File.ReadAllLines(PathBelow(root,ManifestFile)).Single(x=>x.StartsWith("version=",StringComparison.Ordinal)).Substring(8);
            Need(Stable(u.Next)>Stable(u.Old),"この更新は適用済みか、現在より古いバージョンです。");
            string name="AsterCord-update-"+u.Next+"-win-x64.zip";
            Need((string)pending["file"]==name,"ファイル名が一致しません。");
            u.Zip=PathBelow(Path.GetDirectoryName(u.FilePath),name);
            Need(File.Exists(u.Zip) && new FileInfo(u.Zip).Length<=400L*1024*1024,"更新ファイルが見つからないかサイズが不正です。");
            u.Hash=u.Read("verified_sha256");
            Need(u.Hash!=null && u.Hash.Equals((string)pending["sha256"],IC),"ハッシュが一致しません。");
            return u;
        }

        static List<string> Extract(Stream input,string stage,string version) {
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long remaining=512L*1024*1024;
            using(var zip=new ZipArchive(input,ZipArchiveMode.Read,true)) {
                foreach(var e in zip.Entries) {
                    string n=e.FullName;
                    bool allowed=n==CliExe || n=="loader/version.dll" || n=="updater-manifest.json" ||
                        Regex.IsMatch(n,@"\Asignatures/(?!((CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)))[a-z0-9_][a-z0-9_.-]{0,90}(?<!\.)\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
                    int attr=e.ExternalAttributes;
                    int type=(attr>>16)&0xf000;
                    Need(allowed && !n.Contains("..") && (type==0 || type==0x8000) && (attr&0x410)==0 &&
                        names.Add(n) && names.Count<=256 && e.Length>0 && e.Length<=remaining,"安全でない ZIP 項目です。");
                    string dest=PathBelow(stage,n);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    using(var src=e.Open())
                    using(var dst=new FileStream(dest,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                        byte[] buffer=new byte[65536];
                        int count;
                        while((count=src.Read(buffer,0,buffer.Length))>0) {
                            remaining-=count;
                            Need(remaining>=0 && dst.Length+count<=e.Length,"展開サイズが不正です。");
                            dst.Write(buffer,0,count);
                        }
                        Need(dst.Length==e.Length,"展開に失敗しました。");
                    }
                }
            }
            Need(names.Contains(CliExe) && names.Contains("loader/version.dll") && names.Contains("updater-manifest.json") &&
                 names.Any(n=>n.StartsWith("signatures/",StringComparison.OrdinalIgnoreCase)),"更新ファイルが不足しています。");
            string meta=PathBelow(stage,"updater-manifest.json");
            Need(new FileInfo(meta).Length<=65536 && (string)new JavaScriptSerializer().Deserialize<Json>(File.ReadAllText(meta))["version"]==version,"ZIP のバージョンが一致しません。");
            return names.Where(n=>n!="updater-manifest.json").ToList();
        }

        static void ReplaceFrom(string src,string dst) {
            CheckNoReparsePoint(dst);
            Directory.CreateDirectory(Path.GetDirectoryName(dst));
            string tmp=dst+"."+Guid.NewGuid().ToString("N").Substring(0,8)+".tmp";
            File.Copy(src,tmp);
            try {
                Need(HashFile(tmp)==HashFile(src),"コピーの照合に失敗しました。");
                if(File.Exists(dst)) File.Replace(tmp,dst,null);
                else File.Move(tmp,dst);
            } finally { if(File.Exists(tmp)) File.Delete(tmp); }
        }

        static bool MatchTarget(Process p,string exe) {
            try {return !p.HasExited && p.SessionId==Process.GetCurrentProcess().SessionId && exe.Equals(p.MainModule.FileName,IC);}
            catch {return false;}
        }

        static bool StopExact(string exe) {
            bool found=false;
            foreach(var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe))) using(p) {
                if(!MatchTarget(p,exe)) continue;
                found=true;
                if(p.CloseMainWindow() && p.WaitForExit(4000)) continue;
                if(MatchTarget(p,exe)) p.Kill();
                Need(p.WaitForExit(5000),"対象を終了できませんでした。");
            }
            return found;
        }

        static void StartChecked(string cli,string args) {
            var info=new ProcessStartInfo(cli,args) {UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(cli)};
            using(var p=Process.Start(info)) {
                Need(p!=null && (!p.WaitForExit(3000) || p.ExitCode==0),"起動に失敗しました。");
            }
        }

        internal static void ApplyUpdate(Update displayed, Action<int,string> progress
#if CHECK
            , Func<Update,bool> testVerify, Func<string,bool> testStop, Action<string,string> testStart
#endif
        ) {
            string updates=Path.GetDirectoryName(displayed.FilePath);
            using(var gate=new FileStream(PathBelow(updates,"update.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.ReadWrite)) {
                gate.Lock(0,1);
                var u=ReadUpdate(displayed.Root,displayed.FilePath);
                Need(u.Old==displayed.Old && u.Next==displayed.Next && u.Hash==displayed.Hash,"更新情報が変わりました。再確認してください。");
                string root=u.Root, cli=PathBelow(root,CliExe), dll=PathBelow(root,LoaderRelPath);
                string stage=PathBelow(root,"_staging/"+u.Next);
                string backup=PathBelow(root,"_backup/"+u.Old);
                if(Directory.Exists(backup)) backup=PathBelow(root,"_backup/"+u.Old+"-"+DateTime.UtcNow.Ticks);
                if(Directory.Exists(stage)) stage=PathBelow(root,"_staging/"+u.Next+"-"+DateTime.UtcNow.Ticks);
                progress(5,"署名を確認しています…");
                List<string> files;
                using(var input=new FileStream(u.Zip,FileMode.Open,FileAccess.Read,FileShare.Read)) {
                    Need(HashFile(u.Zip).Equals(u.Hash,IC),"SHA-256 が一致しません。");
#if CHECK
                    Need(testVerify(u),"署名が無効です。");
#else
                    var verify=DefaultRunCommand(cli,"verify-update "+QuoteArg(u.Zip)+" "+QuoteArg(PathBelow(updates,"SHA256SUMS"))+" "+
                        QuoteArg(PathBelow(updates,"SHA256SUMS.minisig"))+" "+u.Next,60000);
                    Need(verify.ExitCode==0,"更新の署名を確認できませんでした。");
#endif
                    progress(20,"展開しています…");
                    files=Extract(input,stage,u.Next);
                }
                var targets=LoadTargetsStrict(PathBelow(root,TargetsFile));
                Need(targets.Count>0,"管理対象の Discord がありません。");
                var restart=new List<InstalledTargetRecord>();
                var changes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                foreach(string n in files) changes.Add(PathBelow(root,n),PathBelow(stage,n));
                string oldDll=HashFile(dll);
                foreach(var t in targets) {
                    DetectedClient.ValidateChannel(t.Channel);
                    string dir=EnsureSafeLocalPath(t.RootDir,false);
                    bool inRoot=dir.Equals(Path.GetDirectoryName(t.ExePath),IC) ||
                        (t.Channel=="phoenix" && t.ExePath.Equals(ReadPackagingRuntimeExe(dir),IC));
                    Need(inRoot && Regex.IsMatch(Path.GetFileName(t.ExePath),@"\ADiscord(PTB|Canary|Development|Phoenix)?\.exe\z",RegexOptions.IgnoreCase),"対象のパスが不正です。");
                    CheckNoReparsePoint(t.ExePath);
                    if(!String.IsNullOrEmpty(t.ClientDirArg))
                        Need(EnsureSafeLocalPath(t.ClientDirArg,false).Equals(dir,IC),"起動先と登録パスが一致しません。");
                    if(t.Channel=="phoenix") continue;
                    string dest=PathBelow(dir,"version.dll");
                    if(File.Exists(dest) && HashFile(dest)==oldDll) changes[dest]=changes[dll];
                }
                string manifest=PathBelow(root,ManifestFile);
                string nextManifest=PathBelow(stage,ManifestFile);
                File.WriteAllLines(nextManifest,File.ReadAllLines(manifest).Select(x=>x=="version="+u.Old?"version="+u.Next:x),Utf8);
                changes.Add(manifest,nextManifest);
                var originals=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                var applied=new Stack<string>();
                progress(38,"バックアップしています…");
                foreach(string dest in changes.Keys.Concat(Directory.GetFiles(PathBelow(root,"signatures"))).Distinct(StringComparer.OrdinalIgnoreCase)) {
                    CheckNoReparsePoint(dest);
                    if(!File.Exists(dest)) continue;
                    string relative=dest.StartsWith(root.TrimEnd('\\')+"\\",IC) ? dest.Substring(root.TrimEnd('\\').Length+1) : "electron/"+originals.Count+"/version.dll";
                    string copy=PathBelow(backup,relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(copy));
                    File.Copy(dest,copy);
                    Need(HashFile(dest)==HashFile(copy),"バックアップの照合に失敗しました。");
                    originals.Add(dest,copy);
                }
#if CHECK
                var stop=testStop;
                var start=testStart;
#else
                Func<string,bool> stop=StopExact;
                Action<string,string> start=StartChecked;
#endif
                bool proxy=false;
                Action relaunch=delegate {
                    if(proxy && restart.Count==0) start(cli,"run");
                    foreach(var t in restart) start(cli,BuildLaunchArgs(t.Channel,t.ClientDirArg));
                };
                try {
                    progress(50,"対象の Discord を終了しています…");
                    foreach(var t in targets) if(stop(t.ExePath)) restart.Add(t);
                    proxy=stop(cli);
                    progress(65,"更新しています…");
                    foreach(var pair in changes) {
                        string prior;
                        Need(originals.TryGetValue(pair.Key,out prior) ? HashFile(pair.Key)==HashFile(prior) : !File.Exists(pair.Key),"更新中にファイルが変更されました。");
                        ReplaceFrom(pair.Value,pair.Key);
                        applied.Push(pair.Key);
                    }
                    progress(85,"起動を確認しています…");
#if CHECK
                    start(cli,"--version");
#else
                    var probe=DefaultRunCommand(cli,"--version",10000);
                    Need(probe.ExitCode==0 && probe.StdOut.Trim()=="AsterCord "+u.Next,"起動した更新版のバージョンが一致しません。");
#endif
                    relaunch();
                    u.State["applied"]=new {from=u.Old,to=u.Next,page=u.Read("release_page")??"",shown=false,toast_shown=false};
                    u.State["pending"]=null;
                    u.State["error"]=null;
                    u.State["degraded_build"]=null;
                    u.State["degraded_reasons"]=new string[0];
                    string json=PathBelow(stage,"state.json");
                    File.WriteAllText(json,new JavaScriptSerializer().Serialize(u.State),Utf8);
                    ReplaceFrom(json,u.FilePath);
                } catch(Exception error) {
                    var failures=new List<Exception>();
                    if(applied.Count>0) {
                        foreach(string file in restart.Select(t=>t.ExePath).Concat(new[]{cli}))
                            try {stop(file);} catch(Exception e){failures.Add(e);}
                    }
                    foreach(string file in applied) try {
                        string prior;
                        if(originals.TryGetValue(file,out prior)) ReplaceFrom(prior,file);
                        else File.Delete(file);
                    } catch(Exception e) {failures.Add(e);}
                    if(failures.Count>0) throw new AggregateException("復旧に失敗しました。退避先 "+backup,failures);
                    relaunch();
                    throw new InvalidOperationException("更新を中止し、元に戻しました。"+error.Message,error);
                }
                progress(100,"更新しました。");
            }
        }
    }

    internal static class Dialog {
        static string Resource(string key) {
            using(var r=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(key))) return r.ReadToEnd();
        }
        internal static Window Load(string name) {
            return (Window)XamlReader.Parse(Resource(name).Replace("<!--styles-->",Resource("styles")));
        }
        internal static Window Prompt(Update u) {
            var w=Load("prompt");
            ((TextBlock)w.FindName("Versions")).Text=u.Old+" → "+u.Next;
            var reason=(TextBlock)w.FindName("Reason");
            string build=u.Read("degraded_build");
            if(build!=null && Regex.IsMatch(build,@"\A[0-9.]{1,18}\z"))
                reason.Text="Discord "+build+" の動作に問題が見つかりました。";
            else reason.Visibility=Visibility.Collapsed;
            var status=(TextBlock)w.FindName("Status");
            status.Text="更新時に対象の Discord を再起動します。";
            var bar=(ProgressBar)w.FindName("Bar");
            var apply=(Button)w.FindName("Apply");
            var later=(Button)w.FindName("Later");
            var changes=(Button)w.FindName("Changes");
            changes.Click+=delegate {
                string notes=u.Read("release_notes");
                string page=u.Read("release_page");
                if(!String.IsNullOrWhiteSpace(notes)) MessageBox.Show(w,notes.Substring(0,Math.Min(notes.Length,1500)),"変更内容");
                else if(page!=null && Regex.IsMatch(page,@"\Ahttps://github\.com/[\w.-]+/[\w.-]+/releases/tag/v[0-9.]+\z"))
                    Process.Start(new ProcessStartInfo(page){UseShellExecute=true});
                else MessageBox.Show(w,"変更内容はありません。","AsterCord");
            };
            bool busy=false;
            w.Closing+=delegate(object sender,CancelEventArgs e){e.Cancel=busy;};
            later.Click+=delegate {if(!busy) w.Close();};
#if !CHECK
            apply.Click+=delegate {
                busy=true;
                apply.IsEnabled=later.IsEnabled=changes.IsEnabled=false;
                bar.Visibility=Visibility.Visible;
                var bg=new BackgroundWorker {WorkerReportsProgress=true};
                bg.DoWork+=delegate { Engine.ApplyUpdate(u,(n,msg)=>bg.ReportProgress(n,msg)); };
                bg.ProgressChanged+=(s,e)=>{bar.Value=e.ProgressPercentage;status.Text=(string)e.UserState;};
                bg.RunWorkerCompleted+=(s,e)=>{
                    busy=false;
                    bg.Dispose();
                    if(e.Error==null){w.Close();return;}
                    bar.Visibility=Visibility.Collapsed;
                    apply.IsEnabled=later.IsEnabled=changes.IsEnabled=true;
                    status.Text="更新できませんでした。";
                    MessageBox.Show(w,e.Error.Message,"AsterCord");
                };
                bg.RunWorkerAsync();
            };
#endif
            return w;
        }

#if UPDATER
        [STAThread]
        public static int Main(string[] args) {
            bool automated=args.Length==2 && args[0]=="--apply-update";
            try {
                if(args.Length!=2 || (!automated && args[0]!="--update-prompt")) return 2;
                var u=Engine.ReadUpdate(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'),args[1]);
                if(automated) Engine.ApplyUpdate(u,delegate {});
                else new Application().Run(Prompt(u));
                return 0;
            } catch(Exception e) {
                if(!automated) MessageBox.Show(e.Message,"AsterCord");
                return 1;
            }
        }
#endif
    }
}
