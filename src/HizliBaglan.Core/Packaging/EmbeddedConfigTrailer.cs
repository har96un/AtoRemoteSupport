using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HizliBaglan.Core.Packaging;

public sealed class EmbeddedClientConfig
{
    public string ServerUrl { get; set; } = string.Empty;
    public string? UpdateManifestUrl { get; set; }
    public string? CompanyName { get; set; }
}

/// <summary>
/// Reads, strips, and appends embedded client configuration trailers at the end of single-file executables,
/// and builds customer-ready QuickSupport ZIP packages.
/// Trailer layout: [UTF-8 JSON bytes][4B Int32 LE payloadLength][16B ASCII magic "ATOREMOTECFG0001"].
/// </summary>
public static class EmbeddedConfigTrailer
{
    public const int MaxPayloadBytes = 65536;
    private const int LengthFieldBytes = 4;
    private const int MagicLength = 16;
    private const int FooterSize = LengthFieldBytes + MagicLength;

    private static ReadOnlySpan<byte> MagicBytes => "ATOREMOTECFG0001"u8;

    private static readonly JsonSerializerOptions ReadJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions WriteCompactJsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly JsonSerializerOptions WriteIndentedJsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static bool TryReadFromFile(string exePath, out EmbeddedClientConfig? config)
    {
        config = null;
        if (string.IsNullOrWhiteSpace(exePath))
            return false;

        try
        {
            if (!File.Exists(exePath))
                return false;

            using var stream = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long fileLen = stream.Length;
            if (fileLen < FooterSize)
                return false;

            Span<byte> footer = stackalloc byte[FooterSize];
            stream.Seek(fileLen - FooterSize, SeekOrigin.Begin);
            if (!TryReadExact(stream, footer))
                return false;

            if (!TryParseFooter(footer, fileLen, out int payloadLength))
                return false;

            byte[] payload = new byte[payloadLength];
            stream.Seek(fileLen - FooterSize - payloadLength, SeekOrigin.Begin);
            if (!TryReadExact(stream, payload))
                return false;

            var parsed = JsonSerializer.Deserialize<EmbeddedClientConfig>(payload, ReadJsonOptions);
            if (parsed is null)
                return false;

            config = parsed;
            return true;
        }
        catch
        {
            config = null;
            return false;
        }
    }

    public static long GetBaseLengthWithoutTrailer(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek || !stream.CanRead)
            throw new ArgumentException("Stream must support seeking and reading.", nameof(stream));

