using System;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;

namespace StashDb.Providers
{
    /// <summary>
    /// 电影元数据提供方：按文件名线索去 StashDB 找场景。
    /// </summary>
    public class MovieProvider : IRemoteMetadataProvider<Movie, MovieInfo>, IHasOrder
    {
        public string Name => "StashDB";

        public int Order => 3;

        public async Task<IEnumerable<RemoteSearchResult>> GetSearchResults(MovieInfo searchInfo, CancellationToken cancellationToken)
        {
            var results = new List<RemoteSearchResult>();
            if (searchInfo == null)
            {
                return results;
            }

            var cfg = Config.Load();
            Plugin.Info("StashDB 收到搜索请求 name=" + (searchInfo.Name ?? "-") + " path=" + (searchInfo.Path ?? "-") + " key长度=" + (cfg.ApiKey ?? string.Empty).Length);
            if (string.IsNullOrWhiteSpace(cfg.ApiKey))
            {
                Plugin.Error("StashDB 未配置 API key，跳过");
                return results;
            }

            var hints = BuildHints(searchInfo);
            Plugin.Info("StashDB 解析线索: " + hints.ToString());
            using (var client = new StashDbClient(cfg))
            {
                var matcher = new Matcher(client, cfg);
                var scene = await matcher.FindBestAsync(hints, cancellationToken, PathOf(searchInfo)).ConfigureAwait(false);
                if (scene == null)
                {
                    return results;
                }


                try
                {
                    var one = ToSearchResult(scene);
                    one.SearchProviderName = this.Name;
                    results.Add(one);
                    Plugin.Info("StashDB 返回搜索结果: " + one.Name + " id=" + one.ProviderIds["StashDB"]);
                }
                catch (Exception ex)
                {
                    Plugin.Error("StashDB 构造搜索结果失败: " + ex);
                }
            }

            Plugin.Info("StashDB 本次返回 " + results.Count + " 条");
            return results;
        }

        public async Task<MetadataResult<Movie>> GetMetadata(MovieInfo info, CancellationToken cancellationToken)
        {
            var result = new MetadataResult<Movie>
            {
                Item = new Movie(),
                People = new List<PersonInfo>(),
            };

            if (info == null)
            {
                return result;
            }

            var cfg = Config.Load();
            if (string.IsNullOrWhiteSpace(cfg.ApiKey))
            {
                return result;
            }

            Scene scene = null;
            using (var client = new StashDbClient(cfg))
            {
                string knownId = null;
                if (info.ProviderIds != null)
                {
                    info.ProviderIds.TryGetValue("StashDB", out knownId);
                    if (string.IsNullOrWhiteSpace(knownId))
                    {
                        foreach (var kv in info.ProviderIds)
                        {
                            if (string.Equals(kv.Key, "StashDB", StringComparison.OrdinalIgnoreCase))
                            {
                                knownId = kv.Value;
                                break;
                            }
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(knownId))
                {
                    scene = await client.FindByIdAsync(knownId, cancellationToken).ConfigureAwait(false);
                }

                if (scene == null)
                {
                    var hints = BuildHints(info);
                    var matcher = new Matcher(client, cfg);
                    scene = await matcher.FindBestAsync(hints, cancellationToken, PathOf(info)).ConfigureAwait(false);
                }
            }

            if (scene == null)
            {
                return result;
            }

            result.HasMetadata = true;
            result.QueriedById = true;

            var movie = result.Item;
            movie.Name = scene.Title;
            movie.ProviderIds["StashDB"] = scene.Id;
            movie.OfficialRating = "XXX";

            var overview = scene.Details;
            if (!string.IsNullOrWhiteSpace(overview))
            {
                movie.Overview = await Translate.ToChineseAsync(overview, cfg, cancellationToken).ConfigureAwait(false);
            }

            if (DateTime.TryParse(scene.ReleaseDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var released))
            {
                movie.PremiereDate = released;
                movie.ProductionYear = released.Year;
            }

            if (!string.IsNullOrWhiteSpace(scene.StudioName))
            {
                movie.Studios = new[] { scene.StudioName.Trim() };
            }

            if (cfg.TagsAsGenres && scene.Tags.Count > 0)
            {
                movie.Genres = scene.Tags
                    .Select(t => t.Trim())
                    .Where(t => t.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(Math.Max(1, cfg.MaxGenres))
                    .ToArray();
            }

            if (scene.DurationSeconds.HasValue)
            {
                movie.RunTimeTicks = TimeSpan.FromSeconds(scene.DurationSeconds.Value).Ticks;
            }

            foreach (var performer in scene.Performers)
            {
                result.People.Add(new PersonInfo
                {
                    Name = performer,
                    Type = PersonType.Actor,
                    Role = string.Empty,
                });
            }

            return result;
        }

        public Task<HttpResponseInfo> GetImageResponse(string url, CancellationToken cancellationToken)
        {
            return Plugin.Http.GetResponse(new HttpRequestOptions
            {
                CancellationToken = cancellationToken,
                Url = url,
                EnableDefaultUserAgent = false,
                UserAgent = "Mozilla/5.0",
            });
        }

        /// <summary>取本地文件路径：Emby 有时只给目录+文件名，能用的就用。</summary>
        private static string PathOf(MovieInfo info)
        {
            if (info == null)
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(info.Path) && File.Exists(info.Path))
            {
                return info.Path;
            }

            return null;
        }

        internal static SceneHints BuildHints(MovieInfo info)
        {
            var name = info?.Path;
            if (string.IsNullOrWhiteSpace(name))
            {
                name = info?.Name;
            }

            return SceneParser.Parse(name);
        }

        internal static RemoteSearchResult ToSearchResult(Scene scene)
        {
            var res = new RemoteSearchResult
            {
                Name = scene.Title,
                ImageUrl = scene.ImageUrls.FirstOrDefault(),
            };

            res.ProviderIds["StashDB"] = scene.Id;

            if (DateTime.TryParse(scene.ReleaseDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var released))
            {
                res.ProductionYear = released.Year;
                res.PremiereDate = released;
            }

            return res;
        }
    }
}
