using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace PaperLens.Updater;

/// <summary>
/// PaperLens 独立更新器（控制台程序，随主程序发布）。流程：
///   1. 等待指定主进程退出（超时则不动任何文件直接退出，退出码 2）；
///   2. 校验更新包 SHA-256（不匹配则拒绝，退出码 3）；
///   3. 备份当前安装目录到 backups/app-v{from}-{时间}（跳过 data/ 用户数据目录）；
///   4. 解压更新包（全量包=直接覆盖安装目录；增量包=覆盖变化文件并按 delete.txt 删除废弃文件）；
///   5. 任一步失败自动从备份回滚（退出码 4）；
///   6. 清理暂存包并重启主程序（--no-start 可禁止重启，便于测试）。
/// 正在运行的更新器自身如出现在更新包中，会先重命名为 *.old 再写入新文件。
/// </summary>
internal static class Program
{
    private const int ExitOk = 0;
    private const int ExitTimeout = 2;
    private const int ExitVerifyFailed = 3;
    private const int ExitApplyFailed = 4;
    private const int ExitArgs = 5;

    private static readonly object LogGate = new();
    private static string _logFile = "";

    private sealed class Options
    {
        public int Pid;
        public string AppDir = "";
        public string Package = "";
        public string Sha256 = "";
        public string FromVersion = "0.0.0";
        public string ToVersion = "";
        public string Kind = "full";
        public string Exe = "";
        public string BackupRoot = "";
        public string LogFile = "";
        public int WaitSeconds = 60;
        public int SettleMs = 400;
        public bool NoStart;
        public bool KeepZip;
    }

    private sealed class ApplyOutcome
    {
        public int Written;
        public int Deleted;
        public string BackupDir = "";
    }

    private sealed class UpdateApplyException : Exception
    {
        public bool RolledBack { get; }
        public string BackupDir { get; }
        public string RollbackError { get; }

        public UpdateApplyException(string message, bool rolledBack, string backupDir, string rollbackError, Exception inner)
            : base(message, inner)
        {
            RolledBack = rolledBack;
            BackupDir = backupDir;
            RollbackError = rollbackError;
        }
    }

    private static int Main(string[] args)
    {
        var opts = ParseArgs(args);
        if (opts is null || string.IsNullOrWhiteSpace(opts.AppDir) || string.IsNullOrWhiteSpace(opts.Package))
        {
            Console.Error.WriteLine("用法：PaperLens.Updater --pid <主进程PID> --app-dir <安装目录> --package <更新包.zip> --sha256 <SHA-256>");
            Console.Error.WriteLine("       [--from <版本>] [--to <版本>] [--kind full|delta] [--exe <主程序.exe>]");
            Console.Error.WriteLine("       [--backup-root <备份目录>] [--log <日志文件>] [--wait-seconds 60] [--no-start] [--keep-zip]");
            return ExitArgs;
        }
        _logFile = opts.LogFile;
        try
        {
            Log($"更新器启动（PID={Environment.ProcessId}）：等待主进程 {opts.Pid} 退出；安装目录 {opts.AppDir}；更新包 {opts.Package}；{opts.FromVersion} → {opts.ToVersion}（{opts.Kind}）。");
            CleanupOldUpdaterFiles(opts.AppDir);
            if (!WaitForProcessExit(opts.Pid, TimeSpan.FromSeconds(Math.Max(1, opts.WaitSeconds))))
            {
                Log($"等待主进程 {opts.Pid} 退出超时（{opts.WaitSeconds}s），放弃应用更新（未修改任何文件）。");
                return ExitTimeout;
            }
            if (opts.SettleMs > 0) Thread.Sleep(opts.SettleMs);

            if (!VerifyPackage(opts)) return ExitVerifyFailed;
            var outcome = ApplyPackage(opts);
            Log($"更新应用成功：v{opts.FromVersion} → v{opts.ToVersion}，写入 {outcome.Written} 个文件，删除 {outcome.Deleted} 个文件，备份目录 {outcome.BackupDir}。");

            if (!opts.KeepZip)
            {
                TryDeleteFile(opts.Package);
                try
                {
                    var stagePointer = Path.Combine(Path.GetDirectoryName(opts.Package) ?? "", "stage.json");
                    TryDeleteFile(stagePointer);
                }
                catch { /* ignore */ }
            }
            if (!opts.NoStart)
            {
                if (!StartMainApp(opts)) Log("警告：更新已应用，但重启主程序失败，请手动启动 PaperLens。");
            }
            return ExitOk;
        }
        catch (UpdateApplyException uae)
        {
            Log("更新失败：" + uae.Message);
            if (uae.RolledBack)
                Log($"已回滚到更新前状态（备份：{uae.BackupDir}）。");
            else
                Log($"回滚未完全成功（{uae.RollbackError}），请使用备份手动恢复：{uae.BackupDir}");
            return ExitApplyFailed;
        }
        catch (Exception ex)
        {
            Log("更新失败：" + ex.Message);
            return ExitApplyFailed;
        }
    }

