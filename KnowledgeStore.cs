using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace TramMa
{
    internal sealed class KnowledgeStore
    {
        readonly string directory;
        static readonly StringComparer Alphabet = StringComparer.Create(CultureInfo.GetCultureInfo("en-US"), true);
        static readonly StringComparer Terms = StringComparer.OrdinalIgnoreCase;
        static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = 32000000 }; }

        public KnowledgeStore(string directory) { this.directory = directory; }

        string FilePath(DocumentGlossary basis)
        {
            string name = basis.Name == "Lọc hóa dầu" ? "refinery" : "information-technology";
            return Path.Combine(directory, name + ".json");
        }

        static Dictionary<string, string[]> ReadEdits(string file)
        {
            if (!File.Exists(file)) return new Dictionary<string, string[]>(Terms);
            var data = Json().Deserialize<Dictionary<string, string[]>>(File.ReadAllText(file, Encoding.UTF8));
            if (data == null || data.Any(item => item.Value == null || item.Value.Length != 3))
                throw new InvalidDataException("Không đọc được dữ liệu từ điển đã chỉnh sửa.");
            return new Dictionary<string, string[]>(data, Terms);
        }

        static DocumentGlossary Merge(DocumentGlossary basis, Dictionary<string, string[]> edits)
        {
            var active = new Dictionary<string, GlossaryEntry>(Terms);
            foreach (var entry in basis.Entries) active.Add(entry.Key, entry);
            foreach (var item in edits)
                active[item.Key] = Entry(item.Key, item.Value[0], item.Value[1], item.Value[2]);
            var result = new DocumentGlossary(basis.Name);
            result.Entries.AddRange(active.Values.OrderBy(entry => entry.English, Alphabet));
            return result;
        }

        public DocumentGlossary Read(DocumentGlossary basis)
        {
            return Merge(basis, ReadEdits(FilePath(basis)));
        }

        static GlossaryEntry Entry(string key, string english, string vietnamese, string pronunciation)
        {
            english = Clean(english, 220);
            vietnamese = Clean(vietnamese, 400);
            pronunciation = Clean(pronunciation, 180);
            var terms = english.Split('|').Select(term => term.Trim()).ToArray();
            if (terms.Any(String.IsNullOrWhiteSpace) || vietnamese.Length == 0)
                throw new IOException("Nhập từ tiếng Anh và nghĩa tiếng Việt. Dùng dấu | giữa các biến thể của cùng một từ.");
            if (terms.Distinct(Terms).Count() != terms.Length)
                throw new IOException("Mục từ có biến thể tiếng Anh bị trùng.");
            return new GlossaryEntry(terms, vietnamese, pronunciation, key);
        }

        static string Clean(string text, int limit)
        {
            if (text == null || text.Any(Char.IsControl) || text.Length > limit)
                throw new IOException("Mỗi trường cần nằm trên một dòng và trong giới hạn ký tự.");
            return text.Trim().Normalize(NormalizationForm.FormC);
        }

        public string Save(DocumentGlossary basis, GlossaryEntry previous, string english, string vietnamese, string pronunciation)
        {
            string key = previous == null ? "custom-" + Guid.NewGuid().ToString("N") : previous.Key;
            var update = Entry(key, english, vietnamese, pronunciation);
            Update(basis, (edits, current) =>
            {
                if (previous != null)
                {
                    var original = current.Entries.FirstOrDefault(item => Terms.Equals(item.Key, key));
                    if (original == null || !original.EnglishTerms.SequenceEqual(previous.EnglishTerms) ||
                        original.Vietnamese != previous.Vietnamese || original.Pronunciation != previous.Pronunciation)
                        throw new IOException("Mục từ đã thay đổi ở cửa sổ khác. Hãy mở lại Kiến thức rồi sửa lại.");
                }
                var clash = current.Entries.FirstOrDefault(item => !Terms.Equals(item.Key, key) &&
                    item.EnglishTerms.Intersect(update.EnglishTerms, Terms).Any());
                if (clash != null) throw new IOException("Mục từ trùng với “" + clash.English + "”. Hãy sửa mục đã có.");
                edits[key] = Fields(update);
                return true;
            });
            return key;
        }

        static string[] Fields(GlossaryEntry entry)
        {
            return new[] { String.Join("|", entry.EnglishTerms), entry.Vietnamese, entry.Pronunciation };
        }

        public int Import(DocumentGlossary basis, IList<string[]> rows)
        {
            int added = 0;
            Update(basis, (edits, current) =>
            {
                var seen = new HashSet<string>(current.Entries.SelectMany(entry => entry.EnglishTerms), Terms);
                for (int i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    var key = "custom-" + Guid.NewGuid().ToString("N");
                    GlossaryEntry entry;
                    try { entry = Entry(key, row[0], row[1], row[2]); }
                    catch (IOException ex) { throw new IOException("Dòng " + (i + 1) + " · " + ex.Message, ex); }
                    if (entry.EnglishTerms.Any(seen.Contains)) continue;
                    seen.UnionWith(entry.EnglishTerms);
                    edits[key] = Fields(entry);
                    added++;
                }
                return added > 0;
            });
            return added;
        }

        void Update(DocumentGlossary basis, Func<Dictionary<string, string[]>, DocumentGlossary, bool> edit)
        {
            string file = FilePath(basis);
            string mutexName;
            using (var sha = SHA256.Create())
                mutexName = @"Local\Robo.Knowledge." + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(file.ToUpperInvariant())));
            using (var mutex = new Mutex(false, mutexName))
            {
                bool acquired;
                try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(4)); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) throw new IOException("Một cửa sổ Robo khác đang lưu từ điển. Hãy thử lại.");
                try
                {
                    var edits = ReadEdits(file);
                    if (!edit(edits, Merge(basis, edits))) return;
                    Directory.CreateDirectory(directory);
                    string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllText(temp, Json().Serialize(edits), new UTF8Encoding(false));
                        if (File.Exists(file)) File.Replace(temp, file, null);
                        else File.Move(temp, file);
                    }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                }
                finally { mutex.ReleaseMutex(); }
            }
        }
    }
}
