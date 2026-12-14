using System;
using System.IO;
using MediaBrowser.Common;
using MediaBrowser.Common.Net;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Logging;

namespace StashDb
{
    /// <summary>
    /// 插件入口：既保存实例、注入 HTTP 客户端和日志，也在 Emby 后台提供设置页。
    /// </summary>
    public class Plugin : BasePluginSimpleUI<PluginOptions>, IHasThumbImage
    {
        private static readonly Guid PluginId = Guid.Parse("8f3c2b1a-4d5e-4f60-9a7b-1c2d3e4f5a6b");

        static Plugin()
        {
            DependencyLoader.Register();

            AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
            {
                try
                {
                    var simple = new System.Reflection.AssemblyName(args.Name).Name;
                    if (string.Equals(simple, "Newtonsoft.Json", StringComparison.OrdinalIgnoreCase))
                    {
                        var dll = System.IO.Path.Combine(PluginDir ?? ".", "Newtonsoft.Json.dll");
                        if (System.IO.File.Exists(dll))
                        {
                            return System.Reflection.Assembly.LoadFrom(dll);
                        }
                    }
                }
                catch
                {
                    // ignore
                }

                return null;
            };
        }

        public Plugin(IApplicationHost applicationHost, IHttpClient http, ILogManager logger)
            : base(applicationHost)
        {
            Instance = this;
            Http = http;
            if (logger != null)
            {
                Log = logger.GetLogger(Name);
            }

            try
            {
                var c = Config.Load();
                LastApiKey = c.ApiKey;
                LastTranslateApiKey = c.TranslateApiKey;
                Info("插件初始化，配置路径解析完成，API key 长度=" + (c.ApiKey ?? string.Empty).Length);

                // 设置里没填 ffmpeg 就自己找一次并写回配置，省得每次算 phash 都现找
                if (string.IsNullOrWhiteSpace(c.FfmpegPath))
                {
                    var cfg = c;
                    System.Threading.Tasks.Task.Run(() => FfmpegLocator.Resolve(cfg.FfmpegPath, true));
                }
            }
            catch (Exception ex)
            {
                Error("插件初始化读取配置失败: " + ex.Message);
            }
        }

        public static Plugin Instance { get; private set; }

        /// <summary>最后一次确认可用的真实密钥，防止占位符把配置写坏。</summary>
        private static string LastApiKey { get; set; }

        private static string LastTranslateApiKey { get; set; }

        public static IHttpClient Http { get; private set; }

        public static ILogger Log { get; private set; }

        public override string Name => "StashDB";

        /// <summary>
        /// BasePluginSimpleUI 靠这个属性把选项对象暴露给 Emby 的插件设置页；
        /// 少了它，设置页取配置时会抛 NullReference，界面上就变成「没有设置页」。
        /// </summary>
        public PluginOptions Configuration => this.GetOptions();

        public override Guid Id => PluginId;

        public override string Description => "StashDB (stashdb.org) 欧美场景元数据提供方";

        public ImageFormat ThumbImageFormat => ImageFormat.Png;

        public Stream GetThumbImage() => this.GetType().Assembly.GetManifestResourceStream($"{this.GetType().Namespace}.Resources.logo.png");

        /// <summary>插件所在目录（/var/lib/emby/plugins）。</summary>
        public static string PluginDir
        {
            get
            {
                try
                {
                    var loc = typeof(Plugin).Assembly.Location;
                    if (!string.IsNullOrEmpty(loc))
                    {
                        return System.IO.Path.GetDirectoryName(loc);
                    }
                }
                catch
                {
                    // ignore
                }

                return "/var/lib/emby/plugins";
            }
        }