    // ---------------------------------------------------------------- 参数解析

    private static Options? ParseArgs(string[] args)
    {
        var opts = new Options();
        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i];
            string? Next()
            {
                if (i + 1 >= args.Length) return null;
                return args[++i];
            }
            switch (key.ToLowerInvariant())
            {
                case "--pid":
                    if (!int.TryParse(Next(), out opts.Pid)) return null;
                    break;
                case "--app-dir": opts.AppDir = Next() ?? ""; break;
                case "--package": opts.Package = Next() ?? ""; break;
                case "--sha256": opts.Sha256 = Next() ?? ""; break;
                case "--from": opts.FromVersion = Next() ?? "0.0.0"; break;
                case "--to": opts.ToVersion = Next() ?? ""; break;
                case "--kind": opts.Kind = (Next() ?? "full").ToLowerInvariant(); break;
                case "--exe": opts.Exe = Next() ?? ""; break;
                case "--backup-root": opts.BackupRoot = Next() ?? ""; break;
                case "--log": opts.LogFile = Next() ?? ""; break;
                case "--wait-seconds":
                    if (!int.TryParse(Next(), out opts.WaitSeconds)) opts.WaitSeconds = 60;
                    break;
                case "--settle-ms":
                    if (!int.TryParse(Next(), out opts.SettleMs)) opts.SettleMs = 400;
                    break;
                case "--no-start": opts.NoStart = true; break;
                case "--keep-zip": opts.KeepZip = true; break;
                default:
                    // 忽略未知参数，保持向后/向前兼容
                    break;
            }
        }
        if (!string.IsNullOrWhiteSpace(opts.AppDir)) opts.AppDir = Path.GetFullPath(opts.AppDir.Trim().TrimEnd('\\', '/'));
        if (!string.IsNullOrWhiteSpace(opts.Package)) opts.Package = Path.GetFullPath(opts.Package.Trim());
        if (!string.IsNullOrWhiteSpace(opts.LogFile)) opts.LogFile = Path.GetFullPath(opts.LogFile.Trim());
        if (!string.IsNullOrWhiteSpace(opts.BackupRoot)) opts.BackupRoot = Path.GetFullPath(opts.BackupRoot.Trim());
        if (opts.Kind != "delta") opts.Kind = "full";
        return opts;
    }

    // ---------------------------------------------------------------- 等待主进程退出

    private static bool WaitForProcessExit(int pid, TimeSpan timeout)
    {
        if (pid <= 0 || pid == Environment.ProcessId) return true;
        Process? proc;
        try { proc = Process.GetProcessById(pid); }
        catch (ArgumentException) { return true; } // 进程不存在：已退出
        catch { return true; }
        using (proc)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (true)
            {
                try
                {
                    if (proc.HasExited) return true;
                }
                catch
                {
                    return true;
                }
                if (DateTime.UtcNow >= deadline) return false;
                Thread.Sleep(150);
            }
        }
    }

    private static void CleanupOldUpdaterFiles(string appDir)
    {
        try
        {
            if (!Directory.Exists(appDir)) return;
            foreach (var file in Directory.EnumerateFiles(appDir, "*.old", SearchOption.TopDirectoryOnly))
            {
                TryDeleteFile(file);
            }
        }
        catch (Exception ex)
        {
            Log("清理旧的更新器文件失败（忽略）：" + ex.Message);
        }
    }

    // ---------------------------------------------------------------- 校验更新包

    private static bool VerifyPackage(Options opts)
    {
        if (!File.Exists(opts.Package))
        {
            Log("更新包不存在：" + opts.Package);
            return false;
        }
        var expected = (opts.Sha256 ?? "").Trim();
        if (expected.Length != 64 || !IsHex(expected))
        {
            Log("未提供合法的 SHA-256 校验值，拒绝应用更新。");
            return false;
        }
        string actual;
        try
        {
            using var fs = new FileStream(opts.Package, FileMode.Open, FileAccess.Read, FileShare.Read);
            actual = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
        }
        catch (Exception ex)
        {
            Log("读取更新包失败：" + ex.Message);
            return false;
        }
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            Log($"更新包 SHA-256 不匹配（期望 {expected}，实际 {actual}），拒绝应用。");
            return false;
        }
        Log($"更新包 SHA-256 校验通过：{actual}");
        return true;
    }

    private static bool IsHex(string text)
    {
        foreach (var c in text)
        {
            var ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!ok) return false;
        }
        return true;
    }

    // ---------------------------------------------------------------- 备份 / 应用 / 回滚

    private static ApplyOutcome ApplyPackage(Options opts)
    {
        var appDir = Path.GetFullPath(opts.AppDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!Directory.Exists(appDir)) throw new InvalidOperationException("安装目录不存在：" + appDir);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var backupRoot = string.IsNullOrWhiteSpace(opts.BackupRoot) ? Path.Combine(appDir, "backups") : opts.BackupRoot;
        var backupDir = Path.Combine(backupRoot, $"app-v{SanitizeVersion(opts.FromVersion)}-{stamp}");
        Directory.CreateDirectory(backupDir);

        // 1) 备份安装目录现有文件（跳过 data/、backups/、logs/ 与更新临时目录）
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in EnumerateInstallFiles(appDir))
        {
            var rel = Path.GetRelativePath(appDir, file);
            existing.Add(rel);
            var dest = Path.Combine(backupDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
        }
        Log($"已备份安装目录（{existing.Count} 个文件）到 {backupDir}。");

        var extractDir = Path.Combine(appDir, ".update-tmp-" + Guid.NewGuid().ToString("N")[..8]);
        var newFiles = new List<string>();
        var written = 0;
        var deleted = 0;
        try
        {
            Directory.CreateDirectory(extractDir);
            ExtractZip(opts.Package, extractDir);

            var deleteList = new List<string>();
            if (opts.Kind == "delta")
            {
                var deleteFile = Path.Combine(extractDir, "delete.txt");
                if (File.Exists(deleteFile)) deleteList = ParseDeleteList(File.ReadAllLines(deleteFile, Encoding.UTF8));
            }

            var selfPath = Environment.ProcessPath is null ? "" : Path.GetFullPath(Environment.ProcessPath);
            foreach (var src in Directory.EnumerateFiles(extractDir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(extractDir, src);
                if (opts.Kind == "delta" && string.Equals(rel, "delete.txt", StringComparison.OrdinalIgnoreCase)) continue;
                if (IsSkipRel(rel)) continue;
                var dest = SafeCombine(appDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                var existed = File.Exists(dest);
                if (existed && selfPath.Length > 0 && string.Equals(Path.GetFullPath(dest), selfPath, StringComparison.OrdinalIgnoreCase))
                {
                    // 运行中的更新器无法覆盖自身：先改名为 .old，再写入新版本
                    var oldPath = dest + ".old";
                    TryDeleteFile(oldPath);
                    File.Move(dest, oldPath);
                    existed = false;
                }
                File.Copy(src, dest, overwrite: true);
                written++;
                if (!existed && !existing.Contains(rel)) newFiles.Add(dest);
            }

            if (opts.Kind == "delta")
            {
                foreach (var rel in deleteList)
                {
                    if (IsSkipRel(rel)) continue;
                    var dest = SafeCombine(appDir, rel);
                    if (File.Exists(dest))
                    {
                        File.Delete(dest);
                        deleted++;
                    }
                }
            }

            var exePath = ResolveMainExe(opts, appDir);
            if (!File.Exists(exePath))
                throw new InvalidOperationException("更新后未找到主程序：" + exePath);

            return new ApplyOutcome { Written = written, Deleted = deleted, BackupDir = backupDir };
        }
        catch (Exception ex)
        {
            Log("应用更新包时出错，开始回滚：" + ex.Message);
            var rolledBack = Rollback(appDir, backupDir, newFiles, out var rollbackError);
            throw new UpdateApplyException("应用更新失败：" + ex.Message, rolledBack, backupDir, rollbackError, ex);
        }
        finally
        {
            try
            {
                if (Directory.Exists(extractDir)) Directory.Delete(extractDir, recursive: true);
            }
            catch (Exception ex)
            {
                Log("清理解压临时目录失败（忽略）：" + ex.Message);
            }
        }
    }

    private static string SanitizeVersion(string? version)
    {
        var text = (version ?? "0.0.0").Trim();
        var sb = new StringBuilder();
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_') sb.Append(c);
        }
        return sb.Length == 0 ? "unknown" : sb.ToString();
    }

    private static string ResolveMainExe(Options opts, string appDir)
    {
        if (!string.IsNullOrWhiteSpace(opts.Exe))
            return Path.IsPathRooted(opts.Exe) ? Path.GetFullPath(opts.Exe) : SafeCombine(appDir, opts.Exe.Replace('\\', '/'));
        return Path.Combine(appDir, "PaperLens.exe");
    }

    private static IEnumerable<string> EnumerateInstallFiles(string appDir)
    {
        var stack = new Stack<string>();
        stack.Push(appDir);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            string[] files;
            try { files = Directory.GetFiles(dir); } catch { files = Array.Empty<string>(); }
            foreach (var f in files)
            {
                var rel = Path.GetRelativePath(appDir, f);
                if (IsSkipRel(rel)) continue;
                yield return f;
            }
            string[] subs;
            try { subs = Directory.GetDirectories(dir); } catch { subs = Array.Empty<string>(); }
            foreach (var sub in subs)
            {
                var name = Path.GetFileName(sub);
                if (IsSkipDirName(name)) continue;
                stack.Push(sub);
            }
        }
    }

    private static bool IsSkipDirName(string name) =>
        name.Equals("data", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("backups", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("logs", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith(".update-tmp-", StringComparison.OrdinalIgnoreCase);

    /// <summary>安装目录根部的 data/、backups/、logs/ 与更新临时目录永远不由更新包覆盖或备份。</summary>
    private static bool IsSkipRel(string relativePath)
    {
        var rel = relativePath.Replace('\\', '/').TrimStart('/');
        var first = rel.Split('/')[0];
        if (first.Equals("data", StringComparison.OrdinalIgnoreCase)) return true;
        if (first.Equals("backups", StringComparison.OrdinalIgnoreCase)) return true;
        if (first.Equals("logs", StringComparison.OrdinalIgnoreCase)) return true;
        if (first.StartsWith(".update-tmp-", StringComparison.OrdinalIgnoreCase)) return true;
        if (rel.Equals("portable.flag", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static void ExtractZip(string zipPath, string destDir)
    {
        var destRoot = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (name.EndsWith("/", StringComparison.Ordinal)) continue; // 目录条目
            var rel = name.TrimStart('/');
            var full = Path.GetFullPath(Path.Combine(destRoot, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(destRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("更新包中包含越界路径：" + entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            entry.ExtractToFile(full, overwrite: true);
        }
    }

    private static List<string> ParseDeleteList(string[] lines)
    {
        var list = new List<string>();
        foreach (var raw in lines)
        {
            var line = (raw ?? "").Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
            line = line.Replace('\\', '/').TrimStart('/');
            if (line.StartsWith("./", StringComparison.Ordinal)) line = line[2..];
            if (line.Length == 0) continue;
            var segments = line.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Any(s => s == ".." || s == "."))
            {
                Log("delete.txt 包含非法路径，已忽略：" + raw);
                continue;
            }
            list.Add(string.Join('/', segments));
        }
        return list;
    }

    private static string SafeCombine(string root, string relative)
    {
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(rootFull, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("相对路径越界：" + relative);
        return full;
    }

    private static bool Rollback(string appDir, string backupDir, List<string> newFiles, out string error)
    {
        error = "";
        try
        {
            // 删除本次更新新增的文件
            foreach (var f in newFiles)
            {
                try { if (File.Exists(f)) File.Delete(f); } catch (Exception ex) { Log("回滚删除新增文件失败（忽略）：" + ex.Message); }
            }
            // 从备份恢复所有原有文件（覆盖被修改的文件、恢复被删除的文件）
            foreach (var src in Directory.EnumerateFiles(backupDir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(backupDir, src);
                try
                {
                    var dest = SafeCombine(appDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Copy(src, dest, overwrite: true);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    Log("回滚恢复文件失败：" + rel + "：" + ex.Message);
                }
            }
            return error.Length == 0;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Log("回滚失败：" + ex.Message);
            return false;
        }
    }

    private static bool StartMainApp(Options opts)
    {
        try
        {
            var exe = ResolveMainExe(opts, Path.GetFullPath(opts.AppDir));
            if (!File.Exists(exe))
            {
                Log("未找到主程序，无法重启：" + exe);
                return false;
            }
            Thread.Sleep(300);
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = Path.GetDirectoryName(exe)!,
                UseShellExecute = true
            };
            var proc = Process.Start(psi);
            Log(proc is null ? "重启主程序失败（进程未创建）。" : $"已重启主程序（PID {proc.Id}）：{exe}");
            return proc is not null;
        }
        catch (Exception ex)
        {
            Log("重启主程序失败：" + ex.Message);
            return false;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) File.Delete(path);
        }
        catch { /* ignore */ }
    }

    private static void Log(string message)
    {
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}";
        try { Console.WriteLine(line); } catch { /* ignore */ }
        if (string.IsNullOrWhiteSpace(_logFile)) return;
        try
        {
            lock (LogGate)
            {
                var dir = Path.GetDirectoryName(_logFile);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.AppendAllText(_logFile, line + Environment.NewLine, new UTF8Encoding(false));
            }
        }
        catch { /* ignore */ }
    }
}
