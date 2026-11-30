namespace PrintConnect.WinForms
{
    internal static class Program
    {
        private static bool showingError;

        /// <summary>
        ///  The main entry point for the application.
        /// </summary>
        [STAThread]
        static void Main()
        {
            // Phase 9: an unexpected error in a button or page (for example the API stopping mid-session)
            // shows a message and keeps the app open instead of terminating it.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) => ShowUnexpectedError(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception ex) ShowUnexpectedError(ex); };
            TaskScheduler.UnobservedTaskException += (_, e) => e.SetObserved();

            // To customize application configuration such as set high DPI settings or default font,
            // see https://aka.ms/applicationconfiguration.
            ApplicationConfiguration.Initialize();
            Application.Run(new LoginForm());
        }

        private static void ShowUnexpectedError(Exception ex)
        {
            if (showingError) return;   // one dialog at a time if several actions fail together
            showingError = true;
            try
            {
                MessageBox.Show(ApiClient.Describe(ex) + "\n\nThe action was not completed. You can try it again; other screens are not affected.",
                    "PC Store CRM", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { showingError = false; }
        }
    }
}
