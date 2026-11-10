// Program.cs - Jobs.exe, the "jobber": test-runs merged PRs on the staging branch with a matching Gekko build.
//
// Several Jobs.exe may run at the same time, on the same PC or on different PCs. They coordinate
// only through files on the shared drive (SharedRoot):
//
//   SharedRoot\state\<sha>.claim   held open by the jobber running that commit (deleted automatically
//                                   by Windows when the jobber closes it, exits or crashes)
//   SharedRoot\state\<sha>.job     one line with the job's status (written only by the claim holder)
//   SharedRoot\state\<sha>.skip    merge commit without .gcm changes
//   SharedRoot\state\status.lock   short lock while jobs.csv / status.html are rewritten
//   SharedRoot\<yyyymmddhhmm_sha8>  the snapshot that Gekko runs in
//   SharedRoot\jobs.csv, status.html, status.css
//
// Each jobber keeps its own git clone locally (LocalDir\repo), because a git repository on a network
// drive used by several PCs at once is fragile. The clone is made automatically on first start.
//
// Settings: Jobs.yaml next to Jobs.exe, or the yaml file given as the first command-line argument.
// The window is MainWindow.xaml(.cs); startup is in App.xaml(.cs). Everything else is in this file.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using YamlDotNet.Serialization;

namespace Jobs
{
    // =====================================================================
    // Settings
    // =====================================================================

    // Defaults here, overridden by Jobs.yaml (next to Jobs.exe, or the file given as first argument).
    public class JobSettings
    {
        public string RepoUrl { get; set; } = null; //https://dev.azure.com/ORG/PROJECT/_git/REPO, Azure DevOps clone URL
        public string Branch { get; set; } = null; //"origin/staging"
        public string SharedRoot { get; set; } = null; // @"\\server\share\Jobs", shared by all jobbers
        public string GekkosRoot { get; set; } = null; //@"\\server\share\Gekkos", contains [3.3.5-2026-10-26] etc.
        public string GekkoExeName { get; set; } = null; //Gekko.exe
        public string ConfigFileName { get; set; } = null; //config.gcm, in the root of the snapshot
        public string LocalDir { get; set; } = null; //@"%LOCALAPPDATA%\Jobs", this user's git clone and log
        public int? MaxHistory { get; set; } = null; //30, merge commits back to consider
        public int? PollMinutes { get; set; } = null; //2
        public int? JobTimeoutMinutes { get; set; } = null; //123

        [YamlIgnore] public string RepoDir { get { return Path.Combine(LocalDir, "repo"); } }
        [YamlIgnore] public string StatusPage { get { return Path.Combine(SharedRoot, "status.html"); } }
        [YamlIgnore] public string SourceFile { get; private set; } = "";     // the yaml file actually used

        public static string DefaultFile
        {
            get { return Path.Combine(AppContext.BaseDirectory, "Jobs.yaml"); }
        }

        /// <summary>Reads the yaml file. Keys are the property names above (same spelling and case);
        /// a key not listed there is an error. Missing keys keep their defaults. %VARS% are expanded.</summary>
        public static JobSettings Load(string file)
        {
            if (!File.Exists(file)) throw new FileNotFoundException("Settings file not found: " + file);

            IDeserializer deserializer = new DeserializerBuilder().Build();
            JobSettings s;
            try
            {
                using (var reader = new StreamReader(file, Encoding.UTF8))
                    s = deserializer.Deserialize<JobSettings>(reader) ?? new JobSettings();   // empty file -> defaults
            }
            catch (YamlDotNet.Core.YamlException e)
            {
                string inner = e.InnerException != null ? " " + e.InnerException.Message : "";
                throw new Exception("Error in " + file + " at line " + e.Start.Line + ": " + e.Message + inner);
            }

            s.SourceFile = file;
            s.SharedRoot = Environment.ExpandEnvironmentVariables(s.SharedRoot);
            s.GekkosRoot = Environment.ExpandEnvironmentVariables(s.GekkosRoot);
            s.LocalDir = Environment.ExpandEnvironmentVariables(s.LocalDir);
            return s;
        }
    }

