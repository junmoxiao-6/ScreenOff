// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 junmoxiao-6

using System;
using System.Drawing;
using System.Windows.Forms;

namespace ScreenOffTool
{
    /// <summary>让用户自己填「熄屏后多少分钟关机」，范围 1–1440 分钟。</summary>
    internal sealed class MinutesInputForm : Form
    {
        private readonly NumericUpDown _num;

        public int Value
        {
            get { return (int)_num.Value; }
        }

        public MinutesInputForm(int current)
        {
            Text = "自定义关机时间";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(316, 152);
            Font = new Font("Microsoft YaHei UI", 9.5f);

            Label tip = new Label();
            tip.Text = "熄屏后多少分钟自动关机？（1 – 1440）";
            tip.SetBounds(20, 18, 280, 22);
            Controls.Add(tip);

            _num = new NumericUpDown();
            _num.Minimum = 1;
            _num.Maximum = 1440;
            _num.Value = Math.Max(1, Math.Min(1440, current));
            _num.SetBounds(20, 50, 120, 26);
            _num.TextAlign = HorizontalAlignment.Right;
            Controls.Add(_num);

            Label unit = new Label();
            unit.Text = "分钟";
            unit.ForeColor = Color.Gray;
            unit.SetBounds(148, 54, 50, 22);
            Controls.Add(unit);

            Label hint = new Label();
            hint.Text = "屏幕一亮即取消，不会误关。";
            hint.ForeColor = Color.Gray;
            hint.SetBounds(20, 84, 280, 20);
            Controls.Add(hint);

            Button ok = new Button();
            ok.Text = "确定";
            ok.DialogResult = DialogResult.OK;
            ok.SetBounds(146, 112, 70, 30);
            Controls.Add(ok);

            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.DialogResult = DialogResult.Cancel;
            cancel.SetBounds(226, 112, 70, 30);
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;
        }
    }
}
