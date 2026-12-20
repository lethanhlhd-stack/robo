using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TramMa
{
    internal enum PcRequestKind { Control, ExplainCode, EditCode }

    internal static class PcRequest
    {
        static readonly Regex CodeTerms = new Regex(@"\b(?:code|ma nguon|lap trinh|ham|function|class|lop|bien|script|chuong trinh|python|javascript|typescript|html|css|sql|java|golang|rust|nodejs|react|vue|angular|git|unit test|refactor|debug|bug)\b");
        static readonly Regex Edit = new Regex(@"\b(?:sua|chinh sua|viet|tao|them|cap nhat|xoa|toi uu|fix|edit|modify|update|write|create|add|implement|remove|refactor)\b");
        static readonly Regex Explain = new Regex(@"\b(?:giai thich|phan tich|doc|kiem tra|review|explain|read|analyze|how to|lam sao|nhu the nao|cach)\b");
        static readonly Regex Control = new Regex(@"^(?:(?:hay|vui long|ban|please) )?(?:(?:mo|open|launch|chay|run|bat|tat|click|nhap|go|type|liet ke|list|sao chep|copy|di chuyen|move|doi ten|rename|sap xep|sort|xoa|delete)\b|(?:tao|create) (?:mot |a )?(?:thu muc|folder)\b)");
        internal static readonly Regex FileReference = new Regex(@"(?<![\p{L}\p{N}_.-])(?:[\p{L}\p{N}_-][\p{L}\p{N}_.-]*\.(?:cs|fs|vb|js|mjs|cjs|jsx|ts|tsx|py|java|kt|go|rs|c|h|cpp|hpp|rb|php|lua|ps1|sh|bat|cmd|sql|vue|svelte|html|htm|css|scss|sass|less|json|xml|yaml|yml|toml|ini|md|txt|csproj|fsproj|sln|gradle)|dockerfile|makefile)(?![\p{L}\p{N}_-]|\.[\p{L}\p{N}_-])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static PcRequestKind Classify(string question, bool selectedFiles, bool codeFollowUp)
        {
            string text = Normalize(question);
            bool namedFile = FileReference.IsMatch(question);
            bool code = CodeTerms.IsMatch(text);
            bool explanation = Explain.IsMatch(text);
            bool editing = Edit.IsMatch(text);
            bool createFile = Regex.IsMatch(text, @"\b(?:tao|viet|ghi|create|write) (?:mot |1 |a |new )?(?:tep|file)\b");
            if (Control.IsMatch(text) && !(explanation && (namedFile || code)) &&
                !Regex.IsMatch(text, @"^(?:(?:hay|vui long|ban|please) )?(?:xoa|delete) (?:dong|ham|class|phan|noi dung|line|function)\b"))
                return PcRequestKind.Control;
            if ((namedFile || selectedFiles || createFile) && editing && !Regex.IsMatch(text, @"\b(?:cach|lam sao|how to)\b"))
                return PcRequestKind.EditCode;
            if (code || (namedFile && explanation) || selectedFiles || codeFollowUp) return PcRequestKind.ExplainCode;
            return PcRequestKind.Control;
        }

        internal static List<string> ReferencedFiles(string question, Workspace workspace, IEnumerable<string> selected)
        {
            var paths = new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase);
            if (workspace != null && FileReference.IsMatch(question))
            {
                string text = question.Replace('\\', '/');
                var project = workspace.ListFiles();
                foreach (string file in project.Where(file => file.Contains("/") && Mentions(text, file)))
                    paths.Add(file);
                foreach (var matchingName in project.GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                {
                    if (!Mentions(text, matchingName.Key) || matchingName.Any(paths.Contains)) continue;
                    if (matchingName.Count() > 1)
                        throw new IOException("Có nhiều tệp tên " + matchingName.Key + ". Hãy chọn tệp dự án hoặc ghi đường dẫn tương đối.");
                    paths.Add(matchingName.First());
                }
            }
            if (paths.Count > 8) throw new IOException("Chỉ gửi tối đa 8 tệp. Hãy chọn ít tệp hoặc nêu ít tên tệp hơn.");
            return paths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static bool Mentions(string text, string path)
        {
            return Regex.IsMatch(text, @"(?<![\p{L}\p{N}_./-])" + Regex.Escape(path) +
                @"(?![\p{L}\p{N}_/-]|\.[\p{L}\p{N}_-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        internal static string Normalize(string text)
        {
            var builder = new StringBuilder();
            foreach (char ch in text.ToLowerInvariant().Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
                builder.Append(ch == 'đ' ? 'd' : Char.IsLetterOrDigit(ch) ? ch : ' ');
            }
            return Regex.Replace(builder.ToString(), @"\s+", " ").Trim();
        }
    }
}
