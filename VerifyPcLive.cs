using System;
using System.IO;
using System.Text;
using System.Threading;
using TramMa;

static class VerifyPcLive
{
    static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        string root = Path.Combine(Environment.CurrentDirectory, "work", "qa-pc-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string file = Path.Combine(root, "nguon.txt");
        string folder = Path.Combine(root, "bao-cao");
        string copy = Path.Combine(folder, "nguon.txt");
        File.WriteAllText(file, "Robo local test");
        try
        {
            using (var model = new Ollama())
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
            {
                const string task = "Tạo thư mục bao-cao rồi sao chép tệp nguon.txt vào bao-cao.";
                var plan = model.PlanPcTask("qwen2.5-coder:3b", task, timeout.Token).GetAwaiter().GetResult();
                if (plan.actions != null)
                    foreach (var action in plan.actions)
                        Console.WriteLine(action.action + " " + action.source + " " + action.destination);
                var workspace = new Workspace(root);
                var steps = PcTasks.Prepare(plan, workspace);
                if (steps.Count != 2 || Directory.Exists(folder)) throw new InvalidOperationException("Expected a two-step preview.");
                var done = PcTasks.Execute(steps, workspace);
                if (done.Error != null || done.Completed.Count != 2 || !File.Exists(copy) || File.ReadAllText(copy) != File.ReadAllText(file))
                    throw new InvalidOperationException(done.Error ?? "Expected an intact copy.");
            }
            Console.WriteLine("PASS: real Qwen model planned a folder and a copy into that folder.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally
        {
            if (File.Exists(copy)) File.Delete(copy);
            if (Directory.Exists(folder) && Directory.GetFileSystemEntries(folder).Length == 0) Directory.Delete(folder);
            File.Delete(file);
            if (Directory.GetFileSystemEntries(root).Length == 0) Directory.Delete(root);
        }
    }
}
