using HizliBaglan.Client.UI;
using HizliBaglan.Core.Runtime;

namespace HizliBaglan.Client;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var guard = new SingleInstanceGuard("AtoRemoteSupport_Client");
        if (!guard.IsPrimaryInstance)
            return;

        ApplicationConfiguration.Initialize();
        var form = new ClientMainForm();
        guard.StartActivationListener(form.BringToFrontFromTray);
        Application.Run(form);
    }
}
