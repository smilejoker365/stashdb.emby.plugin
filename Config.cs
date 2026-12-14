using System;
using System.IO;
using Newtonsoft.Json;

namespace StashDb
{
    /// <summary>
    /// 插件配置，存 JSON 到 plugins/configurations/StashDB.json，改完即时生效（下次读取时重新载入）。
    /// </summary>
    public class Config
    {
        /// <summary>StashDB API key。</summary>
        public string ApiKey { get; set; } = string.Empty;

        public string Endpoint { get; set; } = "https://stashdb.org/graphql";

        /// <summary>匹配最低分（0~1），低于此分视为没找到。</summary>
        public double MinScore { get; set; } = 0.55;

        /// <summary>
        /// 没有「片商+日期」精确锁定时的最低分。
        /// 退回到按片商取一批、再靠标题瞎猜时，0.55 太松会配错片，宁可漏也别配错。
        /// </summary>
        public double NonExactMinScore { get; set; } = 0.75;

        /// <summary>每次搜索候选条数。</summary>
        public int SearchLimit { get; set; } = 20;

        /// <summary>
        /// 关键词搜索取回条数。StashDB 的文本搜索是 OR 型、排序很粗糙，
        /// 只取 20 条经常漏掉正确的那条（ATK 这类系列片尤其明显）。
        /// </summary>
        public int KeywordSearchLimit { get; set; } = 50;

        /// <summary>是否把简介翻译成中文。</summary>
        public bool EnableTranslation { get; set; } = true;

        /// <summary>翻译时是否套用内置的专业术语对照（默认开）。</summary>
        public bool TranslateGlossary { get; set; } = true;

        public string TranslateEndpoint { get; set; } = string.Empty;

        public string TranslateModel { get; set; } = string.Empty;

        public string TranslateApiKey { get; set; } = string.Empty;

        public int TranslateTimeoutSeconds { get; set; } = 120;

        /// <summary>把 tags 写进 Genres。</summary>
        public bool TagsAsGenres { get; set; } = true;

        /// <summary>最多取多少个 tag 当类型，防止类型爆炸。</summary>
        public int MaxGenres { get; set; } = 8;

        /// <summary>是否先按文件指纹（oshash / phash）去 StashDB 找场景，命中就不再猜文件名。</summary>
        public bool UseFingerprint { get; set; } = true;

        /// <summary>
        /// oshash 没命中时，再算视频 phash 去查（需要 ffmpeg）。实测与 stash 逐位一致，
        /// 同一场景的其它压制版本差 2–4 bit 也在容差内，所以默认打开；
        /// 云盘挂载上首刷一条约 40 秒，之后走缓存。
        /// </summary>
        public bool PhashEnabled { get; set; } = true;

        /// <summary>ffmpeg 可执行文件路径，留空自动找。</summary>
        public string FfmpegPath { get; set; } = string.Empty;

        /// <summary>单部片算 phash 的超时（秒）。云盘挂载上 seek 慢，超过就放弃，不拖死刷新。</summary>
        public int PhashTimeoutSeconds { get; set; } = 180;

        public int RequestTimeoutSeconds { get; set; } = 30;

        private static readonly object Sync = new object();

        private static string FilePath
        {
            get
            {
                var candidates = new[]
                {
                    // 插件目录优先：Emby 装在非默认路径时也能读到配置
                    Path.Combine(Plugin.PluginDir ?? ".", "configurations", "StashDB.json"),
                    Path.Combine(Path.GetTempPath(), "StashDB.json"),
                };

                foreach (var c in candidates)
                {
                    try
                    {
                        if (File.Exists(c))
                        {
                            return c;
                        }
                    }
                    catch
                    {
                        // ignore
                    }
                }

                return candidates[0];
            }
        }

        /// <summary>全是星号说明是界面占位符，不是真密钥。</summary>
        private static string SanitizeSecret(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var trimmed = value.Trim();
            return trimmed.Trim('*').Length == 0 ? string.Empty : trimmed;
        }

        public static Config Load()
        {
            lock (Sync)
            {
                try
                {
                    var path = FilePath;
                    if (File.Exists(path))
                    {
                        var json = File.ReadAllText(path);
                        var cfg = JsonConvert.DeserializeObject<Config>(json);
                        if (cfg != null)
                        {
                            // 占位符不是密钥，当成没填，避免拿着 ******** 去请求
                            cfg.ApiKey = SanitizeSecret(cfg.ApiKey);
                            cfg.TranslateApiKey = SanitizeSecret(cfg.TranslateApiKey);
                            return cfg;
                        }
                    }
                }
                catch (Exception e)
                {
                    Plugin.Error("读取配置失败: " + e.Message);
                }

                return new Config();
            }
        }

        public static void Save(Config cfg)
        {
            lock (Sync)
            {
                try
                {
                    var path = FilePath;
                    var dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    File.WriteAllText(path, JsonConvert.SerializeObject(cfg, Formatting.Indented));
                }
                catch (Exception e)
                {
                    Plugin.Error("保存配置失败: " + e.Message);
                }
            }
        }
    }
}