        long originalPosition = stream.Position;
        try
        {
            long length = stream.Length;
            if (length < FooterSize)
                return length;

            Span<byte> footer = stackalloc byte[FooterSize];
            stream.Seek(length - FooterSize, SeekOrigin.Begin);
            if (!TryReadExact(stream, footer))
                return length;

            return TryParseFooter(footer, length, out int payloadLength)
                ? length - FooterSize - payloadLength
                : length;
        }
        finally
        {
            stream.Position = originalPosition;
        }
    }

    public static void StampExecutable(string sourceExePath, string outputExePath, EmbeddedClientConfig config)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceExePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputExePath);
        ArgumentNullException.ThrowIfNull(config);

        string sourceFull = Path.GetFullPath(sourceExePath);
        string outputFull = Path.GetFullPath(outputExePath);

        if (!File.Exists(sourceFull))
            throw new FileNotFoundException("Kaynak çalıştırılabilir dosya bulunamadı.", sourceFull);

        byte[] payloadBytes = JsonSerializer.SerializeToUtf8Bytes(config, WriteCompactJsonOptions);
        if (payloadBytes.Length == 0 || payloadBytes.Length > MaxPayloadBytes)
            throw new ArgumentException(
                $"Gömülü yapılandırma boyutu ({payloadBytes.Length} bayt) izin verilen sınırı ({MaxPayloadBytes} bayt) aşıyor.",
                nameof(config));

        string outputDir = Path.GetDirectoryName(outputFull) ?? Directory.GetCurrentDirectory();
        Directory.CreateDirectory(outputDir);

        string tempPath = Path.Combine(outputDir, $".{Path.GetFileName(outputFull)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var srcStream = new FileStream(sourceFull, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var dstStream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                long baseLength = GetBaseLengthWithoutTrailer(srcStream);
                srcStream.Seek(0, SeekOrigin.Begin);
                CopyExactBytes(srcStream, dstStream, baseLength);

                dstStream.Write(payloadBytes, 0, payloadBytes.Length);

                Span<byte> footer = stackalloc byte[FooterSize];
                BinaryPrimitives.WriteInt32LittleEndian(footer[..LengthFieldBytes], payloadBytes.Length);
                MagicBytes.CopyTo(footer[LengthFieldBytes..]);
                dstStream.Write(footer);
                dstStream.Flush();
            }

            File.Move(tempPath, outputFull, overwrite: true);
        }
        catch
        {
            TryDeleteFileSafe(tempPath);
            throw;
        }
    }

    public static void CreateCustomerZipPackage(string sourceExePath, string outputZipPath, EmbeddedClientConfig config)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceExePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputZipPath);
        ArgumentNullException.ThrowIfNull(config);

        string sourceFull = Path.GetFullPath(sourceExePath);
        string outputZipFull = Path.GetFullPath(outputZipPath);

        if (!File.Exists(sourceFull))
            throw new FileNotFoundException("Kaynak çalıştırılabilir dosya bulunamadı.", sourceFull);

        string outputDir = Path.GetDirectoryName(outputZipFull) ?? Directory.GetCurrentDirectory();
        Directory.CreateDirectory(outputDir);

        string tempStampedExePath = Path.Combine(outputDir, $".{Path.GetFileNameWithoutExtension(outputZipFull)}.{Guid.NewGuid():N}.exe.tmp");
        string tempZipPath = Path.Combine(outputDir, $".{Path.GetFileName(outputZipFull)}.{Guid.NewGuid():N}.zip.tmp");

        try
        {
            StampExecutable(sourceFull, tempStampedExePath, config);

            using (var zipStream = new FileStream(tempZipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: false))
            {
                archive.CreateEntryFromFile(tempStampedExePath, "AtoRemoteSupport.exe", CompressionLevel.Optimal);

                var serverJsonPayload = new Dictionary<string, string>
                {
                    ["ServerUrl"] = config.ServerUrl?.Trim() ?? string.Empty
                };
                if (!string.IsNullOrWhiteSpace(config.UpdateManifestUrl))
                    serverJsonPayload["UpdateManifestUrl"] = config.UpdateManifestUrl.Trim();

                byte[] serverJsonBytes = JsonSerializer.SerializeToUtf8Bytes(serverJsonPayload, WriteIndentedJsonOptions);
                WriteZipEntryBytes(archive, "server.json", serverJsonBytes);

                byte[] guideBytes = Encoding.UTF8.GetBytes(BuildTurkishUsageGuide(config));
                WriteZipEntryBytes(archive, "KULLANIM.txt", guideBytes);
            }

            File.Move(tempZipPath, outputZipFull, overwrite: true);
        }
        finally
        {
            TryDeleteFileSafe(tempStampedExePath);
            TryDeleteFileSafe(tempZipPath);
        }
    }

    private static bool TryParseFooter(ReadOnlySpan<byte> footer, long totalStreamLength, out int payloadLength)
    {
        payloadLength = 0;
        if (footer.Length != FooterSize)
            return false;

        if (!footer[LengthFieldBytes..].SequenceEqual(MagicBytes))
            return false;

        int len = BinaryPrimitives.ReadInt32LittleEndian(footer[..LengthFieldBytes]);
        if (len <= 0 || len > MaxPayloadBytes || len > totalStreamLength - FooterSize)
            return false;

        payloadLength = len;
        return true;
    }

    private static bool TryReadExact(Stream stream, Span<byte> buffer)
    {
        int totalRead = 0;
        while (totalRead < buffer.Length)
        {
            int read = stream.Read(buffer[totalRead..]);
            if (read <= 0)
                return false;
            totalRead += read;
        }
        return true;
    }

    private static void CopyExactBytes(Stream source, Stream destination, long byteCount)
    {
        byte[] buffer = new byte[81920];
        long remaining = byteCount;
        while (remaining > 0)
        {
            int toRead = (int)Math.Min(buffer.Length, remaining);
            int read = source.Read(buffer, 0, toRead);
            if (read <= 0)
                throw new EndOfStreamException("Kaynak dosya okunurken beklenmedik biçimde sonlandı.");

            destination.Write(buffer, 0, read);
            remaining -= read;
        }
    }

    private static void WriteZipEntryBytes(ZipArchive archive, string entryName, byte[] data)
    {
        ZipArchiveEntry entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using Stream entryStream = entry.Open();
        entryStream.Write(data, 0, data.Length);
    }

    private static string BuildTurkishUsageGuide(EmbeddedClientConfig config)
    {
        string companyLine = string.IsNullOrWhiteSpace(config.CompanyName)
            ? "AtoRemoteSupport - Hızlı Uzak Destek"
            : $"AtoRemoteSupport - {config.CompanyName.Trim()} Uzak Destek";

        var sb = new StringBuilder();
        sb.AppendLine(companyLine);
        sb.AppendLine(new string('=', companyLine.Length));
        sb.AppendLine();
        sb.AppendLine("1) Hızlı Kullanım (Kurulum Gerektirmez / QuickSupport):");
        sb.AppendLine("   - ZIP arşivindeki tüm dosyaları bir klasöre çıkarın veya doğrudan AtoRemoteSupport.exe dosyasına çift tıklayın.");
        sb.AppendLine("   - Sunucu bağlantı ayarları uygulamanın içine gömülüdür (ek olarak server.json da paketlenmiştir).");
        sb.AppendLine("   - Ekranda görünen Cihaz ID ve Şifre bilgisini destek ekibinizle paylaşın.");
        sb.AppendLine("   - Dilerseniz \"Servis Çağrısı Gönder\" butonunu kullanarak onay beklemeden hızlı destek talep edebilirsiniz.");
        sb.AppendLine();
        sb.AppendLine("2) İsteğe Bağlı Kalıcı Kurulum (UAC ve Kilit Ekranı Kontrolü İçin):");
        sb.AppendLine("   - Teknisyenin yönetici (UAC) pencerelerini ve Windows kilit ekranını da kontrol edebilmesi için");
        sb.AppendLine("     uygulama içindeki \"Bu Bilgisayara Kur (Servis + UAC)\" butonunu kullanabilirsiniz.");
        sb.AppendLine("   - Bu işlem yönetici izni ister; istemezseniz kurulum yapmadan QuickSupport olarak kullanmaya devam edebilirsiniz.");
        sb.AppendLine();
        return sb.ToString();
    }

    private static void TryDeleteFileSafe(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignore cleanup errors on temp files.
        }
    }
}
