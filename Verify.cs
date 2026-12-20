using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace TramMa
{
    internal static class Verify
    {
        sealed class Stub : HttpMessageHandler
        {
            public int Chats;
            public string ChatPayload;
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                Require(request.RequestUri.Host == "127.0.0.1", "loopback backend");
                var json = new JavaScriptSerializer();
                if (request.RequestUri.AbsolutePath == "/api/tags")
                {
                    return Respond("{\"models\":[{\"name\":\"qwen2.5-coder:3b\"},{\"name\":\"x:cloud\"},{\"name\":\"alias\",\"remote_host\":\"https://ollama.com\"}]}");
                }
                Chats++;
                ChatPayload = await request.Content.ReadAsStringAsync();
                var body = json.Deserialize<Dictionary<string, object>>(ChatPayload);
                Require((string)body["model"] == "qwen2.5-coder:3b", "chosen model");
                Require((bool)body["stream"] == false, "response mode");
                if (ChatPayload.Contains("CANCEL-ME")) await Task.Delay(5000, token);
                bool editing = body.ContainsKey("format");
                Require(request.RequestUri.AbsolutePath == "/api/chat", "chat backend");
                if (editing && ChatPayload.Contains("CHECK-PENDING"))
                    return Respond(json.Serialize(new { message = new Message("assistant",
                        json.Serialize(new Proposal { message = "Đã tạo tệp extra.md.", edits = new List<Edit>() })),
                        done_reason = "stop" }));
                var result = editing ? json.Serialize(new Proposal {
                    message = "Đã tạo tệp extra.md.",
                    edits = new List<Edit> {
                        new Edit { path = "main.js", content = "const answer = 42;\n// unchanged\nlet flag = true;\n" },
                        new Edit { path = "extra.md", content = "Tệp mới\n" },
                        new Edit { path = ".env", content = "blocked" }
                    }
                }) : "Chào bạn, đây là câu trả lời.";
                return Respond(json.Serialize(new { message = new Message("assistant", result), done_reason = "stop" }));
            }

            static HttpResponseMessage Respond(string content)
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content, Encoding.UTF8, "application/json") };
            }
        }

        [STAThread]
        static int Main(string[] args)
        {
            string root = Path.Combine(Environment.CurrentDirectory, "qa-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string recovery = null;
            try
            {
                string original = "const answer = 41;\r\n// unchanged\r\nlet flag = false;\r\n";
                var file = Path.Combine(root, "main.js");
                File.WriteAllText(file, original, new UTF8Encoding(true));
                File.WriteAllText(Path.Combine(root, "notes.txt"), "DO-NOT-INCLUDE");
                File.WriteAllText(Path.Combine(root, ".env"), "secret");
                File.WriteAllText(Path.Combine(root, "binary.txt"), "\0");
                var workspace = new Workspace(root);
                Require(workspace.ListFiles().Contains("main.js") && !workspace.ListFiles().Contains(".env"), "listing");
                foreach (string bad in new[] { "../escape.js", "C:/escape.js", "main.js:stream.js", "COM1.js", ".env", "x./main.js" })
                    Reject(() => workspace.Resolve(bad), "blocked path " + bad);
                Reject(() => workspace.Read("binary.txt"), "binary");
                var snapshot = workspace.Read("main.js");
                Require(snapshot.Content == original && snapshot.Bom, "UTF-8 BOM and line endings");

                var rejected = new List<string>();
                var proposal = workspace.Prepare(new List<Edit> {
                    new Edit { path = "notes.txt", content = "forbidden" },
                    new Edit { path = "main.js", content = "replace" },
                    new Edit { path = "extra.md", content = "new file" }
                }, new List<Snapshot> { snapshot }, rejected);
                Require(proposal.Count == 2 && rejected.Count == 1, "reject writes to unselected files");
                File.WriteAllText(file, "external edit", new UTF8Encoding(true));
                Reject(() => workspace.Apply(proposal[0]), "stale edit");
                Require(File.ReadAllText(file) == "external edit", "external edit preserved");
                File.WriteAllText(file, original, new UTF8Encoding(true));

                Reject(() => workspace.PrepareDelete("../outside.js"), "delete outside workspace");
                var staleDelete = workspace.PrepareDelete(file);
                File.WriteAllText(file, "external edit", new UTF8Encoding(true));
                Reject(() => workspace.Apply(staleDelete), "delete based on stale preview");
                Require(File.ReadAllText(file) == "external edit", "stale deletion preserves the file");
                File.WriteAllText(file, original, new UTF8Encoding(true));

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Control.CheckForIllegalCrossThreadCalls = true;
                var stub = new Stub();
                string preference = Path.Combine(root, "last-workspace.cfg");
                using (var app = new MainWindow(new Ollama(stub), preference))
                {
                    Exception failure = null;
                    app.Shown += async (sender, eventArgs) =>
                    {
                    try
                    {
                    var models = Field<ComboBox>(app, "models");
                    Field<Button>(app, "checkModel").PerformClick();
                    await Wait(() => models.Items.Count > 0, "model discovery");
                    Require(models.Items.Count == 1, "cloud models filtered");
                    Require(app.Text == "Robo" && Field<Bitmap>(app, "brandImage") != null &&
                        Field<Icon>(app, "windowIcon") != null, "Robo branding is loaded");
                    var prompt = Field<TextBox>(app, "prompt");
                    var send = Field<Button>(app, "send");
                    var chat = Field<RichTextBox>(app, "transcript");
                    prompt.Text = "Giải thích một hàm JavaScript";
                    send.PerformClick();
                    await Wait(() => chat.Text.Contains("đây là câu trả lời"), "chat");
                    prompt.Text = "CANCEL-ME";
                    send.PerformClick();
                    await Wait(() => stub.Chats == 2, "model request started before cancellation");
                    Field<Button>(app, "stop").PerformClick();
                    await Wait(() => send.Enabled, "request cancellation");
                    Require(prompt.Text == "CANCEL-ME", "retry prompt restored");

                    Invoke(app, "SetWorkspace", workspace);
                    Invoke(app, "RememberWorkspace");
                    Invoke(app, "RememberWorkspace");
                    Require(File.ReadAllText(preference) == root, "workspace saved and updated on disk");
                    var scan = (Task)Invoke(app, "Scan");
                    await Wait(() => scan.IsCompleted, "project scan");
                    var files = Field<ListView>(app, "files");
                    files.Items.Cast<ListViewItem>().Single(item => item.Text == "main.js").Checked = true;
                    var search = Field<TextBox>(app, "search");
                    search.Text = "notes";
                    Require(files.Items.Count == 1 && !files.Items[0].Checked, "filter");
                    search.Clear();
                    Require(files.Items.Cast<ListViewItem>().Single(item => item.Text == "main.js").Checked, "selection after filter");

                    files.Items.Cast<ListViewItem>().Single(item => item.Text == "main.js").Checked = false;
                    prompt.Text = "Sửa hằng số trong main.js thành 42";
                    send.PerformClick();
                    var changes = Field<ListBox>(app, "changes");
                    await Wait(() => changes.Items.Count == 2 && send.Enabled, "structured edit");
                    Require(stub.ChatPayload.Contains("main.js") && !stub.ChatPayload.Contains("DO-NOT-INCLUDE"), "only approved context sent");
                    Require(File.ReadAllText(file) == original, "preview makes no edits");
                    var diff = Field<RichTextBox>(app, "diff");
                    Require(diff.Text.Contains("  // unchanged") && diff.Text.Contains("+ const answer = 42;"), "line diff");
                    Require(chat.Text.Contains("Đề xuất bị từ chối"), "rejected proposal shown");
                    Require(chat.Text.Contains("Đang chờ bạn duyệt") && !chat.Text.Contains("Đã tạo tệp extra.md"),
                        "model cannot claim files were saved in edit mode");
                    Require(!File.Exists(Path.Combine(root, "extra.md")), "proposed new file has not been created");

                    prompt.Text = "Sửa tiếp mã nguồn CHECK-PENDING trong main.js";
                    send.PerformClick();
                    await Wait(() => send.Enabled, "no-change follow-up");
                    Require(changes.Items.Count == 2 && chat.Text.Contains("vẫn chờ bạn duyệt") &&
                        !chat.Text.Contains("Đã tạo tệp extra.md"), "keep pending edits on empty response");

                    if (args.Length == 1)
                    {
                        using (var bitmap = new Bitmap(app.Width, app.Height))
                        {
                            app.DrawToBitmap(bitmap, new Rectangle(Point.Empty, app.Size));
                            bitmap.Save(args[0], System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }

                    var apply = Field<Button>(app, "apply");
                    apply.PerformClick();
                    Require(File.ReadAllText(file).Contains("42;\r\n"), "atomic apply and CRLF");
                    Require(chat.Text.Contains("Đã cập nhật tệp main.js") && chat.Text.Contains(file),
                        "existing file confirmation shows full path after apply");
                    Require(File.ReadAllBytes(file).Take(3).SequenceEqual(new byte[] { 239, 187, 191 }), "BOM preserved");
                    Require(!apply.Enabled, "applied cannot repeat");
                    changes.SelectedIndex = 1;
                    apply.PerformClick();
                    await Wait(() => files.Items.Cast<ListViewItem>().Any(item => item.Text == "extra.md"), "new file appears");
                    Require(File.ReadAllText(Path.Combine(root, "extra.md")) == "Tệp mới\n", "new file content");
                    Require(chat.Text.Contains("Đã tạo tệp extra.md") && chat.Text.Contains(Path.Combine(root, "extra.md")),
                        "new file confirmation shows full path after apply");
                    Require(Directory.GetFiles(root, "*.tmp").Length == 0 && stub.Chats == 4, "completed flows");

                    var shiftEnter = new KeyEventArgs(Keys.Shift | Keys.Enter);
                    prompt.Text = "xóa đi";
                    prompt.Focus();
                    Require(prompt.Focused, "keyboard test focuses prompt");
                    typeof(Form).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(app, new object[] { shiftEnter });
                    Require(!shiftEnter.SuppressKeyPress && prompt.Text == "xóa đi", "Shift+Enter can insert a line break");
                    SendMessage(prompt.Handle, 0x0100, (IntPtr)Keys.Enter, (IntPtr)1);
                    var delete = changes.SelectedItem as Change;
                    Require(prompt.Text == "" && delete != null && delete.Delete && delete.Path == "extra.md",
                        "Enter submits the deletion request and resolves the most recent file");
                    string deletedFile = Path.Combine(root, "extra.md");
                    Require(File.Exists(deletedFile) && apply.Text == "Chuyển vào Thùng rác" &&
                        chat.Text.Contains(deletedFile), "deletion waits for approval with full path");

                    apply.PerformClick();
                    recovery = delete.RecoveryPath;
                    await Wait(() => delete.Applied && !files.Items.Cast<ListViewItem>().Any(item => item.Text == "extra.md"),
                        "recycle and refresh files");
                    Require(!File.Exists(deletedFile) && chat.Text.Contains("Đã chuyển extra.md vào Thùng rác của Robo."),
                        "successful recycle is confirmed");
                    Require(recovery != null && File.ReadAllText(recovery) == "Tệp mới\n" && chat.Text.Contains(recovery),
                        "file contents can be recovered from the displayed path");
                    Require(!workspace.ListFiles().Any(path => path.StartsWith(".robo-trash")), "recovery files stay out of the workspace list");
                    Require(stub.Chats == 4, "deletion does not send a model request");

                    using (var reopened = new MainWindow(new Ollama(new Stub()), preference) { Opacity = 0, ShowInTaskbar = false })
                    {
                        reopened.Show();
                        var reopenedFiles = Field<ListView>(reopened, "files");
                        await (Task)Invoke(reopened, "LoadRememberedWorkspace");
                        Require(Field<Workspace>(reopened, "workspace").Root == root &&
                            Field<Label>(reopened, "folderText").Text == root, "correct workspace restored");
                        Require(reopenedFiles.Items.Count == 0, "saved workspace is not scanned at startup");
                        await (Task)Invoke(reopened, "Scan");
                        Require(reopenedFiles.Items.Cast<ListViewItem>().Any(item => item.Text == "main.js"), "on-demand workspace scan");
                        reopened.Close();
                    }
                    string blockedParent = Path.Combine(root, "blocked.cfg");
                    File.WriteAllText(blockedParent, "");
                    string blockedPreference = Path.Combine(blockedParent, "last-workspace.cfg");
                    string portablePreference = Path.Combine(root, "portable-workspace.cfg");
                    using (var portable = new MainWindow(new Ollama(new Stub()), blockedPreference, portablePreference)
                        { Opacity = 0, ShowInTaskbar = false })
                    {
                        Invoke(portable, "SetWorkspace", workspace);
                        Invoke(portable, "RememberWorkspace");
                        Require(File.ReadAllText(portablePreference) == root, "portable preference saved when primary location is unavailable");
                    }
                    using (var portableReopened = new MainWindow(new Ollama(new Stub()), blockedPreference, portablePreference)
                        { Opacity = 0, ShowInTaskbar = false })
                    {
                        portableReopened.Show();
                        await (Task)Invoke(portableReopened, "LoadRememberedWorkspace");
                        Require(Field<Label>(portableReopened, "folderText").Text == root, "portable workspace path shown");
                        portableReopened.Close();
                    }
                    }
                    catch (Exception ex) { failure = ex; }
                    finally { app.Close(); }
                    };
                    Application.Run(app);
                    if (failure != null) throw failure;
                }
                Console.WriteLine("PASS: remembered project, keyboard, reviewed recycle, path checks, project scan, chat, cancel, diff, edit and create.");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 1;
            }
            finally
            {
                if (recovery != null)
                {
                    File.Delete(recovery);
                    Directory.Delete(Path.GetDirectoryName(recovery));
                    Directory.Delete(Path.Combine(root, ".robo-trash"));
                }
                foreach (string path in Directory.GetFiles(root)) File.Delete(path);
                Directory.Delete(root);
            }
        }

        static void Require(bool value, string what)
        {
            if (!value) throw new Exception("Verification failed: " + what);
        }

        static void Reject(Action action, string what)
        {
            try { action(); }
            catch (IOException) { return; }
            throw new Exception("Expected rejection: " + what);
        }

        static async Task Wait(Func<bool> condition, string what)
        {
            var watch = Stopwatch.StartNew();
            while (!condition() && watch.ElapsedMilliseconds < 4000)
            {
                await Task.Delay(10);
            }
            Require(condition(), what);
        }

        static T Field<T>(MainWindow app, string name)
        {
            return (T)app.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        static object Invoke(MainWindow app, string name, params object[] arguments)
        {
            return app.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(app, arguments);
        }
    }
}
