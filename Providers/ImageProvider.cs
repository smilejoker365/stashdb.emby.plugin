using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;

namespace StashDb.Providers
{
    /// <summary>
    /// 场景封面 / 背景图。
    /// </summary>
    public class ImageProvider : IRemoteImageProvider
    {
        public string Name => "StashDB";

        public bool Supports(BaseItem item) => item is Movie;

        public IEnumerable<ImageType> GetSupportedImages(BaseItem item)
        {
            return new List<ImageType> { ImageType.Primary, ImageType.Backdrop };
        }

        public async Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, LibraryOptions libraryOptions, CancellationToken cancellationToken)
        {
            var list = new List<RemoteImageInfo>();
            if (!(item is Movie movie))
            {
                return list;
            }

            var cfg = Config.Load();
            if (string.IsNullOrWhiteSpace(cfg.ApiKey))
            {
                return list;
            }

            Scene scene = null;
            using (var client = new StashDbClient(cfg))
            {
                string knownId = null;
                if (movie.ProviderIds != null)
                {
                    movie.ProviderIds.TryGetValue("StashDB", out knownId);
                }

                if (!string.IsNullOrWhiteSpace(knownId))
                {
                    scene = await client.FindByIdAsync(knownId, cancellationToken).ConfigureAwait(false);
                }

                if (scene == null)
                {
                    var info = new MovieInfo
                    {
                        Name = movie.Name,
                        Path = movie.Path,
                        ProviderIds = movie.ProviderIds ?? new ProviderIdDictionary(),
                    };
                    var matcher = new Matcher(client, cfg);
                    scene = await matcher.FindBestAsync(MovieProvider.BuildHints(info), cancellationToken).ConfigureAwait(false);
                }
            }

            if (scene == null)
            {
                return list;
            }

            // 优先用带尺寸的图片；老数据只有 URL 时也能兜住
            var images = scene.Images.Where(i => !string.IsNullOrWhiteSpace(i.Url)).ToList();
            if (images.Count == 0)
            {
                images = scene.ImageUrls
                    .Where(u => !string.IsNullOrWhiteSpace(u))
                    .Select(u => new SceneImage { Url = u })
                    .ToList();
            }

            if (images.Count == 0)
            {
                return list;
            }

            // 海报优先竖图；场景图大多是横的截图，没有竖图就退回第一张
            var poster = images.FirstOrDefault(i => i.IsPortrait) ?? images[0];

            // 背景优先横图，且尽量不是海报同一张；实在只有一张图就复用，
            // 保证 poster 和 fanart 都有一份，而不是只有海报。
            var fanart = images.FirstOrDefault(i => i.IsLandscape && !string.Equals(i.Url, poster.Url, StringComparison.OrdinalIgnoreCase))
                         ?? images.FirstOrDefault(i => !string.Equals(i.Url, poster.Url, StringComparison.OrdinalIgnoreCase))
                         ?? poster;

            // 故意不填 Width/Height：Emby 下载背景图前会用
            // 「if (Width.HasValue && Width < 库设置的最小宽度) 跳过」卡掉低清图，
            // 而 StashDB 有近一半场景图是 640×360，填了尺寸就永远进不了背景墙。
            // 横竖判断我们在插件内部自己做（IsPortrait / IsLandscape），不影响选图。
            list.Add(new RemoteImageInfo
            {
                ProviderName = this.Name,
                Type = ImageType.Primary,
                Url = poster.Url,
            });

            list.Add(new RemoteImageInfo
            {
                ProviderName = this.Name,
                Type = ImageType.Backdrop,
                Url = fanart.Url,
            });

            return list;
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
    }
}
