using System;
using System.Diagnostics;
using System.IO;

namespace AreaQNH
{
    // Bound the lifetime of each client, including proxy discovery and stalled reads.
    internal static class SystemForecastClient
    {
        private const int Limit = 1024 * 1024;
        private const int DeadlineMs = 16000;
        private const string PowerShellArguments =
            "-NoLogo -NoProfile -NonInteractive -Command \"$ProgressPreference='SilentlyContinue'; " +
            "try { Invoke-WebRequest -UseBasicParsing -Uri $env:VATSYS_AREAQNH_URL -TimeoutSec 12 " +
            "-OutFile $env:VATSYS_AREAQNH_BODY -ErrorAction Stop; exit 0 } " +
            "catch { [IO.File]::WriteAllText($env:VATSYS_AREAQNH_ERROR, $_.Exception.Message); exit 1 }\"";
        private const string CurlArguments = "--disable --fail --silent --show-error --location --max-redirs 3 " +
            "--proto =https --proto-redir =https --compressed --connect-timeout 5 --max-time 12 " +
            "--max-filesize 1048576 --output bulletin --stderr error.txt ";

        internal static string Download(string url, Action<string> progress)
        {
            if (url != Bulletin.Url && url != ForecastFeed.NationalUrl && url != ForecastFeed.ProfileUrl && url != ForecastFeed.HistoryUrl)
                throw new ArgumentException("Unknown forecast source.");
            string source = url == ForecastFeed.ProfileUrl ? "Australia profile chart" : "Bureau";
            if (url == ForecastFeed.HistoryUrl) source = "Air Oceanic bulletin archive";
            bool windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
            string system = Environment.SystemDirectory;
            if (windows && Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess)
            {
                string native = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"Sysnative");
                if (Directory.Exists(native)) system = native;
            }
            string powerShell = Path.Combine(system, @"WindowsPowerShell\v1.0\powershell.exe");
            string curl = windows ? Path.Combine(system,"curl.exe") : "/usr/bin/curl";

            string firstError = null;
            if (windows && File.Exists(powerShell))
            {
                progress(source + " via Windows PowerShell");
                try { return Get(powerShell,PowerShellArguments,url); }
                catch (Exception e) { firstError = e.Message; }
            }
            if (!File.Exists(curl))
                throw new IOException(firstError ?? "Windows PowerShell and curl could not be located.");
            progress(source + " via curl");
            try { return Get(curl,CurlArguments + url,url); }
            catch (Exception e)
            {
                if (firstError == null) throw;
                throw new IOException("PowerShell: " + firstError + ". curl: " + e.Message);
            }
        }

        private static string Get(string program, string arguments, string url)
        {
            string dir = Path.Combine(Path.GetTempPath(),"vatSys-AreaQNH-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var start = new ProcessStartInfo(program,arguments) { WorkingDirectory = dir,
                    UseShellExecute = false, CreateNoWindow = true };
                start.EnvironmentVariables["VATSYS_AREAQNH_URL"] = url;
                start.EnvironmentVariables["VATSYS_AREAQNH_BODY"] = Path.Combine(dir,"bulletin");
                start.EnvironmentVariables["VATSYS_AREAQNH_ERROR"] = Path.Combine(dir,"error.txt");
                int code = Run(start,DeadlineMs);
                if (code != 0)
                {
                    var error = new FileInfo(Path.Combine(dir,"error.txt"));
                    string message = error.Exists && error.Length <= 8192 ? File.ReadAllText(error.FullName).Trim() : "";
                    throw new IOException(message.Length > 0 ? message : "Downloader returned exit code " + code);
                }
                var file = new FileInfo(Path.Combine(dir,"bulletin"));
                if (!file.Exists || file.Length == 0 || file.Length > Limit)
                    throw new InvalidDataException("Empty or oversized forecast response.");
                return File.ReadAllText(file.FullName);
            }
            finally
            {
                try { Directory.Delete(dir,true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        internal static int Run(ProcessStartInfo start, int deadlineMs)
        {
            using (var process = Process.Start(start))
            {
                if (process.WaitForExit(deadlineMs)) return process.ExitCode;
                try { process.Kill(); }
                catch (InvalidOperationException) { } // Exited just after the deadline.
                process.WaitForExit(1000);
                throw new TimeoutException("Download timed out after " + deadlineMs/1000 + " seconds.");
            }
        }
    }
}
