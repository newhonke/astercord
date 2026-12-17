// SPDX-License-Identifier: GPL-3.0-or-later
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AsterInject {
    internal sealed class Asset {
        internal readonly string RelPath, Resource, Digest;
        internal readonly long Length;
        internal readonly bool IsWasmPlugin;

        internal Asset(string relPath, string resource, long length, string hash, bool isWasmPlugin) {
            if (String.IsNullOrEmpty(relPath) || relPath.Contains("..") || Path.IsPathRooted(relPath) ||
                relPath.StartsWith("\\") || relPath.StartsWith("/") || relPath.EndsWith(".") ||
                length <= 0 || length > 512L * 1024 * 1024 ||
                !Regex.IsMatch(hash, @"\A[A-F0-9]{64}\z"))
                throw new InvalidDataException("同梱ファイル一覧の検証に失敗しました。");
            RelPath = relPath.Replace('/', '\\');
            Resource = resource;
            Length = length;
            Digest = hash;
            IsWasmPlugin = isWasmPlugin;
        }
    }

    internal sealed class DetectedClient {
        static readonly HashSet<string> AllowedChannels =
            new HashSet<string>(new[] { "phoenix", "stable", "ptb", "canary" }, StringComparer.Ordinal);

        internal readonly string TargetId;
        internal readonly string Channel;
        internal readonly string Family;
        internal readonly string DisplayName;
        internal readonly string Version;
        internal readonly string RootDir;
        internal readonly string ExePath;
        internal readonly string ClientDirArg;
        internal readonly string BaseShortcutName;
        internal readonly string ProcessName;
        internal readonly bool IsCustom;

        internal string UniqueKey {
            get { return TargetId; }
        }

        internal static void ValidateChannel(string channel) {
            if (String.IsNullOrEmpty(channel) || !AllowedChannels.Contains(channel))
                throw new InvalidOperationException("不明な Discord チャンネルです: " + (channel ?? "(null)"));
        }

        internal static string ComputeShortTag(string text) {
            using (var sha = SHA256.Create()) {
                var h = sha.ComputeHash(Encoding.UTF8.GetBytes((text ?? "").ToLowerInvariant()));
                return BitConverter.ToString(h, 0, 4).Replace("-", "").ToLowerInvariant();
            }
        }

        internal static string MakeTargetId(string channel, string family, string rootDir, bool isCustom) {
            if (!isCustom && !String.IsNullOrEmpty(family) && family != "custom")
                return channel + ":" + family;
            return "custom:" + ComputeShortTag(channel + "|" + (rootDir ?? ""));
        }

        internal DetectedClient(string channel, string displayName, string version, string rootDir, string exePath)
            : this(channel, InferFamily(channel, rootDir, exePath), displayName, version, rootDir, exePath, null, null, null, false) { }

        internal DetectedClient(
            string channel,
            string family,
            string displayName,
            string version,
            string rootDir,
            string exePath,
            string clientDirArg,
            string baseShortcutName,
            string processName,
            bool isCustom) {

            ValidateChannel(channel);
            Channel = channel;
            Family = String.IsNullOrEmpty(family) ? InferFamily(channel, rootDir, exePath) : family;
            DisplayName = displayName;
            Version = version;
            RootDir = rootDir;
            ExePath = exePath;
            ClientDirArg = clientDirArg;
            BaseShortcutName = baseShortcutName ?? DefaultBaseShortcutForFamily(Family);
            ProcessName = !String.IsNullOrEmpty(processName) ? processName : DefaultProcessForFamily(Family, exePath);
            IsCustom = isCustom;
            TargetId = MakeTargetId(Channel, Family, RootDir, IsCustom);
        }

        static string InferFamily(string channel, string rootDir, string exePath) {
            string p = ((rootDir ?? "") + " " + (exePath ?? "")).ToLowerInvariant();
            if (channel == "ptb" || p.Contains("discordptb")) return "ptb";
            if (channel == "canary" || p.Contains("discordcanary")) return "canary";
            if (channel == "stable" || p.Contains("\\discord\\")) return "stable";
            return "custom";
        }

        static string DefaultBaseShortcutForFamily(string family) {
            if (family == "ptb") return "Discord PTB.lnk";
            if (family == "canary") return "Discord Canary.lnk";
            if (family == "stable") return "Discord.lnk";
            return null;
        }

        static string DefaultProcessForFamily(string family, string exePath) {
            if (family == "ptb") return "DiscordPTB";
            if (family == "canary") return "DiscordCanary";
            if (family == "stable") return "Discord";
            if (!String.IsNullOrEmpty(exePath)) {
                string n = Path.GetFileNameWithoutExtension(exePath);
                if (!String.IsNullOrEmpty(n)) return n;
            }
            return "Discord";
        }

        public override string ToString() {
            return String.IsNullOrEmpty(Version)
                ? DisplayName
                : DisplayName + " (" + Version + ")";
        }
    }

    internal sealed class InstalledTargetRecord {
        internal string TargetId = "";
        internal string Channel = "";
        internal string Family = "";
        internal string DisplayName = "";
        internal string Version = "";
        internal string RootDir = "";
        internal string ExePath = "";
        internal string ClientDirArg = "";
        internal string ProcessName = "";
        internal string BaseShortcutName = "";
        internal bool SetupRan = false;
        internal string ShortcutPath = "";
        internal string RecoveryShortcutPath = "";
    }

    internal sealed class ShortcutInfo {
        internal string TargetPath = "";
        internal string Arguments = "";
        internal string WorkingDirectory = "";
        internal string IconLocation = "";
    }

    internal sealed class LedgerEntry {
        internal string Kind = "";
        internal string TargetKey = "";
        internal bool ExistedBefore = true;
        internal string OrigTarget = "";
        internal string OrigArgs = "";
        internal string OrigWorkDir = "";
        internal string OrigIcon = "";
        internal string AppliedTarget = "";
        internal string AppliedArgs = "";
        internal string AppliedSha256 = "";
        internal string TargetId = "";
    }

    internal sealed class UriReadResult {
        internal bool Exists;
        internal string Value;
    }

    internal sealed class UriHandlerOps {
        internal Func<UriReadResult> ReadCommandStrict = null;
        internal Action<string> WriteCommand = null;
        internal Action DeleteDefaultValue = null;
    }

    internal enum InstallMode {
        InstallOrUpdate,
        Repair
    }

    internal sealed class ProcessSnapshot {
        internal int Pid;
        internal int SessionId;
        internal string Name;
        internal string MainModulePath;
        internal bool HasMainWindow;
    }

    internal sealed class ProcessOps {
        internal Func<int> CurrentPid = null;
        internal Func<int> CurrentSessionId = null;
        internal Func<string[], List<ProcessSnapshot>> ListMatching = null;
        internal Action<int> RequestCloseMainWindow = null;
        internal Action<int> KillProcess = null;
        internal Action<int> SleepMs = null;
    }

    internal sealed class InstallState {
        internal string CanonicalDir;
        internal string ActiveDir;
        internal string LegacyDir;
        internal bool IsInstalled;
        internal bool IsLegacyOnly;
        internal string InstalledChannel;
        internal string InstalledFamily;
        internal string InstalledClientDir;
        internal string InstalledExePath;
        internal string InstalledProcessName;
        internal bool SetupRan;
        internal bool CliIntact;
        internal int IntegratedCount;
        internal List<InstalledTargetRecord> InstalledTargets = new List<InstalledTargetRecord>();
    }

    internal sealed class InstallOptions {
        internal InstallMode Mode = InstallMode.InstallOrUpdate;
        internal string ParentDir = null;
        internal DetectedClient Client = null;
        internal List<DetectedClient> Clients = null;
        internal bool RunPhoecordSetup = true;
        internal bool DiscordAutostart = true;
        internal bool IntegrateShortcuts = true;
        internal bool IntegrateUri = false;
        internal bool AutoCloseClients = true;
        internal bool InstallWasmPlugins = true;
        internal bool MigrateVencord = false;
        internal string VencordSettingsPath = null;
        internal string PhoecordConfigDir = null;
        internal string PhoecordDataDir = null;
        internal string DesktopDir = null;
        internal string StartMenuProgramsDir = null;
        internal bool SkipProcessCheck = false;
        internal ProcessOps ProcessOps = null;
        internal UriHandlerOps UriOps = null;
        internal Func<string, string, int, CommandResult> CommandRunner = null;
        internal Action<string, string, string, string> ShortcutCreator = null;
        internal Func<string, string> ShortcutTargetReader = null;
        internal Func<string, ShortcutInfo> ShortcutInfoReader = null;
        internal Action<string, ShortcutInfo> ShortcutInfoWriter = null;
    }

    internal sealed class CommandResult {
        internal readonly int ExitCode;
        internal readonly string StdOut;
        internal readonly string StdErr;
        internal CommandResult(int exitCode, string stdOut, string stdErr) {
            ExitCode = exitCode;
            StdOut = stdOut ?? "";
            StdErr = stdErr ?? "";
        }
    }

    internal sealed class InstallOutcome {
        internal string InstallDir;
        internal List<string> InstalledTargetNames = new List<string>();
        internal List<string> ShortcutPaths = new List<string>();
        internal List<string> RecoveryShortcutPaths = new List<string>();
        internal string ShortcutPath;
        internal string RecoveryShortcutPath;
        internal string Channel;
        internal string ClientVersion;
        internal string ClientDirArg;
        internal bool WasUpgrade;
        internal bool SetupRan;
        internal string SetupOutput;
        internal string PreservedBackupDir;
        internal string MigratedLegacyDir;
        internal bool CleanedDuplicateAsterTools;
        internal List<string> IntegratedShortcuts = new List<string>();
        internal List<string> SkippedManualShortcuts = new List<string>();
        internal bool IntegratedUri;
        internal List<string> InstalledWasm = new List<string>();
        internal List<string> SkippedWasm = new List<string>();
        internal string MigrationSummary;
    }

    internal sealed class RetireOutcome {
        internal bool WasPartial;
        internal int RemainingTargetsCount;
        internal List<string> RemovedTargetNames = new List<string>();
        internal string RetiredDir;
        internal string UninstallOutput;
        internal bool HadUserChanges;
        internal bool UninstallSkippedTampered;
        internal bool ManifestMissing;
        internal List<string> RestoredIntegrations = new List<string>();
        internal List<string> SkippedManualIntegrations = new List<string>();
        internal List<string> FailedRestores = new List<string>();
        internal List<string> RemovedElectronDlls = new List<string>();
    }

    internal static partial class Engine {
        internal const string VersionText = BuildInfo.Version;
        internal const string FolderName = "AsterCord-Inject";
        internal static readonly string[] LegacyFolderNames = { "AsterCord-Inject-0.4.0" };
        internal const string ManifestFile = "astercord-inject-manifest.txt";
        internal const string TargetsFile = "targets-state.tsv";
        internal const string LedgerFile = "integration-ledger.tsv";
        internal const string CliExe = "phoecord.exe";
        internal const string MigrateExe = "aster-migrate.exe";
        internal const string LoaderRelPath = "loader\\version.dll";
        const string DiscordUriSubKey = @"Software\Classes\discord\shell\open\command";
        static readonly string[] TargetProcessNames = {
            "Discord", "DiscordPTB", "DiscordCanary", "DiscordDevelopment", "phoecord", "phoecord-installer"
        };
        static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        static readonly StringComparison IC = StringComparison.OrdinalIgnoreCase;

        const uint INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF;
        const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x0400;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFileAttributesW(string lpFileName);

        internal static void Need(bool cond, string message) {
            if (!cond) throw new InvalidOperationException(message);
        }

        internal static string HashFile(string path) {
            using (var sha = SHA256.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                var hash = sha.ComputeHash(fs);
                return BitConverter.ToString(hash).Replace("-", "");
            }
        }

        internal static Asset FindCoreAsset(string relPath) {
            return InjectFiles.All.FirstOrDefault(a => !a.IsWasmPlugin && a.RelPath.Equals(relPath, IC));
        }

        internal static string QuoteArg(string arg) {
            if (arg == null) return "\"\"";
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0)
                return arg;
            var sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            foreach (char c in arg) {
                if (c == '\\') {
                    backslashes++;
                } else if (c == '"') {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                } else {
                    if (backslashes > 0) {
                        sb.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    sb.Append(c);
                }
            }
            if (backslashes > 0) sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        internal static string SanitizeInputPath(string raw) {
            if (String.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim();
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"')
                s = s.Substring(1, s.Length - 2).Trim();
            return s;
        }

        internal static bool TryBuildDisplayTarget(string rawParent, out string targetPath, out string error) {
            targetPath = null;
            error = null;
            string s = SanitizeInputPath(rawParent);
            if (String.IsNullOrEmpty(s)) {
                error = "親フォルダーを指定してください。";
                return false;
            }
            if (s.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || s.Contains("\"") || s.Contains("*") || s.Contains("?")) {
                error = "使用できない文字（\" < > | * ? など）が含まれています。";
                return false;
            }
            try {
                if (s.StartsWith(@"\\", IC) || s.StartsWith("//", IC)) {
                    error = "ネットワークパス（UNC）やデバイスパスは指定できません。";
                    return false;
                }
                string full = Path.GetFullPath(s);
                if (full.Length < 3 || full[1] != ':' || full[2] != '\\') {
                    error = "ローカルドライブのパスを指定してください。";
                    return false;
                }
                targetPath = Path.Combine(full, FolderName);
                return true;
            } catch (Exception) {
                error = "有効なローカルフォルダーのパスを入力してください。";
                return false;
            }
        }

        static void CheckNoReparsePoint(string fullPath) {
            for (string cur = fullPath; !String.IsNullOrEmpty(cur); cur = Path.GetDirectoryName(cur)) {
                uint attrs = GetFileAttributesW(cur);
                if (attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                    throw new InvalidOperationException("シンボリックリンクやジャンクションを含むパスは使用できません: " + cur);
            }
        }

        static bool HasReparsePointSafe(string fullPath) {
            try {
                CheckNoReparsePoint(fullPath);
                return false;
            } catch {
                return true;
            }
        }

        internal static string EnsureSafeLocalPath(string rawPath, bool forbidDiscordDir) {
            string trimmed = SanitizeInputPath(rawPath);
            Need(!String.IsNullOrEmpty(trimmed), "保存先フォルダーを指定してください。");
            Need(!trimmed.StartsWith(@"\\", IC) && !trimmed.StartsWith("//", IC),
                "ネットワークパス（UNC）やデバイスパスは指定できません。");
            Need(trimmed.IndexOfAny(Path.GetInvalidPathChars()) < 0 && !trimmed.Contains("\"") && !trimmed.Contains("*") && !trimmed.Contains("?"),
                "パスに使用できない文字が含まれています。");

            string full;
            try {
                full = Path.GetFullPath(trimmed);
            } catch (Exception) {
                throw new InvalidOperationException("有効なローカルパスを指定してください。");
            }

            Need(full.Length >= 3 && full.Length <= 180, "保存先パスが長すぎるか無効です。短いローカルパスを指定してください。");
            Need(full[1] == ':' && full[2] == '\\' && full.IndexOf(':', 2) < 0, "ローカルドライブのパスを指定してください。");
            var drive = new DriveInfo(full.Substring(0, 3));
            Need(drive.DriveType == DriveType.Fixed, "固定ローカルドライブを指定してください。");

            if (forbidDiscordDir) {
                string[] forbidden = { "\\Discord", "\\DiscordPTB", "\\DiscordCanary", "\\DiscordDevelopment", "\\DiscordPhoenix" };
                foreach (var seg in forbidden) {
                    if (full.IndexOf(seg + "\\", IC) >= 0 || full.EndsWith(seg, IC))
                        throw new InvalidOperationException("公式 Discord のフォルダー内には直接配置できません。別の親フォルダーを選んでください。");
                }
            }

            CheckNoReparsePoint(full);
            return full;
        }

        internal static string PathBelow(string root, string relPath) {
            string fullRoot = Path.GetFullPath(root);
            string combined = Path.GetFullPath(Path.Combine(fullRoot, relPath));
            Need(combined.StartsWith(fullRoot.TrimEnd('\\') + "\\", IC), "出力先がフォルダー外を指しています。");
            Need(combined.Length <= 245, "展開先のファイルパスが長すぎます。より浅いフォルダーを指定してください。");
            CheckNoReparsePoint(combined);
            return combined;
        }

        static string ReadPackagingRuntimeExe(string dir) {
            string pkgPath = Path.Combine(dir, "discord-packaging.json");
            if (!File.Exists(pkgPath) || HasReparsePointSafe(pkgPath)) return null;
            try {
                string txt = File.ReadAllText(pkgPath, Utf8);
                var m = Regex.Match(txt, "\"runtime_executable\"\\s*:\\s*\"([^\"]+)\"");
                if (!m.Success) return null;
                string rel = m.Groups[1].Value.Replace('/', '\\').Trim();
                if (String.IsNullOrEmpty(rel) || rel.Contains("..") || Path.IsPathRooted(rel)) return null;
                string candidate = Path.GetFullPath(Path.Combine(dir, rel));
                string rootPrefix = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
                if (!candidate.StartsWith(rootPrefix, IC)) return null;
                if (File.Exists(candidate) && !HasReparsePointSafe(candidate)) return candidate;
            } catch { }
            return null;
        }

        static string FindPhoenixExeInDir(string dir) {
            if (HasReparsePointSafe(dir)) return null;
            string fromPkg = ReadPackagingRuntimeExe(dir);
            if (fromPkg != null) return fromPkg;
            foreach (var name in new[] { "Discord.exe", "DiscordPTB.exe", "DiscordCanary.exe", "DiscordDevelopment.exe" }) {
                string p = Path.Combine(dir, name);
                if (File.Exists(p) && !HasReparsePointSafe(p)) return p;
            }
            return null;
        }

        static void AddPhoenixInRoot(List<DetectedClient> found, string root, string family, string label, string procName) {
            if (!Directory.Exists(root) || HasReparsePointSafe(root)) return;
            try {
                var phoenixDirs = Directory.GetDirectories(root, "phoenix-*")
                    .Where(d => !HasReparsePointSafe(d))
                    .Select(d => new { Dir = d, Ver = Path.GetFileName(d).Substring("phoenix-".Length), Exe = FindPhoenixExeInDir(d) })
                    .Where(x => x.Exe != null)
                    .OrderByDescending(x => ParseVersionTuple(x.Ver))
                    .ToList();
                if (phoenixDirs.Count > 0) {
                    var top = phoenixDirs[0];
                    string baseSc = family == "ptb" ? "Discord PTB.lnk"
                                  : family == "canary" ? "Discord Canary.lnk"
                                  : "Discord.lnk";
                    string actualProc = Path.GetFileNameWithoutExtension(top.Exe);
                    found.Add(new DetectedClient(
                        "phoenix",
                        family,
                        label,
                        top.Ver,
                        top.Dir,
                        top.Exe,
                        top.Dir,
                        baseSc,
                        !String.IsNullOrEmpty(actualProc) ? actualProc : procName,
                        false));
                }
            } catch { }
        }

        static void AddStandardClient(List<DetectedClient> found, string local, string folder, string family, string label) {
            string root = Path.Combine(local, folder);
            int before = found.Count;
            AddPhoenixInRoot(found, root, family, label, folder);
            if (found.Count == before)
                AddElectron(found, root, family, family, label, folder + ".exe");
        }

        internal static List<DetectedClient> DiscoverClients(string localAppData) {
            var found = new List<DetectedClient>();
            if (String.IsNullOrWhiteSpace(localAppData) || !Directory.Exists(localAppData))
                return found;

            AddStandardClient(found, localAppData, "Discord", "stable", "Discord");
            AddStandardClient(found, localAppData, "DiscordPTB", "ptb", "Discord PTB");
            AddStandardClient(found, localAppData, "DiscordCanary", "canary", "Discord Canary");

            return found;
        }

        internal static bool TryInspectCustomClient(string rawFolder, out DetectedClient client, out string error) {
            client = null;
            error = null;
            string safeDir;
            try {
                safeDir = EnsureSafeLocalPath(rawFolder, false);
            } catch (Exception ex) {
                error = ex.Message;
                return false;
            }
            if (!Directory.Exists(safeDir)) {
                error = "指定されたフォルダーが存在しません。";
                return false;
            }

            string folderName = Path.GetFileName(safeDir.TrimEnd('\\'));
            string low = safeDir.ToLowerInvariant();
            string family = low.Contains("\\discordptb\\") || low.EndsWith("\\discordptb") ? "ptb"
                          : low.Contains("\\discordcanary\\") || low.EndsWith("\\discordcanary") ? "canary"
                          : low.Contains("\\discord\\") || low.EndsWith("\\discord") ? "stable"
                          : "custom";

            Func<string, bool> isValidVersionSegment = ver => {
                if (String.IsNullOrEmpty(ver)) return false;
                var segs = ver.Split('.');
                foreach (var seg in segs) {
                    if (seg.Length == 0) return false;
                    foreach (char ch in seg) if (ch < '0' || ch > '9') return false;
                }
                return true;
            };
            Func<string, Tuple<string, string>> electronParentChannel = parentName => {
                if (String.IsNullOrEmpty(parentName)) return null;
                if (parentName.Equals("Discord", IC)) return Tuple.Create("stable", "Discord.exe");
                if (parentName.Equals("DiscordPTB", IC)) return Tuple.Create("ptb", "DiscordPTB.exe");
                if (parentName.Equals("DiscordCanary", IC)) return Tuple.Create("canary", "DiscordCanary.exe");
                return null;
            };

            if (folderName.StartsWith("phoenix-", IC)) {
                string ver = folderName.Substring("phoenix-".Length);
                if (!isValidVersionSegment(ver)) {
                    error = "指定された phoenix-* フォルダー名がバージョン形式（phoenix-2.0.x 等）に一致しません。";
                    return false;
                }
                string exe = FindPhoenixExeInDir(safeDir);
                if (exe == null) {
                    error = "指定された phoenix-* フォルダー内に有効な Discord 実行ファイルが見つかりません（ジャンクション不可）。";
                    return false;
                }
                string proc = Path.GetFileNameWithoutExtension(exe);
                string label = family == "ptb" ? "Discord PTB（Phoenix・指定）"
                             : family == "canary" ? "Discord Canary（Phoenix・指定）"
                             : "Discord Phoenix（指定）";
                client = new DetectedClient("phoenix", family, label, ver, safeDir, exe, safeDir, null, proc, true);
                return true;
            }

            if (folderName.StartsWith("app-", IC)) {
                string ver = folderName.Substring("app-".Length);
                string parentPath = Path.GetDirectoryName(safeDir.TrimEnd('\\'));
                string parentName = !String.IsNullOrEmpty(parentPath) ? Path.GetFileName(parentPath) : "";
                var chanInfo = electronParentChannel(parentName);
                if (!isValidVersionSegment(ver) || chanInfo == null) {
                    error = "Electron 版の app-* フォルダーは Discord / DiscordPTB / DiscordCanary 配下の app-x.y.z を指定してください。";
                    return false;
                }
                string exe = Path.Combine(safeDir, chanInfo.Item2);
                if (!File.Exists(exe) || HasReparsePointSafe(exe)) {
                    error = "指定された app-* フォルダー内に有効な " + chanInfo.Item2 + " が見つかりません（ジャンクション不可）。";
                    return false;
                }
                string ch = chanInfo.Item1;
                string proc = Path.GetFileNameWithoutExtension(exe);
                string label = ch == "ptb" ? "Discord PTB（Electron・指定）"
                             : ch == "canary" ? "Discord Canary（Electron・指定）"
                             : "Discord（Electron・指定）";
                client = new DetectedClient(ch, ch, label, ver, safeDir, exe, safeDir, null, proc, true);
                return true;
            }

            var subPhoenix = Directory.GetDirectories(safeDir, "phoenix-*")
                .Where(d => !HasReparsePointSafe(d))
                .Select(d => new { Dir = d, Ver = Path.GetFileName(d).Substring("phoenix-".Length), Exe = FindPhoenixExeInDir(d) })
                .Where(x => isValidVersionSegment(x.Ver) && x.Exe != null)
                .OrderByDescending(x => ParseVersionTuple(x.Ver))
                .ToList();
            if (subPhoenix.Count > 0) {
                var top = subPhoenix[0];
                string proc = Path.GetFileNameWithoutExtension(top.Exe);
                string label = family == "ptb" ? "Discord PTB（Phoenix・指定）"
                             : family == "canary" ? "Discord Canary（Phoenix・指定）"
                             : "Discord Phoenix（指定）";
                client = new DetectedClient("phoenix", family, label, top.Ver, top.Dir, top.Exe, top.Dir, null, proc, true);
                return true;
            }

            var selfChanInfo = electronParentChannel(folderName);
            if (selfChanInfo != null) {
                var subApp = Directory.GetDirectories(safeDir, "app-*")
                    .Where(d => !HasReparsePointSafe(d))
                    .Select(d => new { Dir = d, Ver = Path.GetFileName(d).Substring("app-".Length), Exe = Path.Combine(d, selfChanInfo.Item2) })
                    .Where(x => isValidVersionSegment(x.Ver) && File.Exists(x.Exe) && !HasReparsePointSafe(x.Exe))
                    .OrderByDescending(x => ParseVersionTuple(x.Ver))
                    .ToList();
                if (subApp.Count > 0) {
                    var top = subApp[0];
                    string ch = selfChanInfo.Item1;
                    string proc = Path.GetFileNameWithoutExtension(top.Exe);
                    string label = ch == "ptb" ? "Discord PTB（Electron・指定）"
                                 : ch == "canary" ? "Discord Canary（Electron・指定）"
                                 : "Discord（Electron・指定）";
                    client = new DetectedClient(ch, ch, label, top.Ver, top.Dir, top.Exe, top.Dir, null, proc, true);
                    return true;
                }
            }

            // Support DiscordPhoenix or DiscordPhoenix\app (matching Rust discover::clients_at)
            string parentDirName = Path.GetFileName(Path.GetDirectoryName(safeDir.TrimEnd('\\')) ?? "");
            if (folderName.Equals("DiscordPhoenix", IC)) {
                string appDir = Path.Combine(safeDir, "app");
                if (Directory.Exists(appDir) && !HasReparsePointSafe(appDir)) {
                    string exe = FindPhoenixExeInDir(appDir);
                    if (exe != null) {
                        client = new DetectedClient("phoenix", "custom", "Discord Phoenix（指定）", "", appDir, exe, appDir, null, Path.GetFileNameWithoutExtension(exe), true);
                        return true;
                    }
                }
            } else if (folderName.Equals("app", IC) && parentDirName.Equals("DiscordPhoenix", IC)) {
                string exe = FindPhoenixExeInDir(safeDir);
                if (exe != null) {
                    client = new DetectedClient("phoenix", "custom", "Discord Phoenix（指定）", "", safeDir, exe, safeDir, null, Path.GetFileNameWithoutExtension(exe), true);
                    return true;
                }
            }

            error = "指定フォルダー内に有効な Discord（phoenix-x.y.z または Discord*/app-x.y.z）が見つかりませんでした（ジャンクションは拒否されます）。";
            return false;
        }

        static void AddElectron(List<DetectedClient> found, string root, string channel, string family, string label, string exeName) {
            if (!Directory.Exists(root) || HasReparsePointSafe(root)) return;
            try {
                var dirs = Directory.GetDirectories(root, "app-*")
                    .Where(d => !HasReparsePointSafe(d))
                    .Select(d => new { Dir = d, Ver = Path.GetFileName(d).Substring("app-".Length), Exe = Path.Combine(d, exeName) })
                    .Where(x => File.Exists(x.Exe) && !HasReparsePointSafe(x.Exe))
                    .OrderByDescending(x => ParseVersionTuple(x.Ver))
                    .ToList();
                if (dirs.Count > 0) {
                    var top = dirs[0];
                    string proc = Path.GetFileNameWithoutExtension(exeName);
                    found.Add(new DetectedClient(channel, family, label, top.Ver, top.Dir, top.Exe, null, null, proc, false));
                }
            } catch { }
        }

        static Tuple<int, int, int, int> ParseVersionTuple(string ver) {
            var parts = (ver ?? "").Split('.');
            int[] nums = new int[4];
            for (int i = 0; i < Math.Min(4, parts.Length); i++) {
                int v;
                if (int.TryParse(parts[i], out v)) nums[i] = v;
            }
            return Tuple.Create(nums[0], nums[1], nums[2], nums[3]);
        }

        internal static ProcessOps DefaultProcessOps() {
            return new ProcessOps {
                CurrentPid = () => Process.GetCurrentProcess().Id,
                CurrentSessionId = () => Process.GetCurrentProcess().SessionId,
                ListMatching = names => {
                    var list = new List<ProcessSnapshot>();
                    foreach (var name in names) {
                        Process[] procs;
                        try { procs = Process.GetProcessesByName(name); } catch { continue; }
                        foreach (var p in procs) {
                            using (p) {
                                try {
                                    string modPath = null;
                                    try { modPath = p.MainModule != null ? p.MainModule.FileName : null; } catch { }
                                    bool hasWin = false;
                                    try { hasWin = p.MainWindowHandle != IntPtr.Zero; } catch { }
                                    list.Add(new ProcessSnapshot {
                                        Pid = p.Id,
                                        SessionId = p.SessionId,
                                        Name = name,
                                        MainModulePath = modPath,
                                        HasMainWindow = hasWin
                                    });
                                } catch { }
                            }
                        }
                    }
                    return list;
                },
                RequestCloseMainWindow = pid => {
                    try {
                        using (var p = Process.GetProcessById(pid)) { p.CloseMainWindow(); }
                    } catch { }
                },
                KillProcess = pid => {
                    try {
                        using (var p = Process.GetProcessById(pid)) { p.Kill(); }
                    } catch { }
                },
                SleepMs = ms => Thread.Sleep(ms)
            };
        }

        internal static UriHandlerOps DefaultUriOps() {
            return new UriHandlerOps {
                ReadCommandStrict = () => {
                    using (var key = Registry.CurrentUser.OpenSubKey(DiscordUriSubKey, false)) {
                        if (key == null) return new UriReadResult { Exists = false, Value = null };
                        object raw = key.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                        if (raw == null) return new UriReadResult { Exists = false, Value = null };
                        return new UriReadResult { Exists = true, Value = raw.ToString() };
                    }
                },
                WriteCommand = cmd => {
                    using (var key = Registry.CurrentUser.CreateSubKey(DiscordUriSubKey)) {
                        Need(key != null, "discord:// URI レジストリキーを開けませんでした。");
                        key.SetValue("", cmd ?? "", RegistryValueKind.String);
                    }
                },
                DeleteDefaultValue = () => {
                    using (var key = Registry.CurrentUser.OpenSubKey(DiscordUriSubKey, true)) {
                        if (key != null) key.DeleteValue("", false);
                    }
                }
            };
        }

        internal static string ReadDiscordUriCommandBestEffort(UriHandlerOps customOps) {
            try {
                var ops = customOps ?? DefaultUriOps();
                if (ops.ReadCommandStrict == null) return null;
                var r = ops.ReadCommandStrict();
                return (r != null && r.Exists) ? r.Value : null;
            } catch {
                return null;
            }
        }

        static string[] ProcessNamesForScope(string targetProcessName, bool includeDiscord, bool includePhoecord) {
            var names = new List<string>();
            if (includeDiscord && !String.IsNullOrEmpty(targetProcessName)) {
                if (targetProcessName.Equals("DiscordPTB", IC) || targetProcessName.Equals("ptb", IC))
                    names.Add("DiscordPTB");
                else if (targetProcessName.Equals("DiscordCanary", IC) || targetProcessName.Equals("canary", IC))
                    names.Add("DiscordCanary");
                else if (targetProcessName.Equals("DiscordDevelopment", IC))
                    names.Add("DiscordDevelopment");
                else if (targetProcessName.Equals("Discord", IC) || targetProcessName.Equals("phoenix", IC) || targetProcessName.Equals("stable", IC))
                    names.Add("Discord");
                else
                    names.Add(targetProcessName);
            }
            if (includePhoecord) {
                names.Add("phoecord");
                names.Add("phoecord-installer");
            }
            return names.ToArray();
        }

        static string BuildDirPrefixOfExe(string exePath) {
            if (String.IsNullOrWhiteSpace(exePath)) return null;
            try {
                // High #4 fix: keep the exact build directory (phoenix-* vs app-*) so uninstalling
                // Stable Electron (app-*) NEVER closes running Stable Phoenix (phoenix-*)!
                string buildDir = Path.GetDirectoryName(Path.GetFullPath(exePath));
                return !String.IsNullOrEmpty(buildDir) ? (buildDir.TrimEnd('\\') + "\\") : null;
            } catch {
                return null;
            }
        }

        static List<ProcessSnapshot> SameSessionTargets(ProcessOps ops, string targetExePath, string targetProcessName, string installDirScope, bool includePhoecord) {
            int myPid = ops.CurrentPid();
            int mySession = ops.CurrentSessionId();
            bool hasDiscordTarget = !String.IsNullOrEmpty(targetProcessName) || !String.IsNullOrEmpty(targetExePath);
            string procName = !String.IsNullOrEmpty(targetProcessName)
                ? targetProcessName
                : (!String.IsNullOrEmpty(targetExePath) ? Path.GetFileNameWithoutExtension(targetExePath) : null);
            string expectedBuildPrefix = BuildDirPrefixOfExe(targetExePath);
            string expectedInstallPrefix = !String.IsNullOrEmpty(installDirScope)
                ? Path.GetFullPath(installDirScope).TrimEnd('\\') + "\\"
                : null;

            var names = ProcessNamesForScope(procName, hasDiscordTarget, includePhoecord);
            if (names.Length == 0) return new List<ProcessSnapshot>();
            var all = ops.ListMatching(names);
            var filtered = new List<ProcessSnapshot>();
            foreach (var p in all) {
                if (p.SessionId != mySession || p.Pid == myPid) continue;
                bool isPhoe = p.Name.Equals("phoecord", IC) || p.Name.Equals("phoecord-installer", IC);
                if (isPhoe) {
                    if (!includePhoecord) continue;
                    if (!String.IsNullOrEmpty(p.MainModulePath) && expectedInstallPrefix != null) {
                        string fullMod = p.MainModulePath;
                        try { fullMod = Path.GetFullPath(p.MainModulePath); } catch { }
                        if (!fullMod.StartsWith(expectedInstallPrefix, IC) &&
                            fullMod.IndexOf("\\AsterCord-Inject\\", IC) < 0 &&
                            fullMod.IndexOf("\\AsterCord-Inject-0.4.0\\", IC) < 0) {
                            continue;
                        }
                    }
                    filtered.Add(p);
                } else if (hasDiscordTarget) {
                    if (!String.IsNullOrEmpty(p.MainModulePath) && expectedBuildPrefix != null) {
                        string fullMod = p.MainModulePath;
                        try { fullMod = Path.GetFullPath(p.MainModulePath); } catch { }
                        if (!fullMod.StartsWith(expectedBuildPrefix, IC)) {
                            continue;
                        }
                    }
                    filtered.Add(p);
                }
            }
            return filtered;
        }

        internal static HashSet<string> DetectRunningProcessNames(ProcessOps customOps) {
            var ops = customOps ?? DefaultProcessOps();
            var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int myPid = ops.CurrentPid();
            int mySession = ops.CurrentSessionId();
            var all = ops.ListMatching(TargetProcessNames);
            foreach (var p in all) {
                if (p.SessionId != mySession || p.Pid == myPid) continue;
                if (!String.IsNullOrEmpty(p.Name)) running.Add(p.Name);
            }
            return running;
        }

        internal static void EnsureClientsClosed(string targetExePath, string targetProcessName, string installDirScope, ProcessOps customOps) {
            EnsureClientsClosed(targetExePath, targetProcessName, installDirScope, true, customOps);
        }

        internal static void EnsureClientsClosed(string targetExePath, string targetProcessName, string installDirScope, bool includePhoecord, ProcessOps customOps) {
            var ops = customOps ?? DefaultProcessOps();
            var targets = SameSessionTargets(ops, targetExePath, targetProcessName, installDirScope, includePhoecord);
            if (targets.Count > 0)
                throw new InvalidOperationException("対象の Discord / AsterCord ランチャーが起動中です。「自動で終了する」をオンにするか、終了してから再試行してください。");
        }

        internal static void CloseRunningClients(string targetExePath, string targetProcessName, string installDirScope, ProcessOps customOps, Action<string> status) {
            CloseRunningClients(targetExePath, targetProcessName, installDirScope, true, customOps, status);
        }

        internal static void CloseRunningClients(string targetExePath, string targetProcessName, string installDirScope, bool includePhoecord, ProcessOps customOps, Action<string> status) {
            var ops = customOps ?? DefaultProcessOps();
            var targets = SameSessionTargets(ops, targetExePath, targetProcessName, installDirScope, includePhoecord);
            if (targets.Count == 0) return;

            if (status != null) status("対象の起動中 Discord / ランチャーを終了しています…");
            foreach (var p in targets) {
                if (p.HasMainWindow) ops.RequestCloseMainWindow(p.Pid);
            }

            for (int elapsed = 0; elapsed < 2500; elapsed += 150) {
                ops.SleepMs(150);
                targets = SameSessionTargets(ops, targetExePath, targetProcessName, installDirScope, includePhoecord);
                if (targets.Count == 0) break;
            }

            if (targets.Count > 0) {
                if (status != null) status("バックグラウンドの対象 Discord を強制終了しています…");
                foreach (var p in targets) ops.KillProcess(p.Pid);

                for (int elapsed = 0; elapsed < 3000; elapsed += 150) {
                    ops.SleepMs(150);
                    targets = SameSessionTargets(ops, targetExePath, targetProcessName, installDirScope, includePhoecord);
                    if (targets.Count == 0) break;
                }
            }

            if (targets.Count > 0) {
                throw new InvalidOperationException("管理者権限などで起動中の対象 Discord を自動終了できませんでした。タスク マネージャーで終了してから再試行してください。");
            }

            ops.SleepMs(300);
        }

        static string Esc(string s) {
            if (String.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\r", "\\r").Replace("\n", "\\n");
        }

        static string Unesc(string s) {
            if (String.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++) {
                if (s[i] == '\\' && i + 1 < s.Length) {
                    char next = s[++i];
                    if (next == 't') sb.Append('\t');
                    else if (next == 'r') sb.Append('\r');
                    else if (next == 'n') sb.Append('\n');
                    else sb.Append(next);
                } else {
                    sb.Append(s[i]);
                }
            }
            return sb.ToString();
        }

        internal static List<InstalledTargetRecord> LoadTargetsStrict(string targetsPath) {
            var list = new List<InstalledTargetRecord>();
            if (String.IsNullOrEmpty(targetsPath) || !File.Exists(targetsPath)) return list;
            CheckNoReparsePoint(targetsPath);
            int lineNo = 0;
            foreach (var raw in File.ReadAllLines(targetsPath, Utf8)) {
                lineNo++;
                if (String.IsNullOrWhiteSpace(raw) || raw.StartsWith("#", StringComparison.Ordinal)) continue;
                var cols = raw.Split('\t');
                Need(cols.Length == 13, "導入先管理台帳（targets-state.tsv）の " + lineNo + " 行目が破損しているため中止しました。");
                list.Add(new InstalledTargetRecord {
                    TargetId = Unesc(cols[0]),
                    Channel = Unesc(cols[1]),
                    Family = Unesc(cols[2]),
                    DisplayName = Unesc(cols[3]),
                    Version = Unesc(cols[4]),
                    RootDir = Unesc(cols[5]),
                    ExePath = Unesc(cols[6]),
                    ClientDirArg = Unesc(cols[7]),
                    ProcessName = Unesc(cols[8]),
                    BaseShortcutName = Unesc(cols[9]),
                    SetupRan = cols[10] == "1",
                    ShortcutPath = Unesc(cols[11]),
                    RecoveryShortcutPath = Unesc(cols[12])
                });
            }
            return list;
        }

        internal static void SaveTargetsAtomic(string targetsPath, List<InstalledTargetRecord> targets) {
            string dir = Path.GetDirectoryName(targetsPath);
            string tmp = PathBelow(dir, ".targets-state.tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            var lines = new List<string> { "# AsterCord multi-target state v1" };
            foreach (var t in targets) {
                lines.Add(String.Join("\t", new[] {
                    Esc(t.TargetId),
                    Esc(t.Channel),
                    Esc(t.Family),
                    Esc(t.DisplayName),
                    Esc(t.Version),
                    Esc(t.RootDir),
                    Esc(t.ExePath),
                    Esc(t.ClientDirArg),
                    Esc(t.ProcessName),
                    Esc(t.BaseShortcutName),
                    t.SetupRan ? "1" : "0",
                    Esc(t.ShortcutPath),
                    Esc(t.RecoveryShortcutPath)
                }));
            }
            try {
                File.WriteAllLines(tmp, lines, Utf8);
                if (File.Exists(targetsPath)) File.Replace(tmp, targetsPath, null);
                else File.Move(tmp, targetsPath);
                tmp = null;
            } finally {
                try { if (tmp != null && File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        static string ReadPrimaryTargetIdFromManifest(string manifestPath) {
            if (String.IsNullOrEmpty(manifestPath) || !File.Exists(manifestPath)) return null;
            try {
                foreach (var line in File.ReadAllLines(manifestPath, Utf8)) {
                    if (line.StartsWith("primary_target=", StringComparison.Ordinal)) {
                        string v = line.Substring("primary_target=".Length).Trim();
                        return String.IsNullOrEmpty(v) ? null : v;
                    }
                }
            } catch { }
            return null;
        }

        static InstalledTargetRecord SynthesizeLegacyRecordFromManifest(string installDir, string manifestPath) {
            if (!File.Exists(manifestPath)) return null;
            string ch = null, fm = null, cd = null, te = null, pn = null;
            bool setupRan = false;
            foreach (var line in File.ReadAllLines(manifestPath, Utf8)) {
                if (line.StartsWith("channel=", StringComparison.Ordinal)) {
                    string v = line.Substring("channel=".Length).Trim();
                    if (v != "none") ch = v;
                } else if (line.StartsWith("family=", StringComparison.Ordinal)) {
                    string v = line.Substring("family=".Length).Trim();
                    if (v != "none") fm = v;
                } else if (line.StartsWith("client_dir=", StringComparison.Ordinal)) {
                    cd = line.Substring("client_dir=".Length).Trim();
                } else if (line.StartsWith("target_exe=", StringComparison.Ordinal)) {
                    te = line.Substring("target_exe=".Length).Trim();
                } else if (line.StartsWith("process_name=", StringComparison.Ordinal)) {
                    pn = line.Substring("process_name=".Length).Trim();
                } else if (line == "setup_ran=1") {
                    setupRan = true;
                }
            }
            if (String.IsNullOrEmpty(ch)) return null;
            if (String.IsNullOrEmpty(fm)) fm = ch == "phoenix" ? "stable" : ch;
            // Medium #6 fix: recover RootDir from target_exe when client_dir is empty (Electron builds!)
            string rootDir = !String.IsNullOrEmpty(cd) ? cd : (!String.IsNullOrEmpty(te) ? Path.GetDirectoryName(te) : "");
            string tid = DetectedClient.MakeTargetId(ch, fm, rootDir ?? "", fm == "custom");
            string scPath = "";
            string recPath = "";
            try {
                if (Directory.Exists(installDir)) {
                    scPath = Directory.GetFiles(installDir, "* (AsterCord).lnk").FirstOrDefault() ?? "";
                    recPath = Directory.GetFiles(installDir, "*（素のまま起動）.lnk").FirstOrDefault() ?? "";
                }
            } catch { }
            return new InstalledTargetRecord {
                TargetId = tid,
                Channel = ch,
                Family = fm,
                DisplayName = ch + " (" + fm + ")",
                RootDir = rootDir ?? "",
                ExePath = te ?? "",
                ClientDirArg = cd ?? "",
                ProcessName = !String.IsNullOrEmpty(pn) ? pn : (fm == "ptb" ? "DiscordPTB" : fm == "canary" ? "DiscordCanary" : "Discord"),
                BaseShortcutName = fm == "ptb" ? "Discord PTB.lnk" : fm == "canary" ? "Discord Canary.lnk" : fm == "stable" ? "Discord.lnk" : "",
                SetupRan = setupRan,
                ShortcutPath = scPath,
                RecoveryShortcutPath = recPath
            };
        }

        internal static List<InstalledTargetRecord> LoadOrMigrateTargetsStrict(string installDir) {
            string targetsPath = Path.Combine(installDir, TargetsFile);
            if (File.Exists(targetsPath)) return LoadTargetsStrict(targetsPath);
            var list = new List<InstalledTargetRecord>();
            var leg = SynthesizeLegacyRecordFromManifest(installDir, Path.Combine(installDir, ManifestFile));
            if (leg != null) list.Add(leg);
            return list;
        }

        internal static List<LedgerEntry> LoadLedgerStrict(string ledgerPath) {
            return LoadLedgerStrict(ledgerPath, "");
        }

        static string InferLegacyTargetId(string kind, string targetKey, string fallbackTargetId) {
            if (!String.IsNullOrEmpty(fallbackTargetId)) return fallbackTargetId;
            if (kind == "LNK" && !String.IsNullOrEmpty(targetKey)) {
                string fn = Path.GetFileName(targetKey);
                if (fn.Equals("Discord Canary.lnk", IC)) return "phoenix:canary";
                if (fn.Equals("Discord PTB.lnk", IC)) return "phoenix:ptb";
                if (fn.Equals("Discord.lnk", IC)) return "phoenix:stable";
            }
            return "";
        }

        internal static List<LedgerEntry> LoadLedgerStrict(string ledgerPath, string fallbackTargetId) {
            var list = new List<LedgerEntry>();
            if (String.IsNullOrEmpty(ledgerPath) || !File.Exists(ledgerPath)) return list;
            CheckNoReparsePoint(ledgerPath);
            int lineNo = 0;
            foreach (var raw in File.ReadAllLines(ledgerPath, Utf8)) {
                lineNo++;
                if (String.IsNullOrWhiteSpace(raw) || raw.StartsWith("#", StringComparison.Ordinal)) continue;
                var cols = raw.Split('\t');
                Need(cols.Length == 10 || cols.Length == 11, "復元台帳（integration-ledger.tsv）の " + lineNo + " 行目が破損しているため中止しました。");
                string kind = Unesc(cols[0]);
                Need(kind == "LNK" || kind == "URI", "復元台帳の種別が不正です（" + lineNo + " 行目）。");
                string targetKey = Unesc(cols[1]);
                string tid = cols.Length == 11 ? Unesc(cols[10]) : InferLegacyTargetId(kind, targetKey, fallbackTargetId);
                list.Add(new LedgerEntry {
                    Kind = kind,
                    TargetKey = targetKey,
                    ExistedBefore = cols[2] == "1",
                    OrigTarget = Unesc(cols[3]),
                    OrigArgs = Unesc(cols[4]),
                    OrigWorkDir = Unesc(cols[5]),
                    OrigIcon = Unesc(cols[6]),
                    AppliedTarget = Unesc(cols[7]),
                    AppliedArgs = Unesc(cols[8]),
                    AppliedSha256 = Unesc(cols[9]),
                    TargetId = tid
                });
            }
            return list;
        }

        internal static void SaveLedgerAtomic(string ledgerPath, List<LedgerEntry> entries) {
            string dir = Path.GetDirectoryName(ledgerPath);
            string tmp = PathBelow(dir, ".integration-ledger.tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            var lines = new List<string> { "# AsterCord Option-D integration restore ledger v2" };
            foreach (var e in entries) {
                lines.Add(String.Join("\t", new[] {
                    Esc(e.Kind),
                    Esc(e.TargetKey),
                    e.ExistedBefore ? "1" : "0",
                    Esc(e.OrigTarget),
                    Esc(e.OrigArgs),
                    Esc(e.OrigWorkDir),
                    Esc(e.OrigIcon),
                    Esc(e.AppliedTarget),
                    Esc(e.AppliedArgs),
                    Esc(e.AppliedSha256),
                    Esc(e.TargetId)
                }));
            }
            try {
                File.WriteAllLines(tmp, lines, Utf8);
                if (File.Exists(ledgerPath)) File.Replace(tmp, ledgerPath, null);
                else File.Move(tmp, ledgerPath);
                tmp = null;
            } finally {
                try { if (tmp != null && File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        internal static InstallState InspectInstallState(string rawParent, string phoecordDataDir) {
            string parent = SanitizeInputPath(rawParent);
            var st = new InstallState();
            if (String.IsNullOrEmpty(parent)) return st;
            try {
                string fullParent = Path.GetFullPath(parent);
                st.CanonicalDir = Path.Combine(fullParent, FolderName);
                foreach (var leg in LegacyFolderNames) {
                    string p = Path.Combine(fullParent, leg);
                    if (Directory.Exists(p)) { st.LegacyDir = p; break; }
                }
                if (Directory.Exists(st.CanonicalDir)) {
                    st.ActiveDir = st.CanonicalDir;
                    st.IsInstalled = true;
                } else if (st.LegacyDir != null) {
                    st.ActiveDir = st.LegacyDir;
                    st.IsLegacyOnly = true;
                }
                if (st.ActiveDir != null) {
                    try { st.InstalledTargets = LoadOrMigrateTargetsStrict(st.ActiveDir); } catch { }
                    if (st.InstalledTargets.Count > 0) {
                        var first = st.InstalledTargets[0];
                        st.InstalledChannel = first.Channel;
                        st.InstalledFamily = first.Family;
                        st.InstalledClientDir = first.ClientDirArg;
                        st.InstalledExePath = first.ExePath;
                        st.InstalledProcessName = first.ProcessName;
                        st.SetupRan = st.InstalledTargets.Any(t => t.SetupRan);
                    } else if (!String.IsNullOrEmpty(phoecordDataDir) &&
                               File.Exists(Path.Combine(phoecordDataDir, "install.log"))) {
                        st.SetupRan = true;
                    }
                    string ledgerPath = Path.Combine(st.ActiveDir, LedgerFile);
                    if (File.Exists(ledgerPath)) {
                        try { st.IntegratedCount = LoadLedgerStrict(ledgerPath, "").Count; } catch { }
                    }
                    var cliAsset = FindCoreAsset(CliExe);
                    string cliPath = Path.Combine(st.ActiveDir, CliExe);
                    if (cliAsset != null && File.Exists(cliPath)) {
                        try { st.CliIntact = (HashFile(cliPath) == cliAsset.Digest); } catch { }
                    }
                }
            } catch { }
            return st;
        }

        internal static CommandResult DefaultRunCommand(string exePath, string args, int timeoutMs) {
            var psi = new ProcessStartInfo(exePath, args) {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(exePath)
            };
            using (var p = Process.Start(psi)) {
                Need(p != null, "外部コマンドを起動できませんでした: " + Path.GetFileName(exePath));
                var outTask = p.StandardOutput.ReadToEndAsync();
                var errTask = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs)) {
                    try { p.Kill(); } catch { }
                    throw new InvalidOperationException("外部コマンドの処理がタイムアウトしました: " + Path.GetFileName(exePath));
                }
                Task.WaitAll(new Task[] { outTask, errTask }, 5000);
                string stdout = outTask.IsCompleted ? outTask.Result : "";
                string stderr = errTask.IsCompleted ? errTask.Result : "";
                return new CommandResult(p.ExitCode, stdout, stderr);
            }
        }

        internal static void DefaultCreateShortcut(string lnkPath, string targetExe, string arguments, string iconPath) {
            var info = new ShortcutInfo {
                TargetPath = targetExe ?? "",
                Arguments = arguments ?? "",
                WorkingDirectory = !String.IsNullOrEmpty(targetExe) ? Path.GetDirectoryName(targetExe) : "",
                IconLocation = (!String.IsNullOrEmpty(iconPath) && File.Exists(iconPath)) ? (iconPath + ",0") : ""
            };
            DefaultWriteShortcutInfo(lnkPath, info);
        }

        internal static void DefaultWriteShortcutInfo(string lnkPath, ShortcutInfo info) {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            Need(shellType != null, "Windows ショートカット作成機能（WScript.Shell）を利用できません。");
            object shell = Activator.CreateInstance(shellType);
            object sc = null;
            try {
                sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                Need(sc != null, "ショートカットオブジェクトを作成できませんでした。");
                Type scType = sc.GetType();
                scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { info.TargetPath ?? "" });
                scType.InvokeMember("Arguments", BindingFlags.SetProperty, null, sc, new object[] { info.Arguments ?? "" });
                if (!String.IsNullOrEmpty(info.WorkingDirectory))
                    scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { info.WorkingDirectory });
                if (!String.IsNullOrEmpty(info.IconLocation))
                    scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { info.IconLocation });
                scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
            } finally {
                if (sc != null) Marshal.FinalReleaseComObject(sc);
                if (shell != null) Marshal.FinalReleaseComObject(shell);
            }
        }

        internal static ShortcutInfo DefaultReadShortcutInfo(string lnkPath) {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return null;
            object shell = Activator.CreateInstance(shellType);
            object sc = null;
            try {
                sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                if (sc == null) return null;
                Type scType = sc.GetType();
                return new ShortcutInfo {
                    TargetPath = (scType.InvokeMember("TargetPath", BindingFlags.GetProperty, null, sc, null) as string) ?? "",
                    Arguments = (scType.InvokeMember("Arguments", BindingFlags.GetProperty, null, sc, null) as string) ?? "",
                    WorkingDirectory = (scType.InvokeMember("WorkingDirectory", BindingFlags.GetProperty, null, sc, null) as string) ?? "",
                    IconLocation = (scType.InvokeMember("IconLocation", BindingFlags.GetProperty, null, sc, null) as string) ?? ""
                };
            } catch {
                return null;
            } finally {
                if (sc != null) Marshal.FinalReleaseComObject(sc);
                if (shell != null) Marshal.FinalReleaseComObject(shell);
            }
        }

        internal static string DefaultReadShortcutTarget(string lnkPath) {
            var info = DefaultReadShortcutInfo(lnkPath);
            return info != null ? info.TargetPath : null;
        }

        internal static void DefaultLaunchDetached(string exePath, string args, string workDir) {
            var psi = new ProcessStartInfo(exePath, args) {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = workDir
            };
            using (var p = Process.Start(psi)) {
                Need(p != null, "AsterCord ランチャーを起動できませんでした。");
            }
        }

        static bool IsOfficialDiscordShortcutTarget(string targetPath) {
            if (String.IsNullOrWhiteSpace(targetPath)) return false;
            string low = targetPath.ToLowerInvariant();
            string file = Path.GetFileName(low);
            bool isDiscordExe = file == "discord.exe" || file == "discordptb.exe" ||
                                file == "discordcanary.exe" || file == "discorddevelopment.exe" ||
                                file == "update.exe";
            if (!isDiscordExe) return false;
            return low.Contains("\\discord\\") || low.Contains("\\discordptb\\") ||
                   low.Contains("\\discordcanary\\") || low.Contains("\\discorddevelopment\\");
        }

        static bool IsAsterCordShortcutTarget(string targetPath) {
            if (String.IsNullOrWhiteSpace(targetPath)) return false;
            return targetPath.IndexOf("\\AsterCord-Inject\\", IC) >= 0 ||
                   targetPath.IndexOf("\\AsterCord-Inject-0.4.0\\", IC) >= 0;
        }

        internal static string BuildLaunchArgs(string channel, string clientDirArg) {
            DetectedClient.ValidateChannel(channel);
            string a = "launch --channel " + channel;
            if (!String.IsNullOrWhiteSpace(clientDirArg)) {
                a += " --client " + QuoteArg(clientDirArg);
            }
            return a;
        }

        static void WriteEmbeddedAsset(Asset asset, string destPath) {
            Directory.CreateDirectory(Path.GetDirectoryName(destPath));
            CheckNoReparsePoint(destPath);
            using (var src = Assembly.GetExecutingAssembly().GetManifestResourceStream(asset.Resource)) {
                Need(src != null && src.Length == asset.Length, "同梱リソースが破損しています: " + asset.RelPath);
                using (var dst = new FileStream(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var sha = SHA256.Create()) {
                    var buf = new byte[128 * 1024];
                    long total = 0;
                    int n;
                    while ((n = src.Read(buf, 0, buf.Length)) > 0) {
                        dst.Write(buf, 0, n);
                        sha.TransformBlock(buf, 0, n, buf, 0);
                        total += n;
                    }
                    sha.TransformFinalBlock(buf, 0, 0);
                    dst.Flush(true);
                    Need(total == asset.Length, "書き込みサイズが一致しません: " + asset.RelPath);
                    string actual = BitConverter.ToString(sha.Hash).Replace("-", "");
                    Need(actual == asset.Digest, "SHA-256 照合に失敗しました: " + asset.RelPath);
                }
            }
        }

        internal static string PreviewVencordFromEmbedded(
            string vencordPath,
            string existingConfigPath,
            Func<string, string, int, CommandResult> runner) {

            string safeVencord = EnsureSafeLocalPath(vencordPath, false);
            Need(File.Exists(safeVencord), "Vencord の settings.json が見つかりません。");
            var migrateAsset = FindCoreAsset(MigrateExe);
            Need(migrateAsset != null, "移行ヘルパーが同梱されていません。");

            string tmpDir = Path.Combine(Path.GetTempPath(), "aster-preview-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tmpDir);
            try {
                string helper = PathBelow(tmpDir, MigrateExe);
                WriteEmbeddedAsset(migrateAsset, helper);
                string cfgArg = (!String.IsNullOrEmpty(existingConfigPath) && File.Exists(existingConfigPath))
                    ? EnsureSafeLocalPath(existingConfigPath, true)
                    : PathBelow(tmpDir, "empty-base.toml");
                if (!File.Exists(cfgArg)) File.WriteAllText(cfgArg, "", Utf8);

                string beforeHash = HashFile(safeVencord);
                var run = runner ?? DefaultRunCommand;
                var res = run(helper, QuoteArg(safeVencord) + " " + QuoteArg(cfgArg), 15000);
                Need(HashFile(safeVencord) == beforeHash, "Vencord 設定原本の不変検証に失敗しました。");
                Need(res.ExitCode == 0, "旧 Vencord 設定のプレビューに失敗しました: " + res.StdErr.Trim());
                return res.StdOut.Trim();
            } finally {
                try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
            }
        }

        static void WriteManifest(string installDir, DetectedClient primaryClient, string persistentPrimaryId, bool setupRan, bool discordAutostart) {
            string primId = !String.IsNullOrEmpty(persistentPrimaryId)
                ? persistentPrimaryId
                : (primaryClient != null ? primaryClient.TargetId : "");
            var manifestLines = new List<string> {
                "version=" + VersionText,
                "primary_target=" + primId,
                "channel=" + (primaryClient != null ? primaryClient.Channel : "none"),
                "family=" + (primaryClient != null ? primaryClient.Family : "none"),
                "client_dir=" + (primaryClient != null && !String.IsNullOrEmpty(primaryClient.ClientDirArg) ? primaryClient.ClientDirArg : ""),
                "target_exe=" + (primaryClient != null && !String.IsNullOrEmpty(primaryClient.ExePath) ? primaryClient.ExePath : ""),
                "process_name=" + (primaryClient != null ? primaryClient.ProcessName : ""),
                "setup_ran=" + (setupRan ? "1" : "0"),
                "discord_autostart=" + (discordAutostart ? "1" : "0"),
                "created_utc=" + DateTime.UtcNow.ToString("o")
            };
            File.WriteAllLines(PathBelow(installDir, ManifestFile), manifestLines, Utf8);
        }

        static bool FolderHasUserFiles(string dir) {
            var coreMap = new Dictionary<string, Asset>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in InjectFiles.All.Where(x => !x.IsWasmPlugin))
                coreMap[a.RelPath] = a;
            string fullRoot = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
            foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) {
                string rel = f.Substring(fullRoot.Length);
                if (rel.Equals(ManifestFile, IC) || rel.Equals(LedgerFile, IC) || rel.Equals(TargetsFile, IC)) continue;
                if (rel.IndexOf('\\') < 0 && (rel.EndsWith(" (AsterCord).lnk", IC) || rel.EndsWith("（素のまま起動）.lnk", IC))) continue;
                Asset expected;
                if (!coreMap.TryGetValue(rel, out expected)) return true;
                try {
                    if (HashFile(f) != expected.Digest) return true;
                } catch {
                    return true;
                }
            }
            return false;
        }

        static bool CleanupDuplicateAsterToolsWasm(string phoecordDataDir, string pluginsRoot) {
            string dupDir = PathBelow(pluginsRoot, "aster_tools");
            if (!Directory.Exists(dupDir)) return false;
            CheckNoReparsePoint(dupDir);
            string tomlPath = Path.Combine(dupDir, "plugin.toml");
            if (!File.Exists(tomlPath)) return false;
            string toml = File.ReadAllText(tomlPath, Utf8);
            if (!toml.Contains("id = \"aster_tools\"") || !toml.Contains("AsterCord")) return false;

            string retiredRoot = PathBelow(phoecordDataDir, "retired-plugins");
            Directory.CreateDirectory(retiredRoot);
            CheckNoReparsePoint(retiredRoot);
            string dst = PathBelow(retiredRoot, "aster_tools-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Directory.Move(dupDir, dst);
            return true;
        }

        static void CleanupLegacyPhoecordShortcuts(string family, string desktopDir, string startMenuDir, Func<string, string> targetReader) {
            string[] staleNames;
            if (family == "ptb") {
                staleNames = new[] { "Discord PTB (PhoeCord).lnk" };
            } else if (family == "canary") {
                staleNames = new[] { "Discord Canary (PhoeCord).lnk" };
            } else if (family == "stable") {
                staleNames = new[] {
                    "Discord Phoenix (PhoeCord).lnk",
                    "Discord Phoenix (PhoeCord, other install).lnk",
                    "Discord (PhoeCord).lnk"
                };
            } else {
                return;
            }
            var readTarget = targetReader ?? DefaultReadShortcutTarget;
            foreach (var dir in new[] { desktopDir, startMenuDir }) {
                if (String.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                try { CheckNoReparsePoint(Path.GetFullPath(dir)); } catch { continue; }
                foreach (var name in staleNames) {
                    string p = Path.Combine(dir, name);
                    try {
                        if (!File.Exists(p)) continue;
                        CheckNoReparsePoint(p);
                        string target = readTarget(p);
                        if (IsAsterCordShortcutTarget(target)) File.Delete(p);
                    } catch { }
                }
            }
        }

        static List<string> CandidateNormalShortcuts(string desktopDir, string startMenuDir, string baseShortcutName) {
            var paths = new List<string>();
            if (String.IsNullOrWhiteSpace(baseShortcutName)) return paths;
            if (!String.IsNullOrWhiteSpace(desktopDir) && Directory.Exists(desktopDir))
                paths.Add(Path.Combine(desktopDir, baseShortcutName));
            if (!String.IsNullOrWhiteSpace(startMenuDir) && Directory.Exists(startMenuDir)) {
                paths.Add(Path.Combine(startMenuDir, baseShortcutName));
                string vendorDir = Path.Combine(startMenuDir, "Discord Inc");
                if (Directory.Exists(vendorDir))
                    paths.Add(Path.Combine(vendorDir, baseShortcutName));
            }
            return paths;
        }

        static string RecoveryShortcutLabelFor(DetectedClient client) {
            if (client == null) return "公式 Discord（素のまま起動）.lnk";
            if (client.Channel == "phoenix") {
                if (client.Family == "ptb") return "公式 Discord PTB Phoenix（素のまま起動）.lnk";
                if (client.Family == "canary") return "公式 Discord Canary Phoenix（素のまま起動）.lnk";
                return "公式 Discord Phoenix（素のまま起動）.lnk";
            }
            string plainBase = !String.IsNullOrEmpty(client.BaseShortcutName)
                ? Path.GetFileNameWithoutExtension(client.BaseShortcutName)
                : client.ProcessName;
            return "公式 " + plainBase + "（素のまま起動）.lnk";
        }

        static string DedicatedShortcutLabelFor(DetectedClient client) {
            if (client == null) return "Discord Phoenix (AsterCord).lnk";
            if (client.IsCustom) {
                string tag = DetectedClient.ComputeShortTag(client.RootDir);
                return client.Channel == "phoenix"
                    ? "Discord Phoenix " + tag + " (AsterCord).lnk"
                    : client.ProcessName + " " + tag + " (AsterCord).lnk";
            }
            if (client.Channel == "phoenix") {
                if (client.Family == "ptb") return "Discord PTB Phoenix (AsterCord).lnk";
                if (client.Family == "canary") return "Discord Canary Phoenix (AsterCord).lnk";
                return "Discord Phoenix (AsterCord).lnk";
            }
            if (client.Channel == "ptb") return "Discord PTB (AsterCord).lnk";
            if (client.Channel == "canary") return "Discord Canary (AsterCord).lnk";
            return "Discord (AsterCord).lnk";
        }

        internal static void RestoreLedgerEntries(
            List<LedgerEntry> entries,
            Func<string, ShortcutInfo> infoReader,
            Action<string, ShortcutInfo> infoWriter,
            UriHandlerOps uriOps,
            bool forceForRollback,
            List<string> restoredOut,
            List<string> skippedManualOut,
            List<string> failedOut) {

            var writeInfo = infoWriter ?? DefaultWriteShortcutInfo;
            var uOps = uriOps ?? DefaultUriOps();

            for (int i = entries.Count - 1; i >= 0; i--) {
                var e = entries[i];
                if (e.Kind == "LNK") {
                    try {
                        if (!File.Exists(e.TargetKey)) continue;
                        CheckNoReparsePoint(e.TargetKey);
                        if (!forceForRollback) {
                            if (String.IsNullOrEmpty(e.AppliedSha256) || HashFile(e.TargetKey) != e.AppliedSha256) {
                                if (skippedManualOut != null) skippedManualOut.Add(e.TargetKey);
                                continue;
                            }
                        }
                        writeInfo(e.TargetKey, new ShortcutInfo {
                            TargetPath = e.OrigTarget,
                            Arguments = e.OrigArgs,
                            WorkingDirectory = e.OrigWorkDir,
                            IconLocation = e.OrigIcon
                        });
                        if (restoredOut != null) restoredOut.Add(e.TargetKey);
                    } catch {
                        if (failedOut != null) failedOut.Add(e.TargetKey);
                    }
                } else if (e.Kind == "URI") {
                    try {
                        if (!forceForRollback) {
                            Need(uOps.ReadCommandStrict != null, "URI 読み取り機能が利用できません。");
                            var cur = uOps.ReadCommandStrict();
                            if (cur == null || !cur.Exists || !String.Equals(cur.Value ?? "", e.AppliedTarget ?? "", StringComparison.Ordinal)) {
                                if (skippedManualOut != null) skippedManualOut.Add("discord:// URI");
                                continue;
                            }
                        }
                        if (e.ExistedBefore) {
                            Need(uOps.WriteCommand != null, "URI 書き込み機能が利用できません。");
                            uOps.WriteCommand(e.OrigTarget);
                        } else {
                            Need(uOps.DeleteDefaultValue != null, "URI 削除機能が利用できません。");
                            uOps.DeleteDefaultValue();
                        }
                        if (restoredOut != null) restoredOut.Add("discord:// URI");
                    } catch {
                        if (failedOut != null) failedOut.Add("discord:// URI");
                    }
                }
            }
        }

        internal static InstallOutcome InstallOrUpdate(InstallOptions opts, Action<int, string> progress) {
            Need(opts != null, "導入オプションが未指定です。");
            string parent = EnsureSafeLocalPath(opts.ParentDir, true);

            var selected = new List<DetectedClient>();
            if (opts.Clients != null && opts.Clients.Count > 0) {
                selected.AddRange(opts.Clients.Where(c => c != null));
            } else if (opts.Client != null) {
                selected.Add(opts.Client);
            }
            // Deduplicate by TargetId preserving order
            var uniqueSelected = new List<DetectedClient>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in selected) {
                DetectedClient.ValidateChannel(c.Channel);
                if (seenIds.Add(c.TargetId)) uniqueSelected.Add(c);
            }

            // Pick primary target for autostart & URI: Stable Phoenix if checked, else first checked
            int primaryIdx = -1;
            if (uniqueSelected.Count > 0) {
                primaryIdx = 0;
                for (int i = 0; i < uniqueSelected.Count; i++) {
                    if (uniqueSelected[i].TargetId == "phoenix:stable") { primaryIdx = i; break; }
                }
            }
            DetectedClient primaryClient = primaryIdx >= 0 ? uniqueSelected[primaryIdx] : null;

            Directory.CreateDirectory(parent);
            string finalDir = PathBelow(parent, FolderName);
            CheckNoReparsePoint(finalDir);
            Need(!File.Exists(finalDir), "配置先と同名のファイルが存在するため中止しました。");

            // Load existing targets, persistent primary target ID, & integration ledger strictly before touching anything!
            var existingTargets = new List<InstalledTargetRecord>();
            var existingLedger = new List<LedgerEntry>();
            string existingPrimaryId = null;
            if (Directory.Exists(finalDir)) {
                existingTargets = LoadOrMigrateTargetsStrict(finalDir);
                existingPrimaryId = ReadPrimaryTargetIdFromManifest(Path.Combine(finalDir, ManifestFile));
                if (String.IsNullOrEmpty(existingPrimaryId) && existingTargets.Count > 0)
                    existingPrimaryId = existingTargets[0].TargetId;
                string oldLedgerPath = Path.Combine(finalDir, LedgerFile);
                if (File.Exists(oldLedgerPath)) {
                    string fallbackTid = existingTargets.Count > 0 ? existingTargets[0].TargetId : "";
                    existingLedger = LoadLedgerStrict(oldLedgerPath, fallbackTid);
                }
            }

            // High #2 fix: if an existing primary target is already installed and NOT in uniqueSelected,
            // preserve that existing primary's autostart (pass --keep-discord-autostart for all newly added targets)!
            bool keepExistingPrimaryAutostart = !String.IsNullOrEmpty(existingPrimaryId) &&
                existingTargets.Any(t => t.TargetId.Equals(existingPrimaryId, IC)) &&
                !uniqueSelected.Any(c => c.TargetId.Equals(existingPrimaryId, IC));
            string persistentPrimaryId = keepExistingPrimaryAutostart
                ? existingPrimaryId
                : (primaryClient != null ? primaryClient.TargetId : existingPrimaryId);

            // Close ONLY the selected targets' running Discord processes (+ our own phoecord before replacing binaries!)
            if (!opts.SkipProcessCheck) {
                if (uniqueSelected.Count == 0) {
                    if (opts.AutoCloseClients) CloseRunningClients(null, null, finalDir, true, opts.ProcessOps, null);
                    else EnsureClientsClosed(null, null, finalDir, true, opts.ProcessOps);
                } else {
                    for (int i = 0; i < uniqueSelected.Count; i++) {
                        var c = uniqueSelected[i];
                        bool includePhoe = (i == 0);
                        if (opts.AutoCloseClients) {
                            if (progress != null) progress(4 + i * 4 / Math.Max(1, uniqueSelected.Count), "起動中の " + c.DisplayName + " を終了しています…");
                            CloseRunningClients(c.ExePath, c.ProcessName, finalDir, includePhoe, opts.ProcessOps, msg => { if (progress != null) progress(8, msg); });
                        } else {
                            EnsureClientsClosed(c.ExePath, c.ProcessName, finalDir, includePhoe, opts.ProcessOps);
                        }
                    }
                }
            }

            string stageDir = PathBelow(parent, ".astercord-inject-stage-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            string backupDir = null;
            Need(!Directory.Exists(stageDir), "一時フォルダーが重複しました。");
            Directory.CreateDirectory(stageDir);

            var outcome = new InstallOutcome {
                Channel = primaryClient != null ? primaryClient.Channel : null,
                ClientVersion = primaryClient != null ? primaryClient.Version : null,
                ClientDirArg = primaryClient != null ? primaryClient.ClientDirArg : null,
                WasUpgrade = Directory.Exists(finalDir)
            };

            try {
                var coreAssets = InjectFiles.All.Where(a => !a.IsWasmPlugin).ToArray();
                int idx = 0;
                foreach (var asset in coreAssets) {
                    idx++;
                    if (progress != null) progress(10 + idx * 34 / Math.Max(1, coreAssets.Length), "展開中: " + asset.RelPath);
                    string dest = PathBelow(stageDir, asset.RelPath);
                    WriteEmbeddedAsset(asset, dest);
                }

                if (progress != null) progress(48, "展開ファイルの SHA-256 を再検証中…");
                foreach (var asset in coreAssets) {
                    string dest = PathBelow(stageDir, asset.RelPath);
                    Need(HashFile(dest) == asset.Digest, "再検証に失敗しました: " + asset.RelPath);
                }

                // Carry forward existing shortcuts for targets that are NOT being re-generated right now
                if (Directory.Exists(finalDir)) {
                    foreach (var prevT in existingTargets) {
                        foreach (var prevLnk in new[] { prevT.ShortcutPath, prevT.RecoveryShortcutPath }) {
                            if (String.IsNullOrEmpty(prevLnk) || !File.Exists(prevLnk)) continue;
                            string relName = Path.GetFileName(prevLnk);
                            string prevDirFull = Path.GetFullPath(finalDir).TrimEnd('\\') + "\\";
                            if (Path.GetFullPath(prevLnk).StartsWith(prevDirFull, IC)) {
                                string dstCopy = PathBelow(stageDir, relName);
                                if (!File.Exists(dstCopy)) File.Copy(prevLnk, dstCopy, false);
                            }
                        }
                    }
                }

                WriteManifest(stageDir, primaryClient, persistentPrimaryId, false, opts.DiscordAutostart);
                if (existingTargets.Count > 0) SaveTargetsAtomic(PathBelow(stageDir, TargetsFile), existingTargets);
                if (existingLedger.Count > 0) SaveLedgerAtomic(PathBelow(stageDir, LedgerFile), existingLedger);

                if (Directory.Exists(finalDir)) {
                    backupDir = PathBelow(parent, ".astercord-inject-backup-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    Directory.Move(finalDir, backupDir);
                }
                Directory.Move(stageDir, finalDir);
                outcome.InstallDir = finalDir;
            } catch {
                try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true); } catch { }
                if (backupDir != null && Directory.Exists(backupDir) && !Directory.Exists(finalDir)) {
                    try { Directory.Move(backupDir, finalDir); } catch { }
                }
                throw;
            }

            var runner = opts.CommandRunner ?? DefaultRunCommand;
            var scMaker = opts.ShortcutCreator ?? DefaultCreateShortcut;
            var scReader = opts.ShortcutInfoReader ?? DefaultReadShortcutInfo;
            var scWriter = opts.ShortcutInfoWriter ?? DefaultWriteShortcutInfo;
            var uriOps = opts.UriOps ?? DefaultUriOps();
            string cli = PathBelow(finalDir, CliExe);
            string icoPath = PathBelow(finalDir, "AsterCord.ico");

            var allTargets = new List<InstalledTargetRecord>(existingTargets);
            var existingIdSet = new HashSet<string>(existingTargets.Select(t => t.TargetId), StringComparer.OrdinalIgnoreCase);
            var newlySetupTargets = new List<DetectedClient>();
            var ledger = new List<LedgerEntry>(existingLedger);
            var newlyApplied = new List<LedgerEntry>();
            var setupOutputs = new List<string>();
            var claimedNormalShortcuts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try {
                for (int i = 0; i < uniqueSelected.Count; i++) {
                    var c = uniqueSelected[i];
                    bool isPrimary = !keepExistingPrimaryAutostart && (i == primaryIdx);
                    bool isUriPrimary = (i == primaryIdx);
                    int pctBase = 52 + i * 32 / Math.Max(1, uniqueSelected.Count);
                    if (progress != null) progress(pctBase, c.DisplayName + " をセットアップ中…");

                    bool targetSetupRan = false;
                    if (opts.RunPhoecordSetup) {
                        string autoFlag;
                        if (isPrimary) {
                            autoFlag = opts.DiscordAutostart ? "" : " --no-discord-autostart";
                        } else {
                            autoFlag = " --keep-discord-autostart";
                        }
                        string clientFlag = !String.IsNullOrWhiteSpace(c.ClientDirArg)
                            ? " --client " + QuoteArg(c.ClientDirArg)
                            : "";
                        string setupArgs = "setup --accept-terms --channel " + c.Channel + clientFlag + " --loader" + autoFlag;
                        var res = runner(cli, setupArgs, 30000);
                        string outTxt = (res.StdOut + "\n" + res.StdErr).Trim();
                        if (!String.IsNullOrWhiteSpace(outTxt)) setupOutputs.Add("[" + c.DisplayName + "]\n" + outTxt);
                        if (res.ExitCode != 0)
                            throw new InvalidOperationException(c.DisplayName + " のセットアップが失敗しました:\n" + outTxt);

                        // Mark setup as applied immediately so any subsequent failure (e.g. autostart)
                        // triggers rollback (`uninstall` / `uninstall-target`) cleanly.
                        outcome.SetupRan = true;
                        targetSetupRan = true;
                        if (!existingIdSet.Contains(c.TargetId)) newlySetupTargets.Add(c);

                        if (isPrimary && opts.DiscordAutostart &&
                            !String.IsNullOrWhiteSpace(opts.PhoecordDataDir) &&
                            File.Exists(Path.Combine(opts.PhoecordDataDir, "no-discord-autostart"))) {
                            var autoRes = runner(cli, "autostart discord on --channel " + c.Channel + clientFlag, 15000);
                            string autoOut = (autoRes.StdOut + "\n" + autoRes.StdErr).Trim();
                            if (autoRes.ExitCode != 0)
                                throw new InvalidOperationException("Windows 自動起動の有効化に失敗しました:\n" + autoOut);
                            if (!String.IsNullOrWhiteSpace(autoOut)) setupOutputs.Add(autoOut);
                        }

                        CleanupLegacyPhoecordShortcuts(c.Family, opts.DesktopDir, opts.StartMenuProgramsDir, opts.ShortcutTargetReader);
                    }

                    // Dedicated shortcut in AsterCord-Inject
                    string launchArgs = BuildLaunchArgs(c.Channel, c.ClientDirArg);
                    string lnkPath = PathBelow(finalDir, DedicatedShortcutLabelFor(c));
                    scMaker(lnkPath, cli, launchArgs, icoPath);
                    outcome.ShortcutPaths.Add(lnkPath);
                    if (isUriPrimary) outcome.ShortcutPath = lnkPath;

                    // Option D: Integrate this target's normal Desktop/StartMenu shortcuts
                    string recPath = "";
                    if (opts.IntegrateShortcuts && !String.IsNullOrWhiteSpace(c.BaseShortcutName)) {
                        ShortcutInfo firstOriginal = null;
                        foreach (var cand in CandidateNormalShortcuts(opts.DesktopDir, opts.StartMenuProgramsDir, c.BaseShortcutName)) {
                            if (claimedNormalShortcuts.Contains(cand)) continue;
                            if (!File.Exists(cand)) continue;
                            CheckNoReparsePoint(cand);
                            var curInfo = scReader(cand);
                            if (curInfo == null) continue;
                            var prevEntry = ledger.FirstOrDefault(x => x.Kind == "LNK" && x.TargetKey.Equals(cand, IC));
                            bool isOfficial = IsOfficialDiscordShortcutTarget(curInfo.TargetPath);
                            bool isOurs = IsAsterCordShortcutTarget(curInfo.TargetPath);

                            if (prevEntry != null) {
                                // High #3 fix: if ANOTHER still-installed target already owns this normal shortcut
                                // (e.g. Stable Phoenix owns Discord.lnk while user adds Stable Electron), do NOT steal it!
                                bool ownedByAnotherActive = !String.IsNullOrEmpty(prevEntry.TargetId) &&
                                    !prevEntry.TargetId.Equals(c.TargetId, IC) &&
                                    allTargets.Any(t => t.TargetId.Equals(prevEntry.TargetId, IC));
                                if (ownedByAnotherActive) {
                                    claimedNormalShortcuts.Add(cand);
                                    continue;
                                }
                                bool matchesPrev = !String.IsNullOrEmpty(prevEntry.AppliedSha256) && HashFile(cand) == prevEntry.AppliedSha256;
                                if (!matchesPrev && !isOfficial) {
                                    outcome.SkippedManualShortcuts.Add(cand);
                                    continue;
                                }
                            } else if (!isOfficial) {
                                continue;
                            }

                            string origTarget = prevEntry != null ? prevEntry.OrigTarget : curInfo.TargetPath;
                            string origArgs = prevEntry != null ? prevEntry.OrigArgs : curInfo.Arguments;
                            string origWork = prevEntry != null ? prevEntry.OrigWorkDir : curInfo.WorkingDirectory;
                            string origIcon = prevEntry != null ? prevEntry.OrigIcon : curInfo.IconLocation;
                            if (isOurs && prevEntry == null) continue;

                            if (firstOriginal == null && !String.IsNullOrEmpty(origTarget)) {
                                firstOriginal = new ShortcutInfo {
                                    TargetPath = origTarget,
                                    Arguments = origArgs,
                                    WorkingDirectory = origWork,
                                    IconLocation = origIcon
                                };
                            }

                            string iconToUse = !String.IsNullOrEmpty(origIcon) ? origIcon : (icoPath + ",0");
                            var rollbackEntry = new LedgerEntry {
                                Kind = "LNK",
                                TargetKey = cand,
                                ExistedBefore = true,
                                OrigTarget = curInfo.TargetPath,
                                OrigArgs = curInfo.Arguments,
                                OrigWorkDir = curInfo.WorkingDirectory,
                                OrigIcon = curInfo.IconLocation,
                                AppliedTarget = cli,
                                AppliedArgs = launchArgs,
                                AppliedSha256 = "",
                                TargetId = c.TargetId
                            };
                            scWriter(cand, new ShortcutInfo {
                                TargetPath = cli,
                                Arguments = launchArgs,
                                WorkingDirectory = finalDir,
                                IconLocation = iconToUse
                            });
                            newlyApplied.Add(rollbackEntry);
                            claimedNormalShortcuts.Add(cand);

                            string newSha = HashFile(cand);
                            var persistedEntry = new LedgerEntry {
                                Kind = "LNK",
                                TargetKey = cand,
                                ExistedBefore = true,
                                OrigTarget = origTarget,
                                OrigArgs = origArgs,
                                OrigWorkDir = origWork,
                                OrigIcon = origIcon,
                                AppliedTarget = cli,
                                AppliedArgs = launchArgs,
                                AppliedSha256 = newSha,
                                TargetId = c.TargetId
                            };
                            ledger.RemoveAll(x => x.Kind == "LNK" && x.TargetKey.Equals(cand, IC));
                            ledger.Add(persistedEntry);
                            outcome.IntegratedShortcuts.Add(cand);
                        }

                        if (firstOriginal != null) {
                            recPath = PathBelow(finalDir, RecoveryShortcutLabelFor(c));
                            scWriter(recPath, firstOriginal);
                            outcome.RecoveryShortcutPaths.Add(recPath);
                            if (isUriPrimary) outcome.RecoveryShortcutPath = recPath;
                        }
                    }

                    // Optional discord:// URI integration (bound to primary target only)
                    if (isUriPrimary && opts.IntegrateUri && uriOps.WriteCommand != null) {
                        Need(uriOps.ReadCommandStrict != null, "discord:// URI 読み取り機能が利用できません。");
                        var curUriRes = uriOps.ReadCommandStrict();
                        var prevUri = ledger.FirstOrDefault(x => x.Kind == "URI");
                        bool manualUriEdit = prevUri != null &&
                            (!curUriRes.Exists || !String.Equals(curUriRes.Value ?? "", prevUri.AppliedTarget ?? "", StringComparison.Ordinal));
                        if (!manualUriEdit) {
                            bool existed = prevUri != null ? prevUri.ExistedBefore : curUriRes.Exists;
                            string origCmd = prevUri != null ? prevUri.OrigTarget : (curUriRes.Exists ? (curUriRes.Value ?? "") : "");
                            string appliedCmd = QuoteArg(cli) + " " + launchArgs;
                            var rollbackUri = new LedgerEntry {
                                Kind = "URI",
                                TargetKey = DiscordUriSubKey,
                                ExistedBefore = curUriRes.Exists,
                                OrigTarget = curUriRes.Exists ? (curUriRes.Value ?? "") : "",
                                AppliedTarget = appliedCmd,
                                AppliedArgs = launchArgs,
                                AppliedSha256 = "",
                                TargetId = c.TargetId
                            };
                            uriOps.WriteCommand(appliedCmd);
                            newlyApplied.Add(rollbackUri);

                            var uriEntry = new LedgerEntry {
                                Kind = "URI",
                                TargetKey = DiscordUriSubKey,
                                ExistedBefore = existed,
                                OrigTarget = origCmd,
                                AppliedTarget = appliedCmd,
                                AppliedArgs = launchArgs,
                                AppliedSha256 = "",
                                TargetId = c.TargetId
                            };
                            ledger.RemoveAll(x => x.Kind == "URI");
                            ledger.Add(uriEntry);
                            outcome.IntegratedUri = true;
                        }
                    }

                    // Upsert target record
                    allTargets.RemoveAll(t => t.TargetId.Equals(c.TargetId, IC));
                    allTargets.Add(new InstalledTargetRecord {
                        TargetId = c.TargetId,
                        Channel = c.Channel,
                        Family = c.Family,
                        DisplayName = c.DisplayName,
                        Version = c.Version ?? "",
                        RootDir = c.RootDir ?? "",
                        ExePath = c.ExePath ?? "",
                        ClientDirArg = c.ClientDirArg ?? "",
                        ProcessName = c.ProcessName ?? "",
                        BaseShortcutName = c.BaseShortcutName ?? "",
                        SetupRan = targetSetupRan,
                        ShortcutPath = lnkPath,
                        RecoveryShortcutPath = recPath
                    });
                    outcome.InstalledTargetNames.Add(c.ToString());
                }

                outcome.SetupOutput = String.Join("\n\n", setupOutputs).Trim();
                WriteManifest(finalDir, primaryClient, persistentPrimaryId, outcome.SetupRan || allTargets.Any(t => t.SetupRan), opts.DiscordAutostart);
                if (allTargets.Count > 0) SaveTargetsAtomic(PathBelow(finalDir, TargetsFile), allTargets);
                if (ledger.Count > 0) SaveLedgerAtomic(PathBelow(finalDir, LedgerFile), ledger);

                // Step 4: Clean duplicate aster_tools WASM & deploy extra AsterCord WASM plugins
                if (!String.IsNullOrWhiteSpace(opts.PhoecordDataDir)) {
                    string safeData = EnsureSafeLocalPath(opts.PhoecordDataDir, true);
                    string pluginsRoot = PathBelow(safeData, "plugins");
                    if (Directory.Exists(pluginsRoot)) {
                        outcome.CleanedDuplicateAsterTools = CleanupDuplicateAsterToolsWasm(safeData, pluginsRoot);
                    }
                    if (opts.InstallWasmPlugins) {
                        if (progress != null) progress(88, "追加 WASM プラグインを配置中…");
                        Directory.CreateDirectory(pluginsRoot);
                        CheckNoReparsePoint(pluginsRoot);
                        var wasmGroups = InjectFiles.All.Where(a => a.IsWasmPlugin)
                            .GroupBy(a => a.RelPath.Split('\\')[0]);
                        foreach (var grp in wasmGroups) {
                            string pluginDir = PathBelow(pluginsRoot, grp.Key);
                            bool exists = Directory.Exists(pluginDir) || File.Exists(pluginDir);
                            if (exists && opts.Mode != InstallMode.Repair) {
                                outcome.SkippedWasm.Add(grp.Key);
                                continue;
                            }
                            string tmp = PathBelow(pluginsRoot, ".stage-" + grp.Key + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                            string oldPlug = null;
                            Directory.CreateDirectory(tmp);
                            try {
                                foreach (var a in grp) {
                                    string sub = a.RelPath.Substring(grp.Key.Length + 1);
                                    WriteEmbeddedAsset(a, PathBelow(tmp, sub));
                                }
                                if (Directory.Exists(pluginDir)) {
                                    oldPlug = PathBelow(pluginsRoot, ".old-" + grp.Key + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                                    Directory.Move(pluginDir, oldPlug);
                                }
                                Directory.Move(tmp, pluginDir);
                                if (oldPlug != null && Directory.Exists(oldPlug)) {
                                    string retiredRoot = PathBelow(safeData, "retired-plugins");
                                    Directory.CreateDirectory(retiredRoot);
                                    CheckNoReparsePoint(retiredRoot);
                                    string keepOld = PathBelow(retiredRoot, grp.Key + "-before-repair-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                                    Directory.Move(oldPlug, keepOld);
                                }
                                outcome.InstalledWasm.Add(grp.Key);
                            } catch {
                                try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
                                if (oldPlug != null && Directory.Exists(oldPlug) && !Directory.Exists(pluginDir)) {
                                    try { Directory.Move(oldPlug, pluginDir); } catch { }
                                }
                                throw;
                            }
                        }
                    }
                }

                // Step 5: Optional Vencord settings.json migration (read-only on original file!)
                if (opts.MigrateVencord && !String.IsNullOrWhiteSpace(opts.VencordSettingsPath) &&
                    File.Exists(opts.VencordSettingsPath) && !String.IsNullOrWhiteSpace(opts.PhoecordConfigDir)) {
                    if (progress != null) progress(94, "旧 Vencord 設定を引き継ぎ中…");
                    string safeVencord = EnsureSafeLocalPath(opts.VencordSettingsPath, false);
                    string safeCfgDir = EnsureSafeLocalPath(opts.PhoecordConfigDir, true);
                    Directory.CreateDirectory(safeCfgDir);
                    string cfgPath = PathBelow(safeCfgDir, "config.toml");

                    string vencordBefore = HashFile(safeVencord);
                    string helper = PathBelow(finalDir, MigrateExe);
                    string tempBase = null;
                    string tmpCfg = null;
                    try {
                        string baseArg;
                        bool hadExisting = File.Exists(cfgPath);
                        if (hadExisting) {
                            baseArg = cfgPath;
                        } else {
                            tempBase = PathBelow(safeCfgDir, ".aster-empty-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".toml");
                            File.WriteAllText(tempBase, "", Utf8);
                            baseArg = tempBase;
                        }

                        string baseArgs = QuoteArg(safeVencord) + " " + QuoteArg(baseArg);
                        var prev = runner(helper, baseArgs, 15000);
                        Need(prev.ExitCode == 0, "旧 Vencord 設定の照合に失敗しました: " + prev.StdErr.Trim());
                        string previewText = prev.StdOut.Trim();
                        Need(HashFile(safeVencord) == vencordBefore, "Vencord 原本ファイルの不変検証に失敗しました。");

                        if (String.IsNullOrEmpty(previewText)) {
                            outcome.MigrationSummary = "新規に引き継ぐ対象項目はありませんでした（既存設定を保持）。";
                        } else {
                            var apply = runner(helper, baseArgs + " --apply", 15000);
                            Need(apply.ExitCode == 0, "旧 Vencord 設定の変換に失敗しました: " + apply.StdErr.Trim());
                            Need(HashFile(safeVencord) == vencordBefore, "Vencord 原本ファイルの不変検証に失敗しました。");

                            if (hadExisting) {
                                string bakPath = PathBelow(safeCfgDir,
                                    "config.toml.before-astercord-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".bak");
                                File.Copy(cfgPath, bakPath, false);
                            }
                            tmpCfg = PathBelow(safeCfgDir, ".config.toml.aster-tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                            File.WriteAllText(tmpCfg, apply.StdOut, Utf8);
                            if (hadExisting) {
                                File.Replace(tmpCfg, cfgPath, null);
                                tmpCfg = null;
                            } else {
                                File.Move(tmpCfg, cfgPath);
                                tmpCfg = null;
                            }
                            outcome.MigrationSummary = previewText;
                        }
                    } finally {
                        try { if (tempBase != null && File.Exists(tempBase)) File.Delete(tempBase); } catch { }
                        try { if (tmpCfg != null && File.Exists(tmpCfg)) File.Delete(tmpCfg); } catch { }
                    }
                }
            } catch (Exception ex) {
                var rollbackNotes = new List<string>();
                if (newlyApplied.Count > 0) {
                    try {
                        var rbFailed = new List<string>();
                        RestoreLedgerEntries(newlyApplied, scReader, scWriter, uriOps, true, null, null, rbFailed);
                        foreach (var rf in rbFailed) rollbackNotes.Add("入口復元失敗: " + rf);
                    } catch (Exception rbEx) {
                        rollbackNotes.Add("入口復元例外: " + rbEx.Message);
                    }
                }
                if (outcome.SetupRan && !outcome.WasUpgrade && File.Exists(cli)) {
                    try {
                        var rbRes = runner(cli, "uninstall", 15000);
                        if (rbRes.ExitCode != 0) rollbackNotes.Add("phoecord uninstall 終了コード " + rbRes.ExitCode);
                    } catch (Exception rbEx) {
                        rollbackNotes.Add("phoecord uninstall 例外: " + rbEx.Message);
                    }
                } else if (outcome.WasUpgrade && newlySetupTargets.Count > 0 && File.Exists(cli)) {
                    for (int ri = newlySetupTargets.Count - 1; ri >= 0; ri--) {
                        var rt = newlySetupTargets[ri];
                        string cf = !String.IsNullOrWhiteSpace(rt.ClientDirArg) ? (" --client " + QuoteArg(rt.ClientDirArg)) : "";
                        try {
                            var rbRes = runner(cli, "uninstall-target --channel " + rt.Channel + cf, 15000);
                            if (rbRes.ExitCode != 0) rollbackNotes.Add("uninstall-target (" + rt.DisplayName + ") 終了コード " + rbRes.ExitCode);
                        } catch (Exception rbEx) {
                            rollbackNotes.Add("uninstall-target (" + rt.DisplayName + ") 例外: " + rbEx.Message);
                        }
                    }
                }
                try {
                    string failedDir = PathBelow(parent, ".astercord-inject-failed-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                    if (Directory.Exists(finalDir)) {
                        Directory.Move(finalDir, failedDir);
                        Directory.Delete(failedDir, true);
                    }
                } catch { }
                if (backupDir != null && Directory.Exists(backupDir) && !Directory.Exists(finalDir)) {
                    try { Directory.Move(backupDir, finalDir); } catch { }
                }
                if (rollbackNotes.Count > 0) {
                    throw new InvalidOperationException(ex.Message + "\n（ロールバック時の警告: " + String.Join("; ", rollbackNotes) + "）", ex);
                }
                throw;
            }

            if (backupDir != null && Directory.Exists(backupDir)) {
                if (FolderHasUserFiles(backupDir)) {
                    string keep = PathBelow(parent, FolderName + "-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                    Directory.Move(backupDir, keep);
                    outcome.PreservedBackupDir = keep;
                } else {
                    try { Directory.Delete(backupDir, true); } catch { }
                }
            }

            foreach (var legName in LegacyFolderNames) {
                string legPath = PathBelow(parent, legName);
                if (Directory.Exists(legPath)) {
                    CheckNoReparsePoint(legPath);
                    string migPath = PathBelow(parent, legName + "-migrated-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                    Directory.Move(legPath, migPath);
                    outcome.MigratedLegacyDir = migPath;
                }
            }

            if (progress != null) progress(100, "導入が完了しました。");
            return outcome;
        }

        internal static void LaunchAsterCord(
            string installDir,
            string channel,
            string clientDirArg,
            string targetExePath,
            string processScope,
            bool autoClosePlainDiscord,
            ProcessOps processOps,
            Action<string, string, string> launcher,
            Action<string> status) {

            string safeDir = EnsureSafeLocalPath(installDir, true);
            CheckNoReparsePoint(safeDir);
            string launchArgs = BuildLaunchArgs(channel, clientDirArg);
            string cli = PathBelow(safeDir, CliExe);
            var cliAsset = FindCoreAsset(CliExe);
            Need(cliAsset != null && File.Exists(cli) && HashFile(cli) == cliAsset.Digest,
                "ランチャー（phoecord.exe）が欠損または変更されているため起動できません。先に「修復」または「更新」を実行してください。");

            if (autoClosePlainDiscord) {
                // Only close THIS Discord channel (keep shared phoecord proxy running if another Discord is already using it!)
                CloseRunningClients(targetExePath, !String.IsNullOrEmpty(processScope) ? processScope : channel, safeDir, false, processOps, status);
            }
            if (status != null) status("AsterCord ランチャーを起動しています…");
            var runLaunch = launcher ?? DefaultLaunchDetached;
            runLaunch(cli, launchArgs, safeDir);
        }

        // SHA-256 of loader/version.dll from the shipped 0.4.4 through 0.4.7 installers.
        // Older installations may have a CLI which fails the current binary integrity check.
        static readonly HashSet<string> LegacyLoaderDigests = new HashSet<string>(StringComparer.Ordinal) {
            "9A888F343A8636E2436B5D39A5BAFA514FD3923656C8FD840096D021F38E78FD", // 0.4.4 / 0.4.5
            "0211C0E6804EA7B8DA44711DD1DCAF541F2F5B866C56455BBEFFEE379E0EA62B", // 0.4.6
            "A9E2AF787CE4E267FB4CE47178000E906BE850AE8B7038CFD8367043CF440D3C"  // 0.4.7
        };

        // The CLI normally removes recorded copies. Also cover old TSV-only installs
        // on both retirement paths, without deleting an unrelated version.dll.
        static void RemoveElectronCopy(InstalledTargetRecord t, RetireOutcome outcome) {
            if (t.Channel == "phoenix" || String.IsNullOrEmpty(t.RootDir)) return;
            string parent = t.Channel == "stable" ? "Discord" : t.Channel == "ptb" ? "DiscordPTB" :
                t.Channel == "canary" ? "DiscordCanary" : null;
            if (parent == null || !Regex.IsMatch(t.RootDir, @"^[A-Za-z]:[\\/]")) return;
            string root = Path.GetFullPath(t.RootDir).TrimEnd('\\');
            if (!Regex.IsMatch(Path.GetFileName(root), @"^app-[0-9]+(\.[0-9]+)*$", RegexOptions.IgnoreCase) ||
                !String.Equals(Path.GetFileName(Path.GetDirectoryName(root)), parent, IC)) return;
            var loader = FindCoreAsset(LoaderRelPath);
            if (loader == null) return;
            string path = Path.Combine(root, "version.dll");
            if (HasReparsePointSafe(path) || !File.Exists(path)) return;
            string digest = HashFile(path);
            if (digest != loader.Digest && !LegacyLoaderDigests.Contains(digest)) return;
            File.Delete(path);
            outcome.RemovedElectronDlls.Add(path);
        }

        internal static RetireOutcome Retire(
            string parentDir,
            string phoecordDataDir,
            bool autoCloseClients,
            bool skipProcessCheck,
            ProcessOps processOps,
            Func<string, string, int, CommandResult> commandRunner,
            Func<string, ShortcutInfo> shortcutReader,
            Action<string, ShortcutInfo> shortcutWriter,
            UriHandlerOps uriOps,
            Action<int, string> progress) {
            return RetireTargets(parentDir, phoecordDataDir, null, autoCloseClients, skipProcessCheck,
                processOps, commandRunner, shortcutReader, shortcutWriter, uriOps, progress);
        }

        internal static RetireOutcome RetireTargets(
            string parentDir,
            string phoecordDataDir,
            ICollection<string> targetIdsToRemove,
            bool autoCloseClients,
            bool skipProcessCheck,
            ProcessOps processOps,
            Func<string, string, int, CommandResult> commandRunner,
            Func<string, ShortcutInfo> shortcutReader,
            Action<string, ShortcutInfo> shortcutWriter,
            UriHandlerOps uriOps,
            Action<int, string> progress) {

            string parent = EnsureSafeLocalPath(parentDir, true);
            string installDir = PathBelow(parent, FolderName);
            string targetName = FolderName;
            bool isLegacyTarget = false;
            if (!Directory.Exists(installDir)) {
                foreach (var leg in LegacyFolderNames) {
                    string p = PathBelow(parent, leg);
                    if (Directory.Exists(p)) {
                        installDir = p;
                        targetName = leg;
                        isLegacyTarget = true;
                        break;
                    }
                }
            }
            Need(Directory.Exists(installDir), "導入済みの AsterCord フォルダーが見つかりません。");
            CheckNoReparsePoint(installDir);

            var allTargets = LoadOrMigrateTargetsStrict(installDir);
            var removeSet = (targetIdsToRemove != null && targetIdsToRemove.Count > 0)
                ? new HashSet<string>(targetIdsToRemove, StringComparer.OrdinalIgnoreCase)
                : null;

            List<InstalledTargetRecord> removing;
            List<InstalledTargetRecord> remaining;
            if (isLegacyTarget || removeSet == null || allTargets.Count == 0) {
                removing = new List<InstalledTargetRecord>(allTargets);
                remaining = new List<InstalledTargetRecord>();
            } else {
                removing = allTargets.Where(t => removeSet.Contains(t.TargetId)).ToList();
                remaining = allTargets.Where(t => !removeSet.Contains(t.TargetId)).ToList();
                Need(removing.Count > 0, "選択された導入済み対象が見つかりませんでした。");
            }

            bool isPartial = !isLegacyTarget && remaining.Count > 0;
            var outcome = new RetireOutcome {
                WasPartial = isPartial,
                RemainingTargetsCount = remaining.Count
            };

            // Close ONLY the Discord processes being removed (and phoecord only on full retire!)
            if (!skipProcessCheck) {
                if (removing.Count == 0) {
                    if (autoCloseClients) CloseRunningClients(null, null, installDir, !isPartial, processOps, null);
                    else EnsureClientsClosed(null, null, installDir, !isPartial, processOps);
                } else {
                    for (int i = 0; i < removing.Count; i++) {
                        var t = removing[i];
                        bool includePhoe = (!isPartial && i == 0);
                        if (autoCloseClients) {
                            if (progress != null) progress(10, "起動中の " + t.DisplayName + " を終了しています…");
                            CloseRunningClients(t.ExePath, t.ProcessName, installDir, includePhoe, processOps, msg => { if (progress != null) progress(15, msg); });
                        } else {
                            EnsureClientsClosed(t.ExePath, t.ProcessName, installDir, includePhoe, processOps);
                        }
                    }
                }
            }

            string ledgerPath = Path.Combine(installDir, LedgerFile);
            string fallbackTid = allTargets.Count > 0 ? allTargets[0].TargetId : "";
            var allLedger = File.Exists(ledgerPath) ? LoadLedgerStrict(ledgerPath, fallbackTid) : new List<LedgerEntry>();

            if (isPartial) {
                // Selective uninstall: ONLY touch the removed targets! Leave remaining targets untouched!
                var removeIdSet = new HashSet<string>(removing.Select(r => r.TargetId), StringComparer.OrdinalIgnoreCase);
                var ledgerToRestore = allLedger.Where(e => removeIdSet.Contains(e.TargetId)).ToList();
                var ledgerToKeep = allLedger.Where(e => !removeIdSet.Contains(e.TargetId)).ToList();

                if (ledgerToRestore.Count > 0) {
                    if (progress != null) progress(35, "選択した対象のショートカット等を元へ復元中…");
                    RestoreLedgerEntries(ledgerToRestore, shortcutReader, shortcutWriter, uriOps, false,
                        outcome.RestoredIntegrations, outcome.SkippedManualIntegrations, outcome.FailedRestores);
                    if (outcome.FailedRestores.Count > 0) {
                        throw new InvalidOperationException("一部の統合ショートカット／URI を元へ復元できませんでした:\n" +
                            String.Join("\n", outcome.FailedRestores));
                    }
                }

                // Clean Rust install.log LoaderWanted/LoaderCopy & Start Menu shortcuts (High #1 + Medium #5)
                var cliAssetForPartial = FindCoreAsset(CliExe);
                string cliPartial = PathBelow(installDir, CliExe);
                bool cliIntactPartial = cliAssetForPartial != null && File.Exists(cliPartial) && HashFile(cliPartial) == cliAssetForPartial.Digest;
                var runnerPartial = commandRunner ?? DefaultRunCommand;
                var partialCliOutputs = new List<string>();

                string installDirPrefix = Path.GetFullPath(installDir).TrimEnd('\\') + "\\";
                var failedTargets = new List<InstalledTargetRecord>();
                var cliErrors = new List<string>();
                foreach (var t in removing) {
                    if (cliIntactPartial && !String.IsNullOrEmpty(t.Channel)) {
                        string clientDir = t.ClientDirArg;
                        // A channel-only Electron uninstall also matches custom app-* paths.
                        if (String.IsNullOrWhiteSpace(clientDir) && remaining.Any(r => r.Channel == t.Channel)) {
                            Need(!String.IsNullOrWhiteSpace(t.RootDir), "解除対象の Discord フォルダーを特定できません。");
                            clientDir = t.RootDir;
                        }
                        string cf = !String.IsNullOrWhiteSpace(clientDir) ? (" --client " + QuoteArg(clientDir)) : "";
                        var uRes = runnerPartial(cliPartial, "uninstall-target --channel " + t.Channel + cf, 20000);
                        string uOut = (uRes.StdOut + "\n" + uRes.StdErr).Trim();
                        if (!String.IsNullOrWhiteSpace(uOut)) partialCliOutputs.Add(uOut);
                        if (uRes.ExitCode != 0) {
                            failedTargets.Add(t);
                            cliErrors.Add(t.DisplayName + " の解除コマンド（uninstall-target）が失敗しました（終了コード " + uRes.ExitCode + "）" +
                                (!String.IsNullOrWhiteSpace(uOut) ? ": " + uOut : ""));
                            continue;
                        }
                    }
                    foreach (var sc in new[] { t.ShortcutPath, t.RecoveryShortcutPath }) {
                        if (String.IsNullOrEmpty(sc) || !File.Exists(sc)) continue;
                        try {
                            string fullSc = Path.GetFullPath(sc);
                            if (fullSc.StartsWith(installDirPrefix, IC) && !HasReparsePointSafe(fullSc)) {
                                File.Delete(fullSc);
                            }
                        } catch { }
                    }
                    try {
                        RemoveElectronCopy(t, outcome);
                    } catch (IOException ex) {
                        failedTargets.Add(t);
                        cliErrors.Add(t.DisplayName + ": " + ex.Message);
                        continue;
                    }
                    outcome.RemovedTargetNames.Add(t.DisplayName);
                }

                // Keep any target whose CLI uninstall failed so the user can retry cleanly.
                if (failedTargets.Count > 0) {
                    var failedIds = new HashSet<string>(failedTargets.Select(ft => ft.TargetId), StringComparer.OrdinalIgnoreCase);
                    foreach (var ft in failedTargets) remaining.Add(ft);
                    foreach (var le in ledgerToRestore) {
                        if (!String.IsNullOrEmpty(le.TargetId) && failedIds.Contains(le.TargetId))
                            ledgerToKeep.Add(le);
                    }
                }

                // High #2 fix: if the primary autostart target was removed, reassign autostart to the highest-priority remaining target!
                string curPrimaryId = ReadPrimaryTargetIdFromManifest(Path.Combine(installDir, ManifestFile));
                var actuallyRemovedIds = new HashSet<string>(
                    removing.Where(r => !failedTargets.Any(ft => ft.TargetId.Equals(r.TargetId, IC))).Select(r => r.TargetId),
                    StringComparer.OrdinalIgnoreCase);
                bool primaryWasRemoved = String.IsNullOrEmpty(curPrimaryId) || actuallyRemovedIds.Contains(curPrimaryId);
                if (primaryWasRemoved && remaining.Count > 0) {
                    var newPrim = remaining.FirstOrDefault(r => r.TargetId.Equals("phoenix:stable", IC)) ?? remaining[0];
                    bool autostartActive = String.IsNullOrWhiteSpace(phoecordDataDir) ||
                        !File.Exists(Path.Combine(phoecordDataDir, "no-discord-autostart"));
                    if (cliIntactPartial && autostartActive && !String.IsNullOrEmpty(newPrim.Channel)) {
                        string remCf = !String.IsNullOrWhiteSpace(newPrim.ClientDirArg) ? (" --client " + QuoteArg(newPrim.ClientDirArg)) : "";
                        var autoRes = runnerPartial(cliPartial, "autostart discord on --channel " + newPrim.Channel + remCf, 15000);
                        string aOut = (autoRes.StdOut + "\n" + autoRes.StdErr).Trim();
                        if (!String.IsNullOrWhiteSpace(aOut)) partialCliOutputs.Add(aOut);
                        if (autoRes.ExitCode != 0) {
                            cliErrors.Add("残存対象（" + newPrim.DisplayName + "）への自動起動再割り当てに失敗しました（終了コード " + autoRes.ExitCode + "）" +
                                (!String.IsNullOrWhiteSpace(aOut) ? ": " + aOut : ""));
                        }
                    }
                    var primClientSynth = new DetectedClient(newPrim.Channel, newPrim.Family, newPrim.DisplayName, newPrim.Version,
                        newPrim.RootDir, newPrim.ExePath, newPrim.ClientDirArg, newPrim.BaseShortcutName, newPrim.ProcessName,
                        newPrim.TargetId.StartsWith("custom:", IC));
                    WriteManifest(installDir, primClientSynth, newPrim.TargetId, remaining.Any(r => r.SetupRan), autostartActive);
                }
                if (partialCliOutputs.Count > 0) outcome.UninstallOutput = String.Join("\n", partialCliOutputs);

                // Persist remaining targets (including any failed target for retry) & remaining ledger atomically
                outcome.RemainingTargetsCount = remaining.Count;
                SaveTargetsAtomic(PathBelow(installDir, TargetsFile), remaining);
                SaveLedgerAtomic(PathBelow(installDir, LedgerFile), ledgerToKeep);
                if (cliErrors.Count > 0) {
                    throw new InvalidOperationException(String.Join("\n", cliErrors));
                }
                if (progress != null) progress(100, "選択した対象の解除が完了しました（他の導入済み Discord は維持）。");
                return outcome;
            }

            // Full Retire (all targets removed)
            string manifestPath = PathBelow(installDir, ManifestFile);
            bool setupRan = allTargets.Any(t => t.SetupRan);
            if (!File.Exists(manifestPath)) {
                outcome.ManifestMissing = true;
                if (!String.IsNullOrWhiteSpace(phoecordDataDir) &&
                    File.Exists(Path.Combine(phoecordDataDir, "install.log"))) {
                    setupRan = true;
                }
            }

            if (allLedger.Count > 0) {
                if (progress != null) progress(25, "統合した通常ショートカット等を元の状態へ復元中…");
                RestoreLedgerEntries(allLedger, shortcutReader, shortcutWriter, uriOps, false,
                    outcome.RestoredIntegrations, outcome.SkippedManualIntegrations, outcome.FailedRestores);
                if (outcome.FailedRestores.Count > 0) {
                    throw new InvalidOperationException("一部の統合ショートカット／URI を元へ復元できませんでした（再試行できるようフォルダーと台帳を保持しました）:\n" +
                        String.Join("\n", outcome.FailedRestores));
                }
            }

            if (progress != null) progress(35, "導入フォルダーの整合性を検証中…");
            var coreAssets = InjectFiles.All.Where(a => !a.IsWasmPlugin).ToArray();
            bool cliIntact = false;
            foreach (var asset in coreAssets) {
                string f = PathBelow(installDir, asset.RelPath);
                bool matches = File.Exists(f) && HashFile(f) == asset.Digest;
                if (asset.RelPath.Equals(CliExe, IC)) cliIntact = matches;
                if (!matches) outcome.HadUserChanges = true;
            }

            string cli = PathBelow(installDir, CliExe);
            if (setupRan) {
                if (isLegacyTarget) {
                    if (progress != null) progress(60, "旧版の設定・証明書・ショートカットを安全に解除中…");
                    var cliAsset = FindCoreAsset(CliExe);
                    Need(cliAsset != null, "同梱ランチャーが見つかりません。");
                    string tmpDir = Path.Combine(Path.GetTempPath(), "aster-uninstall-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    Directory.CreateDirectory(tmpDir);
                    try {
                        string tmpCli = PathBelow(tmpDir, CliExe);
                        WriteEmbeddedAsset(cliAsset, tmpCli);
                        var runner = commandRunner ?? DefaultRunCommand;
                        var res = runner(tmpCli, "uninstall", 30000);
                        outcome.UninstallOutput = (res.StdOut + "\n" + res.StdErr).Trim();
                        Need(res.ExitCode == 0, "解除コマンド（phoecord uninstall）が失敗しました:\n" + outcome.UninstallOutput);
                    } finally {
                        try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
                    }
                } else if (cliIntact) {
                    if (progress != null) progress(60, "ローカル証明書・自動起動・ショートカットを解除中…");
                    var runner = commandRunner ?? DefaultRunCommand;
                    var res = runner(cli, "uninstall", 30000);
                    outcome.UninstallOutput = (res.StdOut + "\n" + res.StdErr).Trim();
                    Need(res.ExitCode == 0, "解除コマンド（phoecord uninstall）が失敗しました:\n" + outcome.UninstallOutput);
                } else {
                    outcome.UninstallSkippedTampered = true;
                }
            }

            foreach (var t in removing) {
                RemoveElectronCopy(t, outcome);
                outcome.RemovedTargetNames.Add(t.DisplayName);
            }

            if (progress != null) progress(88, "導入フォルダーを別名フォルダーへ退避中…");
            string retiredName = targetName + "-retired-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            string retiredDir = PathBelow(parent, retiredName);
            Directory.Move(installDir, retiredDir);
            outcome.RetiredDir = retiredDir;

            if (progress != null) progress(100, "完全解除と別名退避が完了しました。");
            return outcome;
        }
    }
}