    // =====================================================================
    // One job = one merge commit
    // =====================================================================

    public class JobInfo
    {
        public string Sha = "", Name = "", Status = "", Subject = "", GekkoFolder = "", Jobber = "", Message = "";
        public DateTime Started;
        public DateTime? Finished;

        public JobInfo Copy() { return (JobInfo)MemberwiseClone(); }

        const string TimeFmt = "yyyy-MM-dd HH:mm:ss";
        public static string Fmt(DateTime d) { return d.ToString(TimeFmt, CultureInfo.InvariantCulture); }
        static DateTime ParseTime(string x) { return DateTime.ParseExact(x, TimeFmt, CultureInfo.InvariantCulture); }
        static string Clean(string x) { return (x ?? "").Replace(';', ',').Replace('\r', ' ').Replace('\n', ' '); }

        public const string CsvHeader = "sha;name;status;started;finished;pr;gekko;jobber;message";

        public string ToLine()
        {
            return string.Join(";", Clean(Sha), Clean(Name), Clean(Status), Fmt(Started),
                Finished.HasValue ? Fmt(Finished.Value) : "",
                Clean(Subject), Clean(GekkoFolder), Clean(Jobber), Clean(Message));
        }

        public static JobInfo? FromLine(string line)
        {
            string[] f = line.Split(';');
            if (f.Length < 9) return null;
            return new JobInfo
            {
                Sha = f[0], Name = f[1], Status = f[2],
                Started = ParseTime(f[3]),
                Finished = f[4] == "" ? (DateTime?)null : ParseTime(f[4]),
                Subject = f[5], GekkoFolder = f[6], Jobber = f[7], Message = f[8]
            };
        }
    }

    // =====================================================================
    // The watcher ("jobber"): finds merged PRs, claims one, runs Gekko, reports
    // =====================================================================

    public sealed class Watcher
    {
        public static readonly string Me =
            Environment.MachineName + "/" + Environment.UserName + "/pid " + Process.GetCurrentProcess().Id;

        readonly JobSettings s;
        readonly CancellationTokenSource cts = new CancellationTokenSource();
        readonly string gitMutexName;
        Thread? thread;

        public event Action<string>? StatusChanged;
        public event Action<JobInfo>? JobChanged;
        public event Action<JobInfo>? JobFinished;
        public event Action<string>? LogLine;
        public event Action? Stopped;

        public bool IsRunningJob { get; private set; }

        public Watcher(JobSettings settings)
        {
            s = settings;
            // Serializes git commands between Jobs.exe instances on this PC that share the same local clone.
            gitMutexName = @"Local\Jobs.git." + s.RepoDir.ToLowerInvariant().Replace('\\', '_').Replace(':', '_');
        }

        string StateDir { get { return Path.Combine(s.SharedRoot, "state"); } }
        string CsvFile { get { return Path.Combine(s.SharedRoot, "jobs.csv"); } }
        string CssFile { get { return Path.Combine(s.SharedRoot, "status.css"); } }
        string LockFile { get { return Path.Combine(StateDir, "status.lock"); } }
        string LogFile { get { return Path.Combine(s.LocalDir, "jobs.log"); } }
        string ClaimPath(string sha) { return Path.Combine(StateDir, sha + ".claim"); }
        string RecordPath(string sha) { return Path.Combine(StateDir, sha + ".job"); }
        string SkipPath(string sha) { return Path.Combine(StateDir, sha + ".skip"); }

        public void Start()
        {
            thread = new Thread(Loop) { IsBackground = true, Name = "Jobs watcher" };
            thread.Start();
        }

        public void Stop() { cts.Cancel(); }

        public void Wait(TimeSpan timeout) { if (thread != null) thread.Join(timeout); }

