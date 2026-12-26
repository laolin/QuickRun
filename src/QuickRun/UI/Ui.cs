using System.Diagnostics;
using System.Runtime.InteropServices;

namespace QuickRun.UI;

internal static class Ui
{
    private static readonly bool Dark = Application.IsDarkModeEnabled;
    public static readonly Color Surface = Dark ? Color.FromArgb(32, 34, 40) : Color.White;
    public static readonly Color Output = Dark ? Color.FromArgb(20, 23, 30) : Color.FromArgb(245, 247, 251);
    public static readonly Color Divider = Dark ? Color.FromArgb(52, 57, 68) : Color.FromArgb(230, 235, 243);
    public static readonly Color Ink = Dark ? Color.FromArgb(231, 235, 243) : Color.FromArgb(27, 41, 63);
    public static readonly Color Muted = Dark ? Color.FromArgb(167, 180, 201) : Color.FromArgb(83, 99, 122);
    public static readonly Color Blue = Dark ? Color.FromArgb(133, 184, 255) : Color.FromArgb(31, 79, 170);
    public static readonly Color Red = Dark ? Color.FromArgb(255, 142, 141) : Color.FromArgb(172, 45, 48);
    private static readonly Color Green = Dark ? Color.FromArgb(100, 219, 174) : Color.FromArgb(0, 116, 88);
    private static readonly Color Border = Dark ? Color.FromArgb(78, 85, 99) : Color.FromArgb(204, 214, 228);
    private static readonly Color Action = Dark ? Color.FromArgb(46, 99, 188) : Blue;

    public static Button Button(string text, bool primary = false)
    {
        var button = new ThemedButton
        {
            Text = text, Width = 32 + text.Length * 14, Height = 32,
            Margin = new Padding(4, 2, 0, 2), FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
            FlatAppearance = { BorderSize = 1, BorderColor = primary ? Action : Border },
            BackColor = primary ? Action : Surface, ForeColor = primary ? Color.White : Ink
        };
        if (primary) button.EnabledChanged += (_, _) =>
            button.BackColor = button.Enabled ? Action : Divider;
        return button;
    }

    private sealed class ThemedButton : Button
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Enabled || !Dark) { base.OnPaint(e); return; }
            e.Graphics.Clear(BackColor);
            ControlPaint.DrawBorder(e.Graphics, ClientRectangle, Border, ButtonBorderStyle.Solid);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    public static FlowLayoutPanel Row(params Control[] children)
    {
        var row = new FlowLayoutPanel
        {
            AutoSize = true, WrapContents = false, Margin = Padding.Empty, Padding = Padding.Empty,
            Dock = DockStyle.Top, AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        row.Controls.AddRange(children);
        return row;
    }

    public static ListView List(params (string Name, int Width)[] columns)
    {
        var list = new BufferedList
        {
            Dock = DockStyle.Fill, FullRowSelect = true, MultiSelect = false, View = View.Details,
            HideSelection = false, BorderStyle = BorderStyle.None, HeaderStyle = ColumnHeaderStyle.Nonclickable,
            BackColor = Surface, ForeColor = Ink, Margin = Padding.Empty, ShowItemToolTips = true
        };
        foreach (var (name, width) in columns) list.Columns.Add(name, width);
        void SizeColumns()
        {
            for (int i = 0; i < columns.Length; i++)
                list.Columns[i].Width = list.LogicalToDeviceUnits(columns[i].Width);
        }
        list.HandleCreated += (_, _) => SizeColumns();
        list.DpiChangedAfterParent += (_, _) => SizeColumns();
        return list;
    }

    private sealed class BufferedList : ListView
    {
        public BufferedList() => DoubleBuffered = true;

        // The native group header keeps its dark blue text even on a dark list.
        [StructLayout(LayoutKind.Sequential)]
        private struct Notification { public nint Window, Id; public int Code; }

        [StructLayout(LayoutKind.Sequential)]
        private struct CustomDraw
        {
            public Notification Header;
            public int Stage;
            public nint DC;
            public int Left, Top, Right, Bottom;
            public nint Item;
            public int State;
            public nint Data;
            public int TextColor, Background, SubItem, ItemType;
        }

        protected override unsafe void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            const int reflectedNotify = 0x204e, customDraw = -12, postPaint = 2, groupItem = 1;
            if (!Dark || m.Msg != reflectedNotify || m.LParam == 0) return;
            var draw = (CustomDraw*)m.LParam;
            if (draw->Header.Code != customDraw || draw->Stage != postPaint || draw->ItemType != groupItem) return;

            foreach (ListViewGroup group in Groups)
            {
                if (group.Items.Count == 0) continue;
                int firstRow = group.Items[0].Bounds.Top;
                if (firstRow <= draw->Top || firstRow >= draw->Bottom) continue;
                var area = Rectangle.FromLTRB(draw->Left, draw->Top, draw->Right, firstRow);
                using var graphics = Graphics.FromHdc(draw->DC);
                using var brush = new SolidBrush(BackColor);
                graphics.FillRectangle(brush, area);
                TextRenderer.DrawText(graphics, group.Header, Font, area, Blue, TextFormatFlags.VerticalCenter
                    | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                break;
            }
        }
    }

    public static Color StateColor(RunState? state) => state switch
    {
        RunState.Succeeded => Green,
        RunState.Running or RunState.Starting => Blue,
        RunState.Failed or RunState.StartFailed or RunState.StopFailed or RunState.Interrupted => Red,
        _ => Muted
    };

    public static void Open(Control owner, string file)
    {
        try
        {
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, ex.Message, "无法打开", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
