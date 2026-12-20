using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Media;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TramMa
{
    internal static class PiperSpeech
    {
        const string Version = "piper-2023.11.14-2-vais1000-v1";
        const string VoiceFile = "vi_VN-vais1000-medium.onnx";
        const string VietnameseMale = "vi_VN-tramvang-medium.onnx";
        const string English = "en_GB-vctk-medium.onnx";

        internal static string Prepare(string parent, string voice, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            RoboAssets.Require("Speech", voice);
            RoboAssets.Require("Speech", voice + ".json");
            parent = Path.GetFullPath(parent);
            var target = Path.Combine(parent, Version);
            using (var mutex = new Mutex(false, @"Local\Robo.PiperVietnamese.20231114"))
            {
                int acquired;
                try { acquired = WaitHandle.WaitAny(new WaitHandle[] { mutex, token.WaitHandle }, TimeSpan.FromSeconds(40)); }
                catch (AbandonedMutexException) { acquired = 0; }
                if (acquired == 1) throw new OperationCanceledException(token);
                if (acquired == WaitHandle.WaitTimeout) throw new IOException("Bộ giọng tiếng Việt đang được chuẩn bị. Hãy thử lại.");
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (Directory.Exists(target))
                    {
                        CheckRuntime(target);
                        return target;
                    }
                    Directory.CreateDirectory(parent);
                    string staging = Path.Combine(parent, ".piper-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(staging);
                    try
                    {
                        using (var stream = File.OpenRead(RoboAssets.Require("Speech", "piper-windows.zip")))
                        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                            foreach (var entry in archive.Entries)
                            {
                                token.ThrowIfCancellationRequested();
                                if (entry.Name.Length == 0 || !entry.FullName.StartsWith("piper/", StringComparison.Ordinal)) continue;
                                string output = Path.GetFullPath(Path.Combine(staging, entry.FullName));
                                if (!output.StartsWith(staging + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                                    throw new IOException("Gói giọng đọc có đường dẫn không hợp lệ.");
                                Directory.CreateDirectory(Path.GetDirectoryName(output));
                                entry.ExtractToFile(output);
                            }
                        CheckRuntime(staging);
                        token.ThrowIfCancellationRequested();
                        Directory.Move(staging, target);
                        return target;
                    }
                    finally
                    {
                        if (Directory.Exists(staging)) Directory.Delete(staging, true);
                    }
                }
                finally { mutex.ReleaseMutex(); }
            }
        }

        static void CheckRuntime(string directory)
        {
            foreach (var name in new[] { @"piper\piper.exe", @"piper\onnxruntime.dll", @"piper\espeak-ng.dll",
                @"piper\piper_phonemize.dll", @"piper\espeak-ng-data\vi_dict" })
                if (!File.Exists(Path.Combine(directory, name)))
                    throw new IOException("Bộ giọng Piper chưa đủ tệp. Hãy kiểm tra thư mục " + directory + ".");
        }

        internal static async Task Synthesize(string runtime, string voice, int? speaker, int speed, string text, string output, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string engine = Path.Combine(runtime, @"piper\piper.exe");
            string model = RoboAssets.Require("Speech", voice);
            string scale = (100D / speed).ToString("0.####", CultureInfo.InvariantCulture);
            string arguments = "--model \"" + model + "\" --output_file \"" + output + "\" --length_scale " + scale;
            if (speaker.HasValue) arguments += " --speaker " + speaker.Value.ToString(CultureInfo.InvariantCulture);
            var start = new ProcessStartInfo(engine, arguments)
            {
                WorkingDirectory = Path.GetDirectoryName(engine), UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardError = true
            };
            using (var process = Process.Start(start))
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(45));
                using (deadline.Token.Register(() =>
                {
                    try { if (!process.HasExited) process.Kill(); }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }))
                {
                    var errors = process.StandardError.ReadToEndAsync();
                    var input = Encoding.UTF8.GetBytes(text.Replace('\r', ' ').Replace('\n', ' ') + "\n");
                    try
                    {
                        await process.StandardInput.BaseStream.WriteAsync(input, 0, input.Length, deadline.Token).ConfigureAwait(false);
                        process.StandardInput.Close();
                        while (!process.HasExited)
                            await Task.Delay(50, deadline.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        if (!deadline.IsCancellationRequested || !(ex is IOException || ex is OperationCanceledException))
                            throw;
                    }
                    if (deadline.IsCancellationRequested)
                    {
                        token.ThrowIfCancellationRequested();
                        throw new IOException("Piper mất quá nhiều thời gian để tạo giọng đọc.");
                    }
                    await errors.ConfigureAwait(false);
                    if (process.ExitCode != 0 || !File.Exists(output) || new FileInfo(output).Length <= 44)
                        throw new IOException("Piper không tạo được giọng đọc (mã " + process.ExitCode + ").");
                }
            }
        }

        internal struct SpeechRange
        {
            public readonly int Start, Length;

            public SpeechRange(int start, int length)
            {
                Start = start;
                Length = length;
            }
        }

        static readonly Regex SentenceEnd = new Regex(@"[.!?…]+[”’""')\]]*(?=\s|$)|\r?\n");

        internal static IEnumerable<SpeechRange> SpokenRanges(string text, bool followSentences)
        {
            var boundary = followSentences ? SentenceEnd.Match(text) : Match.Empty;
            int start = 0;
            while (start < text.Length)
            {
                while (start < text.Length && Char.IsWhiteSpace(text[start])) start++;
                if (start == text.Length) yield break;
                while (boundary.Success && boundary.Index + boundary.Length <= start) boundary = boundary.NextMatch();
                int end = boundary.Success ? boundary.Index + boundary.Length : text.Length;
                if (end - start > 620)
                {
                    end = start + 620;
                    int space = text.LastIndexOfAny(new[] { ' ', '\t', '\r', '\n' }, end - 1, 620);
                    if (space >= start + 310) end = space + 1;
                    else if (Char.IsHighSurrogate(text[end - 1])) end--;
                }
                int last = end;
                while (last > start && Char.IsWhiteSpace(text[last - 1])) last--;
                if (last > start) yield return new SpeechRange(start, last - start);
                start = end;
            }
        }

        public static async Task Speak(string text, string language, bool male, int speed, CancellationToken token,
            Action<int, int> progress)
        {
            string voice = language == "en" ? English : male ? VietnameseMale : VoiceFile;
            // VCTK config maps p226 (male) to 95 and p225 (female) to 107.
            int? speaker = voice == English ? (int?)(male ? 95 : 107) : null;
            string parent = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Robo", "speech");
            string runtime = await Task.Run(() => Prepare(parent, voice, token), token);
            foreach (var range in SpokenRanges(text, progress != null))
            {
                token.ThrowIfCancellationRequested();
                string chunk = text.Substring(range.Start, range.Length);
                string output = Path.Combine(Path.GetTempPath(), "robo-piper-" + Guid.NewGuid().ToString("N") + ".wav");
                try
                {
                    await Synthesize(runtime, voice, speaker, speed, chunk, output, token);
                    using (var player = new SoundPlayer(output))
                    {
                        TimeSpan duration = WaveDuration(output);
                        await Task.Run(() => player.Load(), token);
                        token.ThrowIfCancellationRequested();
                        player.Play();
                        try
                        {
                            if (progress != null) progress(range.Start, range.Length);
                            await Task.Delay(duration, token);
                        }
                        finally { player.Stop(); }
                    }
                }
                finally { if (File.Exists(output)) File.Delete(output); }
            }
        }

        static TimeSpan WaveDuration(string path)
        {
            using (var reader = new BinaryReader(File.OpenRead(path), Encoding.ASCII))
            {
                if (new string(reader.ReadChars(4)) != "RIFF") throw new IOException("Âm thanh Piper không hợp lệ.");
                reader.ReadUInt32();
                if (new string(reader.ReadChars(4)) != "WAVE") throw new IOException("Âm thanh Piper không hợp lệ.");
                uint bytesPerSecond = 0;
                while (reader.BaseStream.Length - reader.BaseStream.Position >= 8)
                {
                    string chunk = new string(reader.ReadChars(4));
                    uint size = reader.ReadUInt32();
                    long start = reader.BaseStream.Position;
                    if (size > reader.BaseStream.Length - start) break;
                    if (chunk == "fmt " && size >= 16)
                    {
                        reader.BaseStream.Position = start + 8;
                        bytesPerSecond = reader.ReadUInt32();
                    }
                    if (chunk == "data" && bytesPerSecond > 0)
                        return TimeSpan.FromSeconds((double)size / bytesPerSecond + 0.15);
                    reader.BaseStream.Position = start + size + (size & 1);
                }
                throw new IOException("Âm thanh Piper không có dữ liệu phát.");
            }
        }
    }
}
