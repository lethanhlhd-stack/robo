using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace TramMa
{
    internal static class DocumentPackage
    {
        static IEnumerable<XElement> Named(XContainer root, string name)
        {
            return root.Descendants().Where(element => element.Name.LocalName == name);
        }

        static string Attr(XElement element, string name)
        {
            var attribute = element.Attributes().FirstOrDefault(value => value.Name.LocalName == name);
            return attribute == null ? "" : attribute.Value;
        }

        static XDocument Xml(ZipArchive archive, string path, bool optional = false)
        {
            var entry = archive.GetEntry(path);
            if (entry == null && optional) return null;
            if (entry == null) throw new InvalidDataException("Thiếu thành phần tài liệu: " + path);
            var settings = new XmlReaderSettings { XmlResolver = null, DtdProcessing = DtdProcessing.Ignore,
                MaxCharactersInDocument = 24000000, CheckCharacters = true };
            using (var stream = entry.Open())
            using (var reader = XmlReader.Create(stream, settings))
                return XDocument.Load(reader);
        }

        static string PartPath(string source, string target)
        {
            Uri resolved;
            if (target.Length == 0 || !Uri.TryCreate(new Uri("https://document.invalid/" + source), target, out resolved) ||
                resolved.Scheme != "https" || resolved.Host != "document.invalid")
                throw new InvalidDataException("Tài liệu tham chiếu đến nội dung bên ngoài.");
            return Uri.UnescapeDataString(resolved.AbsolutePath.TrimStart('/'));
        }

        static Dictionary<string, string> Relationships(ZipArchive archive, string source)
        {
            int slash = source.LastIndexOf('/');
            string path = source.Substring(0, slash + 1) + "_rels/" + source.Substring(slash + 1) + ".rels";
            return Named(Xml(archive, path), "Relationship")
                .Where(item => !Attr(item, "TargetMode").Equals("External", StringComparison.OrdinalIgnoreCase))
                .ToDictionary(item => Attr(item, "Id"), item => Attr(item, "Target"), StringComparer.Ordinal);
        }

        static string InnerText(XContainer container, string name)
        {
            return String.Concat(Named(container, name).Where(node =>
                !node.Ancestors().Any(ancestor => ancestor.Name.LocalName == "rPh")).Select(item => item.Value));
        }

        static string Paragraphs(XContainer container)
        {
            return String.Join("\n", Named(container, "p")
                .Select(paragraph => String.Concat(Named(paragraph, "t").Where(text =>
                    text.Ancestors().First(node => node.Name.LocalName == "p") == paragraph).Select(text => text.Value)))
                .Where(value => !String.IsNullOrWhiteSpace(value)));
        }

        public static DocumentExcerpt Read(string path, string extension, string question, CancellationToken token)
        {
            using (var archive = ZipFile.OpenRead(path))
            {
                switch (extension)
                {
                    case ".docx":
                        var word = new DocumentExcerpt { Scope = "Word · nội dung tài liệu" };
                        word.Add("Văn bản Word", Paragraphs(Xml(archive, "word/document.xml")), 8200);
                        return word;
                    case ".xlsx": return Workbook(archive, question, token);
                    case ".pptx": return Slides(archive, question, token);
                    default: return Ebook(archive, question, token);
                }
            }
        }

        static DocumentExcerpt Workbook(ZipArchive archive, string question, CancellationToken token)
        {
            const string source = "xl/workbook.xml";
            var sheets = Named(Xml(archive, source), "sheet").ToList();
            var parts = Relationships(archive, source);
            var shared = Xml(archive, "xl/sharedStrings.xml", true);
            var strings = shared == null ? new List<string>() :
                Named(shared, "si").Select(item => InnerText(item, "t")).ToList();
            var result = new DocumentExcerpt { Scope = "Excel · " + sheets.Count + " trang tính" };
            var requested = sheets.Select((sheet, index) => new { Name = Attr(sheet, "name"), Index = index + 1 })
                .Where(sheet => question.IndexOf("\"" + sheet.Name + "\"", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    question.IndexOf("“" + sheet.Name + "”", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    question.IndexOf("trang tính " + sheet.Name, StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(sheet => sheet.Index).ToList();
            var selection = requested.Count > 0 ? requested : LocalDocument.Units(sheets.Count, question, "trang tính", result);
            result.Partial |= selection.Count < sheets.Count;
            foreach (int index in selection)
            {
                token.ThrowIfCancellationRequested();
                XElement sheet = sheets[index - 1];
                string target;
                if (!parts.TryGetValue(Attr(sheet, "id"), out target)) { result.Partial = true; continue; }
                var data = Xml(archive, PartPath(source, target));
                string label = "Trang tính “" + Attr(sheet, "name") + "”";
                int limit = 7850 / selection.Count;
                var rows = new StringBuilder();
                foreach (var row in Named(data, "row"))
                {
                    token.ThrowIfCancellationRequested();
                    var values = row.Elements().Where(node => node.Name.LocalName == "c")
                        .Select(cell => Cell(cell, strings)).Where(value => value.Length > 0);
                    rows.AppendLine(String.Join(" | ", values));
                    if (rows.Length > limit) { result.Partial = true; break; }
                }
                result.Add(label, rows.ToString(), limit);
            }
            return result;
        }

        static string Cell(XElement cell, IList<string> strings)
        {
            string value = Named(cell, "v").Select(item => item.Value).FirstOrDefault() ?? "";
            int index;
            switch (Attr(cell, "t"))
            {
                case "s":
                    value = Int32.TryParse(value, out index) && index >= 0 && index < strings.Count ? strings[index] : "";
                    break;
                case "inlineStr": value = InnerText(cell, "t"); break;
                case "b": if (value.Length > 0) value = value == "1" ? "TRUE" : "FALSE"; break;
            }
            if (value.Length == 0)
            {
                var formula = Named(cell, "f").FirstOrDefault();
                if (formula != null) value = "=" + formula.Value + " (chưa có kết quả lưu)";
            }
            return value.Length == 0 ? "" : Attr(cell, "r") + " " + value;
        }

        static DocumentExcerpt Slides(ZipArchive archive, string question, CancellationToken token)
        {
            const string source = "ppt/presentation.xml";
            var slides = Named(Xml(archive, source), "sldId").ToList();
            var parts = Relationships(archive, source);
            var result = new DocumentExcerpt { Scope = "PowerPoint · " + slides.Count + " slide" };
            var selection = LocalDocument.Units(slides.Count, question, @"(?:slide|trang chiếu)", result);
            foreach (int index in selection)
            {
                token.ThrowIfCancellationRequested();
                var id = slides[index - 1].Attributes().FirstOrDefault(item =>
                    item.Name.LocalName == "id" && item.Name.Namespace != XNamespace.None);
                string target;
                if (id == null || !parts.TryGetValue(id.Value, out target)) { result.Partial = true; continue; }
                result.Add("Slide " + index, Paragraphs(Xml(archive, PartPath(source, target))), 8000 / selection.Count);
            }
            return result;
        }

        static DocumentExcerpt Ebook(ZipArchive archive, string question, CancellationToken token)
        {
            string package = Named(Xml(archive, "META-INF/container.xml"), "rootfile")
                .Select(root => Attr(root, "full-path")).FirstOrDefault();
            if (String.IsNullOrEmpty(package)) throw new InvalidDataException("EPUB thiếu thông tin sách.");
            var opf = Xml(archive, package);
            var items = Named(opf, "item").ToDictionary(item => Attr(item, "id"), item => item);
            var spine = Named(opf, "itemref").Where(item => Attr(item, "linear") != "no").ToList();
            var encrypted = Xml(archive, "META-INF/encryption.xml", true);
            var locked = encrypted == null ? new HashSet<string>() : new HashSet<string>(Named(encrypted, "CipherReference")
                .Select(item => Uri.UnescapeDataString(Attr(item, "URI")).TrimStart('/')), StringComparer.Ordinal);
            var result = new DocumentExcerpt { Scope = "EPUB · " + spine.Count + " mục theo thứ tự đọc" };
            var selection = LocalDocument.Units(spine.Count, question, @"(?:chương|mục)", result);
            foreach (int index in selection)
            {
                token.ThrowIfCancellationRequested();
                XElement item;
                if (!items.TryGetValue(Attr(spine[index - 1], "idref"), out item) ||
                    Attr(item, "media-type") != "application/xhtml+xml") { result.Partial = true; continue; }
                string path = PartPath(package, Attr(item, "href"));
                if (locked.Contains(path)) throw new IOException("Nội dung sách EPUB được mã hóa hoặc có DRM.");
                var entry = archive.GetEntry(path);
                if (entry == null) { result.Partial = true; continue; }
                using (var stream = entry.Open())
                using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                {
                    var buffer = new char[240000];
                    int count = reader.ReadBlock(buffer, 0, buffer.Length);
                    result.Partial |= reader.Peek() != -1;
                    result.Add("Mục " + index, KindleText.HtmlText(new string(buffer, 0, count)),
                        8000 / selection.Count);
                }
            }
            return result;
        }
    }
}
