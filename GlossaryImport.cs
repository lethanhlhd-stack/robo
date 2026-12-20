using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.VisualBasic.FileIO;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace TramMa
{
    internal static class WindowsOperation
    {
        public static async Task<T> Result<T>(IAsyncOperation<T> operation)
        {
            while (operation.Status == AsyncStatus.Started) await Task.Delay(25);
            return operation.GetResults();
        }
    }

    internal static class GlossaryImport
    {
        const int MaxRows = 3000;
        public static bool IsImage(string path) { return Regex.IsMatch(Path.GetExtension(path), @"^\.(png|jpe?g|bmp)$", RegexOptions.IgnoreCase); }

        public static List<string[]> FromText(string path)
        {
            if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new IOException("Tệp nhập vượt quá 4 MB.");
            string extension = Path.GetExtension(path).ToLowerInvariant();
            string delimiter = extension == ".csv" ? "," : "\t";
            if (extension == ".csv")
                using (var reader = new StreamReader(path, Encoding.UTF8, true))
                {
                    string first = reader.ReadLine() ?? "";
                    first = Regex.Replace(first, "\"(?:[^\"]|\"\")*\"", "");
                    if (!first.Contains(",") && first.Contains(";")) delimiter = ";";
                    else if (first.Contains("\t") && !first.Contains(",")) delimiter = "\t";
                }
            var rows = new List<string[]>();
            using (var reader = new TextFieldParser(path, new UTF8Encoding(false, true), true))
            {
                reader.SetDelimiters(delimiter);
                reader.HasFieldsEnclosedInQuotes = true;
                while (!reader.EndOfData)
                {
                    long line = reader.LineNumber;
                    var fields = reader.ReadFields();
                    if (fields.Length < 2 || fields.Length > 3)
                        throw new IOException("Dòng " + line + " cần 2 hoặc 3 cột.");
                    rows.Add(fields);
                    if (rows.Count > MaxRows + 1) throw new IOException("Có thể nhập tối đa 3.000 mục mỗi tệp.");
                }
            }
            return Arrange(rows);
        }

        static bool Ipa(string text)
        {
            return text.Trim().StartsWith("/") && text.Trim().EndsWith("/");
        }

        static List<string[]> Arrange(IEnumerable<string[]> input)
        {
            bool ipaFirst = false;
            var result = new List<string[]>();
            foreach (var cells in input)
            {
                var row = cells.Select(cell => cell.Trim()).ToArray();
                if (row.All(cell => cell.Length == 0)) continue;
                if (row.Length > 1 && Regex.IsMatch(row[0], @"^(ti[eế]ng anh|từ tiếng anh|english|term)$", RegexOptions.IgnoreCase) &&
                    row.Skip(1).Any(cell => Regex.IsMatch(cell, @"IPA|ti[eế]ng vi[eệ]t|vietnamese|meaning", RegexOptions.IgnoreCase)))
                {
                    ipaFirst = row.Length > 2 && row[1].IndexOf("IPA", StringComparison.OrdinalIgnoreCase) >= 0;
                    continue;
                }
                string first = row[0], second = row.Length > 1 ? row[1] : "", third = row.Length > 2 ? row[2] : "";
                result.Add((ipaFirst || Ipa(second)) && row.Length > 2 ? new[] { first, third, second } : new[] { first, second, third });
            }
            return result;
        }

        public static async Task<List<string[]>> FromImage(string path)
        {
            if (new FileInfo(path).Length > 25 * 1024 * 1024) throw new IOException("Ảnh vượt quá 25 MB.");
            var languages = OcrEngine.AvailableRecognizerLanguages;
            var language = languages.FirstOrDefault(item => item.LanguageTag.StartsWith("vi", StringComparison.OrdinalIgnoreCase)) ??
                languages.FirstOrDefault(item => item.LanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase));
            var engine = language == null ? OcrEngine.TryCreateFromUserProfileLanguages() : OcrEngine.TryCreateFromLanguage(language);
            if (engine == null) throw new IOException("Windows chưa có ngôn ngữ nhận dạng chữ. Bạn có thể thêm ngôn ngữ trong Cài đặt Windows.");
            var bytes = await Task.Run(() => File.ReadAllBytes(path));
            using (var stream = new InMemoryRandomAccessStream())
            {
                using (var writer = new DataWriter(stream))
                {
                    writer.WriteBytes(bytes);
                    await WindowsOperation.Result(writer.StoreAsync());
                    writer.DetachStream();
                }
                stream.Seek(0);
                var decoder = await WindowsOperation.Result(BitmapDecoder.CreateAsync(stream));
                double scale = Math.Min(1, (double)OcrEngine.MaxImageDimension / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
                var transform = new BitmapTransform { ScaledWidth = Math.Max(1U, (uint)(decoder.PixelWidth * scale)),
                    ScaledHeight = Math.Max(1U, (uint)(decoder.PixelHeight * scale)) };
                using (var bitmap = await WindowsOperation.Result(decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied, transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage)))
                {
                    var result = await WindowsOperation.Result(engine.RecognizeAsync(bitmap));
                    return Arrange(ImageRows(result));
                }
            }
        }

        static IEnumerable<string[]> ImageRows(OcrResult result)
        {
            var rows = new List<List<OcrWord>>();
            foreach (var word in result.Lines.SelectMany(line => line.Words).OrderBy(word => word.BoundingRect.Y + word.BoundingRect.Height / 2))
            {
                var row = rows.LastOrDefault();
                if (row == null || Math.Abs(Center(word) - Center(row[0])) > Math.Max(word.BoundingRect.Height, row[0].BoundingRect.Height) * 0.55)
                {
                    row = new List<OcrWord>();
                    rows.Add(row);
                }
                row.Add(word);
            }
            foreach (var row in rows.Take(MaxRows))
            {
                var cells = new List<string>();
                var buffer = new StringBuilder();
                double right = 0;
                double gap = Math.Max(12, row.Average(word => word.BoundingRect.Width / Math.Max(1, word.Text.Length)) * 3);
                foreach (var word in row.OrderBy(word => word.BoundingRect.X))
                {
                    if (buffer.Length > 0 && word.BoundingRect.X - right > gap && cells.Count < 2)
                    {
                        cells.Add(buffer.ToString());
                        buffer.Clear();
                    }
                    if (buffer.Length > 0) buffer.Append(' ');
                    buffer.Append(word.Text);
                    right = word.BoundingRect.Right;
                }
                if (buffer.Length > 0) cells.Add(buffer.ToString());
                if (cells.Count == 1)
                {
                    var ipa = Regex.Match(cells[0], @"^(.+?)\s+(/[^/]+/)\s+(.+)$");
                    if (ipa.Success) { yield return new[] { ipa.Groups[1].Value, ipa.Groups[2].Value, ipa.Groups[3].Value }; continue; }
                    var parts = Regex.Split(cells[0], @"\s+(?:=>|→|[–—]|:)\s+", RegexOptions.None);
                    if (parts.Length == 2) { yield return parts; continue; }
                }
                if (cells.Count > 0) yield return cells.ToArray();
            }
        }

        static double Center(OcrWord word) { return word.BoundingRect.Y + word.BoundingRect.Height / 2; }
    }
}
