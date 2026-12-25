using System.Text;
using System.Windows;

namespace WinPulse;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // Necesario para leer la salida de cmd/sc/powercfg en la página de códigos OEM (850 en español).
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        L.Load(); // antes de crear ventanas o escribir ningún texto
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write(L.T("Error inesperado: ") + args.Exception);
            MessageBox.Show(args.Exception.Message, "WinRaptor", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log.Error(L.T("Error fatal: ") + args.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, args) => { Log.Error(L.T("Error en segundo plano: ") + args.Exception.GetBaseException().Message); args.SetObserved(); };
        Log.Write(L.F("WinRaptor {0} iniciado · {1}", typeof(App).Assembly.GetName().Version?.ToString(3), Environment.OSVersion.VersionString));
        // Tras una actualización queda el ejecutable anterior como .old: se borra en segundo plano.
        Task.Run(Updater.CleanupOld);
        base.OnStartup(e);
    }
}
