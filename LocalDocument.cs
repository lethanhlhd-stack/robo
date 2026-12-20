using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace TramMa
{
    internal sealed class DocumentExcerpt
    {
        public const int Limit = 8500;
        readonly StringBuilder content = new StringBuilder();
        readonly List<string> used = new List<string>();
        readonly List<string> empty = new List<string>();
        public bool Partial;
        public string Scope;
        public readonly List<DocumentCitation> PdfSources = new List<DocumentCitation>();
        public string Text { get { return content.ToString(); } }

        public void Add(string label, string text, int limit)
        {
            text = text.Trim();
            if (text.Length == 0) { empty.Add(label); return; }
            int count = Math.Min(limit, Limit - content.Length - label.Length - 16);
            if (count <= 0) { Partial = true; return; }
            used.Add(label);
            if (text.Length > count)
            {
                Partial = true;
                text = text.Substring(0, count);
            }
            content.Append('[').Append(label).AppendLine("]").AppendLine(text).AppendLine();
        }

        public string Coverage
        {
            get
            {
                return Scope + "\nNội dung đã dùng: " + String.Join(", ", used) + "." +
                    (Partial ? " Có phần nội dung chưa được đưa vào câu trả lời." : "") +
                    (empty.Count == 0 ? "" : "\nKhông trích được chữ ở: " + String.Join(", ", empty) + ".");
            }
        }
    }

    internal static class LocalDocument
    {
        internal const string Filters = "Tài liệu và sách điện tử|*.pdf;*.txt;*.md;*.csv;*.tsv;*.docx;*.xlsx;*.pptx;*.epub;*.mobi;*.azw;*.azw3;*.azw4;*.prc;*.kfx|Tất cả tệp|*.*";
        static readonly HashSet<string> Extensions = new HashSet<string>(
            ".pdf .txt .md .csv .tsv .docx .xlsx .pptx .epub .mobi .azw .azw3 .azw4 .prc .kfx".Split(' '),
            StringComparer.OrdinalIgnoreCase);
        static readonly Regex Request = new Regex(@"^\s*(?:(?:hãy|giúp tôi)\s+)?(?:(mở|đọc|dịch|tóm tắt)\s+(?:cho tôi\s+)?)(?:tệp(?:\s+(?:tài liệu|pdf))?|file|tài liệu|sách|pdf)\s*[:：]?\s+(.+)$",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        static readonly Regex Tail = new Regex(@"\s*[,;\r\n]?\s+(?:(?:rồi\s+|và\s+)?(?:đọc(?:\s+nó)?|dịch|tóm tắt|phân tích|cho tôi biết)\b|(?:từ\s+)?(?:trang|slide|chương)\s+(?:thứ\s+)?\d).*$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        internal const int MaxExplicitUnits = 10;

        static readonly Dictionary<string, Assembly> PdfDependencies = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

        static LocalDocument()
        {
            AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
            {
                string name = new AssemblyName(args.Name).Name;
                lock (PdfDependencies)
                {
                    Assembly assembly;
                    if (PdfDependencies.TryGetValue(name, out assembly)) return assembly;
                    string file = RoboAssets.PathFor("Pdf", name + ".dll");
                    if (!File.Exists(file)) return null;
                    assembly = Assembly.Load(File.ReadAllBytes(file));
                    PdfDependencies.Add(name, assembly);
                    return assembly;
                }
            };
        }

        public static string RequestedName(string question)
        {
            var match = Request.Match(question);
            if (!match.Success) return null;
            string name = match.Groups[2].Value.Trim();
            if (name.StartsWith("\"") || name.StartsWith("“"))
            {
                int end = name.IndexOf(name[0] == '"' ? '"' : '”', 1);
                if (end > 1) return name.Substring(1, end - 1);
            }
            if (match.Groups[1].Value.Equals("dịch", StringComparison.OrdinalIgnoreCase))
            {
                name = Regex.Replace(name, @"(?:^|\s+)sang\s+tiếng\s+[\p{L}\s]+[.!?]?$", "",
                    RegexOptions.IgnoreCase);
                if (name.Length == 0) return null;
            }
            return Tail.Replace(name, "").Trim().Trim('"', '“', '”');
        }

        public static string Resolve(Workspace workspace, string name)
        {
            if (workspace == null) throw new IOException("Mở thư mục dự án hoặc bấm Chọn tệp để Robo tìm tài liệu.");
            string relative = PcTasks.Relative(workspace, name);
            string direct = workspace.ResolveTaskPath(relative, true);
            if (File.Exists(direct))
                return workspace.ResolveTaskPath(relative);
            var parent = Path.GetDirectoryName(relative.Replace('/', '\\'));
            var leaf = Path.GetFileName(relative);
            string start = String.IsNullOrEmpty(parent) ? workspace.TaskRoot() : workspace.ResolveTaskPath(parent);
            if (!Directory.Exists(start)) throw new IOException("Không tìm thấy thư mục chứa tài liệu.");
            var matches = new List<string>();
            var folders = new Queue<string>();
            folders.Enqueue(start);
            int visited = 0;
            while (folders.Count > 0 && matches.Count < 2 && visited < 12000)
            {
                var folder = folders.Dequeue();
                try
                {
                    foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                    {
                        if (++visited > 12000) break;
                        if (Workspace.ExcludedTaskName(entry.Name) ||
                            (entry.Attributes & (FileAttributes.Hidden | FileAttributes.ReparsePoint)) != 0) continue;
                        if ((entry.Attributes & FileAttributes.Directory) != 0)
                        {
                            if (String.IsNullOrEmpty(parent)) folders.Enqueue(entry.FullName);
                            continue;
                        }
                        if (Extensions.Contains(entry.Extension) &&
                            (String.Equals(entry.Name, leaf, StringComparison.OrdinalIgnoreCase) ||
                             String.Equals(Path.GetFileNameWithoutExtension(entry.Name), leaf, StringComparison.OrdinalIgnoreCase)))
                        {
                            matches.Add(entry.FullName);
                            if (matches.Count == 2) break;
                        }
                    }
                }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
            if (matches.Count > 1) throw new IOException("Tìm thấy nhiều tệp trùng tên. Hãy bấm Chọn tệp để xác định đúng tài liệu.");
            if (visited >= 12000 || matches.Count == 0)
                throw new IOException("Không xác định được tệp “" + name + "” trong dự án. Hãy bấm Chọn tệp để mở trực tiếp.");
            return workspace.ResolveTaskPath(PcTasks.Relative(workspace, matches[0]));
        }

        internal static string LocalPath(string path)
        {
            path = Path.GetFullPath(path);
            if (path.StartsWith(@"\\", StringComparison.Ordinal) || !File.Exists(path))
                throw new IOException("Hãy chọn một tệp có sẵn trên máy.");
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Hãy chọn tệp cục bộ đã tải đầy đủ.");
            return path;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static List<KeyValuePair<int, string>> IndexPdf(string path, Action<int, int> progress, CancellationToken token)
        {
            using (var document = PdfDocument.Open(path))
            {
                var pages = new List<KeyValuePair<int, string>>();
                int total = document.NumberOfPages;
                int characters = 0;
                for (int page = 1; page <= total; page++)
                {
                    token.ThrowIfCancellationRequested();
                    string text = ContentOrderTextExtractor.GetText(document.GetPage(page), true).Trim();
                    characters += text.Length;
                    if (characters > 12000000)
                        throw new IOException("PDF quá lớn để lập chỉ mục trong một lượt. Bạn vẫn có thể chỉ định số trang để đọc trực tiếp.");
                    pages.Add(new KeyValuePair<int, string>(page, text));
                    if (page == 1 || page == total || page % 10 == 0) progress(page, total);
                }
                return pages;
            }
        }

        public static DocumentExcerpt Read(string path, string question, CancellationToken token)
        {
            path = LocalPath(path);
            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (!Extensions.Contains(extension)) throw new IOException("Robo chưa hỗ trợ tệp " + extension + ".");
            DocumentExcerpt excerpt;
            switch (extension)
            {
                case ".pdf": excerpt = ReadPdf(path, question, token); break;
                case ".docx": case ".xlsx": case ".pptx": case ".epub":
                    excerpt = DocumentPackage.Read(path, extension, question, token); break;
                case ".mobi": case ".prc": case ".azw": case ".azw3": case ".azw4": case ".kfx":
                    excerpt = KindleText.Read(path, extension, question, token); break;
                default:
                    using (var reader = new StreamReader(path, Encoding.UTF8, true))
                    {
                        var chars = new char[DocumentExcerpt.Limit];
                        int read = reader.ReadBlock(chars, 0, chars.Length);
                        excerpt = new DocumentExcerpt { Scope = "Tệp văn bản", Partial = reader.Peek() != -1 };
                        excerpt.Add("Văn bản", new string(chars, 0, read), DocumentExcerpt.Limit);
                    }
                    break;
            }
            token.ThrowIfCancellationRequested();
            if (excerpt.Text.Length == 0)
                throw new IOException("Robo không trích được chữ. Tệp có thể rỗng hoặc chứa nội dung dạng ảnh cần OCR.");
            return excerpt;
        }

        internal static List<int> RequestedUnits(string question, string unit)
        {
            string prefix = @"\b" + unit + @"\s+(?:số\s+)?";
            const string number = @"(?:thứ\s+)?([0-9]+)\b";
            string item = number + @"(?:\s*(?:[-–—]|đến|tới)\s*(?:" + prefix + @")?" + number + @")?";
            string separator = @"\s*(?:[,;+]|và\b)\s*";
            var result = new List<int>();
            foreach (Match selection in Regex.Matches(question, prefix + item +
                @"(?:" + separator + "(?:" + prefix + ")?" + item + ")*", RegexOptions.IgnoreCase))
            {
                foreach (Match entry in Regex.Matches(selection.Value, item, RegexOptions.IgnoreCase))
                {
                    int first, last;
                    if (!Int32.TryParse(entry.Groups[1].Value, out first) || first < 1)
                        throw new IOException("Số thứ tự phải là số nguyên dương.");
                    last = first;
                    if (entry.Groups[2].Success && (!Int32.TryParse(entry.Groups[2].Value, out last) || last < first))
                        throw new IOException("Số cuối phải lớn hơn hoặc bằng số đầu.");
                    if ((long)last - first + 1 > MaxExplicitUnits)
                        throw new IOException("Hãy yêu cầu tối đa " + MaxExplicitUnits + " mục mỗi lượt.");
                    for (long index = first; index <= last; index++)
                    {
                        if (!result.Contains((int)index)) result.Add((int)index);
                        if (result.Count > MaxExplicitUnits)
                            throw new IOException("Hãy yêu cầu tối đa " + MaxExplicitUnits + " mục mỗi lượt.");
                    }
                }
            }
            return result;
        }

        internal static List<int> Units(int total, string question, string unit, DocumentExcerpt excerpt)
        {
            var selected = RequestedUnits(question, unit);
            if (selected.Count > 0)
            {
                ValidateUnits(total, selected, "mục");
                excerpt.Partial |= selected.Count != total;
                return selected;
            }
            if (total <= MaxExplicitUnits) return Enumerable.Range(1, total).ToList();
            excerpt.Partial = true;
            return Enumerable.Range(0, MaxExplicitUnits)
                .Select(i => 1 + (int)((long)i * (total - 1) / (MaxExplicitUnits - 1))).ToList();
        }

        static void ValidateUnits(int total, List<int> selected, string unit)
        {
            if (selected.Any(index => index > total))
                throw new IOException("Tài liệu có " + total + " " + unit + ". Hãy kiểm tra lại số đã nhập.");
        }

        public static List<KeyValuePair<int, string>> ReadPdfForTranslation(string path, List<int> selected, CancellationToken token)
        {
            return ReadPdfText(LocalPath(path), selected, token);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static List<KeyValuePair<int, string>> ReadPdfText(string path, List<int> selected, CancellationToken token)
        {
            using (var document = PdfDocument.Open(path))
            {
                int total = document.NumberOfPages;
                if (selected.Count == 0)
                {
                    if (total > MaxExplicitUnits)
                        throw new IOException("PDF có " + total + " trang. Hãy chỉ định tối đa " +
                            MaxExplicitUnits + " trang mỗi lượt, ví dụ “Dịch trang 16 và 17 sang tiếng Việt”.");
                    selected = Enumerable.Range(1, total).ToList();
                }
                ValidateUnits(total, selected, "trang");
                var result = new List<KeyValuePair<int, string>>();
                foreach (int index in selected)
                {
                    token.ThrowIfCancellationRequested();
                    string text = ContentOrderTextExtractor.GetText(document.GetPage(index), true).Trim();
                    result.Add(new KeyValuePair<int, string>(index, text));
                }
                return result;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static DocumentExcerpt ReadPdf(string path, string question, CancellationToken token)
        {
            using (var document = PdfDocument.Open(path))
            {
                var result = new DocumentExcerpt { Scope = "PDF · " + document.NumberOfPages + " trang" };
                var pages = Units(document.NumberOfPages, question, "trang", result);
                foreach (int page in pages)
                {
                    token.ThrowIfCancellationRequested();
                    string text = ContentOrderTextExtractor.GetText(document.GetPage(page)).Trim();
                    result.Add("Trang " + page, text, 8100 / pages.Count);
                    if (text.Length > 0) result.PdfSources.Add(Cite(path, page, text));
                }
                return result;
            }
        }

        internal static DocumentCitation Cite(string path, int page, string text)
        {
            return new DocumentCitation {
                Id = Guid.NewGuid().ToString("N"), Path = path, Page = page,
                Excerpt = text.Length > 1000 ? text.Substring(0, 1000) + "…" : text
            };
        }
    }
}
