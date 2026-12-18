using System;

using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyFileVersion("1.9.0.0")]
internal static class FramewayLauncher {
    // Escape Windows argv without sending media paths through a command shell.
    static string Quote(string value) {
        var result = new StringBuilder().Append('"');
        int slashes = 0;
        foreach (char ch in value) {
            if (ch == '\\') { slashes++; continue; }
            result.Append('\\', ch == '"' ? slashes * 2 + 1 : slashes);
            result.Append(ch);
            slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    [STAThread]
    static int Main(string[] args) {
        bool test = args.Length == 2 && args[0] == "--test";
        try {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string dll = Path.Combine(dir, "Frameway.dll");
            string runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
            if (!File.Exists(dll) || !File.Exists(runtime)) throw new FileNotFoundException("Frameway requires Frameway.dll and .NET 8 Desktop Runtime (x64).");
            var command = new StringBuilder(Quote(dll));
            foreach (string arg in args) command.Append(' ').Append(Quote(arg));
            var start = new ProcessStartInfo(runtime, command.ToString()) {
                UseShellExecute = false, CreateNoWindow = true,
                WorkingDirectory = Environment.CurrentDirectory
            };
            using (var player = Process.Start(start)) {
                if (test) { player.WaitForExit(); return player.ExitCode; }
            }
            return 0;
        } catch (Exception ex) {
            if (!test) MessageBox.Show(ex.Message, "Frameway", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
