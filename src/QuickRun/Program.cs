namespace QuickRun;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        using var menu = new ContextMenuStrip();
        using var icon = new NotifyIcon
        {
            Text = "Quick Run", Icon = SystemIcons.Application, ContextMenuStrip = menu, Visible = true
        };
        menu.Items.Add("退出", null, (_, _) => Application.ExitThread());
        Application.Run();
    }
}
