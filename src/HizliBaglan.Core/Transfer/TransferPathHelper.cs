using System.Globalization;

namespace HizliBaglan.Core.Transfer;

/// <summary>
/// Pure helper utilities for file transfer paths, cleanup, and speed formatting.
/// </summary>
public static class TransferPathHelper
{
    public static string GetUniqueFilePath(string desiredPath)
    {
        if (!File.Exists(desiredPath))
            return desiredPath;

        string dir = Path.GetDirectoryName(desiredPath) ?? "";
        string nameWithoutExt = Path.GetFileNameWithoutExtension(desiredPath);
        string ext = Path.GetExtension(desiredPath);

        int index = 1;
        while (true)
        {
            string candidate = Path.Combine(dir, $"{nameWithoutExt} ({index}){ext}");
            if (!File.Exists(candidate))
                return candidate;
            index++;
        }
    }

    public static void CleanupDirectorySafe(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
            return;

        try
        {
            if (!Directory.Exists(directoryPath))
                return;

            try
            {
                Directory.Delete(directoryPath, recursive: true);
                return;
            }
            catch
            {
                // Fall back to item-by-item cleanup if a file is locked or read-only.
            }

            try
            {
                foreach (string file in Directory.EnumerateFiles(directoryPath))
                {
                    try
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                        File.Delete(file);
                    }
                    catch
                    {
                        // Ignore locked or inaccessible files.
                    }
                }
            }
            catch
            {
                // Ignore enumeration errors.
            }

            try
            {
                foreach (string subDir in Directory.EnumerateDirectories(directoryPath))
                {
                    CleanupDirectorySafe(subDir);
                }
            }
            catch
            {
                // Ignore enumeration errors.
            }

            try
            {
                Directory.Delete(directoryPath, recursive: false);
            }
            catch
            {
                // Ignore if locked files/subdirs remain.
            }
        }
        catch
        {
            // Never throw from best-effort cleanup.
        }
    }

    public static int CleanupStaleSubdirectories(string parentDirectoryPath, TimeSpan maxAge, Func<DateTime>? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(parentDirectoryPath) || !Directory.Exists(parentDirectoryPath))
            return 0;

        DateTime now = (utcNow ?? (() => DateTime.UtcNow))();
        DateTime cutoff = maxAge >= (now - DateTime.MinValue) ? DateTime.MinValue : now - maxAge;

        string[] subDirs;
        try
        {
            subDirs = Directory.GetDirectories(parentDirectoryPath);
        }
        catch
        {
            return 0;
        }

        int deletedCount = 0;
        var enumOptions = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true
        };

        foreach (string subDir in subDirs)
        {
            try
            {
                DateTime newestWriteUtc = Directory.GetLastWriteTimeUtc(subDir);

                foreach (string file in Directory.EnumerateFiles(subDir, "*", enumOptions))
                {
                    try
                    {
                        DateTime fileWriteUtc = File.GetLastWriteTimeUtc(file);
                        if (fileWriteUtc > newestWriteUtc)
                            newestWriteUtc = fileWriteUtc;
                    }
                    catch
                    {
                        // Ignore locked or concurrently deleted files.
                    }
                }

                if (newestWriteUtc < cutoff)
                {
                    CleanupDirectorySafe(subDir);
                    if (!Directory.Exists(subDir))
                        deletedCount++;
                }
            }
            catch
            {
                // Never throw on locked/inaccessible subdirectories or files.
            }
        }

        return deletedCount;
    }

    public static string FormatTransferSpeed(double bytesPerSecond)
    {
        if (double.IsNaN(bytesPerSecond) || double.IsInfinity(bytesPerSecond) || bytesPerSecond < 0)
            bytesPerSecond = 0;

        if (bytesPerSecond < 1024)
            return string.Create(CultureInfo.InvariantCulture, $"{bytesPerSecond:F0} B/s");

        if (bytesPerSecond < 1024.0 * 1024)
            return string.Create(CultureInfo.InvariantCulture, $"{bytesPerSecond / 1024.0:F0} KB/s");

        if (bytesPerSecond < 1024.0 * 1024 * 1024)
            return string.Create(CultureInfo.InvariantCulture, $"{bytesPerSecond / (1024.0 * 1024):F1} MB/s");

        return string.Create(CultureInfo.InvariantCulture, $"{bytesPerSecond / (1024.0 * 1024 * 1024):F2} GB/s");
    }
}
