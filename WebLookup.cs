using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace TramMa
{
    internal sealed class WebSource
    {
        public string Title, Text, Date;
        public Uri Link;
    }

    internal sealed class WebResult
    {
        public string ConfirmedAnswer;
        public List<WebSource> Sources = new List<WebSource>();
    }

    internal sealed class WebLookup : IDisposable
    {
        static readonly Uri WhiteHouse = new Uri("https://www.whitehouse.gov/administration/");
        static readonly Regex PresidentHeading = new Regex(
            @"<h[1-4]\b[^>]*>\s*<a\b[^>]*\bhref\s*=\s*[""'](?<link>[^""']+)[""'][^>]*>\s*President\s+(?<name>[^<]+)</a>\s*</h[1-4]>",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        readonly HttpClient http;

        public WebLookup() : this(new HttpClientHandler {
            AllowAutoRedirect = false, UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        }) { }

        internal WebLookup(HttpMessageHandler handler)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 2000000 };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Robo/1.6");
        }

        public async Task<WebResult> Find(string question, CancellationToken token)
        {
            if (IsUsPresidentQuestion(RemoveAccents(question)))
            {
                try
                {
                    string page = await Fetch(WhiteHouse, token);
                    var match = PresidentHeading.Match(page);
                    Uri link;
                    if (match.Success && Uri.TryCreate(WhiteHouse, match.Groups["link"].Value, out link) &&
                        link.Scheme == Uri.UriSchemeHttps && link.Host == WhiteHouse.Host &&
                        link.AbsolutePath.StartsWith("/administration/", StringComparison.Ordinal))
                    {
                        string name = PlainText(match.Groups["name"].Value);
                        if (name.Length > 2 && name.Length < 100)
                            return new WebResult
                            {
                                ConfirmedAnswer = "Tổng thống Hoa Kỳ là " + name + ". [1]\nKiểm tra ngày " +
                                    DateTime.Today.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) + ".",
                                Sources = new List<WebSource> { new WebSource { Title = "Nhà Trắng · Tổng thống Hoa Kỳ", Link = link } }
                            };
                    }
                }
                catch (HttpRequestException) { token.ThrowIfCancellationRequested(); }
                catch (TaskCanceledException) { token.ThrowIfCancellationRequested(); }
            }

            string language = question.Any(ch => ch > 127) ? "&setlang=vi-vn" : "&setlang=en-us";
            var search = new Uri("https://www.bing.com/search?format=rss&q=" + Uri.EscapeDataString(question) + language);
            return new WebResult { Sources = ParseResults(await Fetch(search, token)) };
        }

        public static bool IsCurrentQuestion(string question)
        {
            string text = RemoveAccents(question);
            return IsUsPresidentQuestion(text) ||
                (Regex.IsMatch(text, @"\b(?:hien tai|hien nay|hom nay|moi nhat|bay gio|duong nhiem|current|today|latest)\b") &&
                    Regex.IsMatch(text, @"\A(?:(?:ai la|cho toi biet|the) )?(?:tong thong|thu tuong|chu tich|ty gia|gia vang|thoi tiet|tin tuc|president|prime minister|exchange rate|weather|news)\b"));
        }

        static bool IsUsPresidentQuestion(string text)
        {
            return Regex.IsMatch(text,
                @"\A(?:ai la |cho toi biet )?(?:tong thong (?:hoa ky|my|nuoc my)|(?:us|u s) president)(?: (?:hien tai|hien nay|duong nhiem|bay gio|la ai))*\z") ||
                Regex.IsMatch(text, @"\A(?:who is )?(?:the )?(?:current )?president of (?:the )?(?:united states|us)\z");
        }

        async Task<string> Fetch(Uri address, CancellationToken token)
        {
            Stream resource;
            try
            {
                using (var response = await http.GetAsync(address, token))
                {
                    response.EnsureSuccessStatusCode();
                    return await response.Content.ReadAsStringAsync();
                }
            }
            catch (HttpRequestException)
            {
                token.ThrowIfCancellationRequested();
                resource = File.OpenRead(RoboAssets.Require("Web", "Robo.Curl.exe"));
            }
            using (resource) return await FetchWithCurl(address, resource, token);
        }

        static async Task<string> FetchWithCurl(Uri address, Stream resource, CancellationToken token)
        {
            string directory = Path.Combine(Path.GetTempPath(), "Robo-Web-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string executable = Path.Combine(directory, "curl.exe");
            try
            {
                using (var file = new FileStream(executable, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await resource.CopyToAsync(file, 81920, token);

                var options = new ProcessStartInfo(executable,
                    "-q --ca-native --proto =https --fail --silent --show-error --compressed --max-time 12 --max-filesize 2000000 --url \"" +
                    address.AbsoluteUri + "\"") {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = directory
                };
                using (var process = Process.Start(options))
                using (token.Register(() =>
                {
                    try { if (!process.HasExited) process.Kill(); }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }))
                {
                    var output = process.StandardOutput.ReadToEndAsync();
                    var errors = process.StandardError.ReadToEndAsync();
                    await Task.WhenAll(output, errors);
                    await Task.Run(() => process.WaitForExit());
                    token.ThrowIfCancellationRequested();
                    if (process.ExitCode != 0) throw new HttpRequestException("Không truy cập được nguồn qua HTTPS.");
                    return output.Result;
                }
            }
            finally
            {
                try
                {
                    File.Delete(executable);
                    Directory.Delete(directory);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        static List<WebSource> ParseResults(string xml)
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2000000 };
            using (var text = new StringReader(xml))
            using (var reader = XmlReader.Create(text, settings))
            {
                var document = XDocument.Load(reader);
                var results = new List<WebSource>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in document.Descendants("item").Take(20))
                {
                    Uri link;
                    if (!Uri.TryCreate((string)item.Element("link"), UriKind.Absolute, out link) ||
                        (link.Scheme != Uri.UriSchemeHttps && link.Scheme != Uri.UriSchemeHttp) ||
                        link.IsLoopback || link.HostNameType != UriHostNameType.Dns || link.UserInfo != "" || !seen.Add(link.AbsoluteUri))
                        continue;
                    var title = PlainText((string)item.Element("title"));
                    var summary = PlainText((string)item.Element("description"));
                    if (title.Length == 0 || summary.Length == 0) continue;
                    results.Add(new WebSource { Title = Limit(title, 170), Text = Limit(summary, 600), Link = link,
                        Date = Limit(PlainText((string)item.Element("pubDate")), 80) });
                    if (results.Count == 5) break;
                }
                return results;
            }
        }

        static string PlainText(string html)
        {
            return Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(html ?? "", "<[^>]+>", "")), @"\s+", " ").Trim();
        }

        static string Limit(string text, int length) { return text.Length <= length ? text : text.Substring(0, length) + "…"; }

        internal static string RemoveAccents(string text)
        {
            var builder = new StringBuilder();
            foreach (var ch in text.ToLowerInvariant().Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
                builder.Append(ch == 'đ' ? 'd' : Char.IsLetterOrDigit(ch) ? ch : ' ');
            }
            return Regex.Replace(builder.ToString(), @"\s+", " ").Trim();
        }

        public void Dispose() { http.Dispose(); }
    }
}
