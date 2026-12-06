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

            var prompt =
                "把下面的英文成人影片简介译成通顺自然的简体中文。要求：符合中文表达习惯，不要逐字直译；" +
                "人名、片商名保留英文原文；不添加原文没有的情节；只输出译文本身，不要任何解释或多余格式。\n\n" + text;

            var body = JsonConvert.SerializeObject(new JObject
            {
                ["model"] = cfg.TranslateModel,
                ["temperature"] = 0.3,
                ["messages"] = new JArray
                {
                    new JObject { ["role"] = "user", ["content"] = prompt },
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
