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
                if (!AttachConsole(-1)) AllocConsole();
                int rc = SelfTest.Run();
                Console.WriteLine(rc == 0 ? "SELFTEST OK" : "SELFTEST FAILED");
                Console.Out.Flush();
                Environment.Exit(rc);
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            MainForm form = new MainForm();
            ParseAutoRun(args, form);

            bool created;
            using (Mutex mutex = new Mutex(true, "tela-Studio_SingleInstance_v1", out created))
            {
                if (!created)
                {
                    MessageBox.Show("tela-Studio 已经在运行了。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Application.Run(form);
            }
        }

        static string Arg(string[] a, string name, string def)
        {
            for (int i = 0; i < a.Length - 1; i++)
                if (a[i] == name) return a[i + 1];
            return def;
        }

        static bool ParseAutoRun(string[] a, MainForm f)
        {
            bool on = false;
            foreach (string s in a) if (s == "--auto-run") on = true;
            if (!on) return false;

            f.AutoRun = true;
            f.AutoMode = Arg(a, "--mode", "ref2va");
            f.AutoPrompt = Arg(a, "--prompt", "");
            string refs = Arg(a, "--refs", "");
            f.AutoRefs = refs.Length == 0 ? new string[0] : refs.Split(';');
            string rv = Arg(a, "--refvideos", "");
            f.AutoRefVideos = rv.Length == 0 ? new string[0] : rv.Split(';');
            string ra = Arg(a, "--refaudios", "");
            f.AutoRefAudios = ra.Length == 0 ? new string[0] : ra.Split(';');
            f.AutoFirst = Arg(a, "--first", "");
            f.AutoLast = Arg(a, "--last", "");
            int v;
            if (int.TryParse(Arg(a, "--w", "0"), out v)) f.AutoW = v;
            if (int.TryParse(Arg(a, "--h", "0"), out v)) f.AutoH = v;
            if (int.TryParse(Arg(a, "--steps", "0"), out v)) f.AutoSteps = v;
            if (int.TryParse(Arg(a, "--sec-ms", "0"), out v)) f.AutoSecMilli = v;
            f.AutoLora = Arg(a, "--lora", "");
            f.AutoSampler = Arg(a, "--sampler", "");
            double d;
            if (double.TryParse(Arg(a, "--cfg", "0"), out d)) f.AutoCfg = d;
            if (int.TryParse(Arg(a, "--crf", "0"), out v)) f.AutoCrf = v;
            f.AutoOut = Arg(a, "--out", "");

            string tela = Arg(a, "--tela", "");
            string models = Arg(a, "--models", "");
            if (tela.Length > 0) f.SetTelaPath(tela);
            if (models.Length > 0) f.SetModelsPath(models);
            return true;
        }
    }
}
