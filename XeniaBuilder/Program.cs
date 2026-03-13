using System.Diagnostics;
using System.ComponentModel;

namespace XeniaBuilder;

internal static class Program
{
    private const string DefaultBranch = "canary_experimental";
    private const string DefaultRepoName = "xenia-canary";
    private const string DefaultPatchName = "Deftones.patch";
    private const string CanaryRepoUrl = "https://github.com/xenia-canary/xenia-canary.git";
    private static PythonRuntime? _pythonRuntime;

    private static async Task<int> Main(string[] args)
    {
        try
        {
            var config = BuildConfig.FromArgs(args);

            WriteHeader();
            WriteConfig(config);

            await EnsureRepositoryAsync(config);
            CleanupOldBuildArtifacts(config);

            await StepAsync("Repository sync", async () =>
            {
                await RunCommandCheckedAsync("git", $"checkout {Quote(config.Branch)}", config.RepositoryDirectory);
                await RunCommandCheckedAsync("git", $"fetch origin {Quote(config.Branch)}", config.RepositoryDirectory);
                await RunCommandCheckedAsync("git", $"reset --hard origin/{config.Branch}", config.RepositoryDirectory);
                await RunCommandCheckedAsync("git", "-c fetch.recurseSubmodules=on-demand submodule update --init", config.RepositoryDirectory);
                await RunXeniaBuildAsync("premake", config.RepositoryDirectory);
            });

            await StepAsync("Patch apply", async () =>
            {
                await RunCommandCheckedAsync("git", $"apply --reject --whitespace=fix {Quote(config.PatchFilePath)}", config.RepositoryDirectory);
            });

            await StepAsync("Build release", async () =>
            {
                await RunXeniaBuildAsync("build --config=release", config.RepositoryDirectory);
            });

            await StepAsync("Collect output", async () =>
            {
                var sourceExe = Path.Combine(config.RepositoryDirectory, "build", "bin", "Windows", "Release", "xenia_canary.exe");
                if (!File.Exists(sourceExe))
                {
                    throw new FileNotFoundException("Build tamamlandi ama xenia_canary.exe bulunamadi.", sourceExe);
                }

                Directory.CreateDirectory(config.OutputDirectory);
                var outputExe = Path.Combine(config.OutputDirectory, "xenia_canary.exe");
                File.Copy(sourceExe, outputExe, true);
                Console.WriteLine($"[INFO] Ana cikti: {outputExe}");

                if (!string.IsNullOrWhiteSpace(config.MirrorOutputDirectory))
                {
                    Directory.CreateDirectory(config.MirrorOutputDirectory);
                    var mirrorExe = Path.Combine(config.MirrorOutputDirectory, "xenia_canary.exe");
                    File.Copy(sourceExe, mirrorExe, true);
                    Console.WriteLine($"[INFO] Ek cikti: {mirrorExe}");
                }

                await Task.CompletedTask;
            });

            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine("\nBuild pipeline basariyla tamamlandi.");
            Console.ResetColor();
            return 0;
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"\n[ERROR] {ex.Message}");
            Console.ResetColor();
            return 1;
        }
    }

    private static async Task EnsureRepositoryAsync(BuildConfig config)
    {
        if (Directory.Exists(config.RepositoryDirectory) && Directory.Exists(Path.Combine(config.RepositoryDirectory, ".git")))
        {
            Console.WriteLine("[INFO] Mevcut repo bulundu, clone atlanacak.");
            return;
        }

        if (Directory.Exists(config.RepositoryDirectory))
        {
            throw new InvalidOperationException($"Repo dizini var ama git repo degil: {config.RepositoryDirectory}");
        }

        await StepAsync("Clone repository", async () =>
        {
            await RunCommandCheckedAsync(
                "git",
                $"clone --branch {Quote(config.Branch)} --single-branch {CanaryRepoUrl} {Quote(config.RepositoryDirectory)}",
                config.WorkingDirectory);
        });
    }

    private static void CleanupOldBuildArtifacts(BuildConfig config)
    {
        var oldExe = Path.Combine(config.RepositoryDirectory, "xenia_canary.exe");
        var oldBuild = Path.Combine(config.RepositoryDirectory, "build");

        if (File.Exists(oldExe))
        {
            File.Delete(oldExe);
        }

        if (Directory.Exists(oldBuild))
        {
            Directory.Delete(oldBuild, true);
        }
    }

    private static async Task StepAsync(string title, Func<Task> action)
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine($"\n==> {title}");
        Console.ResetColor();
        await action();
        Console.ForegroundColor = ConsoleColor.DarkGreen;
        Console.WriteLine($"[OK] {title}");
        Console.ResetColor();
    }

    private static async Task RunCommandCheckedAsync(string command, string arguments, string workingDirectory)
    {
        var fileName = command;
        var processArguments = arguments;

        if (command.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ||
            command.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            var batchPath = Path.IsPathRooted(command)
                ? command
                : Path.Combine(workingDirectory, command);

            if (!File.Exists(batchPath))
            {
                throw new FileNotFoundException($"Batch dosyasi bulunamadi: {batchPath}", batchPath);
            }

            fileName = batchPath;
            processArguments = arguments;
        }

        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = processArguments,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };

        process.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                Console.WriteLine(e.Data);
            }
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                Console.ForegroundColor = ConsoleColor.DarkYellow;
                Console.WriteLine(e.Data);
                Console.ResetColor();
            }
        };

        if (!process.Start())
        {
            throw new InvalidOperationException($"Komut baslatilamadi: {command} {arguments}");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        await process.WaitForExitAsync();

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Komut hata verdi ({process.ExitCode}): {command} {arguments}");
        }
    }

    private static Task RunXeniaBuildAsync(string arguments, string workingDirectory)
    {
        var buildScriptPath = Path.Combine(workingDirectory, "xenia-build.py");
        if (!File.Exists(buildScriptPath))
        {
            throw new FileNotFoundException($"xenia-build.py bulunamadi: {buildScriptPath}", buildScriptPath);
        }

        var python = ResolvePythonRuntime(workingDirectory);
        var prefix = string.IsNullOrWhiteSpace(python.PrefixArguments) ? string.Empty : $"{python.PrefixArguments} ";
        return RunCommandCheckedAsync(python.Command, $"{prefix}{Quote(buildScriptPath)} {arguments}", workingDirectory);
    }

    private static PythonRuntime ResolvePythonRuntime(string workingDirectory)
    {
        if (_pythonRuntime is not null)
        {
            return _pythonRuntime;
        }

        var discoveredPython = DiscoverPythonFromSystem(workingDirectory);
        if (discoveredPython is not null)
        {
            _pythonRuntime = discoveredPython;
            Console.WriteLine($"[INFO] Python runtime: {DescribePythonRuntime(discoveredPython)}");
            return discoveredPython;
        }

        var commandCandidates = new[]
        {
            new PythonRuntime("cmd.exe", "/c py -3", "/c py -3 --version"),
            new PythonRuntime("cmd.exe", "/c python3", "/c python3 --version"),
            new PythonRuntime("cmd.exe", "/c python", "/c python --version"),
            new PythonRuntime("py", "-3", "-3 --version"),
            new PythonRuntime("python3", string.Empty, "--version"),
            new PythonRuntime("python", string.Empty, "--version"),
        };

        foreach (var candidate in commandCandidates)
        {
            if (CanExecute(candidate.Command, candidate.ProbeArguments, workingDirectory))
            {
                _pythonRuntime = candidate;
                Console.WriteLine($"[INFO] Python runtime: {DescribePythonRuntime(candidate)}");
                return candidate;
            }
        }

        foreach (var pythonExe in GetPythonExeCandidates())
        {
            var candidate = BuildPythonRuntimeFromPath(pythonExe);
            if (candidate is not null && CanExecute(candidate.Command, candidate.ProbeArguments, workingDirectory))
            {
                _pythonRuntime = candidate;
                Console.WriteLine($"[INFO] Python runtime: {DescribePythonRuntime(candidate)}");
                return candidate;
            }
        }

        throw new FileNotFoundException(
            "Python bulunamadi. Python 3 kur veya PATH'e ekle (ya da py launcher kurulu olsun).");
    }

    private static PythonRuntime? DiscoverPythonFromSystem(string workingDirectory)
    {
        var names = new[] { "python", "python3", "py" };

        foreach (var name in names)
        {
            foreach (var entry in ResolveWithWhere(name, workingDirectory))
            {
                var candidate = BuildPythonRuntimeFromPath(entry);
                if (candidate is not null && CanExecute(candidate.Command, candidate.ProbeArguments, workingDirectory))
                {
                    return candidate;
                }
            }
        }

        foreach (var name in names)
        {
            foreach (var entry in ResolveFromPathEnvironment(name))
            {
                var candidate = BuildPythonRuntimeFromPath(entry);
                if (candidate is not null && CanExecute(candidate.Command, candidate.ProbeArguments, workingDirectory))
                {
                    return candidate;
                }
            }
        }

        foreach (var name in names)
        {
            var entry = ResolveWithPowerShellGetCommand(name, workingDirectory);
            var candidate = BuildPythonRuntimeFromPath(entry);
            if (candidate is not null && CanExecute(candidate.Command, candidate.ProbeArguments, workingDirectory))
            {
                return candidate;
            }
        }

        return null;
    }

    private static IEnumerable<string> ResolveWithWhere(string command, string workingDirectory)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "where.exe",
                    Arguments = command,
                    WorkingDirectory = workingDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };

            if (!process.Start())
            {
                return Array.Empty<string>();
            }

            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(5000);

            return output
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(File.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static IEnumerable<string> ResolveFromPathEnvironment(string commandName)
    {
        var pathValue = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathValue))
        {
            return Array.Empty<string>();
        }

        var pathExt = Environment.GetEnvironmentVariable("PATHEXT");
        var extensions = string.IsNullOrWhiteSpace(pathExt)
            ? new[] { ".exe", ".cmd", ".bat" }
            : pathExt.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var results = new List<string>();
        foreach (var directory in pathValue.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Directory.Exists(directory))
            {
                continue;
            }

            var direct = Path.Combine(directory, commandName);
            if (File.Exists(direct))
            {
                results.Add(direct);
            }

            foreach (var ext in extensions)
            {
                var candidate = Path.Combine(directory, commandName + ext.ToLowerInvariant());
                if (File.Exists(candidate))
                {
                    results.Add(candidate);
                }
            }
        }

        return results.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static string? ResolveWithPowerShellGetCommand(string command, string workingDirectory)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -Command \"$c = Get-Command {command} -ErrorAction SilentlyContinue; if ($c) {{ $c.Source }}\"",
                    WorkingDirectory = workingDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };

            if (!process.Start())
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit(5000);

            return File.Exists(output) ? output : null;
        }
        catch
        {
            return null;
        }
    }

    private static PythonRuntime? BuildPythonRuntimeFromPath(string? candidatePath)
    {
        if (string.IsNullOrWhiteSpace(candidatePath) || !File.Exists(candidatePath))
        {
            return null;
        }

        var extension = Path.GetExtension(candidatePath);
        if (extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".bat", StringComparison.OrdinalIgnoreCase))
        {
            return new PythonRuntime("cmd.exe", $"/c \"{candidatePath}\"", $"/c \"{candidatePath}\" --version");
        }

        return new PythonRuntime(candidatePath, string.Empty, "--version");
    }

    private static string DescribePythonRuntime(PythonRuntime runtime)
    {
        return string.IsNullOrWhiteSpace(runtime.PrefixArguments)
            ? runtime.Command
            : $"{runtime.Command} {runtime.PrefixArguments}";
    }

    private static bool CanExecute(string command, string arguments, string workingDirectory)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = command,
                    Arguments = arguments,
                    WorkingDirectory = workingDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };

            if (!process.Start())
            {
                return false;
            }

            if (!process.WaitForExit(5000))
            {
                process.Kill(true);
                return false;
            }

            return process.ExitCode == 0;
        }
        catch (Win32Exception)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static IEnumerable<string> GetPythonExeCandidates()
    {
        var candidates = new List<string>();

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            candidates.Add(Path.Combine(userProfile, "scoop", "shims", "python.exe"));
            candidates.Add(Path.Combine(userProfile, "scoop", "shims", "python.cmd"));
            candidates.Add(Path.Combine(userProfile, "scoop", "shims", "python3.exe"));
            candidates.Add(Path.Combine(userProfile, "scoop", "shims", "python3.cmd"));
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            var localPrograms = Path.Combine(localAppData, "Programs", "Python");
            if (Directory.Exists(localPrograms))
            {
                candidates.AddRange(Directory.GetFiles(localPrograms, "python.exe", SearchOption.AllDirectories));
            }

            var windowsApps = Path.Combine(localAppData, "Microsoft", "WindowsApps", "python.exe");
            candidates.Add(windowsApps);
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            var root = Path.Combine(programFiles, "Python");
            if (Directory.Exists(root))
            {
                candidates.AddRange(Directory.GetFiles(root, "python.exe", SearchOption.AllDirectories));
            }
        }

        return candidates.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private sealed record PythonRuntime(string Command, string PrefixArguments, string ProbeArguments);

    private static void WriteHeader()
    {
        Console.ForegroundColor = ConsoleColor.White;
        Console.WriteLine("==========================================");
        Console.WriteLine("              Xenia Builder               ");
        Console.WriteLine("==========================================");
        Console.ResetColor();
    }

    private static void WriteConfig(BuildConfig config)
    {
        Console.WriteLine($"Calisma klasoru : {config.WorkingDirectory}");
        Console.WriteLine($"Repo klasoru    : {config.RepositoryDirectory}");
        Console.WriteLine($"Branch          : {config.Branch}");
        Console.WriteLine($"Patch dosyasi   : {config.PatchFilePath}");
        Console.WriteLine($"Cikti klasoru   : {config.OutputDirectory}");
        Console.WriteLine($"Ek cikti        : {(string.IsNullOrWhiteSpace(config.MirrorOutputDirectory) ? "-" : config.MirrorOutputDirectory)}");
    }

    private static string Quote(string value)
    {
        return $"\"{value.Replace("\"", "\\\"")}\"";
    }

    private sealed class BuildConfig
    {
        public required string WorkingDirectory { get; init; }
        public required string RepositoryDirectory { get; init; }
        public required string Branch { get; init; }
        public required string PatchFilePath { get; init; }
        public required string OutputDirectory { get; init; }
        public string? MirrorOutputDirectory { get; init; }

        public static BuildConfig FromArgs(string[] args)
        {
            var workingDirectory = Directory.GetCurrentDirectory();
            var exeDirectory = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            var branch = GetArgValue(args, "--branch") ?? DefaultBranch;
            var repositoryDirectory = ResolvePath(workingDirectory, GetArgValue(args, "--repo-dir") ?? DefaultRepoName);
            var outputDirectory = ResolvePath(workingDirectory, GetArgValue(args, "--output-dir") ?? "output");
            var mirrorDirectory = GetArgValue(args, "--mirror-dir") ?? Environment.GetEnvironmentVariable("XENIA_BUILDER_MIRROR");
            if (!string.IsNullOrWhiteSpace(mirrorDirectory))
            {
                mirrorDirectory = ResolvePath(workingDirectory, mirrorDirectory);
            }

            var patchArg = GetArgValue(args, "--patch");
            var patchPath = ResolvePatchPath(patchArg, exeDirectory, workingDirectory);

            return new BuildConfig
            {
                WorkingDirectory = workingDirectory,
                RepositoryDirectory = repositoryDirectory,
                Branch = branch,
                PatchFilePath = patchPath,
                OutputDirectory = outputDirectory,
                MirrorOutputDirectory = mirrorDirectory
            };
        }

        private static string ResolvePatchPath(string? patchArg, string exeDirectory, string workingDirectory)
        {
            if (!string.IsNullOrWhiteSpace(patchArg))
            {
                var full = ResolvePath(workingDirectory, patchArg);
                if (!File.Exists(full))
                {
                    throw new FileNotFoundException("Verilen patch dosyasi bulunamadi.", full);
                }

                return full;
            }

            var exePatch = Path.Combine(exeDirectory, DefaultPatchName);
            if (File.Exists(exePatch))
            {
                return exePatch;
            }

            var cwdPatch = Path.Combine(workingDirectory, DefaultPatchName);
            if (File.Exists(cwdPatch))
            {
                return cwdPatch;
            }

            throw new FileNotFoundException(
                $"Patch dosyasi bulunamadi. '--patch <dosya>' ver veya {DefaultPatchName} dosyasini exe/calisma klasorune koy.");
        }

        private static string ResolvePath(string baseDirectory, string path)
        {
            return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(baseDirectory, path));
        }

        private static string? GetArgValue(string[] args, string key)
        {
            for (var i = 0; i < args.Length; i++)
            {
                if (!string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (i + 1 >= args.Length)
                {
                    throw new ArgumentException($"Arguman degeri eksik: {key}");
                }

                return args[i + 1];
            }

            return null;
        }
    }
}
