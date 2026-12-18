using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;

namespace Ormyn
{
    public static class Program
    {
        internal static void LogCrash(string source, object error)
        {
            try
            {
                string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ormyn");
                Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder, "crash.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + source + "]\n" + error + "\n\n");
            }
            catch { }
        }

        [STAThread]
        public static void Main()
        {
            // earlier names of this app (DynamicIsland, Buddy, Natalya): close any old copy still running
            foreach (var oldName in new[] { "DynamicIsland", "Buddy", "Natalya" })
                foreach (var old in Process.GetProcessesByName(oldName))
                {
                    try { old.Kill(); old.WaitForExit(2000); } catch { }
                }

            using var mutex = new Mutex(true, "Ormyn.SingleInstance", out bool created);
            if (!created)
            {
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\OrmynDynamicIsland_c851h12345!App") { UseShellExecute = true });
                }
                catch { }
                return;
            }

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (_, e) => { e.Handled = true; LogCrash("WPF dispatcher", e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += (_, e) => LogCrash("AppDomain", e.ExceptionObject);
            var win = new IslandWindow();
            win.Show();
            app.Run();
        }
    }
}
