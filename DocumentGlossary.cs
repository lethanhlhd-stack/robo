using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TramMa
{
    internal sealed class GlossaryEntry
    {
        public readonly string English;
        public readonly string Key;
        public readonly string Vietnamese;
        public readonly string DisplayEnglish;
        public readonly string Pronunciation;
        public readonly string[] EnglishTerms;
        readonly Regex englishPattern;
        readonly Regex vietnamesePattern;

        public GlossaryEntry(string[] english, string vietnamese, string pronunciation, string key = null)
        {
            English = english[0];
            Key = key ?? English;
            EnglishTerms = english;
            DisplayEnglish = String.Join(" / ", english);
            Vietnamese = vietnamese;
            Pronunciation = pronunciation;
            englishPattern = Pattern(english);
            vietnamesePattern = Pattern(new[] { vietnamese });
        }

        static string Normalize(string text)
        {
            return text.Normalize(NormalizationForm.FormC).Replace('’', '\'');
        }

        static Regex Pattern(IEnumerable<string> values)
        {
            var alternatives = values.OrderByDescending(value => value.Length).Select(value =>
                String.Join(@"[\s\p{Pd}]+", Regex.Split(Normalize(value), @"[\s\p{Pd}]+").Select(Regex.Escape)));
            return new Regex(@"(?<![\p{L}\p{N}_])(?:" + String.Join("|", alternatives) + @")(?![\p{L}\p{N}_])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        public Match Match(string normalizedSource, bool toEnglish)
        {
            return (toEnglish ? vietnamesePattern : englishPattern).Match(normalizedSource);
        }
    }

    internal sealed class DocumentGlossary
    {
        internal static readonly Lazy<List<DocumentGlossary>> Catalog = new Lazy<List<DocumentGlossary>>(Load);
        public readonly string Name;
        public readonly List<GlossaryEntry> Entries = new List<GlossaryEntry>();

        internal DocumentGlossary(string name) { Name = name; }

        static List<DocumentGlossary> Load()
        {
            var result = new List<DocumentGlossary>();
            using (var stream = typeof(DocumentGlossary).Assembly.GetManifestResourceStream("Robo.DocumentGlossary.tsv"))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                DocumentGlossary current = null;
                for (string line; (line = reader.ReadLine()) != null;)
                {
                    if (line.StartsWith("# ", StringComparison.Ordinal))
                    {
                        current = new DocumentGlossary(line.Substring(2));
                        result.Add(current);
                        continue;
                    }
                    if (String.IsNullOrWhiteSpace(line)) continue;
                    string[] columns = line.Split('\t');
                    if (current == null || columns.Length < 2 || columns.Length > 3 || columns.Any(String.IsNullOrWhiteSpace))
                        throw new InvalidDataException("Dữ liệu từ điển tích hợp không hợp lệ.");
                    current.Entries.Add(new GlossaryEntry(columns[0].Split('|'), columns[1],
                        columns.Length == 3 ? columns[2] : ""));
                }
            }
            return result;
        }

        public string EnglishSearchTerms(string question)
        {
            string text = question.Normalize(NormalizationForm.FormC).Replace('’', '\'');
            return String.Join(" ", Entries.Select(entry => new { Entry = entry, Hit = entry.Match(text, true) })
                .Where(item => item.Hit.Success).OrderByDescending(item => item.Hit.Length).Take(5)
                .Select(item => item.Entry.English));
        }

        // An empty mapping leaves the normal document workflow in place.
        public string Rules(string source, string language)
        {
            bool toEnglish = IsEnglish(language);
            if (!toEnglish && !IsVietnamese(language)) return "";
            string normalized = source.Normalize(NormalizationForm.FormC).Replace('’', '\'');
            var matched = Entries.Select(entry => new { Entry = entry, Hit = entry.Match(normalized, toEnglish) })
                .Where(item => item.Hit.Success).OrderByDescending(item => item.Hit.Length).ThenBy(item => item.Hit.Index);
            var preferred = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in matched)
            {
                string key = toEnglish ? item.Entry.Vietnamese : item.Entry.English;
                if (!seen.Add(key)) continue;
                string terms = toEnglish ? item.Entry.Vietnamese + " => " + item.Entry.English :
                    item.Entry.DisplayEnglish + " => " + item.Entry.Vietnamese;
                preferred.Add(terms);
                if (preferred.Count == 40) break;
            }
            if (preferred.Count == 0) return "";
            return "\n\nPreferred terminology from the selected " + Name + " glossary (source => target). " +
                "Use the wording after => when it fits the meaning in context. For alternatives, choose the one that fits. " +
                "A word can have a different meaning elsewhere; for example, do not apply a noun translation to an adverb. " +
                "Prefer the longer phrase when entries overlap. Keep equipment tags, acronyms and proper names intact. " +
                "Do not list the glossary or add terms that are absent from the source.\n" + String.Join("\n", preferred);
        }

        static bool IsEnglish(string language)
        {
            return language.Equals("tiếng Anh", StringComparison.OrdinalIgnoreCase) ||
                language.Equals("Anh", StringComparison.OrdinalIgnoreCase) ||
                language.Equals("English", StringComparison.OrdinalIgnoreCase);
        }

        static bool IsVietnamese(string language)
        {
            return language.Equals("tiếng Việt", StringComparison.OrdinalIgnoreCase) ||
                language.Equals("Việt", StringComparison.OrdinalIgnoreCase) ||
                language.Equals("Vietnamese", StringComparison.OrdinalIgnoreCase);
        }
    }
}
