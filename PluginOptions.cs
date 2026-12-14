using System.ComponentModel;
using Emby.Web.GenericEdit;
using MediaBrowser.Model.Attributes;

namespace StashDb
{
    /// <summary>
    /// 在 Emby 后台「插件 → StashDB → 设置」里显示的配置项。
    /// 真正的运行配置仍是 configurations/StashDB.json，这里只是它的界面。
    /// </summary>
    public class PluginOptions : EditableOptionsBase
    {
        /// <summary>密钥不回传给客户端，界面上显示占位符。</summary>
        public const string Mask = "********";

        public override string EditorTitle => "StashDB 设置";

        [DisplayName("StashDB API Key")]
        [Description("stashdb.org 的 API key，作为 GraphQL 请求的 ApiKey 头。留空或保持不变都不会改动已保存的值。")]
        [IsPassword]
        public string ApiKey { get; set; } = string.Empty;

        [DisplayName("GraphQL 地址")]
        [Description("默认 https://stashdb.org/graphql，一般不用改。")]
        public string Endpoint { get; set; } = "https://stashdb.org/graphql";

        [DisplayName("精确匹配最低分")]
        [Description("「片商+日期」锁到场景后采用的最低分（0~1），低于此分当成没找到。")]
        [Decimals(2)]
        public double MinScore { get; set; } = 0.55;

        [DisplayName("片商兜底最低分")]
        [Description("只能在一整批片商作品里猜标题时的门槛。调低会更容易配错片，建议不低于 0.75。")]
        [Decimals(2)]
        public double NonExactMinScore { get; set; } = 0.75;

        [DisplayName("搜索候选条数")]
        [Description("搜索结果里保留的候选数量。")]
        public int SearchLimit { get; set; } = 20;

        [DisplayName("关键词搜索条数")]
        [Description("StashDB 的文本搜索是 OR 型、排序粗糙，取回 50 条才不容易漏掉正确的那部。")]
        public int KeywordSearchLimit { get; set; } = 50;

        [DisplayName("翻译简介")]
        [Description("把 StashDB 的英文简介翻成简体中文；翻译失败时保留英文原文。")]
        public bool EnableTranslation { get; set; } = true;

        [DisplayName("翻译时套用专业术语对照")]
        [Description("按内置术语表统一译法（如 deep throat→深喉、creampie→内射、discipline→调教）。关闭则只做普通翻译。")]
        public bool TranslateGlossary { get; set; } = true;

        [DisplayName("翻译接口地址")]
        [Description("任意 OpenAI 兼容接口的 /v1 地址，例如 http://127.0.0.1:8080/v1。留空则不翻译，保留英文简介。")]
        public string TranslateEndpoint { get; set; } = string.Empty;

        [DisplayName("翻译模型（仅作标识）")]
        [Description("请求里带的模型名，按你的接口实际支持的名字填；部分网关会忽略此值。")]
        public string TranslateModel { get; set; } = string.Empty;

        [DisplayName("翻译接口密钥")]
        [IsPassword]
        public string TranslateApiKey { get; set; } = string.Empty;

        [DisplayName("翻译超时（秒）")]
        public int TranslateTimeoutSeconds { get; set; } = 120;

        [DisplayName("标签写入类型")]
        [Description("开启后把 StashDB 的 tags 写进 Emby 的类型（Genres）。")]
        public bool TagsAsGenres { get; set; } = true;

        [DisplayName("最多类型数")]
        public int MaxGenres { get; set; } = 8;

        [DisplayName("启用文件指纹")]
        [Description("能读取原片时，先用 OSHash 查找同一文件。")]
        public bool UseFingerprint { get; set; } = true;

        [DisplayName("启用 pHash 画面识别")]
        [Description("文件指纹未命中时抽帧查找。pHash 完全一致才采用，未命中再按片名搜索。需要启用文件指纹。")]
        public bool PhashEnabled { get; set; } = true;

        [DisplayName("phash 超时（秒）")]
        [Description("单部片算 phash 最多等多久，超时就跳过（不影响 oshash）。云盘挂载上抽 25 帧较慢，默认 180 秒。")]
        public int PhashTimeoutSeconds { get; set; } = 180;

        [DisplayName("ffmpeg 路径")]
        [Description("算 phash 用。留空会自动在常见位置找；找不到时 phash 自动跳过，不影响 oshash。")]
        public string FfmpegPath { get; set; } = string.Empty;

        [DisplayName("请求超时（秒）")]
        public int RequestTimeoutSeconds { get; set; } = 30;
    }
}
