using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.DeviceSupport;

internal sealed record AppleFirmwareUpdateInfo(
    string LatestVersion,
    string BuildId,
    string DownloadUrl,
    long FileSizeBytes,
    bool IsUpdateAvailable);

internal sealed record AppleFirmwareProgress(double? Percent, string Status);

internal static partial class AppleFirmwareService
{
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("RiseMediaPlayer-DeviceSupport/0.3");
        return client;
    }

    public static string? FindRestoreToolPath()
    {
        var asmDir = Path.GetDirectoryName(typeof(AppleFirmwareService).Assembly.Location);
        if (!string.IsNullOrEmpty(asmDir))
        {
            var local = Path.Combine(asmDir, "idevicerestore.exe");
            if (File.Exists(local)) return local;

            var rid = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.Arm64 => "win-arm64",
                Architecture.X64 => "win-x64",
                _ => null,
            };
            if (rid is not null)
            {
                var dev = Path.Combine(asmDir, "Native", rid, "idevicerestore.exe");
                if (File.Exists(dev)) return dev;
            }
        }
        return null;
    }

    public static async Task<AppleFirmwareUpdateInfo?> CheckForUpdateAsync(
        string productType,
        string currentVersion,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(productType))
            return null;

        var url = $"https://api.ipsw.me/v4/device/{Uri.EscapeDataString(productType.Trim())}?type=ipsw";
        using var resp = await Http.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            return null;

        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!doc.RootElement.TryGetProperty("firmwares", out var firmwares) || firmwares.ValueKind != JsonValueKind.Array)
            return null;

        Version? bestVer = null;
        string bestVerStr = string.Empty;
        string bestBuild = string.Empty;
        string bestUrl = string.Empty;
        long bestSize = 0;

        foreach (var fw in firmwares.EnumerateArray())
        {
            if (!fw.TryGetProperty("signed", out var signedEl) || signedEl.ValueKind != JsonValueKind.True)
                continue;

            var verStr = fw.TryGetProperty("version", out var vEl) ? vEl.GetString() ?? string.Empty : string.Empty;
            var parsed = ParseOsVersion(verStr);
            if (parsed is null) continue;

            if (bestVer is null || parsed > bestVer)
            {
                bestVer = parsed;
                bestVerStr = verStr;
                bestBuild = fw.TryGetProperty("buildid", out var bEl) ? bEl.GetString() ?? string.Empty : string.Empty;
                bestUrl = fw.TryGetProperty("url", out var uEl) ? uEl.GetString() ?? string.Empty : string.Empty;
                bestSize = fw.TryGetProperty("filesize", out var sEl) && sEl.TryGetInt64(out var sz) ? sz : 0;
            }
        }

        if (bestVer is null || string.IsNullOrWhiteSpace(bestUrl))
            return null;

        var currentParsed = ParseOsVersion(currentVersion);
        var updateAvailable = currentParsed is null || bestVer > currentParsed;
        return new AppleFirmwareUpdateInfo(bestVerStr, bestBuild, bestUrl, bestSize, updateAvailable);
    }

    public static async Task DownloadIpswAsync(
        string url,
        string destinationPath,
        IProgress<AppleFirmwareProgress>? progress,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        var tempPath = destinationPath + ".part";
        if (File.Exists(tempPath)) File.Delete(tempPath);

        try
        {
            await DownloadToFileAsync(url, tempPath, progress, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        catch
        {
            // Firmware runs to several gigabytes, and a stopped download is never resumed.
            TryDelete(tempPath);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next download of the same firmware deletes it.
            Debug.WriteLine($"Could not delete {path}: {ex.Message}");
        }
    }

    private static async Task DownloadToFileAsync(
        string url,
        string path,
        IProgress<AppleFirmwareProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        var totalBytes = resp.Content.Headers.ContentLength;
        await using var source = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var target = File.Create(path);
        var buffer = new byte[81920];
        long received = 0;
        int read;
        var lastReport = DateTime.UtcNow;

        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            received += read;

            var now = DateTime.UtcNow;
            if ((now - lastReport).TotalMilliseconds >= 150)
            {
                lastReport = now;
                var pct = totalBytes is > 0 ? Math.Clamp(received * 100.0 / totalBytes.Value, 0, 100) : (double?)null;
                var mb = received / (1024.0 * 1024.0);
                var status = totalBytes is > 0
                    ? $"Downloading firmware ({mb:F0} / {totalBytes.Value / (1024.0 * 1024.0):F0} MB)..."
                    : $"Downloading firmware ({mb:F0} MB)...";
                progress?.Report(new AppleFirmwareProgress(pct, status));
            }
        }
    }

    public static string? FindWinUsbDriverDir()
    {
        var asmDir = Path.GetDirectoryName(typeof(AppleFirmwareService).Assembly.Location);
        if (string.IsNullOrEmpty(asmDir)) return null;

        string[] candidates =
        [
            Path.GetFullPath(Path.Combine(asmDir, "..", "..", "winusb")),
            Path.Combine(asmDir, "Native", "winusb"),
            Path.Combine(asmDir, "winusb"),
        ];

        foreach (var dir in candidates)
        {
            if (File.Exists(Path.Combine(dir, "apple-recovery-winusb.inf")) &&
                File.Exists(Path.Combine(dir, "apple-recovery-winusb.cer")))
                return dir;
        }
        return null;
    }

    public static async Task<(bool Ok, string Message)> EnsureRecoveryWinUsbDriverAsync(
        IProgress<AppleFirmwareProgress>? progress,
        CancellationToken cancellationToken)
    {
        var driverDir = FindWinUsbDriverDir();
        if (driverDir is null)
            return (true, string.Empty);

        try
        {
            using var check = Process.Start(new ProcessStartInfo
            {
                FileName = "pnputil.exe",
                Arguments = "/enum-drivers",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            });
            if (check is not null)
            {
                var output = await check.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                await check.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                if (output.Contains("apple-recovery-winusb.inf", StringComparison.OrdinalIgnoreCase) ||
                    output.Contains("usbaapl", StringComparison.OrdinalIgnoreCase))
                    return (true, string.Empty);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Without an answer the driver is installed again, which does no harm.
            Debug.WriteLine($"Installed drivers could not be listed: {ex.Message}");
        }

        progress?.Report(new AppleFirmwareProgress(null, "Installing Recovery/DFU USB driver..."));

        var cerPath = Path.Combine(driverDir, "apple-recovery-winusb.cer").Replace("'", "''");
        var infPath = Path.Combine(driverDir, "apple-recovery-winusb.inf").Replace("'", "''");
        var script = $"Import-Certificate -FilePath '{cerPath}' -CertStoreLocation 'Cert:\\LocalMachine\\Root' | Out-Null; " +
                     $"Import-Certificate -FilePath '{cerPath}' -CertStoreLocation 'Cert:\\LocalMachine\\TrustedPublisher' | Out-Null; " +
                     $"& pnputil.exe /add-driver '{infPath}' /install";

        try
        {
            using var elevated = Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -Command \"{script}\"",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (elevated is null)
                return (false, "Failed to start Recovery/DFU USB driver installer.");

            await elevated.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return elevated.ExitCode == 0
                ? (true, string.Empty)
                : (false, $"Recovery/DFU USB driver installation failed (exit code {elevated.ExitCode}).");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "Administrator permission is required to install the Recovery/DFU USB driver.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (false, $"Recovery/DFU USB driver installation failed: {ex.Message}");
        }
    }

    public static async Task<(bool Success, string Message)> RunRestoreAsync(
        string? udid,
        string? ipswPath,
        bool eraseRestore,
        IProgress<AppleFirmwareProgress>? progress,
        CancellationToken cancellationToken)
    {
        var toolPath = FindRestoreToolPath();
        if (string.IsNullOrEmpty(toolPath))
            return (false, "idevicerestore.exe was not found in this extension package.");

        var (driverOk, driverMsg) = await EnsureRecoveryWinUsbDriverAsync(progress, cancellationToken).ConfigureAwait(false);
        if (!driverOk)
            return (false, driverMsg);

        var psi = new ProcessStartInfo
        {
            FileName = toolPath,
            WorkingDirectory = Path.GetDirectoryName(toolPath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        if (eraseRestore) psi.ArgumentList.Add("-e");
        if (!string.IsNullOrWhiteSpace(udid) && udid.Replace("-", "").Length >= 20)
        {
            psi.ArgumentList.Add("-u");
            psi.ArgumentList.Add(udid.Trim());
        }

        if (!string.IsNullOrWhiteSpace(ipswPath))
            psi.ArgumentList.Add(ipswPath);
        else
            psi.ArgumentList.Add("-l");

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        string lastLine = string.Empty;
        string lastError = string.Empty;

        void HandleLine(string? line, bool isError)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            var clean = line.Trim();
            lastLine = clean;
            if (isError || clean.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase))
                lastError = clean;

            double? pct = null;
            var m = PercentRegex().Match(clean);
            if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                pct = Math.Clamp(parsed, 0, 100);

            progress?.Report(new AppleFirmwareProgress(pct, clean));
        }

        process.OutputDataReceived += (_, e) => HandleLine(e.Data, isError: false);
        process.ErrorDataReceived += (_, e) => HandleLine(e.Data, isError: true);

        cancellationToken.ThrowIfCancellationRequested();
        if (!process.Start())
            return (false, "Failed to start idevicerestore.");

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            KillTree(process);
            throw;
        }

        if (process.ExitCode == 0)
            return (true, eraseRestore ? "Device restore completed." : "Device update completed.");

        var detail = !string.IsNullOrWhiteSpace(lastError) ? lastError : lastLine;
        if (detail.Contains("Unable to discover device mode", StringComparison.OrdinalIgnoreCase) ||
            detail.Contains("Unable to connect to device", StringComparison.OrdinalIgnoreCase) ||
            detail.Contains("irecv", StringComparison.OrdinalIgnoreCase))
        {
            return (false, $"{detail} (A Recovery/DFU WinUSB or Apple Mobile Device USB driver is required once the device enters Recovery/DFU mode.)");
        }

        return (false, string.IsNullOrWhiteSpace(detail) ? $"idevicerestore exited with code {process.ExitCode}." : detail);
    }

    private static void KillTree(Process process)
    {
        try { process.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
        {
            // It exited by itself first, or Windows refused to end one of its processes.
            Debug.WriteLine($"idevicerestore could not be stopped: {ex.Message}");
        }
    }

    private static Version? ParseOsVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var clean = raw.Trim();
        var space = clean.IndexOf(' ');
        if (space > 0) clean = clean[..space];
        if (!clean.Contains('.')) clean += ".0";
        return Version.TryParse(clean, out var ver) ? ver : null;
    }

    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*%")]
    private static partial Regex PercentRegex();
}
