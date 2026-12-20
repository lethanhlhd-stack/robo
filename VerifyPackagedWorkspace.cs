using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

static class VerifyPackagedWorkspace
{
    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string exe = Path.GetFullPath(args[0]);
        string expected = Path.GetFullPath(args[1]);
        int exit = 1;
        var type = Assembly.LoadFrom(exe).GetType("TramMa.MainWindow", true);
        using (var app = (Form)Activator.CreateInstance(type))
        {
            app.ShowInTaskbar = false;
            app.Opacity = 0;
            app.Shown += async (sender, eventArgs) =>
            {
                try
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    var label = (Label)type.GetField("folderText", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app);
                    var isScanning = type.GetField("scanning", BindingFlags.NonPublic | BindingFlags.Instance);
                    while ((label.Text != expected || (bool)isScanning.GetValue(app)) && watch.ElapsedMilliseconds < 10000)
                        await Task.Delay(50);
                    if (label.Text != expected || (bool)isScanning.GetValue(app))
                        throw new InvalidOperationException("Workspace was not opened: " + label.Text);
                    var list = (ListView)type.GetField("files", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app);
                    Console.WriteLine("PASS: packaged Robo automatically opened " + label.Text + " and listed " + list.Items.Count + " files.");
                    if (args.Length >= 3 && args[2] == "web")
                    {
                        var button = (Button)type.GetField("web", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app);
                        while (!button.Enabled && watch.ElapsedMilliseconds < 10000) await Task.Delay(50);
                        var prompt = (TextBox)type.GetField("prompt", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app);
                        var chat = (RichTextBox)type.GetField("transcript", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app);
                        prompt.Text = "tổng thống hoa kỳ là ai";
                        button.PerformClick();
                        while (!chat.Text.Contains("whitehouse.gov/administration/") && watch.ElapsedMilliseconds < 35000) await Task.Delay(50);
                        if (!chat.Text.Contains("Donald J. Trump") || !chat.Text.Contains("https://www.whitehouse.gov/administration/"))
                            throw new InvalidOperationException("Robo 1.6 did not show the expected live web answer and source.");
                        Console.WriteLine("PASS: packaged Robo checked the question using the White House source.");
                    }
                    exit = 0;
                }
                catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
                finally { app.Close(); }
            };
            Application.Run(app);
        }
        return exit;
    }
}
