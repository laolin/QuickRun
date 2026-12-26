using System.Security.Principal;
using QuickRun.UI;

namespace QuickRun;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--terminal", var executable, var arguments])
        {
            Environment.ExitCode = Native.Terminal.Run(executable, arguments);
            return;
        }
        ApplicationConfiguration.Initialize();
        Application.SetColorMode(SystemColorMode.System);
        using var identity = WindowsIdentity.GetCurrent();
        string name = $@"Local\QuickRun.{identity.User!.Value}";
        using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Show");
        using var instance = new Mutex(false, name, out bool primary);
        if (!primary)
        {
            activate.Set();
            return;
        }

        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".quick-run");
        try
        {
            using var form = new MainForm(folder);
            form.Shown += (_, _) => form.Listen(activate);
            Application.Run(form);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Quick Run 无法启动", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
