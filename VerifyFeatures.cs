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
using System.Windows.Forms;
using TramMa;

static class VerifyFeatures
{
    sealed class WebStub : HttpMessageHandler
    {
        public readonly List<Uri> Calls = new List<Uri>();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls.Add(request.RequestUri);
            string text = request.RequestUri.Host == "www.whitehouse.gov"
                ? "<h2><a href='/administration/example/'>President Test Name</a></h2>"
                : "<rss><channel><item><title>Ollama official site</title><link>https://ollama.com/</link>" +
                    "<description>Run AI models locally.</description></item><item><title>Malformed</title>" +
                    "<link>http://127.0.0.1/</link><description>Local address</description></item></channel></rss>";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) });
        }
    }

    sealed class ModelStub : HttpMessageHandler
    {
        public string LastChat;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string response;
            if (request.RequestUri.AbsolutePath == "/api/tags") response = "{\"models\":[{\"name\":\"local-test\"}]}";
            else
            {
                LastChat = await request.Content.ReadAsStringAsync();
                response = "{\"message\":{\"content\":\"Ollama có thể chạy mô hình trên máy. [1]\"},\"done_reason\":\"stop\"}";
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }

    [STAThread]
    static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Control.CheckForIllegalCrossThreadCalls = true;
        string root = Path.Combine(Environment.CurrentDirectory, "work", "qa-robo-features-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string folder = Path.Combine(root, "bao-cao");
        string original = Path.Combine(root, "nguon.txt");
        string copied = Path.Combine(folder, "nguon.txt");
        string renamed = Path.Combine(folder, "bản sao.txt");
        string moved = Path.Combine(root, "ket-qua.txt");
        File.WriteAllText(original, "PRIVATE-FIXTURE-CONTENT");
        var web = new WebStub();
        var model = new ModelStub();
        Exception failure = null;
        try
        {
            using (var app = new MainWindow(new Ollama(model), lookup: new WebLookup(web)))
            {
                app.Shown += async (sender, args) =>
                {
                    try
                    {
                        Get<Button>(app, "checkModel").PerformClick();
                        await Wait(() => Get<ComboBox>(app, "models").Items.Count == 1, "on-demand model discovery");
                        var workspace = new Workspace(root);
                        Invoke(app, "SetWorkspace", workspace);
                        await (Task)Invoke(app, "Scan");
                        Get<ListView>(app, "files").Items[0].Checked = true;
                        var prompt = Get<TextBox>(app, "prompt");
                        var transcript = Get<RichTextBox>(app, "transcript");

                        prompt.Text = "tổng thống hoa kỳ là ai";
                        await (Task)Invoke(app, "Send");
                        Require(web.Calls.Count == 0 && model.LastChat == null && prompt.Text.Length > 0, "offline send does not send a current question");
                        Get<Button>(app, "web").PerformClick();
                        await Wait(() => transcript.Text.Contains("Test Name") && Get<Button>(app, "web").Enabled, "official answer appears");
                        Require(web.Calls.Count == 1 && web.Calls[0].Query == "" && transcript.Text.Contains("https://www.whitehouse.gov/administration/example/"), "real official source displayed");

                        prompt.Text = "Ollama official documentation";
                        await (Task)Invoke(app, "SearchWeb");
                        Require(transcript.Text.Contains("chạy mô hình trên máy") && transcript.Text.Contains("https://ollama.com/") &&
                            !transcript.Text.Contains("http://127.0.0.1/"), "general answer uses valid clickable sources");
                        Require(!web.Calls[1].Query.Contains("PRIVATE") && !model.LastChat.Contains("PRIVATE-FIXTURE") &&
                            !model.LastChat.Contains("tổng thống hoa kỳ"), "web receives no workspace content or history");

                        Get<ComboBox>(app, "mode").SelectedIndex = 2;
                        await DismissPlan(app, "tạo thư mục bao-cao", "Hủy", () => !Directory.Exists(folder));
                        Require(!Directory.Exists(folder), "cancel left workspace unchanged");
                        await DismissPlan(app, "tạo thư mục bao-cao", "Thực thi", () => !Directory.Exists(folder));
                        Require(Directory.Exists(folder), "approved create");

                        await DismissPlan(app, "sao chép tệp nguon.txt vào bao-cao", "Thực thi", () => !File.Exists(copied));
                        Require(File.ReadAllText(copied) == File.ReadAllText(original), "approved copy");
                        await DismissPlan(app, "đổi tên bao-cao/nguon.txt thành bản sao.txt", "Thực thi", () => !File.Exists(renamed));
                        Require(!File.Exists(copied) && File.Exists(renamed), "approved rename");
                        await DismissPlan(app, "di chuyển bao-cao/bản sao.txt sang ket-qua.txt", "Thực thi", () => !File.Exists(moved));
                        Require(!File.Exists(renamed) && File.ReadAllText(moved) == File.ReadAllText(original), "approved move");
                        await DismissPlan(app, "mở Notepad", "Hủy", () => true);

                        try
                        {
                            PcTasks.Prepare(PcTasks.ParseSimple("sao chép nguon.txt vào ket-qua.txt"), workspace);
                            throw new InvalidOperationException("existing destination unexpectedly allowed");
                        }
                        catch (IOException) { }
                        Require(File.ReadAllText(moved) == File.ReadAllText(original), "no overwrite");
                        try
                        {
                            PcTasks.Prepare(PcTasks.ParseSimple("tạo thư mục ../outside"), workspace);
                            throw new InvalidOperationException("outside path unexpectedly allowed");
                        }
                        catch (IOException) { }
                    }
                    catch (Exception ex) { failure = ex; }
                    finally { app.Close(); }
                };
                Application.Run(app);
            }
            if (failure != null) throw failure;
            Console.WriteLine("PASS: opt-in web, source links, no file content sent, cancel, create, copy, rename, move, preview app launch, no overwrite.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally
        {
            foreach (var path in new[] { original, copied, renamed, moved })
                if (File.Exists(path)) File.Delete(path);
            if (Directory.Exists(folder)) Directory.Delete(folder);
            Directory.Delete(root);
        }
    }

    static async Task DismissPlan(MainWindow app, string text, string button, Func<bool> before)
    {
        bool reviewed = false;
        bool stateIntact = false;
        using (var timer = new System.Windows.Forms.Timer { Interval = 25 })
        {
            timer.Tick += (sender, args) =>
            {
                var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == "Robo · Duyệt tác vụ PC");
                if (dialog == null) return;
                timer.Stop();
                reviewed = true;
                stateIntact = before();
                Descendants(dialog).OfType<Button>().Single(control => control.Text == button).PerformClick();
            };
            Get<TextBox>(app, "prompt").Text = text;
            timer.Start();
            await (Task)Invoke(app, "Send");
        }
        Require(reviewed && stateIntact, "prompt reviews " + text + " before applying changes");
    }

    static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    static void Require(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }

    static async Task Wait(Func<bool> condition, string label)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && elapsed.ElapsedMilliseconds < 6000) await Task.Delay(30);
        Require(condition(), label);
    }

    static T Get<T>(MainWindow app, string name)
    {
        return (T)app.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app);
    }

    static object Invoke(MainWindow app, string name, params object[] args)
    {
        return app.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(app, args);
    }
}
