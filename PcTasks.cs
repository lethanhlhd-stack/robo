using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace TramMa
{
    public sealed class PcPlan
    {
        public List<PcAction> actions { get; set; }
    }

    public sealed class PcAction
    {
        public string action { get; set; }
        public string source { get; set; }
        public string destination { get; set; }
    }

    internal sealed class PcStep
    {
        public string Kind, Source, Destination, Description;
        public NumberedRename Batch;
    }

    internal sealed class PcRunResult
    {
        public readonly List<string> Completed = new List<string>();
        public string Error;
    }

    internal static class PcTasks
    {
        const RegexOptions MatchOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        static readonly Regex StepSeparator = new Regex(
            @"(?:\s*(?:;|\r?\n)\s*|\s+(?:rồi|sau đó|và|then|and)\s+)(?=(?:hãy\s+)?(?:tạo|mở|sao chép|di chuyển|đổi tên|liệt kê|create|open|copy|move|rename|list)\b)",
            MatchOptions);
        static readonly Dictionary<string, string> Apps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "notepad", "notepad.exe" }, { "calculator", "calc.exe" }, { "explorer", "explorer.exe" }
        };
        static readonly HashSet<string> ViewableFiles = new HashSet<string>(
            ".txt .md .pdf .docx .xlsx .pptx .jpg .jpeg .png .gif .webp .heic .tif .tiff .bmp".Split(' '),
            StringComparer.OrdinalIgnoreCase);

        public static PcPlan ParseChain(string question)
        {
            var actions = new List<PcAction>();
            foreach (string part in StepSeparator.Split(question))
            {
                var plan = ParseSimple(part.Trim().TrimEnd('.', '?'));
                if (plan == null) return null;
                actions.AddRange(plan.actions);
            }
            return new PcPlan { actions = actions };
        }

        public static List<PcStep> PrepareBatchRequest(string question, Workspace workspace,
            IEnumerable<string> previousRequests = null)
        {
            string folder, prefix, extension;
            bool imagesOnly;
            if (!NumberedRename.TryParse(question, out folder, out prefix, out imagesOnly, out extension, previousRequests)) return null;
            var rename = NumberedRename.RenameCommand.Match(question);
            if (rename.Success && StepSeparator.IsMatch(rename.Groups["body"].Value)) return null;
            var batch = NumberedRename.Prepare(workspace, folder, prefix, imagesOnly, extension);
            return new List<PcStep> { new PcStep { Kind = "numbered_rename", Batch = batch, Description = batch.Summary } };
        }

        public static PcPlan ParseSimple(string question)
        {
            string normalized = PcRequest.Normalize(question);
            var app = Regex.Match(normalized, @"\A(?:hay )?(?:mo|open|launch) (notepad|calculator|may tinh|file explorer|explorer)\z");
            if (app.Success)
                return Single("open_app", app.Groups[1].Value == "may tinh" ? "calculator" :
                    app.Groups[1].Value == "file explorer" ? "explorer" : app.Groups[1].Value, "");

            if (Regex.IsMatch(question, @"\s+(?:rồi|sau đó|then|và)\s+(?:tạo|mở|sao chép|di chuyển|đổi tên|create|open|copy|move|rename)\b", MatchOptions))
                return null;

            var create = Regex.Match(question, @"\A(?:hãy\s+)?(?:tạo|create)\s+(?:(?:một|a)\s+)?(?:thư mục|folder)\s+(.+)\z", MatchOptions);
            if (create.Success) return Single("create_folder", "", Unquote(create.Groups[1].Value));

            var open = Regex.Match(question, @"\A(?:hãy\s+)?(?:mở|open)\s+(?:thư mục|folder)(?:\s+(.+))?\z", MatchOptions);
            if (open.Success)
            {
                string folder = Unquote(open.Groups[1].Value);
                return Single("open_folder", folder.Equals("dự án", StringComparison.OrdinalIgnoreCase) ? "" : folder, "");
            }
            var openFile = Regex.Match(question, @"\A(?:hãy\s+)?(?:mở|open)\s+(?:tệp|file)\s+(.+)\z", MatchOptions);
            if (openFile.Success) return Single("open_file", Unquote(openFile.Groups[1].Value), "");
            var listFolder = Regex.Match(question,
                @"\A(?:hãy\s+)?(?:liệt kê|list)\s+(?:các\s+)?(?:tệp|file|files)(?:\s+(?:trong|in)\s+(?:(?:thư mục|folder)\s+)?(.+))?\z", MatchOptions);
            if (listFolder.Success)
            {
                string folder = Unquote(listFolder.Groups[1].Value);
                return Single("list_folder", folder.Equals("dự án", StringComparison.OrdinalIgnoreCase) ? "" : folder, "");
            }

            var transfer = Regex.Match(question, @"\A(?:hãy\s+)?(?<kind>sao chép|di chuyển|đổi tên|copy|move|rename)\s+(?:(?:tệp|file)\s+)?(?<from>.+?)\s+(?:vào|sang|thành|into|to|as)\s+(?<to>.+)\z", MatchOptions);
            if (!transfer.Success) return null;
            string verb = transfer.Groups["kind"].Value.ToLowerInvariant();
            string kind = verb == "sao chép" || verb == "copy" ? "copy_file" :
                verb == "di chuyển" || verb == "move" ? "move_file" : "rename_file";
            return Single(kind, Unquote(transfer.Groups["from"].Value), Unquote(transfer.Groups["to"].Value));
        }

        static PcPlan Single(string action, string source, string destination)
        {
            return new PcPlan { actions = new List<PcAction> {
                new PcAction { action = action, source = source, destination = destination }
            } };
        }

        static string Unquote(string text)
        {
            return (text ?? "").Trim().Trim('"', '`', '“', '”').Trim();
        }

        public static List<PcStep> Prepare(PcPlan plan, Workspace workspace)
        {
            if (plan == null || plan.actions == null || plan.actions.Count == 0) return new List<PcStep>();
            var ready = new List<PcStep>();
            var newFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var plannedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var movedAway = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string lastFolder = null;

            foreach (var action in plan.actions)
            {
                if (action == null) throw new IOException("Kế hoạch có một bước không hợp lệ.");
                string kind = (action.action ?? "").Trim().ToLowerInvariant();
                string source = Unquote(action.source);
                string destination = Unquote(action.destination);
                if (kind == "open_app")
                {
                    if (!Apps.ContainsKey(source)) throw new IOException("Chọn Notepad, Calculator hoặc File Explorer.");
                    ready.Add(new PcStep { Kind = kind, Source = source.ToLowerInvariant(), Description = "Mở " + AppDisplayName(source) });
                    continue;
                }
                if (workspace == null) throw new IOException("Mở thư mục dự án để thực hiện thao tác với tệp và thư mục.");
                if (destination == "" && (kind == "copy_file" || kind == "move_file" || kind == "rename_file"))
                    throw new IOException("Chưa có đường dẫn đích cho thao tác với tệp.");
                source = Relative(workspace, source);
                destination = Relative(workspace, destination);

                var step = new PcStep { Kind = kind, Source = source, Destination = destination };
                switch (kind)
                {
                    case "create_folder":
                        string folder = workspace.ResolveTaskPath(destination, true);
                        VerifyParent(workspace, folder, newFolders);
                        if (File.Exists(folder) || plannedFiles.Contains(folder))
                            throw new IOException("Đường dẫn đã được dùng cho tệp: " + folder);
                        newFolders.Add(destination);
                        lastFolder = destination;
                        step.Description = "Tạo thư mục\n" + folder;
                        break;
                    case "open_folder":
                        step.Description = "Mở thư mục\n" + VerifyFolder(workspace, source, newFolders);
                        break;
                    case "list_folder":
                        step.Description = "Liệt kê tệp\n" + VerifyFolder(workspace, source, newFolders);
                        break;
                    case "open_file":
                        if (!ViewableFiles.Contains(Path.GetExtension(source))) throw new IOException("Chọn tệp tài liệu hoặc ảnh để mở.");
                        step.Description = "Mở tệp\n" + VerifySource(workspace, source, plannedFiles, movedAway);
                        break;
                    case "copy_file":
                    case "move_file":
                    case "rename_file":
                        string from = VerifySource(workspace, source, plannedFiles, movedAway);
                        if (kind != "rename_file" && Regex.IsMatch(destination, @"\A(?:đó|thư mục đó|there|that folder)\z", MatchOptions))
                        {
                            if (lastFolder == null) throw new IOException("Hãy nêu rõ thư mục đích.");
                            destination = lastFolder;
                        }
                        if (kind == "rename_file")
                        {
                            if (destination.IndexOfAny(new[] { '/', '\\' }) >= 0)
                                throw new IOException("Đổi tên cần tên tệp mới. Dùng di chuyển nếu muốn đổi thư mục.");
                            int separator = source.LastIndexOf('/');
                            if (separator >= 0) destination = source.Substring(0, separator + 1) + destination;
                        }
                        else if (destination == "" || Directory.Exists(workspace.ResolveTaskPath(destination.TrimEnd('/'), true)) ||
                            newFolders.Contains(destination.TrimEnd('/')) || destination.EndsWith("/", StringComparison.Ordinal))
                        {
                            destination = (destination == "" ? "" : destination.TrimEnd('/') + "/") + Path.GetFileName(from);
                        }
                        step.Destination = destination;
                        string to = workspace.ResolveTaskPath(destination, true);
                        if (String.Equals(from, to, StringComparison.OrdinalIgnoreCase))
                            throw new IOException("Nguồn và đích đang trỏ tới cùng một đường dẫn.");
                        VerifyParent(workspace, to, newFolders);
                        if (Directory.Exists(to) || newFolders.Contains(destination) || plannedFiles.Contains(to) ||
                            (File.Exists(to) && !movedAway.Contains(to)))
                            throw new IOException("Đường dẫn đích đã tồn tại: " + to);
                        plannedFiles.Add(to);
                        if (kind != "copy_file")
                        {
                            plannedFiles.Remove(from);
                            movedAway.Add(from);
                        }
                        string operation = kind == "copy_file" ? "Sao chép tệp" : kind == "move_file" ? "Di chuyển tệp" : "Đổi tên tệp";
                        step.Description = operation + "\nTừ " + from + "\nĐến " + to;
                        break;
                    default:
                        throw new IOException("Robo chưa hỗ trợ bước này.");
                }
                ready.Add(step);
            }
            return ready;
        }

        static string VerifySource(Workspace workspace, string relative, HashSet<string> plannedFiles, HashSet<string> movedAway)
        {
            string full = workspace.ResolveTaskPath(relative, true);
            if (!plannedFiles.Contains(full) && (movedAway.Contains(full) || !File.Exists(full)))
                throw new FileNotFoundException("Không tìm thấy tệp nguồn: " + full + ". Hãy kiểm tra tên tệp hoặc nêu rõ thư mục chứa tệp.");
            return full;
        }

        static string VerifyFolder(Workspace workspace, string relative, HashSet<string> newFolders)
        {
            if (relative == "") return workspace.TaskRoot();
            string full = workspace.ResolveTaskPath(relative, true);
            if (!Directory.Exists(full) && !newFolders.Contains(relative))
                throw new DirectoryNotFoundException("Không tìm thấy thư mục: " + full);
            return full;
        }

        static void VerifyParent(Workspace workspace, string fullPath, HashSet<string> newFolders)
        {
            string parent = Path.GetDirectoryName(fullPath);
            VerifyFolder(workspace, Relative(workspace, parent), newFolders);
        }

        internal static string Relative(Workspace workspace, string value)
        {
            value = value.Replace('\\', '/');
            string root = workspace.Root.Replace('\\', '/').TrimEnd('/');
            if (value == "." || value.TrimEnd('/').Equals(root, StringComparison.OrdinalIgnoreCase)) return "";
            string prefix = root + "/";
            return value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? value.Substring(prefix.Length) : value;
        }

        static string AppDisplayName(string app)
        {
            if (app.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return "File Explorer";
            return Char.ToUpperInvariant(app[0]) + app.Substring(1).ToLowerInvariant();
        }

        public static PcRunResult Execute(List<PcStep> plan, Workspace workspace)
        {
            var result = new PcRunResult();
            foreach (var step in plan)
            {
                try
                {
                    result.Completed.Add(ExecuteStep(step, workspace));
                }
                catch (Exception ex)
                {
                    result.Error = "Bước " + (result.Completed.Count + 1) + " gặp lỗi: " + ex.Message;
                    break;
                }
            }
            return result;
        }

        static string ExecuteStep(PcStep step, Workspace workspace)
        {
            switch (step.Kind)
            {
                case "open_app":
                    string executable = Apps[step.Source];
                    string systemFolder = executable == "explorer.exe" ? Environment.GetFolderPath(Environment.SpecialFolder.Windows) : Environment.SystemDirectory;
                    using (Process.Start(new ProcessStartInfo(Path.Combine(systemFolder, executable)) { UseShellExecute = true })) { }
                    return step.Description;
                case "open_folder":
                    string folder = step.Source == "" ? workspace.TaskRoot() : workspace.ResolveTaskPath(step.Source);
                    if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Không tìm thấy thư mục " + folder);
                    using (Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })) { }
                    return step.Description;
                case "list_folder":
                    string listedFolder = step.Source == "" ? workspace.TaskRoot() : workspace.ResolveTaskPath(step.Source);
                    if (!Directory.Exists(listedFolder)) throw new DirectoryNotFoundException("Không tìm thấy thư mục " + listedFolder);
                    var entries = new DirectoryInfo(listedFolder).EnumerateFiles()
                        .Where(entry => !Workspace.ExcludedTaskName(entry.Name) &&
                            (entry.Attributes & (FileAttributes.Hidden | FileAttributes.ReparsePoint)) == 0)
                        .Select(entry => entry.Name).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
                    return step.Description + "\n" + entries.Count + " tệp" +
                        (entries.Count == 0 ? "" : "\n" + String.Join("\n", entries.Take(100))) +
                        (entries.Count > 100 ? "\nHiển thị 100 tên đầu tiên." : "");
                case "open_file":
                    string document = workspace.ResolveTaskPath(step.Source);
                    if (!File.Exists(document) || !ViewableFiles.Contains(Path.GetExtension(document)))
                        throw new IOException("Không tìm thấy tài liệu hỗ trợ: " + document);
                    using (Process.Start(new ProcessStartInfo(document) { UseShellExecute = true })) { }
                    return step.Description;
                case "numbered_rename":
                    step.Batch.Execute(workspace);
                    return step.Description;
                case "create_folder":
                    string path = workspace.ResolveTaskPath(step.Destination);
                    Directory.CreateDirectory(path);
                    return step.Description;
                case "move_file":
                case "rename_file":
                case "copy_file":
                    string source = workspace.ResolveTaskPath(step.Source);
                    string destination = workspace.ResolveTaskPath(step.Destination);
                    if (!File.Exists(source) || Directory.Exists(source)) throw new FileNotFoundException("Không tìm thấy tệp " + source);
                    if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("Đường dẫn đích đã tồn tại: " + destination);
                    if (step.Kind != "copy_file") File.Move(source, destination);
                    else CopyFile(source, destination);
                    return step.Description;
                default:
                    throw new IOException("Robo chưa hỗ trợ bước này.");
            }
        }

        static void CopyFile(string source, string destination)
        {
            string temp = Path.Combine(Path.GetDirectoryName(destination), ".robo-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.Copy(source, temp, false);
                File.Move(temp, destination);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}