        void Loop()
        {
            CancellationToken token = cts.Token;
            try
            {
                Directory.CreateDirectory(s.LocalDir);
                Directory.CreateDirectory(StateDir);
                CopyCssIfMissing();
                EnsureClone();
                Log("Jobbing as " + Me + " on " + s.Branch);

                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        Status("Checking " + s.Branch + " ...");
                        Commit? next = FindAndClaimNewestPending();
                        if (next != null)
                        {
                            RunJob(next);
                            continue;     // look again at once: newer merges first, then trickle down
                        }
                        UpdateStatusFiles();  // also shows jobs of jobbers that died as failed
                    }
                    catch (Exception e) { Log("Error: " + e.Message); }

                    if (token.IsCancellationRequested) break;
                    Status("Idle, next check at " + DateTime.Now.AddMinutes(s.PollMinutes.Value).ToString("HH:mm"));
                    token.WaitHandle.WaitOne(TimeSpan.FromMinutes(s.PollMinutes.Value));
                }
            }
            catch (Exception e) { Log("Stopped by error: " + e.Message); }
            finally
            {
                Log("Stopped jobbing");
                var a = Stopped;
                if (a != null) a();
            }
        }

        // ---------------- finding and claiming work ----------------

        class Commit { public string Sha = "", Subject = ""; public DateTime Time; public FileStream Claim = null!; }

        Commit? FindAndClaimNewestPending()
        {
            Git("fetch --quiet origin");

            // One line per completed PR (merge commit) on staging, newest first.
            string log = Git("log --first-parent --merges -n " + s.MaxHistory + " --format=%H%x09%ct%x09%s " + s.Branch);

            foreach (string raw in log.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = raw.TrimEnd('\r').Split(new[] { '\t' }, 3);
                string sha = parts[0];

                if (File.Exists(SkipPath(sha))) continue;
                if (File.Exists(ClaimPath(sha))) continue;               // another jobber is on it
                if (File.Exists(RecordPath(sha)))
                {
                    JobInfo? r = ReadRecord(RecordPath(sha));
                    if (r == null) continue;                              // being written right now
                    if (r.Status != "running") continue;                  // done (ok or failed)
                    // "running" but nobody holds the claim: that jobber died, so the job is free again
                }

                // Files changed by this PR compared with staging before the merge.
                // --no-renames: a renamed file shows as deleted + added, so both names are checked.
                string changed = Git("diff --name-only --no-renames " + sha + "^1 " + sha);
                bool hasGcm = changed.Split('\n')
                    .Any(f => f.Trim().EndsWith(".gcm", StringComparison.OrdinalIgnoreCase));
                if (!hasGcm)
                {
                    CreateEmptyFile(SkipPath(sha));
                    continue;
                }

                FileStream? claim = TryClaim(sha);
                if (claim == null) continue;                              // someone was quicker

                return new Commit
                {
                    Sha = sha,
                    Time = DateTimeOffset.FromUnixTimeSeconds(long.Parse(parts[1])).LocalDateTime,
                    Subject = parts.Length > 2 ? parts[2] : "",
                    Claim = claim
                };
            }
            return null;
        }

        // The claim is a file created with CreateNew (atomic, also on network drives: only one jobber can
        // succeed) and kept open with DeleteOnClose. Windows deletes it when the stream is closed, when
        // Jobs.exe exits or crashes, and (after the network session times out) when the PC dies.
        FileStream? TryClaim(string sha)
        {
            string path = ClaimPath(sha);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var fs = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read,
                                            4096, FileOptions.DeleteOnClose);
                    byte[] b = Encoding.UTF8.GetBytes(Me + ";" + JobInfo.Fmt(DateTime.Now));
                    fs.Write(b, 0, b.Length);
                    fs.Flush(true);
                    return fs;
                }
                catch (IOException)
                {
                    // Exists. If nobody holds it open (should not happen, but e.g. copied there), deleting
                    // works and we try once more. If someone holds it, the delete fails: not ours.
                    try { File.Delete(path); }
                    catch (Exception) { return null; }
                }
            }
            return null;
        }

        // ---------------- running a job ----------------

        void RunJob(Commit c)
        {
            using (c.Claim)
            {
                var job = new JobInfo
                {
                    Sha = c.Sha,
                    Name = c.Time.ToString("yyyyMMddHHmm") + "_" + c.Sha.Substring(0, 8),
                    Status = "running",
                    Subject = c.Subject,
                    Jobber = Me,
                    Started = DateTime.Now
                };
                string folder = Path.Combine(s.SharedRoot, job.Name);

                IsRunningJob = true;
                WriteRecord(job);
                UpdateStatusFiles();
                Status("Running " + job.Name);
                Raise(JobChanged, job);
                Log("Running " + job.Name + "  " + c.Subject);

                bool cancelled = false;
                try
                {
                    ExtractSnapshot(c.Sha, folder);
                    // If the .gcm programs need Dlink data files, restore them into 'folder' here.

                    GekkoBuild? required = GekkoLocator.ReadRequirement(Path.Combine(folder, s.ConfigFileName));
                    GekkoBuild build = GekkoLocator.FindFirstGoodEnough(required, s.GekkosRoot);
                    job.GekkoFolder = Path.GetFileName(build.Path);
                    WriteRecord(job);
                    Raise(JobChanged, job);
                    Log("Gekko: " + build.Path + (required == null
                        ? "  (no 'gekko version' line, using newest)"
                        : "  (needs >= " + required + ")"));

                    string exe = Path.Combine(build.Path, s.GekkoExeName);
                    if (!File.Exists(exe)) throw new FileNotFoundException("Not found: " + exe);

                    int exitCode = RunGekko(exe, folder);
                    job.Status = exitCode == 0 ? "ok" : "failed";
                    job.Message = "exit code " + exitCode;
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    job.Status = "cancelled";
                    job.Message = "stopped by user";
                }
                catch (Exception e)
                {
                    job.Status = "failed";
                    job.Message = e.Message;
                }
                finally
                {
                    job.Finished = DateTime.Now;
                    try
                    {
                        if (cancelled) File.Delete(RecordPath(job.Sha));   // free again for any jobber
                        else WriteRecord(job);
                        UpdateStatusFiles();
                    }
                    catch (Exception e) { Log("Could not save result: " + e.Message); }
                    IsRunningJob = false;
                    Raise(JobFinished, job);
                    Log(job.Name + ": " + job.Status + " (" + job.Message + ")");
                }
            } // claim closed -> claim file deleted
        }

        // The merge commit's files, without any .git folder.
        void ExtractSnapshot(string sha, string folder)
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);   // left by a jobber that died
            string zip = Path.Combine(s.LocalDir, "snapshot_" + Process.GetCurrentProcess().Id + ".zip");
            if (File.Exists(zip)) File.Delete(zip);
            Git("archive --format=zip -o \"" + zip + "\" " + sha);
            ZipFile.ExtractToDirectory(zip, folder);
            File.Delete(zip);
        }

        int RunGekko(string exe, string folder)
        {
            // Everything Gekko starts goes into this job object; closing it (also if Jobs.exe crashes)
            // kills the whole tree. Only this run's processes are affected, never other jobbers' Gekkos.
            using (var job = new KillOnCloseJob())
            {
                var psi = new ProcessStartInfo(exe, "\"" + folder + "\"")
                {
                    WorkingDirectory = folder,
                    UseShellExecute = false
                };
                using (Process p = Process.Start(psi) ?? throw new Exception("Could not start " + exe))
                {
                    job.Add(p);
                    DateTime deadline = DateTime.Now.AddMinutes(s.JobTimeoutMinutes.Value);
                    while (!p.WaitForExit(1000))
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        if (DateTime.Now > deadline)
                            throw new TimeoutException("Gekko did not finish within " + s.JobTimeoutMinutes + " min");
                    }
                    return p.ExitCode;
                }
            }
        }

        // ---------------- git (local clone) ----------------

        void EnsureClone()
        {
            WithGitLock(() =>
            {
                if (Directory.Exists(Path.Combine(s.RepoDir, ".git"))) return "";
                Status("Cloning " + s.RepoUrl + " ...");
                Log("Cloning into " + s.RepoDir);
                return RunGit("clone --no-checkout \"" + s.RepoUrl + "\" \"" + s.RepoDir + "\"", s.LocalDir);
            });
        }

        string Git(string args) { return WithGitLock(() => RunGit(args, s.RepoDir)); }

        T WithGitLock<T>(Func<T> f)
        {
            using (var m = new Mutex(false, gitMutexName))
            {
                bool owned;
                try { owned = m.WaitOne(TimeSpan.FromMinutes(10)); }
                catch (AbandonedMutexException) { owned = true; }   // previous owner crashed; we own it now
                if (!owned) throw new TimeoutException("Another Jobs.exe on this PC held the git lock for 10 min");
                try { return f(); }
                finally { m.ReleaseMutex(); }
            }
        }

        static string RunGit(string args, string workDir)
        {
            var psi = new ProcessStartInfo("git", "-c core.quotePath=false " + args)
            {
                WorkingDirectory = workDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";   // fail instead of hanging on a login prompt

            using (Process p = Process.Start(psi) ?? throw new Exception("Could not start git"))
            {
                var err = p.StandardError.ReadToEndAsync();
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0) throw new Exception("git " + args + " failed: " + err.Result.Trim());
                return output;
            }
        }

        // ---------------- shared state files ----------------

        void WriteRecord(JobInfo job) { WriteAtomic(RecordPath(job.Sha), job.ToLine(), Encoding.UTF8); }

        static JobInfo? ReadRecord(string path)
        {
            try { return JobInfo.FromLine(File.ReadAllText(path, Encoding.UTF8).Trim()); }
            catch (Exception) { return null; }   // missing, or being replaced right now
        }

        static void CreateEmptyFile(string path)
        {
            try { using (new FileStream(path, FileMode.CreateNew)) { } }
            catch (IOException) { /* another jobber made it already */ }
        }

        // Write to a temp file, then swap it in, so readers never see a half-written file.
        static void WriteAtomic(string path, string text, Encoding enc)
        {
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(tmp, text, enc);
            try
            {
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            catch (Exception)
            {
                // e.g. a browser has the file open right now: fall back to overwriting
                try { File.Copy(tmp, path, true); }
                finally { try { File.Delete(tmp); } catch { } }
            }
        }

        // Exclusive lock file; DeleteOnClose means a crashed holder can never leave it behind.
        static FileStream? AcquireLock(string path, TimeSpan wait)
        {
            DateTime until = DateTime.Now + wait;
            while (true)
            {
                try
                {
                    return new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                                          1, FileOptions.DeleteOnClose);
                }
                catch (IOException)
                {
                    if (DateTime.Now > until) return null;
                    Thread.Sleep(300);
                }
            }
        }

        // Rebuilds jobs.csv and status.html from all state\*.job files, under the status lock.
        void UpdateStatusFiles()
        {
            using (FileStream? lk = AcquireLock(LockFile, TimeSpan.FromSeconds(30)))
            {
                if (lk == null) { Log("Status files busy; skipped update"); return; }

                var list = new List<JobInfo>();
                foreach (string file in Directory.GetFiles(StateDir, "*.job"))
                {
                    JobInfo? r = ReadRecord(file);
                    if (r == null) continue;
                    if (r.Status == "running" && !File.Exists(ClaimPath(r.Sha)))
                    {
                        r.Status = "failed";
                        r.Message = "jobber stopped during the job (will be run again)";
                    }
                    list.Add(r);
                }
                list = list.OrderByDescending(r => r.Started).ToList();

                var csv = new StringBuilder();
                csv.AppendLine(JobInfo.CsvHeader);
                foreach (JobInfo r in list) csv.AppendLine(r.ToLine());
                WriteAtomic(CsvFile, csv.ToString(), Encoding.UTF8);   // UTF-8 with BOM, so Excel shows æøå

                WriteAtomic(s.StatusPage, BuildHtml(list), Encoding.UTF8);
            }
        }

        static string BuildHtml(List<JobInfo> list)
        {
            Func<string, string> h = x => WebUtility.HtmlEncode(x);
            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html>");
            sb.AppendLine("<html><head><meta charset=\"utf-8\">");
            sb.AppendLine("<meta http-equiv=\"refresh\" content=\"30\">");
            sb.AppendLine("<title>Gekko staging jobs</title>");
            sb.AppendLine("<link rel=\"stylesheet\" href=\"status.css\">");
            sb.AppendLine("</head><body>");
            sb.AppendLine("<h2>Gekko jobs on staging</h2>");
            sb.AppendLine("<p class=\"updated\">Updated " + JobInfo.Fmt(DateTime.Now) + "</p>");
            sb.AppendLine("<div id=\"table\"><table>");
            sb.AppendLine("<tr><th></th><th>Job</th><th>Status</th><th>Started</th><th>Minutes</th><th>PR</th><th>Gekko</th><th>Jobber</th><th>Details</th></tr>");
            foreach (JobInfo e in list)
            {
                string minutes = e.Finished.HasValue
                    ? (e.Finished.Value - e.Started).TotalMinutes.ToString("0.0", CultureInfo.InvariantCulture) : "";
                sb.AppendLine("<tr>"
                    + "<td><span class=\"dot " + h(e.Status) + "\"></span></td>"
                    + "<td class=\"name\">" + h(e.Name) + "</td>"
                    + "<td>" + h(e.Status) + "</td>"
                    + "<td>" + JobInfo.Fmt(e.Started) + "</td>"
                    + "<td class=\"num\">" + minutes + "</td>"
                    + "<td>" + h(e.Subject) + "</td>"
                    + "<td class=\"name\">" + h(e.GekkoFolder) + "</td>"
                    + "<td>" + h(e.Jobber) + "</td>"
                    + "<td>" + h(e.Message) + "</td>"
                    + "</tr>");
            }
            sb.AppendLine("</table></div>");
            sb.AppendLine("</body></html>");
            return sb.ToString();
        }

        // status.css ships next to Jobs.exe and is copied to SharedRoot only if missing there,
        // so edits to the shared copy are kept. Delete the shared copy to get the shipped one again.
        void CopyCssIfMissing()
        {
            string shipped = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "status.css");
            if (!File.Exists(shipped) || File.Exists(CssFile)) return;
            try { File.Copy(shipped, CssFile, false); }
            catch (IOException) { /* another jobber copied it just now */ }
        }

        // ---------------- reporting ----------------

        void Status(string text) { var a = StatusChanged; if (a != null) a(text); }

        void Raise(Action<JobInfo>? ev, JobInfo job) { if (ev != null) ev(job.Copy()); }

        void Log(string msg)
        {
            string line = JobInfo.Fmt(DateTime.Now) + "  " + msg;
            try { File.AppendAllText(LogFile, line + Environment.NewLine); } catch { }
            var a = LogLine;
            if (a != null) a(line);
        }
    }

    // =====================================================================
    // Choosing the Gekko build
    // =====================================================================

    /// <summary>A Gekko version + build date (+ "a", "b"... for later builds on the same date).</summary>
    public sealed class GekkoBuild : IComparable<GekkoBuild>
    {
        public Version Version = new Version();
        public DateTime Date;
        public string Suffix = "";
        public string Path = "";         // folder, for builds found on disk

        public int CompareTo(GekkoBuild? o)
        {
            if (o == null) return 1;
            int c = Version.CompareTo(o.Version);
            if (c != 0) return c;
            c = Date.CompareTo(o.Date);
            if (c != 0) return c;
            return string.Compare(Suffix, o.Suffix, StringComparison.OrdinalIgnoreCase);   // "" < "a" < "b"
        }

        public override string ToString()
        {
            return Version.ToString(3) + (Date == DateTime.MinValue ? "" : " " + Date.ToString("yyyy-MM-dd") + Suffix);
        }
    }

    public static class GekkoLocator
    {
        // gekko version >= '3.3.5' 2026m10d26;     (the date part is optional)
        static readonly Regex ConfigLine = new Regex(
            @"^gekko\s+version\s*(>=)?\s*'(?<ver>\d+(\.\d+)*)'(\s*(?<y>\d{4})m(?<m>\d{1,2})d(?<d>\d{1,2}))?",
            RegexOptions.IgnoreCase);

        // [3.3.5-2026-09-01a]     (brackets and suffix optional)
        static readonly Regex FolderName = new Regex(
            @"^\[?(?<ver>\d+(\.\d+)*)-(?<y>\d{4})-(?<m>\d{1,2})-(?<d>\d{1,2})(?<suf>[a-z]*)\]?$",
            RegexOptions.IgnoreCase);

        /// <summary>The requirement from the first 'gekko version' line, or null if there is none.</summary>
        public static GekkoBuild? ReadRequirement(string configFile)
        {
            if (!File.Exists(configFile)) throw new FileNotFoundException("Missing " + configFile);
            foreach (string raw in File.ReadAllLines(configFile))
            {
                string line = raw;
                int comment = line.IndexOf("//");
                if (comment >= 0) line = line.Substring(0, comment);

                Match m = ConfigLine.Match(line.Trim());
                if (!m.Success) continue;
                return new GekkoBuild
                {
                    Version = ParseVersion(m.Groups["ver"].Value),
                    Date = m.Groups["y"].Success
                        ? new DateTime(int.Parse(m.Groups["y"].Value), int.Parse(m.Groups["m"].Value), int.Parse(m.Groups["d"].Value))
                        : DateTime.MinValue
                };
            }
            return null;
        }

        /// <summary>All Gekko folders under root with a parseable name, oldest first.</summary>
        public static List<GekkoBuild> ListBuilds(string root)
        {
            var list = new List<GekkoBuild>();
            foreach (string dir in Directory.GetDirectories(root))
            {
                Match m = FolderName.Match(System.IO.Path.GetFileName(dir));
                if (!m.Success) continue;
                try
                {
                    list.Add(new GekkoBuild
                    {
                        Version = ParseVersion(m.Groups["ver"].Value),
                        Date = new DateTime(int.Parse(m.Groups["y"].Value), int.Parse(m.Groups["m"].Value), int.Parse(m.Groups["d"].Value)),
                        Suffix = m.Groups["suf"].Value,
                        Path = dir
                    });
                }
                catch (ArgumentOutOfRangeException) { /* impossible date in folder name: ignore */ }
            }
            list.Sort();
            return list;
        }

        /// <summary>The oldest build that satisfies the requirement (the newest build if there is no requirement).</summary>
        public static GekkoBuild FindFirstGoodEnough(GekkoBuild? required, string root)
        {
            List<GekkoBuild> builds = ListBuilds(root);
            if (builds.Count == 0) throw new Exception("No Gekko folders found in " + root);
            if (required == null) return builds[builds.Count - 1];

            GekkoBuild? hit = builds.FirstOrDefault(b => b.CompareTo(required) >= 0);
            if (hit == null)
                throw new Exception("No Gekko in " + root + " is >= " + required + " (newest is " + builds[builds.Count - 1] + ")");
            return hit;
        }

        // "3.3.5" -> 3.3.5.0, so that 3.3.5 and 3.3.5.0 compare as equal.
        static Version ParseVersion(string s)
        {
            int[] p = s.Split('.').Select(int.Parse).ToArray();
            int[] q = new int[4];
            for (int i = 0; i < Math.Min(4, p.Length); i++) q[i] = p[i];
            return new Version(q[0], q[1], q[2], q[3]);
        }
    }

    // =====================================================================
    // Killing a Gekko run with everything it started
    // =====================================================================

    // Windows job object with "kill on close": when it is disposed (or Jobs.exe dies),
    // Windows kills every process in it, including child processes Gekko started.
    sealed class KillOnCloseJob : IDisposable
    {
        IntPtr handle;

        public KillOnCloseJob()
        {
            handle = CreateJobObject(IntPtr.Zero, null);
            if (handle == IntPtr.Zero) throw new InvalidOperationException("CreateJobObject failed");
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformation, ref info,
                    (uint)Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION))))
                throw new InvalidOperationException("SetInformationJobObject failed");
        }

        public void Add(Process p)
        {
            if (!AssignProcessToJobObject(handle, p.Handle))
                throw new InvalidOperationException("AssignProcessToJobObject failed");
        }

        public void Dispose()
        {
            if (handle != IntPtr.Zero) { CloseHandle(handle); handle = IntPtr.Zero; }
        }

        const int JobObjectExtendedLimitInformation = 9;
        const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

        [StructLayout(LayoutKind.Sequential)]
        struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct IO_COUNTERS
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
            public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(IntPtr hJob, int infoType,
            ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpInfo, uint cbInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr hObject);
    }
}
