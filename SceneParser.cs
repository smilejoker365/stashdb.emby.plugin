using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace StashDb
{
    /// <summary>
    /// 从文件名猜片商、日期、标题词。欧美片命名很乱，这里只求给出可靠的搜索线索。
    /// </summary>
    public class SceneHints
    {
        public string FileName { get; set; } = string.Empty;

        /// <summary>猜测的片商（文件名第一段）。</summary>
        public string Studio { get; set; } = string.Empty;

        /// <summary>从文件名识别出的拍摄/发行日期。</summary>
        public DateTime? Date { get; set; }

        /// <summary>去掉片商、日期、画质等噪音后的标题词。</summary>
        public List<string> TitleWords { get; set; } = new List<string>();

        public string TitleWordsText => string.Join(" ", this.TitleWords);

        public override string ToString()
            => string.Format(CultureInfo.InvariantCulture, "studio={0} date={1} words={2}", this.Studio, this.Date?.ToString("yyyy-MM-dd") ?? "-", this.TitleWordsText);
    }

    public static class SceneParser
    {
        private static readonly HashSet<string> VideoExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mkv", ".avi", ".wmv", ".mov", ".m4v", ".ts", ".flv", ".webm", ".mpg", ".mpeg", ".iso", ".rmvb", ".strm",
        };

        /// <summary>不算内容的虚词，打分时忽略。</summary>
        public static readonly HashSet<string> Fillers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "and", "the", "with", "in", "of", "a", "to", "her", "his", "my", "for", "on", "at", "is", "it",
        };

        private static readonly HashSet<string> Junk = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "2160p", "1080p", "720p", "480p", "4k", "uhd", "hdr", "hdr10", "dv", "sdr",
            "x264", "x265", "h264", "h265", "hevc", "avc", "aac", "ac3", "dts", "mp4", "mkv", "wmv", "mov", "avi",
            "web", "webdl", "web-dl", "webrip", "bluray", "bdrip", "dvdrip", "hdrip", "remux",
            "xxx", "xxxvideo", "porn", "uncensored", "censored", "xxxav",
            "hq", "hd", "sd", "60fps", "30fps", "10bit", "8bit", "proper", "repack", "internal",
            "c", "uc", "ltx", "破解", "中字", "无码", "有码",
        };

        private static readonly Regex DateRegex = new Regex(
            @"(?<y>19|20)(?<yy>\d{2})[.\-_](?<m>\d{1,2})[.\-_](?<d>\d{1,2})",
            RegexOptions.Compiled);

        private static readonly Regex ShortDateRegex = new Regex(
            @"(?:^|[.\-_ ])(?<yy>\d{2})[.\-_](?<m>\d{1,2})[.\-_](?<d>\d{1,2})(?:[.\-_ ]|$)",
            RegexOptions.Compiled);

        public static SceneHints Parse(string pathOrName)
        {
            var hints = new SceneHints();
            if (string.IsNullOrWhiteSpace(pathOrName))
            {
                return hints;
            }

            var name = Path.GetFileName(pathOrName.Trim());
            var ext = Path.GetExtension(name) ?? string.Empty;
            if (VideoExts.Contains(ext))
            {
                name = name.Substring(0, name.Length - ext.Length);
            }

            hints.FileName = name;

            var work = name.Replace('_', '.').Replace(' ', '.');

            var m = DateRegex.Match(work);
            if (m.Success)
            {
                if (TryDate(m.Groups["y"].Value + m.Groups["yy"].Value, m.Groups["m"].Value, m.Groups["d"].Value, out var dt))
                {
                    hints.Date = dt;
                    work = work.Remove(m.Index, m.Length).Insert(m.Index, ".");
                }
            }
            else
            {
                var ms = ShortDateRegex.Match(work);
                if (ms.Success &&
                    TryDate("20" + ms.Groups["yy"].Value, ms.Groups["m"].Value, ms.Groups["d"].Value, out var dt2))
                {
                    hints.Date = dt2;
                    work = work.Remove(ms.Index, ms.Length).Insert(ms.Index, ".");
                }
            }

            var parts = work.Split(new[] { '.', '-', '[', ']', '(', ')', '{', '}' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim())
                .Where(p => p.Length > 0)
                .ToList();

            if (parts.Count > 0)
            {
                hints.Studio = parts[0];
            }

            var words = new List<string>();
            for (var i = 1; i < parts.Count; i++)
            {
                var p = parts[i];
                if (Junk.Contains(p) || Fillers.Contains(p))
                {
                    continue;
                }

                if (p.All(char.IsDigit) && p.Length <= 2)
                {
                    // 片名结尾常见的 "2"、"3" 这类序号，保留成单词但影响很小
                    words.Add(p);
                    continue;
                }

                words.Add(p);
            }

            hints.TitleWords = words;
            return hints;
        }

        private static bool TryDate(string y, string m, string d, out DateTime dt)
        {
            dt = default;
            if (!int.TryParse(y, out var year) || !int.TryParse(m, out var month) || !int.TryParse(d, out var day))
            {
                return false;
            }

            if (year < 1990 || year > DateTime.Now.Year + 2 || month < 1 || month > 12 || day < 1 || day > 31)
            {
                return false;
            }

            try
            {
                dt = new DateTime(year, month, day);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
