using System;
using System.Windows.Forms;

namespace PhiScrubber
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
if (SelfTest.WantsConsole(args)) { Environment.Exit(SelfTest.Run(args)); return; }
#if NETFRAMEWORK
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
#else
            ApplicationConfiguration.Initialize();
#endif
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            // Never show exception details (they could contain pasted text). No log is written.
            Application.ThreadException += (s, e) => MessageBox.Show("Something went wrong. Nothing was saved. Please click Clear and try again.", "PHI Scrubber");
            AppDomain.CurrentDomain.UnhandledException += (s, e) => { };
            Application.Run(new MainForm());
        }
    }
}
