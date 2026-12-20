using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using TramMa;

static class VerifyWeddingUi
{
    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Control.CheckForIllegalCrossThreadCalls = true;
        var workspace = new Workspace(args[0]);
        string folder = args[1];
        var before = Directory.GetFiles(folder).OrderBy(path => path).ToArray();
        int alreadyNamed = before.Count(path =>
            System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileNameWithoutExtension(path), @"^Ảnh cưới \d+$"));
        int exit = 1;
        using (var app = new MainWindow(new Ollama()) { Opacity = 0, ShowInTaskbar = false })
        {
            app.Shown += async (sender, eventArgs) =>
            {
                try
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var flags = BindingFlags.NonPublic | BindingFlags.Instance;
                    while ((bool)typeof(MainWindow).GetField("checking", flags).GetValue(app) && clock.ElapsedMilliseconds < 8000)
                        await Task.Delay(20);
                    typeof(MainWindow).GetMethod("SetWorkspace", flags).Invoke(app, new object[] { workspace });
                    var prompt = (TextBox)typeof(MainWindow).GetField("prompt", flags).GetValue(app);
                    prompt.Text = "đổi tên file ảnh trong thư mục thành tên hàng loạt theo mẫu \"Ảnh Cưới 1,2,3\"\n" + folder;
                    bool verified = false;
                    using (var timer = new Timer { Interval = 40 })
                    {
                        timer.Tick += (s, e) =>
                        {
                            var preview = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == "Robo · Duyệt tác vụ PC");
                            if (preview == null) return;
                            timer.Stop();
                            var layout = preview.Controls.OfType<TableLayoutPanel>().Single();
                            var description = layout.Controls.OfType<TextBox>().Single();
                            var prefix = layout.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<TextBox>().Single();
                            var buttons = layout.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>().ToList();
                            bool initial = prefix.Text == "Ảnh Cưới" && description.Text.Contains("Mẫu tên mới: Ảnh Cưới 1");
                            var run = buttons.Single(button => button.Text == "Thực thi");
                            prefix.Text = "Ảnh cưới/";
                            bool invalidBlocked = !run.Enabled;
                            prefix.Text = "Ảnh cưới";
                            verified = initial && invalidBlocked && run.Enabled == (alreadyNamed < 151) &&
                                description.Text.Contains("Mẫu tên mới: Ảnh cưới 1") && description.Text.Contains("Ảnh cưới 151.") &&
                                before.SequenceEqual(Directory.GetFiles(folder).OrderBy(path => path));
                            buttons.Single(button => button.Text == "Hủy").PerformClick();
                        };
                        timer.Start();
                        await (Task)typeof(MainWindow).GetMethod("Send", flags).Invoke(app, null);
                    }
                    if (!verified || !before.SequenceEqual(Directory.GetFiles(folder).OrderBy(path => path)))
                        throw new InvalidOperationException("The real-file preview or cancel did not behave as expected.");
                    prompt.Text = "là sao";
                    await (Task)typeof(MainWindow).GetMethod("Send", flags).Invoke(app, null);
                    var conversation = (RichTextBox)typeof(MainWindow).GetField("transcript", flags).GetValue(app);
                    if (!conversation.Text.Contains("Cửa sổ duyệt đã đóng") || !conversation.Text.Contains("Tác vụ đó chưa chạy"))
                        throw new InvalidOperationException("The follow-up did not explain the cancellation.");
                    if (alreadyNamed == 151)
                    {
                        prompt.Text = "Đổi tên tất cả ảnh theo mẫu : Ảnh cưới (n) " + folder;
                        await (Task)typeof(MainWindow).GetMethod("Send", flags).Invoke(app, null);
                        if (!conversation.Text.Contains("Các tệp đã có tên theo thứ tự yêu cầu."))
                            throw new InvalidOperationException("The correctly named photos should require no action.");
                    }
                    Console.WriteLine("PASS: the PC request preview isolated the prefix, blocked invalid input and preserved all files on Cancel.");
                    exit = 0;
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); }
                finally { app.Close(); }
            };
            Application.Run(app);
        }
        return exit;
    }
}
