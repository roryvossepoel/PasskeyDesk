using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

internal sealed record RequirementCheck(bool Installed, string? Version = null)
{
    public string Detail => !Installed ? "Not installed" :
        Version is null ? "Installed · version unavailable" : $"Installed · version {Version}";
}
internal sealed record RequirementReport(bool Administrator, RequirementCheck Enrollment, RequirementCheck Manager, string EnrollmentPath)
{
    public bool ManagerReady => Manager.Installed && Version.TryParse(Manager.Version, out var version) && version >= KeyResetService.MinimumVersion;
    public bool Ready => Administrator && Enrollment.Installed && ManagerReady;
}

internal static class Requirements
{
    internal static string DesktopRuntimeVersion()
    {
        // The shared desktop framework can be serviced independently of Microsoft.NETCore.App.
        var depsFiles = AppContext.GetData("APP_CONTEXT_DEPS_FILES") as string;
        var desktop = depsFiles?.Split(Path.PathSeparator).FirstOrDefault(path =>
            string.Equals(Path.GetFileName(path), "Microsoft.WindowsDesktop.App.deps.json", StringComparison.OrdinalIgnoreCase));
        if (desktop != null && Path.GetDirectoryName(desktop) is string directory)
            return Path.GetFileName(directory);
        return typeof(System.Windows.Window).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "Version unavailable";
    }

    internal static string FindEnrollment()
    {
        var candidates = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(folder => Path.Combine(Environment.GetFolderPath(folder), "Yubico", "YubiEnroll", "yubienroll.exe"));
        return candidates.FirstOrDefault(File.Exists) ?? "";
    }

    // Only --version is used here. No authentication, device discovery or configuration writes.
    internal static async Task<RequirementReport> ProbeAsync(bool administrator, string enrollment, string manager,
        Func<string, Task<CliResult>>? version = null)
    {
        version ??= path => new CliRunner(path).CaptureWithTimeoutAsync(TimeSpan.FromSeconds(10), "--version");
        async Task<RequirementCheck> Check(string path, bool isManager = false)
        {
            if (!File.Exists(path)) return new(false);
            try
            {
                var result = await version(path);
                if (result.ExitCode != 0) return new(true);
                var output = string.IsNullOrWhiteSpace(result.Output) ? result.Error : result.Output;
                if (isManager) return new(true, KeyResetService.ReadVersion(output)?.ToString());
                var firstLine = new StringReader(output.TrimStart()).ReadLine() ?? "";
                var match = Regex.Match(firstLine, @"(?<![\w.])v?(?<version>\d+(?:\.\d+)+(?:-[a-zA-Z0-9.-]+)?(?:\+[a-zA-Z0-9.-]+)?)(?![\w.+-])");
                return new(true, match.Success ? match.Groups["version"].Value : null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException or TimeoutException)
            { return new(File.Exists(path)); }
        }
        var checks = await Task.WhenAll(Check(enrollment), Check(manager, true));
        return new(administrator, checks[0], checks[1], enrollment);
    }
}
