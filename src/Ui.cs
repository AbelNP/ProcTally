using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ProcTally
{
    /// <summary>Shared colours, control factories and settings parsing.</summary>
    static class Ui
    {
        public const string AppTitle = "ProcTally 負載小秤";
        public static readonly Color Alert = Color.FromArgb(0xb8, 0x24, 0x25), Ink = Color.FromArgb(0x19, 0x19, 0x19), Ink2 = Color.FromArgb(0x66, 0x66, 0x66);
        public static readonly Color Page = Color.FromArgb(0xf9, 0xf9, 0xf9);

        public static void Setup(Form f)
        {
            f.Font = new Font("Microsoft JhengHei UI", 9f);
            f.AutoScaleDimensions = new SizeF(96, 96);
            f.AutoScaleMode = AutoScaleMode.Dpi;
            f.BackColor = Page;
            f.ShowIcon = false;
        }
        public static Icon BarsIcon()
        {
            using (var b = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(b))
                using (var blue = new SolidBrush(Color.FromArgb(0x25, 0x7d, 0xe0)))
                using (var orange = new SolidBrush(Color.FromArgb(0xf4, 0x72, 0x30)))
                {
                    g.Clear(Color.White);
                    g.FillRectangle(blue, 3, 16, 7, 13);
                    g.FillRectangle(orange, 13, 4, 7, 25);
                    g.FillRectangle(blue, 23, 10, 7, 19);
                }
                return Icon.FromHandle(b.GetHicon());     // one icon for the life of the process
            }
        }
        public static ComboBox Combo(int width, params string[] items)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width };
            c.Items.AddRange(items);
            c.SelectedIndex = 0;
            return c;
        }
        public static NumericUpDown Num(decimal min, decimal max, decimal v, int places)
        {
            return new NumericUpDown { Minimum = min, Maximum = max, Value = v, DecimalPlaces = places, Width = 62 };
        }
        public static Button Btn(string t, int width) { return new Button { Text = t, Width = width, Height = 27, UseVisualStyleBackColor = true }; }
        public static Label Caption(string t) { return new Label { Text = t, AutoSize = true, ForeColor = Ink2, Anchor = AnchorStyles.Left, Margin = new Padding(3, 0, 0, 0) }; }
        public static FlowLayoutPanel Row(params Control[] c)
        {
            var p = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Margin = Padding.Empty };
            p.Controls.AddRange(c);
            return p;
        }

        /// <summary>A caption and its control that wrap to the next line together.</summary>
        public static Control Pair(string caption, Control c)
        {
            var p = Row(Caption(caption), c);
            p.Dock = DockStyle.None;
            p.WrapContents = false;
            return p;
        }

        public static void Pick(Dictionary<string, string> v, string key, ComboBox c)
        {
            string s; int i;
            if (v.TryGetValue(key, out s) && int.TryParse(s, out i) && i >= 0 && i < c.Items.Count) c.SelectedIndex = i;
        }
        public static void Pick(Dictionary<string, string> v, string key, NumericUpDown c)
        {
            string s; decimal d;
            if (v.TryGetValue(key, out s) && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out d) && d >= c.Minimum && d <= c.Maximum) c.Value = d;
        }
    }
}
