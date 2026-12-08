using System;
using System.Threading;
using System.Windows;

namespace HakimiPet
{
    public static class Program
    {
        private static Mutex _singleInstanceMutex;

        [STAThread]
        public static void Main(string[] args)
        {
            bool createdNew;
            _singleInstanceMutex = new Mutex(true, "Local\\AntigravityHakimiPetSingleInstance", out createdNew);
            if (!createdNew)
            {
                return;
            }

            string lsAddress = Environment.GetEnvironmentVariable("ANTIGRAVITY_LS_ADDRESS") ?? "";
            string csrfToken = Environment.GetEnvironmentVariable("ANTIGRAVITY_CSRF_TOKEN") ?? "";
            string conversationId = Environment.GetEnvironmentVariable("ANTIGRAVITY_CONVERSATION_ID") ?? "";

            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--ls-address") lsAddress = args[i + 1];
                else if (args[i] == "--csrf-token") csrfToken = args[i + 1];
                else if (args[i] == "--conversation-id") conversationId = args[i + 1];
            }

            try
            {
                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                MainWindow win = new MainWindow(lsAddress, csrfToken, conversationId);
                app.Run(win);
            }
            finally
            {
                if (_singleInstanceMutex != null)
                {
                    _singleInstanceMutex.ReleaseMutex();
                    _singleInstanceMutex.Dispose();
                }
            }
        }
    }
}
