using System;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("WindowLens Setup")]
[assembly: AssemblyProduct("WindowLens")]
[assembly: AssemblyVersion("2.1.0.0")]
[assembly: AssemblyFileVersion("2.1.0.0")]

internal static class Setup {
    static readonly string[] Files = {
        "WindowLens.exe", "server.py", "setup-mcp.ps1", "requirements.lock", "START-HERE.md"
    };

    // Extract only built-in, known resources. Refuse any existing destination.
    // Stage as a sibling so that an interrupted install cannot overwrite user files.
    static void Install(string directory) {
        string finalPath = Path.GetFullPath(directory);
        if (Directory.Exists(finalPath) || File.Exists(finalPath))
            throw new IOException("目标目录已存在。请另选一个新目录，现有文件将保持不变。");
        DirectoryInfo parent = Directory.GetParent(finalPath);
        if (parent == null) throw new IOException("请选择有效的新目录。");
        string stage = Path.Combine(parent.FullName, ".WindowLens-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try {
            foreach (string file in Files) {
                using (Stream input = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload." + file)) {
                    if (input == null) throw new InvalidDataException("缺少文件 " + file);
                    using (FileStream output = new FileStream(Path.Combine(stage,file),FileMode.CreateNew, FileAccess.Write))
                        input.CopyTo(output);
                }
            }
            Directory.Move(stage,finalPath);
        } finally {
            if (Directory.Exists(stage)) {
                foreach (string file in Files) File.Delete(Path.Combine(stage,file));
                Directory.Delete(stage,false);
            }
        }
    }

    [STAThread]
    static int Main(string[] args) {
        bool interactive = args.Length == 0;
        if (!interactive && (args.Length != 2 || args[0]!="--target" || string.IsNullOrWhiteSpace(args[1])))
            return 2;
        try {
            string target;
            if (interactive) {
                Application.EnableVisualStyles();
                using (var picker = new FolderBrowserDialog()) {
                    picker.Description = "WindowLens 2.1.0  |  选择安装位置。将在所选文件夹中新建 WindowLens-2.1.0 子目录。";
                    picker.SelectedPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    if (picker.ShowDialog()!=DialogResult.OK) return 0;
                    target = Path.Combine(picker.SelectedPath,"WindowLens-2.1.0");
                }
                if (MessageBox.Show("将安装只读命令行工具及可选的 MCP 配置脚本。\n\n"+target+
                    "\n\n不会联网、修改系统设置或写入 Codex 配置。是否继续？",
                    "安装 WindowLens 2.1.0", MessageBoxButtons.OKCancel,MessageBoxIcon.Information)
                    != DialogResult.OK) return 0;
            } else target=args[1];
            Install(target);
            if (interactive)
                MessageBox.Show("安装完成。\n\n"+target+"\n\n请打开目录中的 START-HERE.md 查看命令和 MCP 配置方法。","WindowLens 2.1.0");
            return 0;
        } catch (Exception error) {
            if(interactive) MessageBox.Show(error.Message,"安装未完成",MessageBoxButtons.OK,MessageBoxIcon.Error);
            return 1;
        }
    }
}
