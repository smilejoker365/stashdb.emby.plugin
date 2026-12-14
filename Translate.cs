using System;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace StashDb
{
    /// <summary>
    /// 走 OpenAI 兼容接口把英文简介译成中文；失败就返回原文。
    /// </summary>
    public static class Translate
    {
        /// <summary>
        /// 专业术语对照（英文 → 中文）。只作译法参照：句中明显是性爱/调教语境才套用，
        /// 普通用法必须照常意译；表里没有的术语自然翻，不要猜。
        /// </summary>
        private const string Glossary =
@"training/discipline = 调教
obedience training = 服从训练
dom/master = 主导方
sub/slave = 臣服方
switch = 主导和臣服皆可
domination = 支配
submission = 臣服
rope bondage = 绳缚
shibari = 日式绳缚
turtle tie = 龟甲缚
ball gag = 口球
ring gag = 环形口塞
collar = 项圈
leash = 牵引绳
blindfold = 眼罩
bondage mitts = 束缚手套
spreader bar = 束缚撑杆
chastity cage = 贞操锁
cock ring = 阴茎锁
tail plug = 尾巴塞
butt plug = 肛塞
nipple clamps = 乳夹
bullet vibe = 跳蛋
remote vibe = 遥控跳蛋
dildo = 假阳具
spanking = 打屁股
impact play = 拍打玩法
wax play = 滴蜡
e-stim = 电击
enema = 灌肠
sensory deprivation = 感官剥夺
pet play = 宠物扮演
pup play/puppy play = 小狗扮演/犬调
kitten play = 猫调
boot worship = 靴子崇拜
foot fetish/paw fetish = 恋足/恋爪
foot worship = 舔足
shoe worship = 舔鞋
trampling = 踩踏玩法
face stepping/face trampling = 踩脸
facesitting = 坐脸
humiliation play = 羞辱玩法
verbal degradation = 言语羞辱
praise kink = 夸夸癖
shame = 羞耻
shaving = 剃毛
top = 攻
bottom = 受
versatile/vers = 互攻/可攻可受
vers top = 可攻可受偏攻
vers bottom = 可攻可受偏受
side = 非插入式偏好者
foreplay = 前戏
dirty talk = 色情挑逗式言语/说骚话
blowjob/oral = 口交
deepthroating/deep throat = 深喉
face fucking = 顶喉
cum in mouth = 口爆
swallowing semen = 吞精
facial = 颜射
rimming = 舔肛
handjob = 手交
footjob = 足交
titfuck = 乳交
thighjob = 腿交
mutual masturbation = 互相手淫
grinding = 贴身磨蹭
frotting = 阴茎互蹭
nipple stimulation = 乳头刺激
prostate stimulation = 前列腺刺激
orgasm control = 高潮控制
edging = 边缘控制
orgasm denial = 高潮剥夺
orgasm/climax = 高潮
doggy style = 后入
cowboy/riding = 骑乘
double penetration = 双插
pin down = 压在身下
thrusting = 顶撞
creampie/breeding = 内射
pull out = 体外射精
squirting = 潮吹
moaning = 呻吟
grit teeth = 咬牙
pleasure = 快感";

        /// <summary>翻译用的提示词：基础要求 + 术语对照（可选）+ 上下文判断规则 + 输出要求。</summary>
        private static string BuildInstruction(bool useGlossary)
        {
            var sb = new StringBuilder();
            sb.Append("你是成人影片元数据的翻译助手。把下面的英文成人影片简介译成通顺自然的简体中文。")
              .Append("要求：符合中文表达习惯，不要逐字直译；人名、片商名保留英文原文；不添加原文没有的情节。");

            if (useGlossary)
            {
                sb.Append("\n\n遇到下列术语时，按对照统一译法（英文 → 中文）：\n").Append(Glossary)
                  .Append("\n\n").Append(@"这些词里有一批是英语常用词（top / bottom / switch / side / shame / collar / leash / grinding / shaving / training / domination / submission / pleasure / impact / play）。必须看上下文：只有当句子明显在讲性爱、调教或身体接触时，才用上面的专业译法；如果是普通用法——例如 top studio（顶尖片商）、the bottom line（底线）、side note（旁注）、shame about it（真可惜）、dog collar（狗项圈）、leash law（牵绳法规）、grinding coffee（磨咖啡）、shaving legs（剃腿毛）、training camp（训练营）、market domination（市场支配）、submission deadline（提交截止）、pleasure trip（愉快旅行）、impact on sales（对销量的影响）、play a role（起作用）——必须照常意译，绝不译成「攻 / 受 / 非插入式偏好者 / 羞耻 / 项圈 / 牵引绳 / 磨蹭 / 剃毛 / 调教 / 支配 / 臣服 / 快感 / 影响 / 玩法」。")
                  .Append("\n\n对照表里没有的术语按通顺中文自然翻，不要猜、不要生造；译法要服从句子通顺，");
                sb.Append("不要为了套术语破坏语序；原文没有的内容不许补。");
            }

            sb.Append("\n\n只输出译文本身，不要任何解释或多余格式。");
            return sb.ToString();
        }

        private static readonly HttpClient Http = new HttpClient();

        public static async Task<string> ToChineseAsync(string text, Config cfg, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(text) || cfg == null || !cfg.EnableTranslation)
            {
                return text;
            }

            var endpoint = (cfg.TranslateEndpoint ?? string.Empty).TrimEnd('/');
            if (endpoint.Length == 0)
            {
                return text;
            }

            var instruction = BuildInstruction(cfg.TranslateGlossary);

            var body = JsonConvert.SerializeObject(new JObject
            {
                ["model"] = cfg.TranslateModel,
                ["temperature"] = 0.3,
                ["messages"] = new JArray
                {
                    new JObject { ["role"] = "system", ["content"] = instruction },
                    new JObject { ["role"] = "user", ["content"] = text },
                },
            });

            using (var req = new HttpRequestMessage(HttpMethod.Post, endpoint + "/chat/completions"))
            {
                if (!string.IsNullOrWhiteSpace(cfg.TranslateApiKey))
                {
                    req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + cfg.TranslateApiKey.Trim());
                }
                req.Content = new StringContent(body, Encoding.UTF8, "application/json");

                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(10, cfg.TranslateTimeoutSeconds)));
                    try
                    {
                        using (var resp = await Http.SendAsync(req, cts.Token).ConfigureAwait(false))
                        {
                            var raw = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                            if (!resp.IsSuccessStatusCode)
                            {
                                Plugin.Error("翻译 HTTP " + (int)resp.StatusCode);
                                return text;
                            }

                            var jo = JObject.Parse(raw);
                            var content = jo["choices"]?[0]?["message"]?["content"]?.ToString();
                            if (string.IsNullOrWhiteSpace(content))
                            {
                                return text;
                            }

                            return content.Trim();
                        }
                    }
                    catch (Exception e)
                    {
                        Plugin.Error("翻译失败: " + e.Message);
                        return text;
                    }
                }
            }
        }
    }
}
