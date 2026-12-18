using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace zapret_gui;

public enum ServiceMenuOperation
{
    Install,
    Remove,
    CheckStatus,
    UpdateIpSet,
    UpdateHosts,
    Diagnostics,
    Tests,
}

public static class ZapretServiceCommands
{
    private static readonly Regex DigitSortRegex = new(@"(\d+)", RegexOptions.Compiled);
    private static readonly Regex MenuOptionLineRegex = new(
        @"^\s*\d+\.\s+(Install Service|Reinstall Service|Remove Services|Check Status|Game Filter|IPSet Filter|Auto-Update|YouTube WS|Replace active fakes|Update IPSet|Update Hosts|Check for Updates|Run Diagnostics|Run Tests|Exit)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex InstallBatLineRegex = new(
        @"^\d+\.\s+general.*\.bat\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MainMenuPromptRegex = new(
        @"Select option \(0-\d+\):",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MenuItemRegex = new(
        @"^\s*(\d+)\.\s+(Install Service|Reinstall Service|Remove Services|Check Status|Update IPSet|Update Hosts|Run Diagnostics|Run Tests)\b",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex InstallFilePromptRegex = new(
        @"Input file index|Input option \(0-\d+|Select option \(0-\d+, default:",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex WinwsProcessRegex = new(
        @"winws2?\.exe",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public const string ArgAdmin = "admin";

    public const string MenuInstall = "1";
    public const string MenuRemove = "2";
    public const string MenuStatus = "3";
    // Fallback indexes from service.bat 2.0.0. Earlier menus used different numbers
    // after items such as "Replace active fakes" and "YouTube WS" were inserted.
    // The runner replaces the first stdin line with the index printed by the menu
    // that is actually running.
    public const string MenuUpdateIpSet = "9";
    public const string MenuUpdateHosts = "10";
    public const string MenuDiagnostics = "12";
    public const string MenuRunTests = "13";

    public static readonly IReadOnlyList<string> StdinRemoveServices = [MenuRemove, ""];
    public static readonly IReadOnlyList<string> StdinCheckStatus = [MenuStatus, ""];
    public static readonly IReadOnlyList<string> StdinUpdateIpSetList = [MenuUpdateIpSet];
    public static readonly IReadOnlyList<string> StdinUpdateHostsFile = [MenuUpdateHosts];
    /// <summary>N = no conflicting-software removal; Y = clear Discord cache (service.bat set /p defaults).</summary>
    public static readonly IReadOnlyList<string> StdinRunDiagnostics = [MenuDiagnostics, "N", "Y", ""];
    public static readonly IReadOnlyList<string> StdinRunTests = [MenuRunTests];

    public static IReadOnlyList<string> StdinInstallService(int installMenuIndex) =>
        [MenuInstall, installMenuIndex.ToString()];

    public static IReadOnlyList<string> GetInstallableBatFiles(string zapretFolder) =>
        Directory.Exists(zapretFolder)
            ? Directory
                .EnumerateFiles(zapretFolder, "*.bat", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileName)
                .Where(name => name is not null &&
                               !name.StartsWith("service", StringComparison.OrdinalIgnoreCase))
                .Cast<string>()
                .OrderBy(
                    name => DigitSortRegex.Replace(name, m => m.Value.PadLeft(8, '0')),
                    StringComparer.OrdinalIgnoreCase)
                .ToList()
            : [];

    public static int? GetInstallMenuIndex(string zapretFolder, string batFileName)
    {
        var files = GetInstallableBatFiles(zapretFolder);
        var normalizedName = NormalizeStrategyBatFileName(batFileName);
        var index = files.ToList().FindIndex(f =>
            string.Equals(f, normalizedName, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            var stem = Path.GetFileNameWithoutExtension(normalizedName);
            index = files.ToList().FindIndex(f =>
                string.Equals(Path.GetFileNameWithoutExtension(f), stem, StringComparison.OrdinalIgnoreCase));
        }

        return index >= 0 ? index + 1 : null;
    }

    private static string NormalizeStrategyBatFileName(string strategy)
    {
        strategy = strategy.Trim();
        return strategy.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)
            ? strategy
            : strategy + ".bat";
    }

    public static string? ReadInstalledStrategy()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"System\CurrentControlSet\Services\zapret");
            var value = key?.GetValue("zapret-discord-youtube") as string;
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
        catch
        {
            return null;
        }
    }

    public static bool TryGetRunningServiceMenuIndex(string zapretFolder, out int menuIndex)
    {
        menuIndex = 0;
        if (string.IsNullOrWhiteSpace(zapretFolder) || !Directory.Exists(zapretFolder))
            return false;

        if (!IsZapretWindowsServiceRunning())
            return false;

        var strategy = ReadInstalledStrategy();
        if (strategy is null)
            return false;

        var index = GetInstallMenuIndex(zapretFolder, strategy);
        if (index is null)
            return false;

        menuIndex = index.Value;
        return true;
    }

    private static bool IsZapretWindowsServiceRunning()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "sc.exe",
                Arguments = "query zapret",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (process is null)
                return false;

            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(5000);
            return process.ExitCode == 0 &&
                   output.Contains("STATE", StringComparison.OrdinalIgnoreCase) &&
                   output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static string GetIpSetListPath(string zapretFolder) =>
        Path.Combine(zapretFolder, "lists", "ipset-all.txt");

    public static string GetSystemHostsPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");

    public static string GetConnectivityTestsScriptPath(string zapretFolder) =>
        Path.Combine(zapretFolder, "utils", "test zapret.ps1");

    public static bool ConnectivityTestsScriptExists(string zapretFolder) =>
        File.Exists(GetConnectivityTestsScriptPath(zapretFolder));

    public static string FormatFileTimestamp(string path) =>
        File.Exists(path) ? File.GetLastWriteTime(path).ToString("g") : Loc.Missing;

    public static Task<ZapretBatResult> InstallServiceAsync(
        ZapretBatRunner runner,
        string strategyBatFileName,
        CancellationToken cancellationToken = default)
    {
        var menuIndex = GetInstallMenuIndex(runner.ZapretFolder, strategyBatFileName)
            ?? throw new ArgumentException(
                Loc.BatNotInInstallList(strategyBatFileName),
                nameof(strategyBatFileName));

        return InstallServiceByMenuIndexAsync(runner, menuIndex, cancellationToken);
    }

    public static Task<ZapretBatResult> InstallServiceByMenuIndexAsync(
        ZapretBatRunner runner,
        int installMenuIndex,
        CancellationToken cancellationToken = default) =>
        runner.RunServiceMenuAsync(
            StdinInstallService(installMenuIndex),
            ServiceMenuOperation.Install,
            cancellationToken);

    public static bool IsServiceRunningSuccessfully(ZapretBatResult result)
    {
        var text = $"{result.StdOut}\n{result.StdErr}";
        if (!HasStatusReport(text))
            return false;

        var zapretRunning =
            text.Contains("service is RUNNING", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("is ALREADY RUNNING", StringComparison.OrdinalIgnoreCase);
        if (!zapretRunning)
            return false;

        if (IsBypassNotRunning(text))
            return false;

        return MentionsBypass(text) &&
               text.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
    }

    public static Task<ZapretBatResult> RemoveServicesAsync(
        ZapretBatRunner runner,
        CancellationToken cancellationToken = default) =>
        runner.RunServiceMenuAsync(StdinRemoveServices, ServiceMenuOperation.Remove, cancellationToken);

    public static Task<ZapretBatResult> CheckStatusAsync(
        ZapretBatRunner runner,
        CancellationToken cancellationToken = default) =>
        runner.RunServiceMenuAsync(StdinCheckStatus, ServiceMenuOperation.CheckStatus, cancellationToken);

    public static Task<ZapretBatResult> UpdateIpSetListAsync(
        ZapretBatRunner runner,
        CancellationToken cancellationToken = default) =>
        runner.RunServiceMenuAsync(StdinUpdateIpSetList, ServiceMenuOperation.UpdateIpSet, cancellationToken);

    public static Task<ZapretBatResult> UpdateHostsFileAsync(
        ZapretBatRunner runner,
        CancellationToken cancellationToken = default) =>
        runner.RunServiceMenuAsync(StdinUpdateHostsFile, ServiceMenuOperation.UpdateHosts, cancellationToken);

    public static Task<ZapretBatResult> RunDiagnosticsAsync(
        ZapretBatRunner runner,
        CancellationToken cancellationToken = default) =>
        runner.RunServiceMenuAsync(StdinRunDiagnostics, ServiceMenuOperation.Diagnostics, cancellationToken);

    public static Task<ZapretBatResult> RunTestsAsync(
        ZapretBatRunner runner,
        CancellationToken cancellationToken = default) =>
        runner.RunServiceMenuAsync(StdinRunTests, ServiceMenuOperation.Tests, cancellationToken);

    public static bool ShouldSendStdin(
        string output,
        int lineIndex,
        IReadOnlyList<string> stdinLines,
        ServiceMenuOperation operation)
    {
        if (lineIndex >= stdinLines.Count)
            return false;

        if (stdinLines[lineIndex].Length == 0)
            return IsPausePrompt(output);

        if (operation == ServiceMenuOperation.Diagnostics)
            return ShouldSendDiagnosticsStdin(output, lineIndex, operation);

        return lineIndex switch
        {
            0 => IsMainMenuReady(output, operation),
            1 when operation == ServiceMenuOperation.Install =>
                InstallFilePromptRegex.IsMatch(output),
            _ => false,
        };
    }

    /// <summary>
    /// Menu choice for <paramref name="operation"/> taken from the printed service.bat menu.
    /// Line 0 of the planned stdin is only a fallback for older menus.
    /// </summary>
    public static string ResolveStdinLine(
        string output,
        int lineIndex,
        string plannedLine,
        ServiceMenuOperation operation)
    {
        if (lineIndex == 0 && TryGetMenuChoice(output, operation, out var choice))
            return choice;

        return plannedLine;
    }

    public static bool TryGetMenuChoice(string output, ServiceMenuOperation operation, out string choice)
    {
        choice = "";
        var label = MenuItemLabel(operation);
        if (label is null)
            return false;

        Match? last = null;
        foreach (Match match in MenuItemRegex.Matches(output))
        {
            if (MenuLabelMatches(match.Groups[2].Value, operation, label))
                last = match;
        }

        if (last is null)
            return false;

        choice = last.Groups[1].Value;
        return choice.Length > 0;
    }

    /// <summary>Conflict prompt is skipped when no conflicting software is found.</summary>
    public static bool CanSkipStdinLine(string output, int lineIndex, ServiceMenuOperation operation)
    {
        if (operation != ServiceMenuOperation.Diagnostics || lineIndex != 1)
            return false;

        return output.Contains("Do you want to clear the Discord cache", StringComparison.OrdinalIgnoreCase) &&
               !HasConflictingSoftwarePrompt(output);
    }

    private static bool ShouldSendDiagnosticsStdin(
        string output,
        int lineIndex,
        ServiceMenuOperation operation) =>
        lineIndex switch
        {
            0 => IsMainMenuReady(output, operation),
            1 => HasConflictingSoftwarePrompt(output),
            2 => output.Contains("Do you want to clear the Discord cache", StringComparison.OrdinalIgnoreCase),
            3 => IsPausePrompt(output),
            _ => false,
        };

    private static bool IsMainMenuReady(string output, ServiceMenuOperation operation) =>
        MainMenuPromptRegex.IsMatch(output) && TryGetMenuChoice(output, operation, out _);

    private static bool IsPausePrompt(string output) =>
        output.Contains("Press any key", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("Для продолжения", StringComparison.OrdinalIgnoreCase);

    private static string? MenuItemLabel(ServiceMenuOperation operation) =>
        operation switch
        {
            ServiceMenuOperation.Install => "Install Service",
            ServiceMenuOperation.Remove => "Remove Services",
            ServiceMenuOperation.CheckStatus => "Check Status",
            ServiceMenuOperation.UpdateIpSet => "Update IPSet",
            ServiceMenuOperation.UpdateHosts => "Update Hosts",
            ServiceMenuOperation.Diagnostics => "Run Diagnostics",
            ServiceMenuOperation.Tests => "Run Tests",
            _ => null,
        };

    private static bool MenuLabelMatches(string printed, ServiceMenuOperation operation, string label) =>
        printed.Equals(label, StringComparison.OrdinalIgnoreCase) ||
        (operation == ServiceMenuOperation.Install &&
         printed.Equals("Reinstall Service", StringComparison.OrdinalIgnoreCase));

    private static bool MentionsWinws(string text) =>
        WinwsProcessRegex.IsMatch(text);

    private static bool MentionsBypass(string text) =>
        text.Contains("Bypass (winws.exe)", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("Bypass (winws2.exe)", StringComparison.OrdinalIgnoreCase) ||
        MentionsWinws(text);

    private static bool IsBypassNotRunning(string text) =>
        MentionsWinws(text) &&
        text.Contains("is NOT RUNNING", StringComparison.OrdinalIgnoreCase);

    private static bool HasConflictingSoftwarePrompt(string output) =>
        output.Contains("conflicting software", StringComparison.OrdinalIgnoreCase) ||
        (output.Contains("conflicting", StringComparison.OrdinalIgnoreCase) &&
         output.Contains("(Y/N)", StringComparison.OrdinalIgnoreCase) &&
         !output.Contains("Do you want to clear the Discord cache", StringComparison.OrdinalIgnoreCase));

    public static bool IsActionComplete(string output, ServiceMenuOperation operation) =>
        operation switch
        {
            ServiceMenuOperation.Install =>
                output.Contains("Final args:", StringComparison.OrdinalIgnoreCase) ||
                output.Contains("sc create", StringComparison.OrdinalIgnoreCase),
            ServiceMenuOperation.Remove => HasRemoveOutput(output),
            ServiceMenuOperation.CheckStatus => HasStatusReport(output),
            ServiceMenuOperation.UpdateIpSet =>
                output.Contains("Updating ipset", StringComparison.OrdinalIgnoreCase) &&
                output.Contains("Finished", StringComparison.OrdinalIgnoreCase),
            ServiceMenuOperation.UpdateHosts =>
                output.Contains("Checking hosts file", StringComparison.OrdinalIgnoreCase) &&
                (output.Contains("Hosts file is up to date", StringComparison.OrdinalIgnoreCase) ||
                 output.Contains("Hosts file needs to be updated", StringComparison.OrdinalIgnoreCase) ||
                 output.Contains("Failed to download hosts", StringComparison.OrdinalIgnoreCase)),
            ServiceMenuOperation.Diagnostics => HasDiagnosticsFinished(output),
            ServiceMenuOperation.Tests =>
                output.Contains("Starting configuration tests", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };

    public static bool IndicatesFailure(ZapretBatResult result) =>
        result.ExitCode != 0 || HasFailureText(result.StdOut, result.StdErr);

    public static int ResolveExitCode(
        int processExitCode,
        string stdout,
        string stderr,
        ServiceMenuOperation operation)
    {
        if (HasFailureText(stdout, stderr))
            return processExitCode == 0 ? 1 : processExitCode;

        if (IsActionComplete($"{stdout}\n{stderr}", operation))
            return 0;

        return processExitCode == 0 ? 1 : processExitCode;
    }

    private static bool HasFailureText(string stdout, string stderr)
    {
        var text = $"{stdout}\n{stderr}";
        return text.Contains("Invalid choice", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Invalid option", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("The choice is empty", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Failed to download hosts", StringComparison.OrdinalIgnoreCase);
    }

    public static string FormatOutput(ZapretBatResult result, ServiceMenuOperation operation)
    {
        var combined = $"{result.StdOut}\n{result.StdErr}";
        var cleaned = CleanOutput(combined, operation);
        return string.IsNullOrWhiteSpace(cleaned)
            ? Loc.NoOutput
            : cleaned;
    }

    public static string FormatErrorOutput(ZapretBatResult result)
    {
        var cleaned = CleanOutput($"{result.StdOut}\n{result.StdErr}", operation: null);
        if (!string.IsNullOrWhiteSpace(cleaned))
            return cleaned;

        return result.ExitCode != 0 ? Loc.ServiceMenuNotCompleted : Loc.NoOutput;
    }

    private static string CleanOutput(string combined, ServiceMenuOperation? operation)
    {
        if (string.IsNullOrWhiteSpace(combined))
            return "";

        var kept = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in combined.Replace("\r\n", "\n").Split('\n'))
        {
            var line = NormalizeLine(raw);
            if (line.Length == 0)
                continue;

            if (IsMenuChrome(line))
                continue;

            if (operation is not null && !IsValuableLine(line, operation.Value))
                continue;

            if (operation == ServiceMenuOperation.Install &&
                line.Contains("Final args:", StringComparison.OrdinalIgnoreCase) &&
                line.Length > 400)
            {
                line = line[..400] + "...";
            }

            if (!seen.Add(line))
                continue;

            kept.Add(line);
        }

        return string.Join(Environment.NewLine, kept);
    }

    private static string NormalizeLine(string raw)
    {
        var line = raw.Trim();
        if (line.Length == 0)
            return "";

        var promptIndex = line.IndexOf("Input file index", StringComparison.OrdinalIgnoreCase);
        if (promptIndex >= 0)
        {
            var after = line[(promptIndex + "Input file index".Length)..];
            var colon = after.IndexOf(':');
            if (colon >= 0)
                line = after[(colon + 1)..].Trim();
        }

        return line;
    }

    private static bool IsMenuChrome(string line) =>
        line.Contains("ZAPRET SERVICE MANAGER", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith(":: ", StringComparison.Ordinal) ||
        line.StartsWith("Select option", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith("----", StringComparison.Ordinal) ||
        line.Contains("Started with admin rights", StringComparison.OrdinalIgnoreCase) ||
        MenuOptionLineRegex.IsMatch(line) ||
        InstallBatLineRegex.IsMatch(line) ||
        line.StartsWith("Press any key", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("Для продолжения", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("нажмите любую клавишу", StringComparison.OrdinalIgnoreCase) ||
        (line.Length <= 2 && line.All(char.IsDigit));

    private static bool IsValuableLine(string line, ServiceMenuOperation operation) =>
        operation switch
        {
            ServiceMenuOperation.Install => IsInstallLine(line),
            ServiceMenuOperation.Remove => IsRemoveLine(line),
            ServiceMenuOperation.CheckStatus => IsStatusLine(line),
            ServiceMenuOperation.UpdateIpSet => IsIpSetLine(line),
            ServiceMenuOperation.UpdateHosts => IsHostsLine(line),
            ServiceMenuOperation.Diagnostics => IsDiagnosticsLine(line),
            ServiceMenuOperation.Tests => IsTestsLine(line),
            _ => true,
        };

    private static bool IsInstallLine(string line) =>
        line.Contains("Final args:", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("sc create", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("Pick one of the options", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("Strategy:", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("Service strategy installed", StringComparison.OrdinalIgnoreCase);

    private static bool IsRemoveLine(string line) =>
        line.Contains("sc delete", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("DeleteService", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("net stop", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("stopped successfully", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("остановлен", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("taskkill", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("is not installed", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("WinDivert", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("zapret", StringComparison.OrdinalIgnoreCase);

    private static bool IsStatusLine(string line) =>
        line.Contains("service is ", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("\"zapret\"", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("WinDivert", StringComparison.OrdinalIgnoreCase) ||
        MentionsBypass(line) ||
        line.Contains("Strategy:", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("Service strategy installed", StringComparison.OrdinalIgnoreCase);

    private static bool IsIpSetLine(string line) =>
        line.Contains("Updating ipset", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("Finished", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("ipset", StringComparison.OrdinalIgnoreCase);

    private static bool IsHostsLine(string line) =>
        line.Contains("hosts", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("Checking hosts file", StringComparison.OrdinalIgnoreCase);

    private static bool IsDiagnosticsLine(string line) =>
        line.Contains("Base Filtering Engine", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("check passed", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("check failed", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("Proxy check", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("TCP timestamps", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("conflicting", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("Discord cache", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("secure DNS", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("Adguard", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("Killer check", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("VPN check", StringComparison.OrdinalIgnoreCase);

    private static bool IsTestsLine(string line) =>
        line.Contains("Starting configuration tests", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("test zapret", StringComparison.OrdinalIgnoreCase);

    private static bool HasRemoveOutput(string output) =>
        output.Contains("DeleteService", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("sc delete", StringComparison.OrdinalIgnoreCase) ||
        (output.Contains("is not installed", StringComparison.OrdinalIgnoreCase) &&
         output.Contains("zapret", StringComparison.OrdinalIgnoreCase)) ||
        output.Contains("taskkill", StringComparison.OrdinalIgnoreCase) ||
        (output.Contains("net stop", StringComparison.OrdinalIgnoreCase) &&
         output.Contains("zapret", StringComparison.OrdinalIgnoreCase)) ||
        (output.Contains("stopped successfully", StringComparison.OrdinalIgnoreCase) &&
         output.Contains("zapret", StringComparison.OrdinalIgnoreCase)) ||
        (output.Contains("успешно остановлена", StringComparison.OrdinalIgnoreCase) &&
         output.Contains("zapret", StringComparison.OrdinalIgnoreCase));

    private static bool HasStatusReport(string output) =>
        (output.Contains("service is NOT running", StringComparison.OrdinalIgnoreCase) ||
         output.Contains("service is RUNNING", StringComparison.OrdinalIgnoreCase) ||
         output.Contains("is ALREADY RUNNING", StringComparison.OrdinalIgnoreCase) ||
         output.Contains("\"zapret\"", StringComparison.OrdinalIgnoreCase)) &&
        (output.Contains("WinDivert", StringComparison.OrdinalIgnoreCase) ||
         MentionsBypass(output));

    private static bool HasDiagnosticsFinished(string output) =>
        output.Contains("Do you want to clear the Discord cache", StringComparison.OrdinalIgnoreCase) &&
        (output.Contains("Press any key", StringComparison.OrdinalIgnoreCase) ||
         output.Contains("Discord cache cleared", StringComparison.OrdinalIgnoreCase) ||
         output.Contains("cleared Discord cache", StringComparison.OrdinalIgnoreCase) ||
         output.Contains("Deleting Discord", StringComparison.OrdinalIgnoreCase) ||
         output.Contains("cache has been cleared", StringComparison.OrdinalIgnoreCase));
}
