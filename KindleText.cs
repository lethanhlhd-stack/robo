using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace TramMa
{
    internal static class KindleText
    {
        const int MaxRawText = 512000;
        static readonly TimeSpan HtmlTimeout = TimeSpan.FromSeconds(3);

        internal static string HtmlText(string html)
        {
            html = Regex.Replace(html, @"<(head|script|style|svg)\b[^>]*>[\s\S]*?</\1\s*>|<!--[\s\S]*?-->",
                "", RegexOptions.IgnoreCase, HtmlTimeout);
            html = Regex.Replace(html, @"</(?:p|div|li|h[1-6]|section|tr|blockquote)\s*>|<br\s*/?>|<mbp:pagebreak\s*/?>",
                "\n", RegexOptions.IgnoreCase, HtmlTimeout);
            html = Regex.Replace(html, @"<[^<>]*>", "", RegexOptions.None, HtmlTimeout);
            html = WebUtility.HtmlDecode(html).Replace('\u00a0', ' ').Replace("\0", "");
            return Regex.Replace(html, @"[ \t]{2,}|(?:\r?\n){3,}", match =>
                match.Value[0] == '\r' || match.Value[0] == '\n' ? "\n\n" : " ", RegexOptions.None, HtmlTimeout).Trim();
        }

        public static DocumentExcerpt Read(string path, string extension, string question, CancellationToken token)
        {
            if (extension == ".kfx")
                throw new IOException("Robo chưa đọc được Kindle KFX. Nếu bạn có bản EPUB hoặc PDF của sách, hãy mở bản đó.");
            if (extension == ".mobi" || extension == ".prc" || extension == ".azw" || extension == ".azw3")
            {
                var excerpt = ReadPalmBook(path, extension, token);
                if (excerpt != null) return excerpt;
            }
            string converter = new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) }.Where(dir => dir.Length > 0)
                .Select(dir => Path.Combine(dir, "Calibre2", "ebook-convert.exe")).FirstOrDefault(File.Exists);
            if (converter == null)
                throw new IOException("Biến thể Kindle này cần Calibre cho Windows. Bạn cũng có thể chọn bản EPUB hoặc PDF của sách.");
            return ConvertBook(converter, path, question, token);
        }

        static DocumentExcerpt ConvertBook(string converter, string path, string question, CancellationToken token)
        {
            string folder = Path.Combine(Path.GetTempPath(), "Robo-ebook-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string output = Path.Combine(folder, "book.epub");
            string log = "";
            try
            {
                using (var process = Process.Start(new ProcessStartInfo(converter, "\"" + path + "\" \"" + output + "\"")
                {
                    WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                }))
                {
                    var stderr = process.StandardError.ReadToEndAsync();
                    var stdout = process.StandardOutput.ReadToEndAsync();
                    try
                    {
                        while (!process.WaitForExit(120)) token.ThrowIfCancellationRequested();
                    }
                    finally
                    {
                        if (!process.HasExited) { process.Kill(); process.WaitForExit(5000); }
                    }
                    token.ThrowIfCancellationRequested();
                    log = stderr.GetAwaiter().GetResult() + stdout.GetAwaiter().GetResult();
                    if (process.ExitCode != 0 || !File.Exists(output))
                    {
                        if (log.IndexOf("DRM", StringComparison.OrdinalIgnoreCase) >= 0)
                            throw new IOException("Sách Kindle có DRM. Hãy chọn bản sách bạn được phép mở dưới dạng EPUB hoặc PDF.");
                        throw new IOException("Calibre không đọc được tệp Kindle này.");
                    }
                }
                var result = DocumentPackage.Read(output, ".epub", question, token);
                result.Scope = "Kindle · " + result.Scope;
                return result;
            }
            finally
            {
                try { if (File.Exists(output)) File.Delete(output); Directory.Delete(folder); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        static int U16(byte[] bytes, int index)
        {
            return (bytes[index] << 8) | bytes[index + 1];
        }

        static long U32(byte[] bytes, int index)
        {
            return ((long)bytes[index] << 24) + ((long)bytes[index + 1] << 16) + (bytes[index + 2] << 8) + bytes[index + 3];
        }

        static byte[] Record(BinaryReader reader, long[] offsets, int index, int limit)
        {
            reader.BaseStream.Position = offsets[index];
            long count = offsets[index + 1] - offsets[index];
            if (count < 0 || count > limit) throw new InvalidDataException("Bản ghi MOBI có kích thước không hợp lệ.");
            var bytes = reader.ReadBytes((int)count);
            if (bytes.Length != count) throw new EndOfStreamException();
            return bytes;
        }

        static DocumentExcerpt ReadPalmBook(string path, string extension, CancellationToken token)
        {
            using (var reader = new BinaryReader(File.OpenRead(path)))
            {
                var header = reader.ReadBytes(78);
                if (header.Length < 78 || Encoding.ASCII.GetString(header, 60, 8) != "BOOKMOBI") return null;
                int count = U16(header, 76);
                if (count < 2) throw new InvalidDataException("Sách MOBI thiếu nội dung.");
                var offsets = new long[count + 1];
                for (int i = 0; i < count; i++)
                {
                    var row = reader.ReadBytes(8);
                    if (row.Length != 8) throw new EndOfStreamException();
                    offsets[i] = U32(row, 0);
                    if (offsets[i] < 78 + count * 8 || offsets[i] > reader.BaseStream.Length ||
                        (i > 0 && offsets[i - 1] > offsets[i]))
                        throw new InvalidDataException("Bảng bản ghi MOBI không hợp lệ.");
                }
                offsets[count] = reader.BaseStream.Length;
                var info = Record(reader, offsets, 0, 1024 * 1024);
                if (info.Length < 40 || Encoding.ASCII.GetString(info, 16, 4) != "MOBI") return null;
                if (U16(info, 12) != 0) throw new IOException("Sách Kindle có DRM.");
                int compression = U16(info, 0);
                if ((compression != 1 && compression != 2) || U32(info, 36) >= 8) return null;
                int textRecords = U16(info, 8);
                if (textRecords >= count) throw new InvalidDataException("Số bản ghi văn bản MOBI không hợp lệ.");
                var encoding = U32(info, 28) == 65001 ? Encoding.UTF8 : Encoding.GetEncoding(1252);
                int flags = U32(info, 20) >= 228 && info.Length >= 244 ? U16(info, 242) : 0;
                using (var output = new MemoryStream())
                {
                    int recordIndex = 1;
                    for (; recordIndex <= textRecords && output.Length < MaxRawText; recordIndex++)
                    {
                        token.ThrowIfCancellationRequested();
                        byte[] data = Record(reader, offsets, recordIndex, 1024 * 1024);
                        int length = RemoveTrailers(data, flags);
                        if (compression == 1) output.Write(data, 0, length);
                        else
                        {
                            byte[] decoded = PalmDoc(data, length);
                            output.Write(decoded, 0, decoded.Length);
                        }
                    }
                    var excerpt = new DocumentExcerpt { Scope = extension.TrimStart('.').ToUpperInvariant() + " · sách điện tử",
                        Partial = recordIndex <= textRecords };
                    excerpt.Add("Văn bản sách", HtmlText(encoding.GetString(output.ToArray())), 8100);
                    return excerpt;
                }
            }
        }

        static int RemoveTrailers(byte[] data, int flags)
        {
            int end = data.Length;
            for (int extras = flags >> 1; extras != 0; extras >>= 1)
            {
                if ((extras & 1) == 0) continue;
                int size = 0, shift = 0, index = end;
                while (index > 0 && shift < 28)
                {
                    int b = data[--index];
                    size |= (b & 127) << shift;
                    if ((b & 128) != 0) break;
                    shift += 7;
                }
                if (size <= 0 || size > end || (data[index] & 128) == 0)
                    throw new InvalidDataException("Dữ liệu phụ MOBI không hợp lệ.");
                end -= size;
            }
            if ((flags & 1) != 0 && end > 0) end -= (data[end - 1] & 3) + 1;
            if (end < 0) throw new InvalidDataException("Dữ liệu phụ MOBI không hợp lệ.");
            return end;
        }

        static byte[] PalmDoc(byte[] bytes, int length)
        {
            using (var output = new MemoryStream())
            {
                for (int i = 0; i < length;)
                {
                    int value = bytes[i++];
                    if (output.Length > 65536) throw new InvalidDataException("Khối văn bản MOBI quá lớn.");
                    if (value >= 1 && value <= 8)
                    {
                        if (i + value > length) throw new InvalidDataException("Khối văn bản MOBI bị cắt.");
                        output.Write(bytes, i, value);
                        i += value;
                    }
                    else if (value <= 127) output.WriteByte((byte)value);
                    else if (value >= 192)
                    {
                        output.WriteByte(32);
                        output.WriteByte((byte)(value ^ 128));
                    }
                    else
                    {
                        if (i >= length) throw new InvalidDataException("Khối văn bản MOBI bị cắt.");
                        int pair = (value << 8) | bytes[i++];
                        int distance = (pair >> 3) & 2047;
                        int repeat = (pair & 7) + 3;
                        if (distance == 0 || distance > output.Length) throw new InvalidDataException("Tham chiếu MOBI không hợp lệ.");
                        while (repeat-- > 0) output.WriteByte(output.GetBuffer()[(int)output.Length - distance]);
                    }
                }
                return output.ToArray();
            }
        }
    }
}
