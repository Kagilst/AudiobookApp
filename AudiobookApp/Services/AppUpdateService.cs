using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AudiobookApp.Services
{
    /// <summary>
    /// Checks GitHub Releases for a newer Setup.exe and downloads/runs it.
    /// </summary>
    public static class AppUpdateService
    {
        private const string GitHubOwner = "Kagilst";
        private const string GitHubRepo = "AudiobookApp";
        private const string SetupAssetName = "AudiobookApp-Setup-x64.exe";
        private const string LatestApiUrl =
            $"https://api.github.com/repos/{GitHubOwner}/{GitHubRepo}/releases/latest";

        public sealed record CheckResult(
            bool UpdateAvailable,
            string CurrentVersion,
            string? LatestVersion,
            string? SetupDownloadUrl,
            string? Message);

        public static string CurrentVersion
        {
            get
            {
                var version = Assembly.GetExecutingAssembly().GetName().Version;
                if (version == null)
                    return "0.0.0";

                // Prefer Major.Minor.Patch (drop build = 0).
                return version.Build >= 0
                    ? $"{version.Major}.{version.Minor}.{version.Build}"
                    : $"{version.Major}.{version.Minor}";
            }
        }

        public static async Task<CheckResult> CheckForUpdateAsync(
            CancellationToken cancellationToken = default)
        {
            var current = CurrentVersion;

            try
            {
                using var client = CreateClient();
                using var response = await client.GetAsync(LatestApiUrl, cancellationToken)
                    .ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    return new CheckResult(
                        false,
                        current,
                        null,
                        null,
                        $"Could not reach GitHub ({(int)response.StatusCode}). Try again later.");
                }

                await using var stream = await response.Content
                    .ReadAsStreamAsync(cancellationToken)
                    .ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);

                var root = doc.RootElement;
                var tag = root.TryGetProperty("tag_name", out var tagEl)
                    ? tagEl.GetString()
                    : null;
                var latest = NormalizeVersion(tag);
                if (string.IsNullOrWhiteSpace(latest))
                {
                    return new CheckResult(
                        false,
                        current,
                        null,
                        null,
                        "Latest release did not include a version tag.");
                }

                string? setupUrl = null;
                if (root.TryGetProperty("assets", out var assets) &&
                    assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (var asset in assets.EnumerateArray())
                    {
                        var name = asset.TryGetProperty("name", out var nameEl)
                            ? nameEl.GetString()
                            : null;
                        if (!string.Equals(name, SetupAssetName, StringComparison.OrdinalIgnoreCase))
                            continue;

                        setupUrl = asset.TryGetProperty("browser_download_url", out var urlEl)
                            ? urlEl.GetString()
                            : null;
                        break;
                    }
                }

                if (string.IsNullOrWhiteSpace(setupUrl))
                {
                    setupUrl =
                        $"https://github.com/{GitHubOwner}/{GitHubRepo}/releases/latest/download/{SetupAssetName}";
                }

                if (IsNewer(latest!, current))
                {
                    return new CheckResult(
                        true,
                        current,
                        latest,
                        setupUrl,
                        $"Version {latest} is available (you have {current}).");
                }

                return new CheckResult(
                    false,
                    current,
                    latest,
                    setupUrl,
                    $"You're up to date ({current}).");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new CheckResult(
                    false,
                    current,
                    null,
                    null,
                    $"Update check failed: {ex.Message}");
            }
        }

        public static async Task DownloadSetupAsync(
            string downloadUrl,
            string destinationPath,
            IProgress<double>? progress = null,
            CancellationToken cancellationToken = default)
        {
            using var client = CreateClient();
            using var response = await client.GetAsync(
                    downloadUrl,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var total = response.Content.Headers.ContentLength;
            await using var input = await response.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);
            await using var output = new FileStream(
                destinationPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                81920,
                useAsync: true);

            var buffer = new byte[81920];
            long readTotal = 0;
            int read;
            while ((read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                       .ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken)
                    .ConfigureAwait(false);
                readTotal += read;
                if (total is > 0)
                    progress?.Report(readTotal / (double)total.Value);
            }

            progress?.Report(1);
        }

        /// <summary>
        /// Starts the Setup.exe (silent upgrade) and returns. Caller should exit the app.
        /// </summary>
        public static void LaunchSetupAndExit(string setupPath)
        {
            if (!File.Exists(setupPath))
                throw new FileNotFoundException("Downloaded setup was not found.", setupPath);

            var start = new ProcessStartInfo
            {
                FileName = setupPath,
                // Silent install upgrades the existing AppId install; UAC still prompts.
                Arguments = "/SILENT /NORESTART",
                UseShellExecute = true
            };

            Process.Start(start);
        }

        private static HttpClient CreateClient()
        {
            var client = new HttpClient
            {
                Timeout = TimeSpan.FromMinutes(10)
            };
            client.DefaultRequestHeaders.UserAgent.Add(
                new ProductInfoHeaderValue("AudiobookApp", CurrentVersion));
            client.DefaultRequestHeaders.Accept.Add(
                new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            return client;
        }

        private static string? NormalizeVersion(string? tag)
        {
            if (string.IsNullOrWhiteSpace(tag))
                return null;

            var value = tag.Trim();
            if (value.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                value = value[1..];

            // Strip any suffix like "-beta" for compare; keep numeric core.
            var core = new string(value.TakeWhile(c => char.IsDigit(c) || c == '.').ToArray());
            return string.IsNullOrWhiteSpace(core) ? null : core.TrimEnd('.');
        }

        private static bool IsNewer(string latest, string current)
        {
            if (!Version.TryParse(PadVersion(latest), out var latestVersion))
                return false;
            if (!Version.TryParse(PadVersion(current), out var currentVersion))
                return true;

            return latestVersion > currentVersion;
        }

        private static string PadVersion(string value)
        {
            var parts = value.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            while (parts.Length < 3)
                parts = parts.Append("0").ToArray();
            if (parts.Length == 3)
                return $"{parts[0]}.{parts[1]}.{parts[2]}";
            return $"{parts[0]}.{parts[1]}.{parts[2]}.{parts[3]}";
        }
    }
}
