using System.Text;
using System.Text.Json;
using HizliBaglan.Client.Config;
using HizliBaglan.Client.Service;
using HizliBaglan.Client.SystemIntegration;
using HizliBaglan.Client.UI;
using HizliBaglan.Core.Packaging;

namespace HizliBaglan.Client;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (HasFlag(args, "--check-config"))
        {
            EmbeddedConfigTrailer.TryReadFromFile(Environment.ProcessPath ?? string.Empty, out var embedded);
            var payload = new
            {
                HasEmbeddedConfig = embedded is not null,
                ServerUrl = embedded?.ServerUrl ?? string.Empty,
                UpdateManifestUrl = embedded?.UpdateManifestUrl,
                CompanyName = embedded?.CompanyName
            };
            Console.WriteLine(JsonSerializer.Serialize(payload));
            return 0;
        }

        if (HasFlag(args, "--service"))
        {
            WindowsServiceHost.Run();
            return 0;
        }

        if (HasFlag(args, "--install"))
            return HandleInstallCommand(args);

        if (HasFlag(args, "--uninstall"))
            return HandleUninstallCommand(args);

        bool isSystemAgent = HasFlag(args, "--system-agent");
        bool isTray = isSystemAgent || HasFlag(args, "--tray");

        using var guard = new SessionSingleInstance();
        if (!guard.IsPrimaryInstance)
            return 0;

        ApplicationConfiguration.Initialize();
        var form = new ClientMainForm(startMinimized: isTray, isSystemAgent: isSystemAgent);
        guard.StartActivationListener(form.BringToFrontFromTray);
        Application.Run(form);
        return 0;
    }

    private static int HandleInstallCommand(string[] args)
    {
        bool silent = HasFlag(args, "--silent");
        string sourceExe = GetOptionValue(args, "--source") ?? (Environment.ProcessPath ?? string.Empty);
        string sourceConfig = GetOptionValue(args, "--source-config") ?? ClientConfig.ActiveConfigPath(useMachineScope: false);

        if (!ClientInstaller.IsRunningAsAdministrator())
        {
            var sb = new StringBuilder("--install");
            if (!string.IsNullOrWhiteSpace(sourceExe))
                sb.Append($" --source \"{sourceExe}\"");
            if (!string.IsNullOrWhiteSpace(sourceConfig))
                sb.Append($" --source-config \"{sourceConfig}\"");
            if (silent)
                sb.Append(" --silent");

            bool started = ClientInstaller.RelaunchElevated(sb.ToString());
            if (!started && !silent)
            {
                MessageBox.Show(
                    "Kurulum için yönetici izni gereklidir.",
                    "AtoRemoteSupport — Kurulum",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
            return started ? 0 : 1;
        }

        var (ok, message) = ClientInstaller.Install(sourceExe, sourceConfig);
        if (!silent)
        {
            MessageBox.Show(
                message,
                "AtoRemoteSupport — Kurulum",
                MessageBoxButtons.OK,
                ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
        }
        return ok ? 0 : 1;
    }

    private static int HandleUninstallCommand(string[] args)
    {
        bool silent = HasFlag(args, "--silent");

        if (!ClientInstaller.IsRunningAsAdministrator())
        {
            bool started = ClientInstaller.RelaunchElevated(silent ? "--uninstall --silent" : "--uninstall");
            if (!started && !silent)
            {
                MessageBox.Show(
                    "Kaldırma işlemi için yönetici izni gereklidir.",
                    "AtoRemoteSupport — Kaldırma",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
            return started ? 0 : 1;
        }

        var (ok, message) = ClientInstaller.Uninstall();
        if (!silent)
        {
            MessageBox.Show(
                message,
                "AtoRemoteSupport — Kaldırma",
                MessageBoxButtons.OK,
                ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
        }
        return ok ? 0 : 1;
    }

    private static bool HasFlag(string[] args, string flag) =>
        args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));

    private static string? GetOptionValue(string[] args, string option)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], option, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }
}
