using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TramMa
{
    static class VerifyLiveTextFile
    {
        [STAThread]
        static int Main(string[] arguments)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Control.CheckForIllegalCrossThreadCalls = true;
            string root = Path.Combine(Environment.CurrentDirectory, "work", "live-check-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            bool song = arguments.Length > 0 && arguments[0] == "song";
            bool remove = arguments.Length > 0 && arguments[0] == "delete";
            bool collision = arguments.Length > 0 && arguments[0] == "unnamed-existing";
            bool unnamed = collision || (arguments.Length > 0 && arguments[0] == "unnamed");
            string targetName = unnamed ? (collision ? "bai-hat-2.txt" : "bai-hat.txt") : song ? "bài bát.txt" : "work.txt";
            string target = Path.Combine(root, targetName);
            string previousSong = Path.Combine(root, "bai-hat.txt");
            if (collision) File.WriteAllText(previousSong, "Old song");
            int exit = 1;
            string recovery = null;
            using (var app = new MainWindow(new Ollama()) { Opacity = 0, ShowInTaskbar = false })
            {
                app.Shown += async (sender, args) =>
                {
                    try
                    {
                        var models = Field<ComboBox>(app, "models");
                        await Until(() => models.Items.Contains("qwen2.5-coder:3b"), 8, "model unavailable");
                        models.SelectedItem = "qwen2.5-coder:3b";
                        typeof(MainWindow).GetField("workspace", BindingFlags.Instance | BindingFlags.NonPublic)
                            .SetValue(app, new Workspace(root));
                        Field<ComboBox>(app, "mode").SelectedIndex = 1;
                        var prompt = Field<TextBox>(app, "prompt");
                        var list = Field<ListBox>(app, "changes");
                        var chat = Field<RichTextBox>(app, "transcript");
                        var requests = unnamed ? new[] { "sáng tác 1 bài hát về tình yêu và chép lời vào 1 file" } :
                            song ? new[] { "tạo 1 file txt chép 1 bài hát bất kỳ", "bài bát.txt bạn tự sáng tác đi" } :
                            arguments.Length == 0 || remove
                            ? new[] { "Tạo tệp work.txt trong thư mục dự án. Nội dung tệp đúng một dòng: Đây là tệp thử." }
                            : new[] { "Tạo file work và chép câu này vào: Đây là tệp thử.", "thế txt đi", "cho tôi đường dẫn tới file đó" };
                        foreach (string question in requests)
                        {
                            prompt.Text = question;
                            var send = (Task)typeof(MainWindow).GetMethod("Send", BindingFlags.Instance | BindingFlags.NonPublic)
                                .Invoke(app, null);
                            await Until(() => send.IsCompleted, 100, "model response timed out");
                            await send;
                            Console.WriteLine("Question: " + question);
                            Console.WriteLine("Reply: " + chat.Text.Substring(Math.Max(chat.Text.LastIndexOf("\nRobo\n"), 0)));
                            Console.WriteLine("Status: " + Field<Label>(app, "status").Text);
                            Console.WriteLine("Listed proposals: " + list.Items.Count);
                            Console.WriteLine("File exists before apply: " + File.Exists(target));
                            if (File.Exists(target)) throw new Exception("file was written without approval");
                            if (chat.Text.Contains("Đã tạo tệp")) throw new Exception("premature save confirmation");
                        }
                        for (int i = 0; i < list.Items.Count; i++)
                        {
                            var change = (Change)list.Items[i];
                            Console.WriteLine("Proposed path: " + change.Path);
                            if (change.Path != targetName) continue;
                            list.SelectedIndex = i;
                            Field<Button>(app, "apply").PerformClick();
                            await Until(() => File.Exists(target), 3, "file not written on apply");
                            string content = File.ReadAllText(target);
                            Console.WriteLine("File content after apply: " + content);
                            if ((song || unnamed) && !System.Text.RegularExpressions.Regex.IsMatch(content, "[ăâđêôơưáàảãạấầẩẫậắằẳẵặếềểễệốồổỗộớờởỡợứừửữự]"))
                                throw new Exception("Vietnamese lyrics expected");
                            if (unnamed && !System.Text.RegularExpressions.Regex.IsMatch(content, @"\b(?:yêu|tim|nhớ|thương)\b",
                                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                                throw new Exception("love song topic expected");
                            if (collision && File.ReadAllText(previousSong) != "Old song")
                                throw new Exception("old song was overwritten");
                            if (!chat.Text.Contains("Đã tạo tệp " + targetName) || !chat.Text.Contains(target))
                                throw new Exception("missing full-path save confirmation");
                            Console.WriteLine("Full path shown in confirmation: True");
                            if (remove)
                            {
                                await Until(() => !Field<Button>(app, "apply").Enabled && Field<Button>(app, "send").Enabled, 8, "refresh after creation");
                                prompt.Text = "xóa đi";
                                await (Task)typeof(MainWindow).GetMethod("Send", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(app, null);
                                var deletion = list.SelectedItem as Change;
                                if (deletion == null || !deletion.Delete || !File.Exists(target))
                                    throw new Exception("follow-up deletion was not properly staged");
                                Field<Button>(app, "apply").PerformClick();
                                await Until(() => deletion.Applied, 3, "deletion not applied");
                                recovery = deletion.RecoveryPath;
                                if (File.Exists(target) || !File.Exists(recovery) || File.ReadAllText(recovery) != content)
                                    throw new Exception("file was not correctly moved to the recovery folder");
                                Console.WriteLine("Follow-up deletion waits for approval and keeps the original content recoverable.");
                            }
                            exit = 0;
                            break;
                        }
                    }
                    catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
                    finally { app.Close(); }
                };
                Application.Run(app);
            }
            if (recovery != null)
            {
                File.Delete(recovery);
                Directory.Delete(Path.GetDirectoryName(recovery));
                Directory.Delete(Path.Combine(root, ".robo-trash"));
            }
            if (File.Exists(target)) File.Delete(target);
            if (collision && File.Exists(previousSong)) File.Delete(previousSong);
            if (Directory.GetFileSystemEntries(root).Length == 0) Directory.Delete(root);
            return exit;
        }

        static T Field<T>(MainWindow app, string name)
        {
            return (T)typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(app);
        }

        static async Task Until(Func<bool> condition, int seconds, string error)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && clock.Elapsed.TotalSeconds < seconds) await Task.Delay(50);
            if (!condition()) throw new Exception(error);
        }
    }
}
