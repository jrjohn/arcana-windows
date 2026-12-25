using System.Runtime.InteropServices;
using Arcana.Data.Local;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Arcana.App.Services;

/// <summary>
/// Tells the user why the application could not start. Uses the Win32 message box because
/// no window (and so no XamlRoot for a ContentDialog) exists at that point.
/// </summary>
internal static class StartupFailureReporter
{
    private const uint IconError = 0x00000010;

    public static void Report(Exception exception)
    {
        // Services is still null when building the container is what failed.
        App.Services?.GetService<ILoggerFactory>()?
            .CreateLogger(typeof(StartupFailureReporter))
            .LogCritical(exception, "Application start-up failed");

        var message = exception is DatabaseInitializationException
            ? exception.Message
            : $"Arcana could not start.\n\n{exception.Message}";

        _ = MessageBoxW(IntPtr.Zero, message, "Arcana", IconError);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
}
