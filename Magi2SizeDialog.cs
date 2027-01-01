// Magi2SizeDialog.cs - MAGI-2 页「自定义…」的输入框
// 分辨率自定义：直接填宽/高像素；画幅自定义：填宽:高比，按当前档位像素量换算成 16 的倍数的宽高。
using System;
using System.Drawing;
using System.Windows.Forms;

namespace TelaStudio
{
    public class Magi2SizeDialog : Form
    {
        readonly bool aspectMode;
        NumericUpDown n1, n2;
        Label ratioLabel;

        public int ResultW, ResultH;
        public double AspectW = 16, AspectH = 9;

        public Magi2SizeDialog(int curW, int curH, bool forAspect)
        {
            aspectMode = forAspect;
            Text = forAspect ? "自定义画幅（宽比 : 高比）" : "自定义分辨率（宽 × 高）";
            ClientSize = new Size(450, 245);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Font = new Font("Microsoft YaHei UI", 9F);

            Label tip = new Label();
            tip.AutoSize = false;
            tip.SetBounds(16, 12, 418, 40);
            tip.Text = forAspect
                ? "填一个宽 : 高比（可写小数），按当前分辨率档的像素量换算出宽高。\r\n例如 5:3、2.35:1。"
                : "直接填像素宽、高。不是 16 的倍数会自动对齐到最近的 16 的倍数；范围 32–4096。";
            tip.ForeColor = Color.Gray;
            Controls.Add(tip);

            Label l1 = new Label();
            l1.AutoSize = false;
            l1.SetBounds(16, 69, 46, 22);
            l1.Text = forAspect ? "宽比" : "宽";
            Controls.Add(l1);

            n1 = new NumericUpDown();
            n1.SetBounds(68, 66, 130, 25);
            Controls.Add(n1);

            Label lx = new Label();
            lx.AutoSize = false;
            lx.SetBounds(212, 69, 22, 22);
            lx.Text = forAspect ? ":" : "×";
            Controls.Add(lx);

            Label l2 = new Label();
            l2.AutoSize = false;
            l2.SetBounds(244, 69, 46, 22);
            l2.Text = forAspect ? "高比" : "高";
            Controls.Add(l2);

            n2 = new NumericUpDown();
            n2.SetBounds(296, 66, 130, 25);
            Controls.Add(n2);

            if (forAspect)
            {
                n1.DecimalPlaces = 2;
                n2.DecimalPlaces = 2;
                n1.Minimum = 0.01m; n1.Maximum = 99999m; n1.Increment = 0.1m;
                n2.Minimum = 0.01m; n2.Maximum = 99999m; n2.Increment = 0.1m;

                // 如果当前宽高能对上某个预设画幅，优先用它更顺眼的整数比（如 16:9）；
                // 否则把当前宽高约分，作为默认值。
                double dw = 16, dh = 9;
                int match = MainForm.Magi2MatchAspectIndex(curW, curH);
                if (match >= 0)
                {
                    string[] ps = MainForm.Magi2AspectNames[match].Split(':');
                    double a, b;
                    if (ps.Length == 2
                        && double.TryParse(ps[0], System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out a)
                        && double.TryParse(ps[1], System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out b)
                        && a > 0 && b > 0) { dw = a; dh = b; }
                }
                else
                {
                    int g = Gcd(curW, curH);
                    if (g > 0) { dw = curW / g; dh = curH / g; }
                }
                decimal rw = (decimal)dw;
                decimal rh = (decimal)dh;
                if (rw > n1.Maximum) rw = curW;
                if (rh > n2.Maximum) rh = curH;
                n1.Value = Math.Max(n1.Minimum, Math.Min(n1.Maximum, rw));
                n2.Value = Math.Max(n2.Minimum, Math.Min(n2.Maximum, rh));

                ratioLabel = new Label();
                ratioLabel.AutoSize = false;
                ratioLabel.SetBounds(16, 102, 418, 20);
                ratioLabel.ForeColor = Color.Gray;
                Controls.Add(ratioLabel);
                n1.ValueChanged += delegate { SyncRatioLabel(); };
                n2.ValueChanged += delegate { SyncRatioLabel(); };
                SyncRatioLabel();
            }
            else
            {
                n1.Minimum = 32; n1.Maximum = 4096; n1.Increment = 16;
                n2.Minimum = 32; n2.Maximum = 4096; n2.Increment = 16;
                n1.Value = Math.Max(32, Math.Min(4096, curW));
                n2.Value = Math.Max(32, Math.Min(4096, curH));
                Label note = new Label();
                note.AutoSize = false;
                note.SetBounds(16, 102, 418, 34);
                note.ForeColor = Color.Gray;
                note.Text = "提示：也可随时直接改主界面 LoRA 右边那两个「宽 × 高」数字框。";
                Controls.Add(note);
            }

            Button ok = new Button();
            ok.Text = "确定";
            ok.SetBounds(250, 200, 84, 28);
            ok.Click += delegate { AcceptInput(); };
            Controls.Add(ok);
            AcceptButton = ok;

            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.SetBounds(346, 200, 84, 28);
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(cancel);
            CancelButton = cancel;
        }

        static int Gcd(int a, int b)
        {
            a = Math.Abs(a); b = Math.Abs(b);
            while (b != 0) { int t = a % b; a = b; b = t; }
            return a;
        }

        void SyncRatioLabel()
        {
            if (ratioLabel == null) return;
            ratioLabel.Text = "比例 " + ((double)n1.Value).ToString("0.##") + " : "
                + ((double)n2.Value).ToString("0.##");
        }

        void AcceptInput()
        {
            if (aspectMode)
            {
                double a = (double)n1.Value, b = (double)n2.Value;
                if (!(a > 0) || !(b > 0))
                {
                    MessageBox.Show(this, "宽比和高比都要大于 0。", "提示");
                    return;
                }
                AspectW = a; AspectH = b;
            }
            else
            {
                int w = (int)n1.Value, h = (int)n2.Value;
                // 用户只填数字，不用自己算：自动夹到 32–4096 并对齐到最近的 16 倍数
                ResultW = MainForm.Magi2Snap16(w);
                ResultH = MainForm.Magi2Snap16(h);
                if (ResultW != w) n1.Value = ResultW;
                if (ResultH != h) n2.Value = ResultH;
            }
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
