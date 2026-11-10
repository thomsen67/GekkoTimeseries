using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Jobs
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml: the "Jobs" window.
    /// </summary>
    public partial class MainWindow : Window
    {
        readonly JobSettings settings;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        Watcher? watcher;      // null when not jobbing
        JobInfo? current;      // the job being run, or null

        public MainWindow(JobSettings settings)
        {
            InitializeComponent();
            this.settings = settings;

            JobberText.Text = Watcher.Me;
            SettingsText.Text = settings.SourceFile;
            SharedText.Text = settings.SharedRoot;
            ClearJob();

            timer.Tick += (s, e) => UpdateElapsed();
            timer.Start();
        }

        // ---------------- buttons ----------------

        void StartButton_Click(object sender, RoutedEventArgs e)
        {
            if (watcher == null)
            {
                if (string.IsNullOrWhiteSpace(settings.RepoUrl))
                {
                    MessageBox.Show(this, "Set RepoUrl in " + settings.SourceFile, "Jobs");
                    return;
                }
                var w = new Watcher(settings);
                w.StatusChanged += t => Ui(() => StatusText.Text = t);
                w.LogLine += t => Ui(() => AddLog(t));
                w.JobChanged += j => Ui(() => ShowJob(j));
                w.JobFinished += j => Ui(() => FinishJob(j));
                w.Stopped += () => Ui(() => OnStopped(w));
                watcher = w;
                StartButton.Content = "Stop jobbing";
                w.Start();
            }
            else
            {
                if (watcher.IsRunningJob &&
                    !Confirm("A job is running. Stopping will kill it (another jobber can take it later). Stop anyway?"))
                    return;
                watcher.Stop();
                StartButton.Content = "Stopping...";
                StartButton.IsEnabled = false;
            }
        }

        void PageButton_Click(object sender, RoutedEventArgs e)
        {
            if (File.Exists(settings.StatusPage))
                Process.Start(new ProcessStartInfo(settings.StatusPage) { UseShellExecute = true });   // opens the browser
            else
                MessageBox.Show(this, "No status page yet: " + settings.StatusPage, "Jobs");
        }

        void Window_Closing(object? sender, CancelEventArgs e)
        {
            if (watcher == null) return;
            if (watcher.IsRunningJob &&
                !Confirm("A job is running. Closing will kill it (another jobber can take it later). Close anyway?"))
            {
                e.Cancel = true;
                return;
            }
            timer.Stop();
            watcher.Stop();
            watcher.Wait(TimeSpan.FromSeconds(5));   // let it record "cancelled" and release its claim
        }

        // ---------------- watcher events (always marshalled to the UI thread) ----------------

        void Ui(Action a) { Dispatcher.BeginInvoke(a); }

        void OnStopped(Watcher w)
        {
            if (watcher != w) return;
            watcher = null;
            current = null;
            ClearJob();
            StatusText.Text = "Not jobbing";
            StartButton.Content = "Start jobbing";
            StartButton.IsEnabled = true;
        }

        void ShowJob(JobInfo j)
        {
            current = j;
            JobText.Text = j.Name;
            PrText.Text = j.Subject;
            GekkoText.Text = j.GekkoFolder == "" ? "(finding...)" : j.GekkoFolder;
            StartedText.Text = j.Started.ToString("HH:mm:ss");
            SetDot("running");
            UpdateElapsed();
        }

        void FinishJob(JobInfo j)
        {
            current = null;
            ClearJob();
            double minutes = ((j.Finished ?? DateTime.Now) - j.Started).TotalMinutes;
            LastText.Text = "Last: " + j.Name + "  " + j.Status.ToUpper() + " after " +
                            minutes.ToString("0.0") + " min  (" + j.Message + ")";
            SetDot(j.Status);
        }

        // ---------------- helpers ----------------

        void ClearJob()
        {
            JobText.Text = PrText.Text = GekkoText.Text = StartedText.Text = ElapsedText.Text = "-";
        }

        void UpdateElapsed()
        {
            if (current == null) return;
            TimeSpan el = DateTime.Now - current.Started;
            ElapsedText.Text = (int)el.TotalMinutes + " min " + el.Seconds.ToString("00") + " s";
        }

        void AddLog(string line)
        {
            LogList.Items.Insert(0, line);                     // newest at the top
            while (LogList.Items.Count > 500) LogList.Items.RemoveAt(LogList.Items.Count - 1);
        }

        void SetDot(string status)
        {
            string key = status == "ok" ? "OkBrush"
                       : status == "failed" ? "FailedBrush"
                       : status == "running" ? "RunningBrush"
                       : "IdleBrush";
            Dot.Fill = (Brush)FindResource(key);
        }

        bool Confirm(string question)
        {
            return MessageBox.Show(this, question, "Jobs", MessageBoxButton.YesNo, MessageBoxImage.Warning)
                   == MessageBoxResult.Yes;
        }
    }
}
