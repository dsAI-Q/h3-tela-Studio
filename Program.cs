// Program.cs - 入口
using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace TelaStudio
{
    static class Program
    {
        [DllImport("kernel32.dll")]
        static extern bool AttachConsole(int dwProcessId);

        [DllImport("kernel32.dll")]
        static extern bool AllocConsole();

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--selftest")
            {
                // winexe 没有控制台，借一个
                if (!AttachConsole(-1)) AllocConsole();
                int rc = SelfTest.Run();
                Console.WriteLine(rc == 0 ? "SELFTEST OK" : "SELFTEST FAILED");
                Console.Out.Flush();
                Environment.Exit(rc);
            }

            bool created;
            using (Mutex mutex = new Mutex(true, "tela-Studio_SingleInstance_v1", out created))
            {
                if (!created)
                {
                    MessageBox.Show("tela-Studio 已经在运行了。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
            }
        }
    }
}
