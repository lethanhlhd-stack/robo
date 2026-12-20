using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace TramMa
{
    internal sealed class NumberedRename
    {
        const RegexOptions MatchOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        internal static readonly Regex RenameCommand = new Regex(
            @"\b(?:đổi\s+(?:(?:lại|hết|toàn\s+bộ|tất\s+cả)\s+)?tên|rename)\b(?<body>[\s\S]*)", MatchOptions);
        static readonly Regex Numbering = new Regex(
            @"\b(?:đánh\s+số|số\s+đếm|số\s+thứ\s+tự|theo\s+thứ\s+tự|numbered|numbering|sequential(?:ly)?)\b|\b1\s*[,;]\s*2\b|\{\s*n\s*\}", MatchOptions);
        static readonly Regex ImageWords = new Regex(@"\b(?:ảnh|hình|images?|photos?)\b", MatchOptions);
        static readonly Regex FolderReference = new Regex(@"\A(?:(?:(?:thư\s+mục|file|tệp)\s+)?(?:này|đó|ấy|dự án)|thư\s+mục|folder|this folder)\z", MatchOptions);
        static readonly Regex PathLine = new Regex("^[ \\t]*[\"`“]?(?<folder>[A-Za-z]:[\\\\/][^:\"`”\\r\\n]+?)[\"`”]?[ \\t]*(?=\\r?$)", MatchOptions | RegexOptions.Multiline);
        static readonly Regex TrailingFolder = new Regex(
            @"[ \t]+(?:(?:trong|tại|ở)\s+(?:thư\s+mục\s+)?|đường\s+dẫn\s*:\s*)?(?:""(?<folder>[A-Za-z]:[\\/][^""\r\n]+)""|“(?<folder>[A-Za-z]:[\\/][^”\r\n]+)”|`(?<folder>[A-Za-z]:[\\/][^`\r\n]+)`|(?<folder>[A-Za-z]:[\\/][^:""`”\r\n]+?))[ \t]*\z",
            MatchOptions);
        static readonly Regex NamingCue = new Regex(@"\b(?:theo\s+(?:mẫu|dạng|thứ\s+tự)|mẫu\s+tên|tiền\s+tố|thành|đặt\s+tên\s+là|với\s+tên|naming\s+pattern|as|to)\b", MatchOptions);
        static readonly Regex PlaceholderSuffix = new Regex(
            @"(?:\s*\{\s*n\s*\}|\s*\(\s*n\s*\)|\s*\[\s*n\s*\]|\s+n)\s*[.…]*\z", MatchOptions);
        static readonly HashSet<string> ImageTypes = new HashSet<string>(
            ".jpg .jpeg .jfif .png .gif .webp .bmp .tif .tiff .avif .heic .heif .dng .arw .cr2 .cr3 .nef .raf .orf .rw2".Split(' '),
            StringComparer.OrdinalIgnoreCase);
        static readonly StringComparer FileNames = StringComparer.OrdinalIgnoreCase;
        readonly string relativeFolder;
        readonly List<Photo> photos;
        readonly bool imagesOnly;
        readonly string extensionFilter;
        public readonly string Folder;
        public readonly string Prefix;
        public readonly int Changed;

        sealed class Photo
        {
            public string OldName, NewName, TempName;
            public long Length;
            public DateTime LastWrite;
        }

        NumberedRename(string relativeFolder, string folder, string prefix, List<Photo> photos, bool imagesOnly, string extensionFilter)
        {
            this.relativeFolder = relativeFolder;
            Folder = folder;
            Prefix = prefix;
            this.photos = photos;
            this.imagesOnly = imagesOnly;
            this.extensionFilter = extensionFilter;
            Changed = photos.Count(photo => photo.OldName != photo.NewName);
        }

        public string Summary { get { return "Đổi tên " + Changed + (imagesOnly ? " ảnh" : " tệp") + "\n" + Folder; } }

        public string Preview
        {
            get
            {
                return Summary + "\nMẫu tên mới: " + Prefix + " 1, " + Prefix + " 2, …" +
                    "\nSắp xếp theo tên hiện tại, ví dụ 1, 2, 10. Giữ nguyên đuôi tệp.\n\n" +
                    String.Join("\n", photos.Select(photo => photo.OldName + "  →  " + photo.NewName));
            }
        }

        public static bool TryParse(string question, out string folder, out string prefix, out bool imagesOnly,
            out string extensionFilter, IEnumerable<string> previousRequests = null)
        {
            folder = "";
            prefix = "Tệp";
            imagesOnly = false;
            extensionFilter = "";
            var prior = (previousRequests ?? Enumerable.Empty<string>()).LastOrDefault();
            var command = RenameCommand.Match(question);
            if (!command.Success && prior != null && RenameCommand.IsMatch(prior) &&
                (Numbering.IsMatch(question) || PathLine.IsMatch(question)))
            {
                question = prior + "\n" + question;
                command = RenameCommand.Match(question);
            }
            if (!command.Success) return false;
            string inlineFolder;
            var body = SeparateFolder(command.Groups["body"].Value, out inlineFolder);
            if (Regex.IsMatch(body, @"\b[0-9]+\s+(?:ảnh|hình|tệp|files?|photos?|images?)\b", MatchOptions))
                return false;
            var format = Regex.Match(body, @"\b(?:tệp|files?)\s+(?:đuôi\s+)?\.(?<extension>[A-Za-z0-9]{1,12})\b", MatchOptions);
            if (format.Success) extensionFilter = "." + format.Groups["extension"].Value;
            var template = Regex.Match(body, @"\b(?:theo\s+mẫu|theo\s+dạng|mẫu\s+tên|tiền\s+tố|naming\s+pattern)\b\s*[:=]?\s*(?<name>.+)\z", MatchOptions);
            var named = template.Success ? template :
                Regex.Match(body, @"\b(?:thành|đặt\s+tên\s+là|với\s+tên|as|to)\b\s*:?\s*(?<name>.+)\z", MatchOptions);
            if (!named.Success)
                named = Regex.Match(body, @"\btheo\s+thứ\s+tự\b\s*:?\s*(?<name>.+)\z", MatchOptions);
            string source = named.Success ? body.Substring(0, named.Index) : body;
            string sourceWithoutFilter = format.Success ? source.Replace(format.Value, "") : source;
            if (Regex.IsMatch(source, @"\A(?:thư\s+mục|folder)\b", MatchOptions) ||
                Regex.IsMatch(sourceWithoutFilter, @"[\p{L}\p{N}_-]\.[A-Za-z0-9]{1,12}(?=$|[\s""`”])", MatchOptions))
                return false;

            folder = inlineFolder ?? FindFolder(question, body);
            bool folderReference = Regex.IsMatch(body, @"\btrong\s+(?:này|đó|ấy|(?:file|tệp|thư\s+mục)\s+(?:này|đó|ấy))\b", MatchOptions);
            if (folder == "" && folderReference && prior != null && RenameCommand.IsMatch(prior))
            {
                string previousInline;
                string previousBody = SeparateFolder(RenameCommand.Match(prior).Groups["body"].Value, out previousInline);
                folder = previousInline ?? FindFolder(prior, previousBody);
            }
            imagesOnly = extensionFilter.Length == 0 && ImageWords.IsMatch(body);
            if (!imagesOnly && !Regex.IsMatch(body, @"\b(?:tệp|files?)\b", MatchOptions)) return false;
            if (!Numbering.IsMatch(body) && !template.Success && !(imagesOnly && (folder != "" || folderReference ||
                Regex.IsMatch(body, @"\b(?:tất\s+cả|toàn\s+bộ|từng|mỗi|hàng\s+loạt|all|batch)\b", MatchOptions))))
                return false;

            prefix = imagesOnly ? "Ảnh" : "Tệp";
            if (named.Success)
            {
                string name = ReadPrefix(named.Groups["name"].Value);
                if (name.Length > 0 && !Regex.IsMatch(name, @"\A(?:tên\s+tệp|tên\s+cũ|ngày\s+chụp|thời\s+gian)\z", MatchOptions))
                    prefix = name;
            }
            return true;
        }

        static string SeparateFolder(string input, out string folder)
        {
            string body = PathLine.Replace(input, "").Trim();
            folder = null;
            var trailing = TrailingFolder.Match(body);
            if (trailing.Success)
            {
                string prefix = body.Substring(0, trailing.Index);
                if (NamingCue.IsMatch(prefix))
                {
                    folder = trailing.Groups["folder"].Value.Trim();
                    body = prefix;
                }
            }
            return Regex.Replace(body, @"\r?\n", " ").Trim();
        }

        static string ReadPrefix(string input)
        {
            string name = input.Trim();
            var quoted = Regex.Match(name, @"\A(?:""(?<value>[^""]+)""|“(?<value>[^”]+)”|`(?<value>[^`]+)`|'(?<value>[^']+)')");
            if (quoted.Success) name = quoted.Groups["value"].Value;
            else
            {
                name = Regex.Split(name,
                    @"\s+(?:(?:rồi|sau\s+đó|và|then)\s+)*(?:(?:thêm|gắn)\s+số\s+(?:đếm|thứ\s+tự)|đánh\s+số|cho\s+đến\s+hết|từ\s+(?:số\s+)?1|theo\s+thứ\s+tự)\b|,\s*(?:từng|mỗi)\s+",
                    MatchOptions)[0].Trim();
                name = Regex.Replace(name, @"\A(?:tên\s+hàng\s+loạt|tên\s+mới)\s+", "", MatchOptions);
                name = Regex.Replace(name, @"\s+(?:nhé|giúp\s+tôi)\s*[.!?]*\z", "", MatchOptions);
            }
            name = PlaceholderSuffix.Replace(name, "");
            var example = Regex.Match(name, @"\A(?<prefix>.+?)\s+1(?=\s*(?:[,;.…]|\z))", MatchOptions);
            return (example.Success ? example.Groups["prefix"].Value : name).Trim().TrimEnd('.', '…').TrimEnd();
        }

        static string FindFolder(string question, string body)
        {
            var lines = PathLine.Matches(question);
            if (lines.Count > 0) return lines[lines.Count - 1].Groups["folder"].Value.Trim();
            var leading = Regex.Match(question, "\\A\\s*[\"`“]?(?<folder>[A-Za-z]:[\\\\/][^:\"`”\\r\\n]+?)[\"`”]?\\s*:\\s*", MatchOptions);
            if (leading.Success) return leading.Groups["folder"].Value.Trim();
            var inside = Regex.Match(body, @"\b(?:trong|in)\s+(?:(?:thư\s+mục|folder)\s+)?(?<folder>.+?)(?=\s+(?:theo\s+(?:thứ\s+tự|mẫu|dạng)|thành|với\s+tiền\s+tố|to|as)\b|\s*[.!?]?\z)", MatchOptions);
            string folder = inside.Success ? inside.Groups["folder"].Value.Trim().Trim('"', '`', '“', '”') : "";
            return FolderReference.IsMatch(folder) ? "" : folder;
        }

        public static NumberedRename Prepare(Workspace workspace, string requestedFolder, string prefix, bool imagesOnly, string extensionFilter)
        {
            if (workspace == null) throw new IOException("Mở thư mục dự án để đổi tên tệp.");
            string relative = PcTasks.Relative(workspace, requestedFolder.TrimEnd('/', '\\'));
            if (Path.IsPathRooted(relative))
                throw new IOException("Thư mục ảnh nằm ngoài dự án hiện tại. Hãy chọn thư mục đó bằng Mở thư mục.");
            string folder = ResolveFolder(workspace, relative);
            var images = ReadFiles(workspace, folder, relative, imagesOnly, extensionFilter);
            if (images.Count == 0 && imagesOnly && relative == "")
            {
                string candidate = FindOnlyImageFolder(folder);
                if (candidate != null)
                {
                    relative = candidate;
                    folder = ResolveFolder(workspace, relative);
                    images = ReadFiles(workspace, folder, relative, imagesOnly, extensionFilter);
                }
            }
            if (images.Count == 0) throw new IOException("Không tìm thấy tệp phù hợp trong thư mục " + folder);
            images.Sort((left, right) => CompareNatural(left.OldName, right.OldName));
            return BuildPlan(workspace, relative, folder, prefix, images, imagesOnly, extensionFilter);
        }

        public NumberedRename WithPrefix(Workspace workspace, string prefix)
        {
            var names = photos.Select(photo => new Photo {
                OldName = photo.OldName, Length = photo.Length, LastWrite = photo.LastWrite
            }).ToList();
            return BuildPlan(workspace, relativeFolder, ResolveFolder(workspace, relativeFolder), prefix.Trim(), names, imagesOnly, extensionFilter);
        }

        static NumberedRename BuildPlan(Workspace workspace, string relative, string folder, string prefix,
            List<Photo> images, bool imagesOnly, string extensionFilter)
        {
            if (prefix.Length == 0 || prefix.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                prefix.EndsWith(".", StringComparison.Ordinal))
                throw new IOException("Nhập phần tên đứng trước số. Ví dụ: Ảnh cưới.");
            for (int i = 0; i < images.Count; i++)
            {
                var photo = images[i];
                photo.NewName = prefix + " " + (i + 1).ToString(CultureInfo.InvariantCulture) + Path.GetExtension(photo.OldName);
                workspace.ResolveTaskPath(Join(relative, photo.NewName));
            }
            CheckConflicts(folder, images);
            return new NumberedRename(relative, folder, prefix, images, imagesOnly, extensionFilter);
        }

        static string FindOnlyImageFolder(string root)
        {
            string only = null;
            foreach (var directory in new DirectoryInfo(root).EnumerateDirectories())
            {
                if (Workspace.ExcludedTaskName(directory.Name) ||
                    (directory.Attributes & (FileAttributes.Hidden | FileAttributes.ReparsePoint)) != 0) continue;
                if (!directory.EnumerateFiles().Any(file => ImageTypes.Contains(file.Extension))) continue;
                if (only != null)
                    throw new IOException("Có nhiều thư mục ảnh. Hãy dán đường dẫn thư mục cần đổi tên hoặc mở trực tiếp thư mục đó.");
                only = directory.Name;
            }
            return only;
        }

        static string ResolveFolder(Workspace workspace, string relative)
        {
            string folder = relative == "" ? workspace.TaskRoot() : workspace.ResolveTaskPath(relative);
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Không tìm thấy thư mục " + folder);
            return folder;
        }

        static string Join(string folder, string file) { return folder == "" ? file : folder + "/" + file; }

        static List<Photo> ReadFiles(Workspace workspace, string folder, string relative, bool imagesOnly, string extensionFilter)
        {
            var result = new List<Photo>();
            foreach (var image in new DirectoryInfo(folder).EnumerateFiles())
            {
                if (imagesOnly && !ImageTypes.Contains(image.Extension)) continue;
                if (extensionFilter.Length > 0 && !FileNames.Equals(image.Extension, extensionFilter)) continue;
                if (Workspace.ExcludedTaskName(image.Name)) continue;
                workspace.ResolveTaskPath(Join(relative, image.Name));
                result.Add(new Photo { OldName = image.Name, Length = image.Length, LastWrite = image.LastWriteTimeUtc });
            }
            return result;
        }

        static void CheckConflicts(string folder, List<Photo> images)
        {
            var original = new HashSet<string>(images.Select(photo => photo.OldName), FileNames);
            if (original.Count != images.Count) throw new IOException("Có tên tệp trùng nhau khi so sánh chữ hoa và chữ thường.");
            var reserved = new HashSet<string>(Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName), FileNames);
            reserved.ExceptWith(original);
            foreach (var image in images)
                if (!reserved.Add(image.NewName)) throw new IOException("Tên đích đã được sử dụng: " + image.NewName);
        }

        public void Execute(Workspace workspace)
        {
            string id;
            using (var sha = SHA256.Create())
                id = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(Folder.ToUpperInvariant()))).Replace("-", "");
            using (var mutex = new Mutex(false, @"Local\RoboNumberedRename-" + id))
            {
                bool acquired;
                try { acquired = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) throw new IOException("Một cửa sổ Robo khác đang đổi tên tệp trong thư mục này.");
                try { ExecuteLocked(workspace); }
                finally { mutex.ReleaseMutex(); }
            }
        }

        void ExecuteLocked(Workspace workspace)
        {
            string folder = ResolveFolder(workspace, relativeFolder);
            var present = ReadFiles(workspace, folder, relativeFolder, imagesOnly, extensionFilter).ToDictionary(photo => photo.OldName, StringComparer.Ordinal);
            if (present.Count != photos.Count || photos.Any(photo => !present.ContainsKey(photo.OldName) ||
                present[photo.OldName].Length != photo.Length || present[photo.OldName].LastWrite != photo.LastWrite))
                throw new IOException("Danh sách tệp đã thay đổi. Hãy tạo bản xem trước mới.");
            CheckConflicts(folder, photos);

            var changed = photos.Where(photo => photo.OldName != photo.NewName).ToList();
            string operation = Guid.NewGuid().ToString("N");
            for (int i = 0; i < changed.Count; i++)
                changed[i].TempName = ".robo-rename-" + operation + "-" + i + ".tmp";
            string journal = Path.Combine(folder, ".robo-rename-" + operation + ".tsv");
            using (var log = new FileStream(journal, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            using (var writer = new StreamWriter(log, new UTF8Encoding(true)))
            {
                writer.WriteLine("Tên cũ\tTên mới\tTên tạm");
                foreach (var photo in changed) writer.WriteLine(photo.OldName + "\t" + photo.NewName + "\t" + photo.TempName);
                writer.Flush();
                log.Flush(true);
            }
            var staged = new List<Photo>();
            var completed = new List<Photo>();
            try
            {
                foreach (var photo in changed)
                {
                    File.Move(Path.Combine(folder, photo.OldName), Path.Combine(folder, photo.TempName));
                    staged.Add(photo);
                }
                foreach (var photo in changed)
                {
                    File.Move(Path.Combine(folder, photo.TempName), Path.Combine(folder, photo.NewName));
                    completed.Add(photo);
                }
            }
            catch (Exception failure)
            {
                bool restored = true;
                foreach (var photo in completed)
                    restored = RestoreName(folder, photo.NewName, photo.TempName) && restored;
                foreach (var photo in staged)
                    restored = RestoreName(folder, photo.TempName, photo.OldName) && restored;
                if (restored) RemoveJournal(journal);
                throw new IOException(restored ? "Không hoàn tất đợt đổi tên. Tên ban đầu đã được khôi phục. " + failure.Message :
                    "Không hoàn tất đợt đổi tên. Xem bảng đối chiếu để khôi phục tên tệp:\n" + journal, failure);
            }
            RemoveJournal(journal);
        }

        static bool RestoreName(string folder, string from, string to)
        {
            try { File.Move(Path.Combine(folder, from), Path.Combine(folder, to)); return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        static void RemoveJournal(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static int CompareNatural(string left, string right)
        {
            var a = Regex.Split(left, "([0-9]+)");
            var b = Regex.Split(right, "([0-9]+)");
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
            {
                int order;
                if (i % 2 == 1)
                {
                    string an = a[i].TrimStart('0');
                    string bn = b[i].TrimStart('0');
                    order = an.Length.CompareTo(bn.Length);
                    if (order == 0) order = String.CompareOrdinal(an, bn);
                }
                else order = FileNames.Compare(a[i], b[i]);
                if (order != 0) return order;
            }
            int count = a.Length.CompareTo(b.Length);
            return count == 0 ? FileNames.Compare(left, right) : count;
        }
    }
}
