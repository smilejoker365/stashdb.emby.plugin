using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace StashDb
{
    public class Scene
    {
        public string Id { get; set; } = string.Empty;

        public string Title { get; set; } = string.Empty;

        public string Details { get; set; } = string.Empty;

        public string ReleaseDate { get; set; } = string.Empty;

        public int? DurationSeconds { get; set; }

        public string StudioName { get; set; } = string.Empty;

        public List<string> Performers { get; set; } = new List<string>();

        public List<string> Tags { get; set; } = new List<string>();

        /// <summary>这个场景下所有 PHASH 指纹（只有按指纹查询并要求带指纹时才有值）。</summary>
        public List<string> Phashes { get; set; } = new List<string>();

        public List<string> ImageUrls { get; set; } = new List<string>();

        /// <summary>带尺寸的图片，用来区分竖图（海报）和横图（背景）。</summary>
        public List<SceneImage> Images { get; set; } = new List<SceneImage>();
    }

    public class SceneImage
    {
        public string Url { get; set; } = string.Empty;

        public int Width { get; set; }

        public int Height { get; set; }

        /// <summary>竖图，适合当海报。</summary>
        public bool IsPortrait => this.Height > this.Width;

        /// <summary>横图，适合当背景墙。</summary>
        public bool IsLandscape => this.Width > 0 && this.Width >= this.Height;
    }

    public class Studio
    {
        public string Id { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;
    }

    /// <summary>
    /// stashdb.org GraphQL 客户端。
    /// </summary>
    public class StashDbClient : IDisposable
    {
        private const string SceneFields = @"
            id
            title
            details
            release_date
            duration
            studio { name }
            performers { performer { name } }
            images { url width height }
            tags { name }";

        private static readonly HttpClient Http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(60),
        };

        private readonly Config config;

        public StashDbClient(Config config)
        {
            this.config = config ?? new Config();
        }

        public async Task<List<Scene>> SearchAsync(string term, int limit, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(term))
            {
                return new List<Scene>();
            }

            var query = @"query($term: String!, $limit: Int) {
                searchScenes(term: $term, limit: $limit) {
                    count
                    scenes {" + SceneFields + @"
                    }
                }
            }";

            var data = await this.PostAsync(query, new JObject { ["term"] = term, ["limit"] = limit }, ct).ConfigureAwait(false);
            return ParseScenes(data?["searchScenes"]?["scenes"]);
        }

        public async Task<List<Scene>> QueryByTitleAsync(string title, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return new List<Scene>();
            }

            var query = @"query($title: String) {
                queryScenes(input: { title: $title }) {
                    count
                    scenes {" + SceneFields + @"
                    }
                }
            }";

            var data = await this.PostAsync(query, new JObject { ["title"] = title }, ct).ConfigureAwait(false);
            return ParseScenes(data?["queryScenes"]?["scenes"]);
        }

        /// <summary>按名字找片商，选归一化后最接近的一个。</summary>
        public async Task<Studio> SearchStudioAsync(string term, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(term))
            {
                return null;
            }

            var query = @"query($term: String!) { searchStudio(term: $term) { id name } }";
            var data = await this.PostAsync(query, new JObject { ["term"] = term }, ct).ConfigureAwait(false);
            var arr = data?["searchStudio"] as JArray;
            if (arr == null || arr.Count == 0)
            {
                return null;
            }

            var target = NormalizeName(term);
            Studio best = null;
            var bestScore = -1;
            foreach (var node in arr)
            {
                var name = node?["name"]?.ToString() ?? string.Empty;
                var id = node?["id"]?.ToString() ?? string.Empty;
                if (id.Length == 0)
                {
                    continue;
                }

                var norm = NormalizeName(name);
                var score = norm == target ? 3 : (norm.Contains(target) || target.Contains(norm)) ? 2 : 1;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = new Studio { Id = id, Name = name };
                }
            }

            return bestScore >= 2 ? best : null;
        }

        /// <summary>片商 + 日期精确查场景。</summary>
        public async Task<List<Scene>> QueryScenesByStudioDateAsync(string studioId, DateTime date, CancellationToken ct)
        {
            var query = @"{
                queryScenes(input: {studios: {value: [""" + studioId + @"""], modifier: INCLUDES}, date: {value: """ + date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + @""", modifier: EQUALS}, per_page: 50}) {
                    scenes {" + SceneFields + @"
                    }
                }
            }";

            var data = await this.PostAsync(query, null, ct).ConfigureAwait(false);
            return ParseScenes(data?["queryScenes"]?["scenes"]);
        }

        /// <summary>按片商取最近的一批场景。</summary>
        public async Task<List<Scene>> QueryScenesByStudioAsync(string studioId, int limit, CancellationToken ct)
        {
            var query = @"{
                queryScenes(input: {studios: {value: [""" + studioId + @"""], modifier: INCLUDES}, per_page: " + Math.Max(1, limit) + @"}) {
                    scenes {" + SceneFields + @"
                    }
                }
            }";

            var data = await this.PostAsync(query, null, ct).ConfigureAwait(false);
            return ParseScenes(data?["queryScenes"]?["scenes"]);
        }

        private static string NormalizeName(string s)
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

        public async Task<Scene> FindByIdAsync(string id, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return null;
            }

            var query = @"query($id: ID!) {
                findScene(id: $id) {" + SceneFields + @"
                }
            }";

            var data = await this.PostAsync(query, new JObject { ["id"] = id }, ct).ConfigureAwait(false);
            var node = data?["findScene"];
            if (node == null || node.Type == JTokenType.Null)
            {
                return null;
            }

            var list = ParseScenes(new JArray(node));
            return list.FirstOrDefault();
        }

        /// <summary>
        /// 按指纹找场景。algorithm 只能是 OSHASH 或 PHASH（服务端直接丢掉 MD5）。
        /// 多个指纹一组传，服务端会把命中的场景都返回；这里按传参顺序整理成一组结果。
        /// </summary>
        public async Task<List<Scene>> FindByFingerprintsAsync(IList<KeyValuePair<string, string>> fingerprints, CancellationToken ct, bool withFingerprints = false)
        {
            var result = new List<Scene>();
            if (fingerprints == null || fingerprints.Count == 0)
            {
                return result;
            }

            var group = new JArray();
            foreach (var fp in fingerprints)
            {
                if (string.IsNullOrWhiteSpace(fp.Value))
                {
                    continue;
                }

                group.Add(new JObject
                {
                    ["algorithm"] = fp.Key,
                    ["hash"] = fp.Value.Trim().ToLowerInvariant(),
                });
            }

            if (group.Count == 0)
            {
                return result;
            }

            var query = @"query($f: [[FingerprintQueryInput!]!]!) {
                findScenesBySceneFingerprints(fingerprints: $f) {
                    " + SceneFields + @"
                    " + (withFingerprints ? "fingerprints { algorithm hash }" : string.Empty) + @"
                }
            }";

            var variables = new JObject { ["f"] = new JArray(group) };
            var data = await this.PostAsync(query, variables, ct).ConfigureAwait(false);
            var groups = data?["findScenesBySceneFingerprints"] as JArray;
            if (groups == null || groups.Count == 0)
            {
                return result;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var g in groups)
            {
                foreach (var scene in ParseScenes(g as JArray))
                {
                    if (scene != null && !string.IsNullOrWhiteSpace(scene.Id) && seen.Add(scene.Id))
                    {
                        result.Add(scene);
                    }
                }
            }

            return result;
        }

        private async Task<JObject> PostAsync(string query, JObject variables, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(this.config.ApiKey))
            {
                Plugin.Error("StashDB: 未配置 API key");
                return null;
            }

            var payload = JsonConvert.SerializeObject(new JObject
            {
                ["query"] = query,
                ["variables"] = variables ?? new JObject(),
            });

            using (var req = new HttpRequestMessage(HttpMethod.Post, this.config.Endpoint))
            {
                req.Headers.TryAddWithoutValidation("ApiKey", this.config.ApiKey);
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                req.Content = new StringContent(payload, Encoding.UTF8, "application/json");

                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, this.config.RequestTimeoutSeconds)));
                    try
                    {
                        using (var resp = await Http.SendAsync(req, cts.Token).ConfigureAwait(false))
                        {
                            var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                            if (!resp.IsSuccessStatusCode)
                            {
                                Plugin.Error("StashDB HTTP " + (int)resp.StatusCode + ": " + Trim(body));
                                return null;
                            }

                            var jo = JObject.Parse(body);
                            var errors = jo["errors"] as JArray;
                            if (errors != null && errors.Count > 0)
                            {
                                Plugin.Error("StashDB GraphQL 错误: " + Trim(errors[0]?["message"]?.ToString() ?? "unknown"));
                                return null;
                            }

                            return jo["data"] as JObject;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        Plugin.Error("StashDB 请求超时");
                        return null;
                    }
                    catch (Exception e)
                    {
                        Plugin.Error("StashDB 请求失败: " + e.Message);
                        return null;
                    }
                }
            }
        }

        private static List<Scene> ParseScenes(JToken token)
        {
            var list = new List<Scene>();
            if (!(token is JArray arr))
            {
                return list;
            }

            foreach (var node in arr)
            {
                if (node == null || node.Type == JTokenType.Null)
                {
                    continue;
                }

                var scene = new Scene
                {
                    Id = node["id"]?.ToString() ?? string.Empty,
                    Title = node["title"]?.ToString() ?? string.Empty,
                    Details = node["details"]?.ToString() ?? string.Empty,
                    ReleaseDate = node["release_date"]?.ToString() ?? string.Empty,
                    StudioName = node["studio"]?["name"]?.ToString() ?? string.Empty,
                };

                var dur = node["duration"];
                if (dur != null && dur.Type != JTokenType.Null)
                {
                    if (int.TryParse(dur.ToString(), out var seconds))
                    {
                        scene.DurationSeconds = seconds;
                    }
                }

                foreach (var p in node["performers"] as JArray ?? new JArray())
                {
                    var name = p?["performer"]?["name"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        scene.Performers.Add(name.Trim());
                    }
                }

                foreach (var fp in node["fingerprints"] as JArray ?? new JArray())
                {
                    var algo = fp?["algorithm"]?.ToString();
                    var hash = fp?["hash"]?.ToString();
                    if (string.Equals(algo, "PHASH", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(hash))
                    {
                        scene.Phashes.Add(hash.Trim().ToLowerInvariant());
                    }
                }

                foreach (var t in node["tags"] as JArray ?? new JArray())
                {
                    var name = t?["name"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        scene.Tags.Add(name.Trim());
                    }
                }

                foreach (var img in node["images"] as JArray ?? new JArray())
                {
                    var url = img?["url"]?.ToString();
                    if (string.IsNullOrWhiteSpace(url))
                    {
                        continue;
                    }

                    var one = new SceneImage
                    {
                        Url = url.Trim(),
                        Width = img?["width"] != null ? (int)img["width"] : 0,
                        Height = img?["height"] != null ? (int)img["height"] : 0,
                    };

                    scene.Images.Add(one);
                    scene.ImageUrls.Add(one.Url);
                }

                list.Add(scene);
            }

            return list;
        }

        private static string Trim(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return string.Empty;
            }

            s = s.Replace("\r", " ").Replace("\n", " ");
            return s.Length <= 200 ? s : s.Substring(0, 200);
        }

        public void Dispose()
        {
            // 静态 HttpClient 不做释放
        }
    }
}
