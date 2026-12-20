using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using TramMa;

static class VerifyWeddingIntent
{
    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            var parent = new Workspace(args[0]);
            var folder = new Workspace(args[1]);
            var names = Directory.GetFiles(folder.Root).OrderBy(path => path, StringComparer.Ordinal).ToArray();
            var first = "đổi tên file thành Ảnh cưới rồi sau đó thêm số đếm";
            var second = "đổi tên file thành Ảnh cưới rồi sau đó thêm số đếm, từng ảnh trong file ấy";
            var third = "đổi tên trong này thành Ảnh cưới\n" + folder.Root;
            Check(PcTasks.PrepareBatchRequest(first, folder), folder.Root, 151, "add counters");
            Check(PcTasks.PrepareBatchRequest(second, folder, new[] { first }), folder.Root, 151, "each photo");
            Check(PcTasks.PrepareBatchRequest(third, parent, new[] { first, second }), folder.Root, 151, "path on next line");
            Check(PcTasks.PrepareBatchRequest(folder.Root, parent, new[] { second }), folder.Root, 151, "path follow-up");
            Check(PcTasks.PrepareBatchRequest("đổi toàn bộ tên file ảnh thành Ảnh cưới 1,2,3.... cho đến hết\n" + folder.Root, parent),
                folder.Root, 151, "complete user wording");
            Check(PcTasks.PrepareBatchRequest("đổi tên file ảnh trong thư mục thành tên hàng loạt theo mẫu Ảnh cưới 1,2,3\n" + folder.Root, parent),
                folder.Root, 151, "strip unquoted instructions");
            Check(PcTasks.PrepareBatchRequest("đổi tên file ảnh trong thư mục thành tên hàng loạt theo mẫu \"Ảnh cưới 1, Ảnh cưới 2, …\"\n" + folder.Root, parent),
                folder.Root, 151, "strip instructions and repeated names in quotes");
            Check(PcTasks.PrepareBatchRequest("đổi tên tất cả ảnh theo mẫu \"Ảnh cưới {n}\"\n" + folder.Root, parent),
                folder.Root, 151, "number placeholder");
            Check(PcTasks.PrepareBatchRequest("Đổi tên tất cả ảnh theo mẫu : Ảnh cưới n\n" + folder.Root, parent),
                folder.Root, 151, "bare placeholder and separate folder line");
            Check(PcTasks.PrepareBatchRequest("Đổi tên tất cả ảnh theo mẫu : Ảnh cưới (n) " + folder.Root, parent),
                folder.Root, 151, "parentheses and inline folder");
            Check(PcTasks.PrepareBatchRequest("Đổi tên tất cả ảnh theo mẫu \"Ảnh cưới [n]\" trong thư mục \"" + folder.Root + "\"", parent),
                folder.Root, 151, "square brackets and inline quoted folder");
            Require(PcTasks.PrepareBatchRequest("đổi tên tệp IMG123.jpg thành Ảnh cưới rồi sau đó thêm số đếm", folder) == null,
                "single named file is never treated as all images");
            try
            {
                var bogus = new PcPlan { actions = new List<PcAction> {
                    new PcAction { action = "open_folder", source = folder.Root, destination = "" },
                    new PcAction { action = "rename_file", source = "file", destination = "Ảnh cưới" }
                } };
                PcTasks.Prepare(bogus, parent);
                throw new InvalidOperationException("Missing source was not blocked before plan approval.");
            }
            catch (FileNotFoundException) { }
            Require(names.SequenceEqual(Directory.GetFiles(folder.Root).OrderBy(path => path, StringComparer.Ordinal)),
                "preview did not rename any real files");
            Console.WriteLine("PASS: exact and follow-up prompts preview numbers 1–151; the real photo filenames are unchanged.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    static void Check(List<PcStep> plan, string folder, int count, string description)
    {
        Require(plan != null && plan.Count == 1 && plan[0].Batch != null && plan[0].Batch.Folder == folder &&
            plan[0].Batch.Prefix == "Ảnh cưới", "expected one batch for the specified image folder: " + description);
        var targets = Regex.Matches(plan[0].Batch.Preview, @"→  Ảnh cưới ([0-9]+)\.[^\r\n]+");
        Require(targets.Count == count && targets.Cast<Match>().Select(item => Int32.Parse(item.Groups[1].Value))
            .SequenceEqual(Enumerable.Range(1, count)), "numbered names are contiguous and match the requested prefix: " + description);
    }

    static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }
}
