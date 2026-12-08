// LoraDialog.cs - 多 LoRA 选择（主下拉是第 1 个，这里再挂最多 4 个：文件 + 强度）
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace TelaStudio
{
    public class LoraDialog : Form
    {
        public List<LoraPick> Result = new List<LoraPick>();

        readonly List<string> files = new List<string>();
        readonly ComboBox[] combos = new ComboBox[4];
        readonly NumericUpDown[] strengths = new NumericUpDown[4];

        /// <summary>files：models\loras 下的文件名；current：当前已挂的第 2~5 个。</summary>
        public LoraDialog(List<string> loraFiles, IList<LoraPick> current, string firstLora)
        {
            if (loraFiles != null) files.AddRange(loraFiles);

            Text = "多 LoRA（最多 5 个）";
            ClientSize = new Size(600, 300);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Font = new Font("Microsoft YaHei UI", 9F);

            Label tip = new Label();
            tip.AutoSize = false;
            tip.SetBounds(16, 10, 566, 44);
            tip.Text = "第 1 个 LoRA 用主界面上的下拉（强度固定 1.0）："
                     + (string.IsNullOrEmpty(firstLora) ? "（现在没挂）" : firstLora) + "\n"
                     + "这里再挂最多 4 个（比如：加速 + 人物 + 风格）。强度 0 或选「（不挂）」= 这一栏不生效。";
            tip.ForeColor = Color.Gray;
            Controls.Add(tip);

            for (int i = 0; i < 4; i++)
            {
                int y = 62 + i * 44;

                Label lb = new Label();
                lb.AutoSize = false;
                lb.SetBounds(16, y + 3, 64, 20);
                lb.Text = "LoRA " + (i + 2);
                Controls.Add(lb);

                ComboBox cb = new ComboBox();
                cb.SetBounds(84, y, 372, 24);
                cb.DropDownStyle = ComboBoxStyle.DropDownList;
                cb.DropDownWidth = 560;
                cb.Items.Add("（不挂）");
                foreach (string f in files) cb.Items.Add(f);
                cb.SelectedIndex = 0;
                cb.SelectedIndexChanged += delegate(object s, EventArgs e) { SyncStrength(); };
                Controls.Add(cb);
                combos[i] = cb;

                NumericUpDown num = new NumericUpDown();
                num.SetBounds(470, y, 90, 24);
                num.DecimalPlaces = 2;
                num.Minimum = 0m;
                num.Maximum = 2m;
                num.Increment = 0.05m;
                num.Value = 1.0m;
                Controls.Add(num);
                strengths[i] = num;
            }

            Label hint = new Label();
            hint.AutoSize = false;
            hint.SetBounds(16, 244, 566, 20);
            hint.ForeColor = Color.Gray;
            hint.Text = "同名文件选两次只会挂一次；DWD 适配器（pi_h3 / dwd_adapter）不能和别的 LoRA 混用。";
            Controls.Add(hint);

            Button ok = new Button();
            ok.Text = "确定";
            ok.SetBounds(400, 264, 84, 26);
            ok.Click += delegate { Collect(); };
            Controls.Add(ok);
            AcceptButton = ok;

            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.SetBounds(496, 264, 84, 26);
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(cancel);
            CancelButton = cancel;

            Apply(current);
            SyncStrength();
        }

        void Apply(IList<LoraPick> current)
        {
            if (current == null) return;
            for (int i = 0; i < 4; i++)
            {
                LoraPick p = i < current.Count ? current[i] : null;
                if (p == null || p.IsEmpty) continue;
                int index = combos[i].Items.IndexOf(p.Name);
                if (index < 0) { combos[i].Items.Add(p.Name); index = combos[i].Items.Count - 1; }
                combos[i].SelectedIndex = index;
                decimal v = (decimal)p.Strength;
                if (v < strengths[i].Minimum) v = strengths[i].Minimum;
                if (v > strengths[i].Maximum) v = strengths[i].Maximum;
                strengths[i].Value = v;
            }
        }

        void SyncStrength()
        {
            for (int i = 0; i < 4; i++)
            {
                bool on = combos[i].SelectedIndex > 0;
                strengths[i].Enabled = on;
                if (on && strengths[i].Value <= 0) strengths[i].Value = 1.0m;
            }
        }

        void Collect()
        {
            List<LoraPick> picks = new List<LoraPick>();
            List<string> seen = new List<string>();
            for (int i = 0; i < 4; i++)
            {
                if (combos[i].SelectedIndex <= 0) continue;
                string name = combos[i].Items[combos[i].SelectedIndex].ToString();
                if (seen.Contains(name)) continue;      // 同名只挂一次
                seen.Add(name);
                if (strengths[i].Value <= 0) continue;  // 强度 0 = 不生效
                picks.Add(new LoraPick(name, (double)strengths[i].Value));
            }
            Result = picks;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
