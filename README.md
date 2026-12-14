# StashDB for Emby

把 [StashDB](https://stashdb.org) 接进 Emby，作为欧美场景（Scene）影片的元数据与图片提供方。

## 功能

- 元数据：标题、简介（可选译成简体中文）、发行日期、片商、时长、演员、标签（写进类型）
- 图片：同一场景给出海报与背景各一张——优先竖图当海报、横图当背景，只有一张图时两个位置复用
- 匹配：优先用已知 StashDB id 反查；否则按「片商 + 日期」精确锁定，再退到关键词标题打分
- 只在你手动「识别」或刷新元数据时被调用，不会主动改动媒体文件

## 环境要求

- Emby Server 4.10（按 `netstandard2.1` 与 `MediaBrowser.Server.Core 4.10.0.24-beta2` 编译）
- 一个 StashDB 账号和 API Key：stashdb.org → 右上角头像 → Settings → Applications → Create API Key

## 安装

1. 从 [Releases](../../releases) 下载最新的 `StashDB-vX.Y.Z.zip`
2. 解压到 Emby 的插件目录：
   - Linux：`/var/lib/emby/plugins/`
   - Windows：`%AppData%\Emby-Server\programdata\plugins\`
   - Docker / 群晖：对应容器挂载的 `plugins` 目录
3. 重启 Emby
4. 后台 → 插件 → StashDB → 设置，填入 API Key 并保存（改完即时生效，不用再重启）
5. **在哪几个库生效，就在那几个库的「元数据下载器」里勾上 StashDB**（和 ThePornDB 一样的用法）：勾了「欧美」就只对欧美库生效，勾了「国产」就只对国产库生效，不需要填媒体库 ID。也可以在单部影片上点「识别」手动选 StashDB。

压缩包里**只有 `StashDb.dll` 一个文件**（从 1.0.2 起 Newtonsoft.Json 已内嵌进 DLL，不再需要单独放）。

- 之前装过旧版的，插件目录里那个 `Newtonsoft.Json.dll` 可以留着也可以删掉，插件会优先用外面的、找不到就用内嵌的
- 如果 Emby 报「找不到文件 Newtonsoft.Json」，说明装的是旧版 DLL，换成新版即可

## 配置项

配置文件位于 `plugins/configurations/StashDB.json`。界面里保存的设置会写到这份文件，运行期直接读它。

| 键 | 默认 | 说明 |
|---|---|---|
| `ApiKey` | 空 | StashDB API Key，必填 |
| `Endpoint` | `https://stashdb.org/graphql` | GraphQL 地址，一般不用改 |
| `MinScore` | `0.55` | 「片商+日期」锁定到具体场景后采用的最低分 |
| `NonExactMinScore` | `0.75` | 只能在一批片商作品里猜标题时的门槛，调低更容易配错片 |
| `SearchLimit` | `20` | 搜索结果保留的候选数 |
| `KeywordSearchLimit` | `50` | 关键词搜索取回条数；StashDB 的文本搜索是 OR 型、排序粗糙，取 20 条容易漏掉正确的那部 |
| `EnableTranslation` | `true` | 是否把简介翻译成中文 |
| `TranslateEndpoint` | 空 | 任意 OpenAI 兼容接口的 `/v1` 地址；留空不翻译，保留原文 |
| `TranslateModel` | 空 | 请求里带的模型名，按你的接口支持的名字填 |
| `TranslateApiKey` | 空 | 接口密钥；留空则不发送 `Authorization` 头 |
| `TranslateTimeoutSeconds` | `120` | 翻译请求超时 |
| `TranslateGlossary` | `true` | 翻译简介时套用内置的 85 条专业术语对照（`deep throat`→深喉、`creampie`→内射、`discipline`→调教…），并做上下文判断，`top studio` 这类普通用法不会被套成「攻」 |
| `TagsAsGenres` | `true` | 把 StashDB 的标签写进 Emby 的类型 |
| `MaxGenres` | `8` | 最多写几个类型 |
| `RequestTimeoutSeconds` | `30` | StashDB 请求超时 |
| `UseFingerprint` | `true` | 先按文件指纹去 StashDB 找场景，命中就不再猜文件名 |
| `PhashEnabled` | `true` | oshash 没命中时再算视频 phash 查一次（要 ffmpeg；云盘挂载首刷一条约 40 秒，之后走缓存） |
| `FfmpegPath` | 空 | phash 用的 ffmpeg 路径。留空时插件启动会自己找一次（PATH 和 Emby 常见安装位置），找到就写回这个键，之后设置页里能直接看到实际路径 |


## 匹配逻辑

1. 影片已有 `StashDB` 提供方 id → 直接按 id 取场景
2. **按文件指纹匹配**：算本地文件的 oshash 去 `findScenesBySceneFingerprints` 查，命中就直接用那个场景，不再猜文件名；没命中且开了 `PhashEnabled` 时再算 phash 查一次
3. 指纹都没命中，就从文件名解析片商、日期、标题，先用「片商 + 日期」查一批，再用标题词打分
4. 还没有精确线索时退到关键词搜索，用更高的门槛过滤，宁可漏也不配错

### 文件指纹

- **oshash**：取文件首尾各 64 KiB，按小端 uint64 相加，再加文件大小，出 16 位十六进制；算法与 [stash 的实现](https://github.com/stashapp/stash/blob/develop/pkg/hash/oshash/oshash.go) 一致。只读首尾 128 KiB，几十 GB 的片子也是毫秒级。命中前提是本地文件和提交给 StashDB 的是同一份（重封装、转码过的对不上）。
- **phash**：按 stash 的做法在片长 5%–95% 之间等距抽 25 帧（每帧宽 160）、拼成 5×5，再缩到 64×64 做 DCT、取低频 8×8 与中位数比较，得到 64 位哈希。实测与 stash 的输出逐位一致（同一文件算出的值与库里存的值汉明距离 0）。
  **只认完全一致**：StashDB 服务端是按汉明距离容差返回候选的（差几个 bit 也会返回），而相近的哈希有可能是另一部片，所以插件会把候选场景的指纹取回来在本地逐位比对，只有存在完全相同的 PHASH 才采用；只有相近的就不采用、回退片名匹配，日志写 `phash 只找到接近的（最近差 N bit），不采用`。因此 phash 只能命中与 StashDB 里那份完全同源的副本，转码/不同压制版本通常不会命中——这是为了避免认错片。要调 ffmpeg 抽帧：本地盘几秒，云盘挂载上首刷约 40 秒，之后走缓存。
- 服务端会丢弃 MD5 指纹，所以插件只用 OSHASH 和 PHASH。
- 设置里 `FfmpegPath` 留空时，插件启动会跑一次 `ffmpeg -version` 探测（不是只看文件在不在，权限/架构不对也算不可用），找到就写回配置并打日志 `ffmpeg: 使用 <路径>（已写回配置）`；找不到会留空并在算 phash 时跳过。
- 算过的指纹按「路径 + 大小 + 修改时间」缓存在 `plugins/configurations/StashDB-fingerprints.json`，重复识别不再读盘/抽帧。
- 全 0 的 oshash（零字节文件）和命中超过 50 个场景的指纹会直接丢掉，避免误配。

## 和 ThePornDB 插件一起用

[ThePornDB 插件](https://github.com/smilejoker365/tpdb.emby.plugin) 也能提供欧美影片的元数据。**两个插件同时启用时，Emby 对一部影片只会采用一个提供方的结果**，不会把两边的字段合并——先命中谁就用谁。

因此推荐：

- **ThePornDB 排第一**：覆盖更全、图片更多，日常刮削以它为主
- **StashDB 只作为补充**：排在 ThePornDB 后面，仅当 TPDB 匹配不到时兜底

如果你只想要 StashDB 的匹配结果，就把它在列表里提到第一位，或者把 ThePornDB 从该媒体库的下载器里去掉。

## 已知限制

- 只处理 Emby 的 `Movie` 类型
- StashDB 的文本搜索是 OR 型，标题特别短或太通用时可能搜不到；这时改用「识别」手动指定更稳
- 图片故意不返回宽高：Emby 下载背景图前会用媒体库设置的「最小宽度」过滤，而 StashDB 相当一部分场景图只有 640×360，带上尺寸会被直接跳过
- 设置页在 Emby 4.10 下能正常打开（控制台 → 插件 → StashDB → 设置），三个指纹开关都在里面；也可以直接改 `StashDB.json`，改完立即生效、不用重启。不要拿 `GET /Plugins/{id}/Configuration` 判断设置页是否可用——这个接口在 Emby 4.10 对所有插件都返回 500，跟插件无关

## 构建

需要 .NET SDK 8（或任何能编译 `netstandard2.1` 的 SDK）：

```bash
dotnet restore
dotnet build -c Release
```

产物在 `bin/Release/netstandard2.1/StashDb.dll`。

不装 SDK 也可以用 Docker 构建：

```bash
docker run --rm -v "$PWD":/src -w /src mcr.microsoft.com/dotnet/sdk:8.0 dotnet build -c Release
```

## 隐私

API Key 只保存在本机的 `plugins/configurations/StashDB.json`，不会写进日志，也不会发往 `Endpoint` 以外的地址。翻译功能只在你填了 `TranslateEndpoint` 时才发请求，发出去的内容是影片简介文本。

## 许可

MIT，见 [LICENSE](LICENSE)。
