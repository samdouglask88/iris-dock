using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Iris.Dock;

internal enum SystemPowerAction { Lock, Sleep, Restart, ShutDown }

internal static class SystemPower
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();

    internal static string Label(SystemPowerAction action) => action switch
    {
        SystemPowerAction.Lock => "bloquear o Windows",
        SystemPowerAction.Sleep => "suspender o Windows",
        SystemPowerAction.Restart => "reiniciar o Windows",
        SystemPowerAction.ShutDown => "desligar o Windows",
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    internal static void Run(SystemPowerAction action)
    {
        switch (action)
        {
            case SystemPowerAction.Lock:
                if (!LockWorkStation())
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                break;
            case SystemPowerAction.Sleep:
                if (!System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Suspend,
                        force: false, disableWakeEvent: false))
                    throw new InvalidOperationException("O Windows não aceitou o pedido de suspensão.");
                break;
            case SystemPowerAction.Restart:
            case SystemPowerAction.ShutDown:
                var arguments = action == SystemPowerAction.Restart ? "/r /t 0" : "/s /t 0";
                using (var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), arguments)
                       {
                           UseShellExecute = false,
                           CreateNoWindow = true,
                       }) ?? throw new InvalidOperationException("O comando de energia não iniciou."))
                {
                    if (!process.WaitForExit(5000) || process.ExitCode != 0)
                        throw new InvalidOperationException("O Windows não confirmou o comando de energia.");
                }
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action));
        }
    }
}