        /// <summary>
        /// 打开设置页时，把磁盘上的真实配置填进界面。
        /// 密钥原样回填：Emby 的选项存储会先把界面上的值写回配置文件，
        /// 早期版本为了不回传密钥显示成 ********，结果 ******** 被当成真 key 写进了配置。
        /// </summary>
        protected override PluginOptions OnBeforeShowUI(PluginOptions options)
        {
            var c = Config.Load();
            if (!string.IsNullOrWhiteSpace(c.ApiKey))
            {
                LastApiKey = c.ApiKey;
            }

            if (!string.IsNullOrWhiteSpace(c.TranslateApiKey))
            {
                LastTranslateApiKey = c.TranslateApiKey;
            }

            var o = options ?? new PluginOptions();
            o.ApiKey = LastApiKey ?? string.Empty;
            o.TranslateApiKey = LastTranslateApiKey ?? string.Empty;
            o.Endpoint = c.Endpoint;
            o.MinScore = c.MinScore;
            o.NonExactMinScore = c.NonExactMinScore;
            o.SearchLimit = c.SearchLimit;
            o.KeywordSearchLimit = c.KeywordSearchLimit;
            o.EnableTranslation = c.EnableTranslation;
            o.TranslateGlossary = c.TranslateGlossary;
            o.TranslateEndpoint = c.TranslateEndpoint;
            o.TranslateModel = c.TranslateModel;
            o.TranslateTimeoutSeconds = c.TranslateTimeoutSeconds;
            o.TagsAsGenres = c.TagsAsGenres;
            o.MaxGenres = c.MaxGenres;
            o.RequestTimeoutSeconds = c.RequestTimeoutSeconds;
            o.UseFingerprint = c.UseFingerprint;
            o.PhashEnabled = c.PhashEnabled;
            o.FfmpegPath = c.FfmpegPath;
            o.PhashTimeoutSeconds = c.PhashTimeoutSeconds;
            return o;
        }

        /// <summary>
        /// 保存设置时写回 configurations/StashDB.json —— 运行期读的就是它，改完立即生效，不用重启。
        /// </summary>
        protected override void OnOptionsSaved(PluginOptions options)
        {
            try
            {
                var old = Config.Load();
                var apiKey = this.ResolveSecret(options.ApiKey, LastApiKey ?? old.ApiKey);
                var translateKey = this.ResolveSecret(options.TranslateApiKey, LastTranslateApiKey ?? old.TranslateApiKey);

                LastApiKey = apiKey;
                LastTranslateApiKey = translateKey;

                var c = new Config
                {
                    ApiKey = apiKey,
                    TranslateApiKey = translateKey,
                    Endpoint = options.Endpoint,
                    MinScore = options.MinScore,
                    NonExactMinScore = options.NonExactMinScore,
                    SearchLimit = options.SearchLimit,
                    KeywordSearchLimit = options.KeywordSearchLimit,
                    EnableTranslation = options.EnableTranslation,
                    TranslateGlossary = options.TranslateGlossary,
                    TranslateEndpoint = options.TranslateEndpoint,
                    TranslateModel = options.TranslateModel,
                    TranslateTimeoutSeconds = options.TranslateTimeoutSeconds,
                    TagsAsGenres = options.TagsAsGenres,
                    MaxGenres = options.MaxGenres,
                    RequestTimeoutSeconds = options.RequestTimeoutSeconds,
                    UseFingerprint = options.UseFingerprint,
                    PhashEnabled = options.PhashEnabled,
                    FfmpegPath = options.FfmpegPath,
                    PhashTimeoutSeconds = options.PhashTimeoutSeconds,
                };

                Config.Save(c);
                Info("设置已保存: MinScore=" + c.MinScore + " NonExactMinScore=" + c.NonExactMinScore
                    + " 关键词条数=" + c.KeywordSearchLimit + " 翻译=" + c.EnableTranslation
                    + " 指纹匹配=" + c.UseFingerprint + " phash=" + c.PhashEnabled
                    + " key长度=" + (c.ApiKey ?? string.Empty).Length);
            }
            catch (Exception ex)
            {
                Error("保存设置失败: " + ex.Message);
            }
        }

        /// <summary>界面上如果是空值或占位符，就沿用上一次的真实密钥，绝不让占位符写进配置。</summary>
        private string ResolveSecret(string incoming, string fallback)
        {
            if (string.IsNullOrWhiteSpace(incoming))
            {
                return fallback ?? string.Empty;
            }

            var trimmed = incoming.Trim();
            if (trimmed.Trim('*').Length == 0)
            {
                return fallback ?? string.Empty;
            }

            return trimmed;
        }

        public static void Info(string msg)
        {
            try
            {
                Log?.Info(msg);
            }
            catch
            {
                // ignore
            }
        }

        public static void Error(string msg)
        {
            try
            {
                Log?.Error(msg);
            }
            catch
            {
                // ignore
            }
        }
    }
}
