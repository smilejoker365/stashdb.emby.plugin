using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace StashDb
{
    /// <summary>
    /// 把文件名线索和 StashDB 候选场景做打分匹配。
    /// 优先「片商 + 日期」精确锁场景，锁不到再退回关键词搜索。
    /// </summary>
    public class Matcher
    {
        private readonly StashDbClient client;

        private readonly Config config;

        public Matcher(StashDbClient client, Config config)
        {
            this.client = client;
            this.config = config ?? new Config();
        }

        /// <summary>
        /// 按文件指纹查场景。顺序：先 oshash（精确、只读首尾 64 KiB），没命中再算 phash 查一次。
        /// 分开查是为了日志能看出到底是哪一个命中——phash 有容差，命中不等于逐位相同。
        /// </summary>
        private async Task<Scene> TryFingerprintAsync(string mediaPath, CancellationToken ct)
        {
            if (!this.config.UseFingerprint || string.IsNullOrWhiteSpace(mediaPath))
            {
                return null;
            }

            try
            {
                var oshash = Fingerprint.OsHashCached(mediaPath);
                if (string.IsNullOrWhiteSpace(oshash))
                {
                    Plugin.Info("指纹: 这个文件算不出 oshash，按文件名匹配 path=" + mediaPath);
                }
                else
                {
                    var byOshash = await this.QueryAsync("OSHASH", oshash, ct).ConfigureAwait(false);
                    if (byOshash != null)
                    {
                        return byOshash;
                    }
                }

                if (!this.config.PhashEnabled)
                {
                    return null;
                }

                var phash = Fingerprint.PhashCached(mediaPath, this.config.FfmpegPath, this.config.PhashTimeoutSeconds);
                if (string.IsNullOrWhiteSpace(phash))
                {
                    Plugin.Info("指纹未命中: oshash=" + (oshash ?? "-") + "，phash 没算出来，回退文件名匹配");
                    return null;
                }

                var byPhash = await this.QueryPhashExactAsync(phash, ct).ConfigureAwait(false);
                if (byPhash != null)
                {
                    return byPhash;
                }

                Plugin.Info("指纹未命中: oshash=" + (oshash ?? "-") + " phash=" + phash + "，回退文件名匹配");
                return null;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                Plugin.Error("指纹查询失败: " + e.Message);
                return null;
            }
        }

        private async Task<Scene> QueryAsync(string algorithm, string hash, CancellationToken ct)
        {
            var fps = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>(algorithm, hash),
            };

            var scenes = await this.client.FindByFingerprintsAsync(fps, ct).ConfigureAwait(false);
            if (scenes == null || scenes.Count == 0)
            {
                return null;
            }

            // 一个指纹命中几十上百个场景，基本是撞上了公用文件（空文件、占位片），没法判断是哪个
            if (scenes.Count > 50)
            {
                Plugin.Info("指纹命中 " + scenes.Count + " 个场景，太模糊不作数: " + Describe(fps));
                return null;
            }

            var hit = scenes[0];
            Plugin.Info("指纹命中: " + Describe(fps) + " -> 场景 " + hit.Id + " " + hit.Title
                        + (scenes.Count > 1 ? "（另有 " + (scenes.Count - 1) + " 个候选）" : string.Empty));
            return hit;
        }

        /// <summary>
        /// phash 只认完全一致：服务端是按汉明距离容差返回的，容差内的近似值有可能是别的片，
        /// 所以要把候选场景的指纹取回来逐个比对，没有一模一样的就不采用、交给片名匹配。
        /// </summary>
        private async Task<Scene> QueryPhashExactAsync(string phash, CancellationToken ct)
        {
            var fps = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("PHASH", phash),
            };

            var scenes = await this.client.FindByFingerprintsAsync(fps, ct, true).ConfigureAwait(false);
            if (scenes == null || scenes.Count == 0)
            {
                return null;
            }

            if (scenes.Count > 50)
            {
                Plugin.Info("phash 命中 " + scenes.Count + " 个场景，太模糊不作数: phash=" + phash);
                return null;
            }

            var best = int.MaxValue;
            foreach (var scene in scenes)
            {
                foreach (var stored in scene.Phashes)
                {
                    var distance = HammingDistance(phash, stored);
                    if (distance == 0)
                    {
                        Plugin.Info("指纹命中: phash=" + phash + " -> 场景 " + scene.Id + " " + scene.Title
                                    + (scenes.Count > 1 ? "（另有 " + (scenes.Count - 1) + " 个候选）" : string.Empty));
                        return scene;
                    }

                    if (distance < best)
                    {
                        best = distance;
                    }
                }
            }

            Plugin.Info("phash 只找到接近的（最近差 " + best + " bit），不采用: phash=" + phash);
            return null;
        }

        private static int HammingDistance(string a, string b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            {
                return int.MaxValue;
            }

            if (a.Length != b.Length)
            {
                return int.MaxValue;
            }

            var bits = 0;
            for (var i = 0; i < a.Length; i++)
            {
                int va, vb;
                if (!Uri.IsHexDigit(a[i]) || !Uri.IsHexDigit(b[i]))
                {
                    return int.MaxValue;
                }

                va = Convert.ToInt32(a[i].ToString(), 16);
                vb = Convert.ToInt32(b[i].ToString(), 16);
                bits += BitCount(va ^ vb);
            }

            return bits;
        }

        private static int BitCount(int v)
        {
            var n = 0;
            while (v != 0)
            {
                n += v & 1;
                v >>= 1;
            }

            return n;
        }

        private static string Describe(List<KeyValuePair<string, string>> fps)
        {
            var parts = new List<string>();
            foreach (var fp in fps)
            {
                parts.Add(fp.Key.ToLowerInvariant() + "=" + fp.Value);
            }

            return string.Join(" ", parts);
        }

        public async Task<Scene> FindBestAsync(SceneHints hints, CancellationToken ct, string mediaPath = null)
        {
            if (hints == null)
            {
                hints = new SceneHints();
            }

            // 0) 指纹优先：命中就是同一部片，比任何文件名线索都可靠
            var byFingerprint = await this.TryFingerprintAsync(mediaPath, ct).ConfigureAwait(false);
            if (byFingerprint != null)
            {
                return byFingerprint;
            }

            Studio studio = null;
            if (!string.IsNullOrWhiteSpace(hints.Studio))
            {
                studio = await this.client.SearchStudioAsync(hints.Studio, ct).ConfigureAwait(false);
                if (studio != null)
                {
                    Plugin.Info("StashDB 片商锁定: " + hints.Studio + " -> " + studio.Name);
                }
            }

            // 1) 片商 + 日期精确锁定，这是唯一的强证据组合
            if (studio != null && hints.Date.HasValue)
            {
                var byDate = await this.client.QueryScenesByStudioDateAsync(studio.Id, hints.Date.Value, ct).ConfigureAwait(false);
                var hit = Pick(hints, byDate, this.config.MinScore, 0.15, "片商+日期");
                if (hit != null)
                {
                    return hit;
                }
            }

            // 2) 关键词搜索
            var keyword = new Dictionary<string, Scene>(StringComparer.OrdinalIgnoreCase);
            var keywordLimit = Math.Max(3, Math.Max(this.config.SearchLimit, this.config.KeywordSearchLimit));
            foreach (var term in this.BuildSearchTerms(hints))
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                var found = await this.client.SearchAsync(term, keywordLimit, ct).ConfigureAwait(false);
                var confident = false;
                foreach (var s in found)
                {
                    keyword[s.Id] = s;
                    if (!confident && Evaluate(hints, s, out var solidNow) >= 0.85 && solidNow)
                    {
                        confident = true;
                    }
                }

                // 已经有一条几乎确定的，就不再多打一轮接口
                if (confident)
                {
                    break;
                }
            }

            var picked = Pick(hints, keyword.Values, this.config.MinScore, 0, "关键词");
            if (picked != null)
            {
                return picked;
            }

            // 3) 最后的兜底：片商全部场景里靠标题瞎猜，误判率最高，门槛拉到 NonExactMinScore
            if (studio != null)
            {
                var byStudio = await this.client.QueryScenesByStudioAsync(studio.Id, 100, ct).ConfigureAwait(false);
                picked = Pick(hints, byStudio, Math.Max(this.config.MinScore, this.config.NonExactMinScore), 0, "片商兜底");
                if (picked != null)
                {
                    return picked;
                }
            }

            Plugin.Info("StashDB 未匹配: " + hints.FileName);
            return null;
        }

        /// <summary>在一批候选里挑分数最高、且够门槛、且有正面证据的那条。</summary>
        private static Scene Pick(SceneHints hints, IEnumerable<Scene> pool, double need, double bonus, string stage)
        {
            Scene best = null;
            var bestScore = 0.0;
            var total = 0;
            foreach (var s in pool)
            {
                total++;
                var score = Evaluate(hints, s, out var solid);
                if (bonus > 0)
                {
                    score += bonus;
                }

                if (score < need || !solid)
                {
                    continue;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    best = s;
                }
            }

            if (best == null)
            {
                return null;
            }

            Plugin.Info(string.Format(
                CultureInfo.InvariantCulture,
                "StashDB 匹配[{0}]: {1} -> {2}（分 {3:0.00}，候选 {4} 个）",
                stage,
                hints.FileName,
                best.Title,
                bestScore,
                total));

            return best;
        }

        public static double Score(SceneHints hints, Scene scene)
        {
            return Evaluate(hints, scene, out _);
        }

        /// <summary>
        /// 打分，并顺便判断这条候选有没有「正面证据」。
        /// 光靠演员名出现在文件名里（Skye Blue 这种人名标题）很容易撞到别家的片，
        /// 必须至少命中片商、日期、或足够长的相同标题之一。
        /// </summary>
        public static double Evaluate(SceneHints hints, Scene scene, out bool solid)
        {
            solid = false;
            if (hints == null || scene == null)
            {
                return 0;
            }

            var fileTokens = hints.TitleWords
                .Where(w => !SceneParser.Fillers.Contains(w))
                .Select(Normalize)
                .Where(t => t.Length > 0)
                .ToList();
            var sceneTokens = Tokenize(scene.Title);

            var titleScore = TitleScore(fileTokens, sceneTokens);

            // 片商
            var studioScore = 0.0;
            var fileStudio = Normalize(hints.Studio);
            var sceneStudio = Normalize(scene.StudioName);
            if (fileStudio.Length > 2 && sceneStudio.Length > 2)
            {
                if (fileStudio == sceneStudio)
                {
                    studioScore = 1.0;
                }
                else if (fileStudio.Contains(sceneStudio) || sceneStudio.Contains(fileStudio))
                {
                    studioScore = 0.7;
                }
            }

            // 日期
            var dateScore = 0.0;
            if (hints.Date.HasValue &&
                DateTime.TryParse(scene.ReleaseDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var rd))
            {
                var days = Math.Abs((rd.Date - hints.Date.Value.Date).TotalDays);
                if (days <= 0.5)
                {
                    dateScore = 1.0;
                }
                else if (days <= 2)
                {
                    dateScore = 0.7;
                }
                else if (days <= 7)
                {
                    dateScore = 0.3;
                }
            }

            // 演员：场景演员有多少个完整出现在文件名里
            var performerScore = 0.0;
            if (scene.Performers.Count > 0)
            {
                var fileWords = new HashSet<string>(hints.FileName.ToLowerInvariant()
                    .Split(new[] { '.', '_', '-', ' ' }, StringSplitOptions.RemoveEmptyEntries));
                var hit = scene.Performers.Count(p =>
                {
                    var parts = p.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    return parts.Length > 0 && parts.All(w => w.Length < 2 || fileWords.Contains(w));
                });
                performerScore = (double)hit / scene.Performers.Count;
            }

            var score = (0.45 * titleScore) + (0.20 * studioScore) + (0.25 * dateScore) + (0.10 * performerScore);

            // 标题几乎逐字相同，是比片商/日期更强的证据：文件名的片商段常写成缩写、
            // 站点名，场景里的片商却是制作方，靠不上反而拖低分。
            // 但短标题（比如只有 "Skye Blue" 两个人名）容易撞车，必须要求两边都有足够多的词。
            var strongTitle = titleScore >= 0.9 &&
                              Math.Min(fileTokens.Count, sceneTokens.Count) >= 4;
            if (strongTitle)
            {
                score = Math.Max(score, 0.85);
            }

            solid = strongTitle || studioScore >= 0.7 || dateScore > 0;
            return score;
        }

        /// <summary>
        /// 标题相似度：既看「场景标题有多少被文件名覆盖」，也看语序是否相近。
        /// 文件名普遍比场景标题长，纯 Jaccard 会把正确结果压到阈值以下。
        /// </summary>
        private static double TitleScore(List<string> fileTokens, List<string> sceneTokens)
        {
            if (fileTokens.Count == 0 || sceneTokens.Count == 0)
            {
                return 0;
            }

            var setFile = new HashSet<string>(fileTokens);
            var setScene = new HashSet<string>(sceneTokens);
            var inter = setFile.Intersect(setScene).Count();
            if (inter == 0)
            {
                return 0;
            }

            var coverage = (double)inter / Math.Min(setFile.Count, setScene.Count);
            var precision = (double)inter / setFile.Count;
            var orderBonus = BigramOverlap(fileTokens, sceneTokens);
            return (0.55 * coverage) + (0.25 * precision) + (0.20 * orderBonus);
        }

        /// <summary>相邻词对重合率，能区分「同样的词但语序完全不同」。</summary>
        private static double BigramOverlap(List<string> a, List<string> b)
        {
            if (a.Count < 2 || b.Count < 2)
            {
                return 0;
            }

            var pa = Bigrams(a);
            var pb = Bigrams(b);
            if (pa.Count == 0 || pb.Count == 0)
            {
                return 0;
            }

            return (double)pa.Intersect(pb).Count() / Math.Min(pa.Count, pb.Count);
        }

        private static HashSet<string> Bigrams(List<string> tokens)
        {
            var set = new HashSet<string>();
            for (var i = 0; i + 1 < tokens.Count; i++)
            {
                set.Add(tokens[i] + "|" + tokens[i + 1]);
            }

            return set;
        }

        private List<string> BuildSearchTerms(SceneHints hints)
        {
            var terms = new List<string>();

            var words = hints.TitleWords
                .Where(w => !string.IsNullOrWhiteSpace(w) && !SceneParser.Fillers.Contains(w))
                .ToList();

            if (words.Count > 0)
            {
                var take = Math.Min(5, words.Count);
                var titleTerm = string.Join(" ", words.Take(take));

                // 纯标题词先搜：带上片商前缀反而会把「片商名」当成关键词，
                // StashDB 是 OR 搜索，返回一堆无关的片商名匹配，把真正的结果挤出去。
                terms.Add(titleTerm);
                if (!string.IsNullOrWhiteSpace(hints.Studio) && hints.Studio.Length > 2)
                {
                    terms.Add(hints.Studio + " " + titleTerm);
                }

                terms.Add(titleTerm);
            }

            if (terms.Count == 0 && !string.IsNullOrWhiteSpace(hints.Studio))
            {
                terms.Add(hints.Studio);
            }

            return terms.Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToList();
        }

        private static List<string> Tokenize(string s)
        {
            if (string.IsNullOrWhiteSpace(s))
            {
                return new List<string>();
            }

            return s.Split(new[] { ' ', '.', ',', '-', '_', ':', ';', '(', ')', '[', ']', '"', '\'', '!', '?', '&', '/' },
                    StringSplitOptions.RemoveEmptyEntries)
                .Select(Normalize)
                .Where(t => t.Length > 0)
                .Where(t => !SceneParser.Fillers.Contains(t))
                .ToList();
        }

        private static string Normalize(string s)
        {
            if (string.IsNullOrWhiteSpace(s))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(s.Length);
            foreach (var ch in s.ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(ch))
                {
                    sb.Append(ch);
                }
            }

            return sb.ToString();
        }
    }
}
