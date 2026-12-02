using HizliBaglan.Core.Runtime;
using HizliBaglan.Technician.UI;

namespace HizliBaglan.Technician;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var guard = new SingleInstanceGuard("AtoRemoteSupport_Panel");
        if (!guard.IsPrimaryInstance)
            return;

        ApplicationConfiguration.Initialize();
        var form = new TechnicianMainForm();
        guard.StartActivationListener(form.BringToFrontSafely);
        Application.Run(form);
    }
}
