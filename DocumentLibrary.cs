using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace TramMa
{
    internal sealed class DocumentLibrary
    {
        readonly string directory;

        public DocumentLibrary(string directory) { this.directory = directory; }

        string CatalogPath(string project)
        {
            using (var sha = SHA256.Create())
            {
                var key = sha.ComputeHash(Encoding.UTF8.GetBytes((project ?? "").ToUpperInvariant()));
                return Path.Combine(directory, BitConverter.ToString(key).Replace("-", "") + ".json");
            }
        }

        public List<string> Read(string project)
        {
            string path = CatalogPath(project);
            return File.Exists(path)
                ? new JavaScriptSerializer().Deserialize<List<string>>(File.ReadAllText(path, Encoding.UTF8)) ?? new List<string>()
                : new List<string>();
        }

        public List<string> Update(string project, IEnumerable<string> added, string removed)
        {
            string path = CatalogPath(project);
            var catalogKey = Path.GetFileNameWithoutExtension(path);
            using (var mutex = new Mutex(false, @"Local\Robo.Documents." + catalogKey))
            {
                bool acquired;
                try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(4)); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) throw new IOException("Thư viện đang được một cửa sổ Robo khác cập nhật.");
                try
                {
                    var entries = Read(project).Where(item => !String.Equals(item, removed, StringComparison.OrdinalIgnoreCase))
                        .Concat(added).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    Directory.CreateDirectory(directory);
                    string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllText(temp, new JavaScriptSerializer().Serialize(entries), new UTF8Encoding(false));
                        if (File.Exists(path)) File.Replace(temp, path, null);
                        else File.Move(temp, path);
                    }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                    return entries;
                }
                finally { mutex.ReleaseMutex(); }
            }
        }
    }

    public sealed class DocumentCitation
    {
        public string Id { get; set; }
        public string Path { get; set; }
        public int Page { get; set; }
        public string Excerpt { get; set; }
    }

    internal sealed class PdfSearch
    {
        sealed class IndexedPdf
        {
            public string Path;
            public long Size;
            public long ModifiedTicks;
            public List<KeyValuePair<int, string>> Pages;
        }

        sealed class Hit
        {
            public string Path;
            public int Page;
            public string Excerpt;
            public double Score;
        }

        readonly List<IndexedPdf> cache = new List<IndexedPdf>();
        static readonly Regex Terms = new Regex(@"[\p{L}\p{Nd}]+(?:[-–][\p{L}\p{Nd}]+)*");
        static readonly Regex Spaces = new Regex(@"\s+");
        static readonly HashSet<string> Stop = new HashSet<string>(
            ("trong tai lieu pdf nao gi la cua duoc hay cho toi ban co khong o va ve mot cac nhung nay bao nhieu day ben " +
             "dau the theo tra loi noi dung phan trang do no thi ra mot tim doc nay hay sach file voi ma tag rieng phai " +
             "what is are has have for with from this the which and where how was on in of to a an page document about please " +
             "source english tieng viet nhac lai chi tiet can cung cap neu ro cau hoi").Split(' '), StringComparer.Ordinal);

        static string Normalize(string text)
        {
            var buffer = new StringBuilder();
            foreach (char c in text.ToLowerInvariant().Normalize(NormalizationForm.FormD))
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    buffer.Append(c == 'đ' ? 'd' : c == '–' ? '-' : c);
            return buffer.ToString();
        }

        List<KeyValuePair<int, string>> Pages(string path, Action<int, int> progress, CancellationToken token)
        {
            path = LocalDocument.LocalPath(path);
            var info = new FileInfo(path);
            long size = info.Length, modified = info.LastWriteTimeUtc.Ticks;
            var saved = cache.FirstOrDefault(item => String.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
            if (saved != null && saved.Size == size && saved.ModifiedTicks == modified)
                return saved.Pages;
            var pages = LocalDocument.IndexPdf(path, progress, token);
            info.Refresh();
            if (info.Length != size || info.LastWriteTimeUtc.Ticks != modified)
                throw new IOException("PDF đã thay đổi trong khi đọc. Hãy gửi lại câu hỏi.");
            if (saved != null) cache.Remove(saved);
            cache.Insert(0, new IndexedPdf { Path = path, Size = size, ModifiedTicks = modified, Pages = pages });
            if (cache.Count > 4) cache.RemoveAt(cache.Count - 1);
            return pages;
        }

        public List<DocumentCitation> Find(IEnumerable<string> paths, string query, Action<string, int, int> progress, CancellationToken token)
        {
            var words = Terms.Matches(Normalize(query)).Cast<Match>().Select(match => match.Value)
                .Where(word => word.Length > 1 && !Stop.Contains(word)).Take(45).ToArray();
            var unique = new HashSet<string>(words, StringComparer.Ordinal);
            if (unique.Count == 0) return new List<DocumentCitation>();
            var phrases = Enumerable.Range(0, Math.Max(0, words.Length - 1))
                .Select(i => words[i] + " " + words[i + 1]).Distinct().ToArray();
            var hits = new List<Hit>();
            foreach (string path in paths)
            {
                token.ThrowIfCancellationRequested();
                foreach (var page in Pages(path, (done, count) => progress(Path.GetFileName(path), done, count), token))
                {
                    token.ThrowIfCancellationRequested();
                    string text = Spaces.Replace(page.Value, " ").Trim();
                    if (text.Length == 0) continue;
                    Hit best = null;
                    for (int start = 0; start < text.Length; start += 650)
                    {
                        string excerpt = text.Substring(start, Math.Min(1100, text.Length - start));
                        if (start > 0)
                        {
                            int firstSpace = excerpt.IndexOf(' ');
                            if (firstSpace < 0) continue;
                            excerpt = excerpt.Substring(firstSpace + 1);
                        }
                        string normalized = Normalize(excerpt);
                        var found = new HashSet<string>(Terms.Matches(normalized).Cast<Match>()
                            .Select(match => match.Value).Where(unique.Contains), StringComparer.Ordinal);
                        if (found.Count == 0) continue;
                        double score = found.Sum(word => word.Any(Char.IsDigit) ? 8 : 2) +
                            phrases.Count(phrase => normalized.IndexOf(phrase, StringComparison.Ordinal) >= 0) * 3;
                        if (best == null || score > best.Score)
                            best = new Hit { Path = path, Page = page.Key, Excerpt = excerpt, Score = score };
                    }
                    if (best != null) hits.Add(best);
                }
            }
            return hits.OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Page).Take(6)
                .Select(hit => new DocumentCitation {
                    Id = Guid.NewGuid().ToString("N"), Path = hit.Path, Page = hit.Page, Excerpt = hit.Excerpt
                }).ToList();
        }
    }
}
