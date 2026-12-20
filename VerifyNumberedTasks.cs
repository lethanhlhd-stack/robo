using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using TramMa;

static class VerifyNumberedTasks
{
    static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        string root = Path.Combine(Environment.CurrentDirectory, "work", "qa-numbered-" + Guid.NewGuid().ToString("N"));
        string photoFolder = Path.Combine(root, "Ảnh chụp đám cưới");
        string chainFolder = Path.Combine(root, "bao-cao");
        string textFolder = Path.Combine(root, "tai-lieu");
        Directory.CreateDirectory(photoFolder);
        Directory.CreateDirectory(textFolder);
        try
        {
            var workspace = new Workspace(root);
            File.WriteAllText(Path.Combine(photoFolder, "IMG 1.jpg"), "one");
            File.WriteAllText(Path.Combine(photoFolder, "IMG 2.JPG"), "two");
            File.WriteAllText(Path.Combine(photoFolder, "IMG 10.png"), "ten");
            for (int i = 11; i <= 157; i++) File.WriteAllText(Path.Combine(photoFolder, "IMG " + i + ".jpg"), "fixture-" + i);
            File.WriteAllText(Path.Combine(photoFolder, "Ảnh cưới 1.jpg"), "old target name");
            File.WriteAllText(Path.Combine(photoFolder, "giu-lai.txt"), "keep");
            string request = photoFolder + " : vào đường dẫn này và đổi tên hết tất cả ảnh theo thứ tự Ảnh cưới 1,2,3...";
            var plan = PcTasks.PrepareBatchRequest(request, workspace);
            Require(plan != null && plan.Count == 1 && plan[0].Batch.Changed == 151, "151 photos form one operation");
            Require(plan[0].Batch.Preview.Contains("IMG 2.JPG  →  Ảnh cưới 2.JPG") &&
                plan[0].Batch.Preview.Contains("IMG 10.png  →  Ảnh cưới 3.png"), "natural order and extension");
            Require(File.Exists(Path.Combine(photoFolder, "IMG 1.jpg")), "a preview leaves files alone");

            File.WriteAllText(Path.Combine(photoFolder, "new.jpg"), "post-preview");
            Require(PcTasks.Execute(plan, workspace).Error != null, "a stale preview is rejected");
            File.Delete(Path.Combine(photoFolder, "new.jpg"));

            using (File.Open(Path.Combine(photoFolder, "IMG 2.JPG"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var blocked = PcTasks.Execute(plan, workspace);
                Require(blocked.Error != null && File.Exists(Path.Combine(photoFolder, "IMG 1.jpg")) &&
                    !Directory.EnumerateFiles(photoFolder, ".robo-rename-*").Any(), "a locked second file rolls back any first move");
            }
            var result = PcTasks.Execute(plan, workspace);
            Require(result.Error == null && result.Completed.Count == 1, "approved batch completed");
            Require(File.ReadAllText(Path.Combine(photoFolder, "Ảnh cưới 1.jpg")) == "one" &&
                File.ReadAllText(Path.Combine(photoFolder, "Ảnh cưới 2.JPG")) == "two" &&
                File.ReadAllText(Path.Combine(photoFolder, "Ảnh cưới 3.png")) == "ten" &&
                File.ReadAllText(Path.Combine(photoFolder, "Ảnh cưới 151.jpg")) == "old target name" &&
                File.ReadAllText(Path.Combine(photoFolder, "giu-lai.txt")) == "keep", "contents and non-images preserved");

            File.WriteAllText(Path.Combine(textFolder, "Bao cao 1.txt"), "first");
            File.WriteAllText(Path.Combine(textFolder, "Bao cao 2.txt"), "second");
            File.WriteAllText(Path.Combine(textFolder, "giu.pdf"), "PDF fixture");
            var textPlan = PcTasks.PrepareBatchRequest("đổi tên tất cả tệp .txt trong thư mục tai-lieu theo thứ tự Mục 1,2,3...", workspace);
            Require(textPlan != null && textPlan[0].Batch.Changed == 2 && PcTasks.Execute(textPlan, workspace).Error == null &&
                File.ReadAllText(Path.Combine(textFolder, "Mục 2.txt")) == "second" && File.Exists(Path.Combine(textFolder, "giu.pdf")),
                "bulk workflow supports non-image types");

            var chain = PcTasks.ParseChain("tạo thư mục bao-cao rồi sao chép tai-lieu/Mục 1.txt vào đó rồi đổi tên bao-cao/Mục 1.txt thành 1.txt rồi sao chép bao-cao/1.txt vào bao-cao/2.txt rồi sao chép bao-cao/1.txt vào bao-cao/3.txt rồi liệt kê các tệp trong thư mục bao-cao.");
            var steps = PcTasks.Prepare(chain, workspace);
            Require(steps.Count == 6 && !Directory.Exists(chainFolder), "preview supports over five actions without taking action");
            var chainResult = PcTasks.Execute(steps, workspace);
            Require(chainResult.Error == null && chainResult.Completed.Count == 6 &&
                chainResult.Completed.Last().Contains("3.txt") && File.ReadAllText(Path.Combine(chainFolder, "2.txt")) == "first", "six-step flow executed and result verified");
            Require(workspace.TaskInventory().Contains("tai-lieu/giu.pdf"), "local inventory includes document names");
            Console.WriteLine("PASS: 151-file batch, natural order, prior target collision, unchanged extensions, stale check, rollback, non-image batch and six-step flow.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally
        {
            foreach (var folder in new[] { photoFolder, chainFolder, textFolder }.Where(Directory.Exists))
            {
                foreach (var file in Directory.GetFiles(folder)) File.Delete(file);
                Directory.Delete(folder);
            }
            Directory.Delete(root);
        }
    }

    static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
