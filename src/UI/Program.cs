namespace ClarityForge.UI;

static class Program
{
    /// <summary>
    ///  The main entry point for the application.
    /// </summary>
    [STAThread]
    static void Main()
    {
        // crash forensics — without this, async-void/background exceptions
        // kill the process silently and we never see the stack
        string logPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ClarityForge", "crash.log");
        void Log(string kind, string text)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                File.AppendAllText(logPath,
                    $"\n===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} {kind} =====\n{text}\n");
            }
            catch { }
        }
        Application.ThreadException += (_, e) => Log("UI thread", e.Exception.ToString());
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log("unhandled", e.ExceptionObject?.ToString() ?? "(no exception object)");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log("unobserved task", e.Exception.ToString());
            e.SetObserved();
        };

        // To customize application configuration such as set high DPI settings or default font,
        // see https://aka.ms/applicationconfiguration.
        ApplicationConfiguration.Initialize();
        Application.Run(new Form1());
    }    
}