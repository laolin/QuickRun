using System.Diagnostics;

namespace QuickRun.UI;

internal static class Ui
{
    public static readonly Color Blue = Color.FromArgb(31, 79, 170);
    public static readonly Color Ink = Color.FromArgb(27, 41, 63);
    public static readonly Color Muted = Color.FromArgb(83, 99, 122);
    public static readonly Color Red = Color.FromArgb(172, 45, 48);
    public static readonly Color Green = Color.FromArgb(0, 116, 88);

    public static Button Button(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text, Width = 32 + text.Length * 14, Height = 32,
            Margin = new Padding(4, 2, 0, 2), FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
            FlatAppearance = { BorderSize = 1, BorderColor = primary ? Blue : Color.FromArgb(204, 214, 228) },
            BackColor = primary ? Blue : Color.White, ForeColor = primary ? Color.White : Ink
        };
        if (primary) button.EnabledChanged += (_, _) =>
            button.BackColor = button.Enabled ? Blue : Color.FromArgb(229, 236, 249);
        return button;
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
            ForeColor = Ink, Margin = Padding.Empty, ShowItemToolTips = true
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
