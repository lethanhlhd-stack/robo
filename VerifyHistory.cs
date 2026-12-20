using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using TramMa;

static class VerifyHistory
{
    sealed class Model : HttpMessageHandler
    {
        public string LastInput;
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string result;
            if (request.RequestUri.AbsolutePath == "/api/tags")
                result = "{\"models\":[{\"name\":\"test-model\"}]}";
            else
            {
                LastInput = await request.Content.ReadAsStringAsync();
                Calls++;
                string content = LastInput.Contains("chuẩn bị báo cáo")
                    ? "{\"actions\":[{\"action\":\"create_folder\",\"source\":\"\",\"destination\":\"BaoCao\"}]}"
                    : "Robo trả lời bằng tiếng Việt.";
                result = new JavaScriptSerializer().Serialize(new {
                    message = new { content = content }, done_reason = "stop"
                });
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(result, Encoding.UTF8, "application/json") };
        }
    }

    [STAThread]
    static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Control.CheckForIllegalCrossThreadCalls = true;
        string fixture = Path.Combine(Environment.CurrentDirectory, "work", "history-test-" + Guid.NewGuid().ToString("N"));
        string project = Path.Combine(fixture, "project");
        string savedDirectory = Path.Combine(fixture, "portable");
        string blocked = Path.Combine(fixture, "blocked");
        string preference = Path.Combine(fixture, "last-workspace.cfg");
        string document = Path.Combine(project, "ghi-chu.txt");
        string report = Path.Combine(project, "bao-cao");
        Directory.CreateDirectory(project);
        File.WriteAllText(preference, project);
        File.WriteAllText(blocked, "A file prevents writing the primary history directory.");
        var store = new ConversationStore(Path.Combine(blocked, "history"), savedDirectory);
        try
        {
            var firstModel = new Model();
            Run(new MainWindow(new Ollama(firstModel), preference, historyStore: store), async app =>
            {
                var prompt = Get<TextBox>(app, "prompt");
                var transcript = Get<RichTextBox>(app, "transcript");
                prompt.Text = "Ghi nhớ ví dụ phiên đầu về mã nguồn";
                await (Task)Invoke(app, "Send");
                Require(transcript.Text.Contains("Ghi nhớ ví dụ phiên đầu"), "chat received");

                prompt.Text = "Tạo tệp ghi-chu.txt với nội dung Ghi chú thử";
                await (Task)Invoke(app, "Send");
                Get<Button>(app, "apply").PerformClick();
                await Wait(() => File.Exists(document) && Get<Button>(app, "send").Enabled, "approved file written");

                prompt.Text = "tạo thư mục bao-cao";
                await WithDialog(app, "Send", "Robo · Duyệt tác vụ PC", dialog =>
                {
                    Require(!Directory.Exists(report), "folder only proposed");
                    Click(dialog, "Thực thi");
                });
                Require(Directory.Exists(report), "approved task executed");
            });
            var stored = store.List().Single();
            Require(File.Exists(Path.Combine(savedDirectory, stored.Id + ".json")) && stored.WorkspaceRoot == project,
                "local fallback saved the project conversation");
            Require(stored.Operations.Count == 2 && stored.ModelHistory.Count >= 2 &&
                stored.Operations.Any(operation => operation.Text.Contains("ghi-chu.txt")) &&
                stored.Operations.Any(operation => operation.Text.Contains("bao-cao")), "file and PC records persisted");

            var secondModel = new Model();
            Run(new MainWindow(new Ollama(secondModel), preference, historyStore: store), async app =>
            {
                var prompt = Get<TextBox>(app, "prompt");
                var transcript = Get<RichTextBox>(app, "transcript");
                Require(!transcript.Text.Contains("Ghi nhớ ví dụ phiên đầu"),
                    "previous conversation deferred after reopening");
                await WithDialog(app, "ShowHistory", "Robo · Lịch sử", dialog =>
                {
                    var tabs = Children(dialog).OfType<TabControl>().Single();
                    Require(tabs.TabPages[0].Controls.OfType<RichTextBox>().Single().Text.Contains("Ghi nhớ ví dụ phiên đầu"), "archived chat view");
                    Require(tabs.TabPages[1].Controls.OfType<RichTextBox>().Single().Text.Contains("bao-cao"), "archived action view");
                    Require(Children(dialog).OfType<Button>().Single(button => button.Text == "Xóa cuộc trò chuyện").Enabled,
                        "selected history can be deleted");
                    Click(dialog, "Đóng");
                });
                prompt.Text = "Nhắc lại ví dụ trước về mã nguồn";
                await (Task)Invoke(app, "Send");
                Require(transcript.Text.Contains("Ghi nhớ ví dụ phiên đầu") && transcript.Text.Contains("bao-cao"),
                    "conversation restored when sending the first question");
                Require(secondModel.LastInput.Contains("Ghi nhớ ví dụ phiên đầu") && secondModel.LastInput.Contains("RECENT LOCAL OPERATIONS") &&
                    secondModel.LastInput.Contains("bao-cao"), "prior chat and operations reach local model");

                Get<Button>(app, "newChat").PerformClick();
                Require(!transcript.Text.Contains("Ghi nhớ ví dụ phiên đầu"), "new session creates a fresh transcript");
                Get<ComboBox>(app, "models").Items.Clear();
                prompt.Text = "Robo đã làm những gì rồi?";
                Require(Get<Button>(app, "send").Enabled, "history is available without Ollama");
                Get<Button>(app, "send").PerformClick();
                Require(transcript.Text.Contains("Đã tạo tệp ghi-chu.txt") && transcript.Text.Contains("bao-cao") &&
                    secondModel.Calls == 1, "history question uses the project's actual records");

                await WithDialog(app, "ShowHistory", "Robo · Lịch sử", dialog =>
                {
                    var list = Children(dialog).OfType<ListBox>().Single();
                    Require(list.Items.Count == 2, "both conversations are available");
                    list.SelectedIndex = list.Items.Cast<string>().ToList().FindIndex(item => item.Contains("Ghi nhớ"));
                    Click(dialog, "Tiếp tục chat");
                });
                Require(transcript.Text.Contains("Ghi nhớ ví dụ phiên đầu"), "earlier conversation resumed");
            });
            Require(store.List().Count == 2, "switching chats preserves both files");
            var simultaneous = store.List().First();
            var stale = store.List().First();
            store.Save(simultaneous);
            store.Save(stale);
            Require(stale.Id != simultaneous.Id && store.List().Count == 3, "concurrent saves preserve both branches");
            Run(new MainWindow(new Ollama(new Model()), preference, historyStore: store), async app =>
            {
                var active = store.List().First(chat => chat.Id == simultaneous.Id);
                Invoke(app, "RestoreConversation", active, false);
                Invoke(app, "DeleteConversation", active);
                Require(Get<SavedChat>(app, "activeChat").Id != active.Id &&
                    !Get<RichTextBox>(app, "transcript").Text.Contains("Ghi nhớ ví dụ phiên đầu"),
                    "deleted active chat is cleared");
                Require(store.List().Count == 2 && !store.List().Any(chat => chat.Id == active.Id),
                    "deleting the active chat leaves other histories");
                try
                {
                    store.Save(active);
                    throw new InvalidOperationException("A stale window recreated a deleted chat.");
                }
                catch (IOException) { }
                await Task.FromResult(0);
            });
            string copy = Path.Combine(project, stale.Id + ".json");
            try
            {
                File.Copy(Path.Combine(savedDirectory, stale.Id + ".json"), copy);
                var both = new ConversationStore(project, savedDirectory);
                both.Delete(stale.Id);
                both.Delete(stale.Id);
                Require(!File.Exists(copy) && !File.Exists(Path.Combine(savedDirectory, stale.Id + ".json")) &&
                    both.List().Count == 1, "both copies are removed and repeated deletion is safe");
            }
            finally { File.Delete(copy); }
            var ruleModel = new Model();
            Run(new MainWindow(new Ollama(ruleModel), preference), async app =>
            {
                await WithDialog(app, "ShowWorkRules", "Dạy Robo", dialog =>
                {
                    var editors = Children(dialog).OfType<TextBox>().ToList();
                    editors[0].Text = "Quy tac PC: BaoCao";
                    editors[1].Text = "Quy tac code: Python type hints";
                    Click(dialog, "Lưu quy tắc");
                });
                var rules = WorkRules.Load(Path.Combine(fixture, "work-rules.json"));
                Require(rules.Pc.Contains("BaoCao") && rules.Code.Contains("type hints"), "work rules persisted");
                var prompt = Get<TextBox>(app, "prompt");
                prompt.Text = "Giải thích một hàm Python";
                await (Task)Invoke(app, "Send");
                Require(ruleModel.LastInput.Contains("Python type hints") && !ruleModel.LastInput.Contains("Quy tac PC"), "code rules scoped to code");
                prompt.Text = "Tác vụ PC: chuẩn bị báo cáo";
                await WithDialog(app, "Send", "Robo · Duyệt tác vụ PC", dialog =>
                {
                    Require(ruleModel.LastInput.Contains("Quy tac PC: BaoCao") && !ruleModel.LastInput.Contains("Python type hints"),
                        "PC rules scoped to planning");
                    Require(!Directory.Exists(Path.Combine(project, "BaoCao")), "learned rule requires approval");
                    Click(dialog, "Hủy");
                });
                Require(!Directory.Exists(Path.Combine(project, "BaoCao")), "cancel blocks learned operation");
            });
            Console.WriteLine("PASS: reopened conversation and model context, both history tabs, offline action memory, concurrent save, local fallback, active deletion and removal of both history copies.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally
        {
            if (File.Exists(document)) File.Delete(document);
            if (Directory.Exists(report)) Directory.Delete(report);
            if (Directory.Exists(project)) Directory.Delete(project);
            if (Directory.Exists(savedDirectory))
            {
                foreach (var file in Directory.GetFiles(savedDirectory)) File.Delete(file);
                Directory.Delete(savedDirectory);
            }
            File.Delete(preference);
            File.Delete(Path.Combine(fixture, "work-rules.json"));
            File.Delete(blocked);
            Directory.Delete(fixture);
        }
    }

    static void Run(MainWindow app, Func<MainWindow, Task> test)
    {
        Exception fault = null;
        using (app)
        {
            app.Shown += async (sender, args) =>
            {
                try
                {
                    await (Task)Invoke(app, "LoadRememberedWorkspace");
                    Require(Get<ComboBox>(app, "models").Items.Count == 0, "model connection deferred at startup");
                    await test(app);
                }
                catch (Exception ex) { fault = ex; }
                finally { app.Close(); }
            };
            Application.Run(app);
        }
        if (fault != null) throw fault;
    }

    static async Task WithDialog(MainWindow app, string method, string title, Action<Form> inspect)
    {
        bool seen = false;
        Exception fault = null;
        using (var timer = new System.Windows.Forms.Timer { Interval = 30 })
        {
            timer.Tick += (sender, args) =>
            {
                var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == title);
                if (dialog == null) return;
                timer.Stop();
                seen = true;
                try { inspect(dialog); }
                catch (Exception ex) { fault = ex; dialog.Close(); }
            };
            timer.Start();
            var pending = Invoke(app, method) as Task;
            if (pending != null) await pending;
        }
        if (fault != null) throw fault;
        Require(seen, title);
    }

    static async Task Wait(Func<bool> condition, string label)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && timer.ElapsedMilliseconds < 6000) await Task.Delay(25);
        Require(condition(), label);
    }

    static void Click(Form form, string label)
    {
        Children(form).OfType<Button>().Single(button => button.Text == label).PerformClick();
    }

    static IEnumerable<Control> Children(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (Control descendant in Children(child)) yield return descendant;
        }
    }

    static T Get<T>(MainWindow app, string name)
    {
        return (T)app.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(app);
    }

    static object Invoke(MainWindow app, string method, params object[] arguments)
    {
        return app.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(app, arguments);
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
