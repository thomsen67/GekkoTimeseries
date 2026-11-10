using System;
using System.Windows;
using System.Windows.Threading;

namespace Jobs
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        // Jobs.exe                          -> uses Jobs.yaml next to Jobs.exe
        // Jobs.exe \\server\share\Jobs.yaml -> uses that file
        void App_OnStartup(object sender, StartupEventArgs e)
        {
            string file = e.Args.Length > 0 ? e.Args[0] : JobSettings.DefaultFile;
            JobSettings settings;
            try
            {
                settings = JobSettings.Load(file);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Jobs: settings error", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
                return;
            }

            var window = new MainWindow(settings);
            MainWindow = window;
            window.Show();
        }

        void App_OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            MessageBox.Show(e.Exception.ToString(), "Jobs: unexpected error", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        }
    }
}
