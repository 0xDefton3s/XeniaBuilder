using System.Diagnostics;
using System.Xml.Linq;

namespace XeniaBuilder
{
    internal class Program
    {
        static void runCommand(string command, string args, string path, EventHandler e)
        {
            Process process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = command,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = path,
                    RedirectStandardOutput = true
                },
                EnableRaisingEvents = true
            };
            process.Exited += e;
            process.Start();
            process.WaitForExit();
        }

        static async Task<string> runCommand(string command, string args, string path)
        {
            Process process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = command,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = path,
                    RedirectStandardOutput = true,
                },
            };
            process.Start();
            string output = await process.StandardOutput.ReadToEndAsync();
            process.WaitForExit();
            return output;
        }
        static void Main(string[] args)
        {
            string dir = "C:\\Users\\Caner\\xenia-canary";
            string branch = "canary_experimental";
            string x = "";
            string exeDir = Path.GetDirectoryName(Environment.ProcessPath);
            Console.WriteLine("Xenia Builder @Deftones");
            Directory.SetCurrentDirectory(dir);
            if (File.Exists("xenia_canary.exe")) File.Delete("xenia_canary.exe");
            if (Directory.Exists("build")) Directory.Delete("build",true);
            Console.WriteLine("Xenia updating...");
            x= runCommand("git", "checkout "+branch, dir).Result;
            x= runCommand("git", "reset --hard", dir).Result;
            x= runCommand("git", "pull --rebase", dir).Result;
            x= runCommand("git", "-c fetch.recurseSubmodules=on-demand submodule update --init", dir).Result;
            x= runCommand("xb.bat", "premake", dir).Result;
            Console.WriteLine("Xenia updated.");
            Console.WriteLine("Xenia patching...");
            x = runCommand("git", "apply --reject --whitespace=fix "+ exeDir + "\\Deftones.patch", dir).Result;
            Console.WriteLine("Xenia patched.");
            Console.WriteLine("Xenia building...");
            x = runCommand("xb.bat", "build --config=release", dir).Result;
            Console.WriteLine("Xenia build complete.");
            File.Copy("build\\bin\\Windows\\Release\\xenia_canary.exe", exeDir+"\\xenia_canary.exe",true);
            File.Copy("build\\bin\\Windows\\Release\\xenia_canary.exe", "H:\\xenia\\xenia_canary.exe",true);
            //Directory.Delete("build",true);
            Console.ReadKey();
        }
    }
}