using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace StashDb
{
    /// <summary>
    /// 本地算 StashDB 用的指纹。目前只有 oshash（OpenSubtitles 那套），
    /// 只读文件首尾各 64 KiB，几十 GB 的片子也是毫秒级，扫描时可以直接算。
    /// </summary>
    public static class Fingerprint
    {
        private const int ChunkSize = 64 * 1024;

        private static readonly object Sync = new object();

        private static string CachePath
        {
            get
            {
                try
                {
                    var dir = Path.Combine(Plugin.PluginDir ?? ".", "configurations");
                    return Path.Combine(dir, "StashDB-fingerprints.json");
                }
                catch (Exception)
                {
                    return Path.Combine(Path.GetTempPath(), "StashDB-fingerprints.json");
                }
            }
        }

        /// <summary>
        /// 算 oshash：首尾各 64 KiB 按小端 uint64 求和，再加文件大小，输出 16 位小写十六进制。
        /// 算法与 stash 的 pkg/hash/oshash 一致，必须逐位相同才能命中 StashDB。
        /// </summary>
        public static string OsHash(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    return null;
                }

                var size = new FileInfo(path).Length;
                if (size <= 8)
                {
                    return null;
                }

                var chunk = ChunkSize;
                if (size < chunk)
                {
                    // 小文件要凑成 8 的倍数，否则分段加不起来
                    chunk = (int)((size / 8) * 8);
                }

                if (chunk < 8)
                {
                    return null;
                }

                var head = new byte[chunk];
                var tail = new byte[chunk];
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    ReadFull(fs, head);
                    fs.Seek(-chunk, SeekOrigin.End);
                    ReadFull(fs, tail);
                }

                ulong sum = 0;
                for (var i = 0; i < chunk; i += 8)
                {
                    sum += BinaryPrimitives.ReadUInt64LittleEndian(head.AsSpan(i));
                }

                for (var i = 0; i < chunk; i += 8)
                {
                    sum += BinaryPrimitives.ReadUInt64LittleEndian(tail.AsSpan(i));
                }

                sum += (ulong)size;
                var hex = sum.ToString("x16");

                // 全 0 是零字节文件的 oshash，StashDB 上有几百个场景共用它，拿去查一定会误配
                return hex == "0000000000000000" ? null : hex;
            }
            catch (Exception e)
            {
                Plugin.Error("计算 oshash 失败 " + path + ": " + e.Message);
                return null;
            }
        }

        /// <summary>
        /// 带缓存：同一个文件（路径 + 大小 + 修改时间都没变）不重复读盘。
        /// 扫描一部片子时 Emby 会连问好几次，算一次就够。
        /// </summary>
        public static string OsHashCached(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    return null;
                }

                var fi = new FileInfo(path);
                var key = path + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;

                lock (Sync)
                {
                    var cache = LoadCache();
                    string hit;
                    if (cache.TryGetValue(key, out hit) && !string.IsNullOrWhiteSpace(hit))
                    {
                        return hit;
                    }

                    var hash = OsHash(path);
                    if (!string.IsNullOrWhiteSpace(hash))
                    {
                        // 同一个文件换了路径也能复用：顺手按路径+大小+时间记一份
                        cache[key] = hash;
                        if (cache.Count > 20000)
                        {
                            cache.Clear();
                        }

                        SaveCache(cache);
                    }

                    return hash;
                }
            }
            catch (Exception)
            {
                return OsHash(path);
            }
        }

        // ---------------- phash：与 stash 的 videophash + goimagehash 对齐 ----------------

        private const int SpriteWidth = 160;
        private const int SpriteCols = 5;
        private const int SpriteRows = 5;
        private const int SpriteCount = SpriteCols * SpriteRows;

        /// <summary>
        /// 算视频 phash：片长 5%~95% 之间等距取 25 帧，每帧宽 160，拼成 5x5 的图，
        /// 再缩到 64x64 算 DCT、取低频 8x8 与中位数比较，得到 64 位。算法对齐 stash 的 videophash。
        /// 需要 ffmpeg；算不出来返回 null（调用方只用 oshash）。
        /// </summary>
        public static string Phash(string path, string ffmpegSetting)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    return null;
                }

                var ffmpeg = ResolveFfmpeg(ffmpegSetting);
                if (ffmpeg == null)
                {
                    Plugin.Info("phash: 找不到 ffmpeg，跳过");
                    return null;
                }

                var duration = ProbeDuration(ffmpeg, path);
                if (duration <= 1)
                {
                    Plugin.Info("phash: 取不到片长，跳过 " + path);
                    return null;
                }

                var offset = 0.05 * duration;
                var step = 0.9 * duration / SpriteCount;

                var sw0 = System.Diagnostics.Stopwatch.StartNew();
                var frames = new List<byte[]>();
                var frameHeight = 0;
                for (var i = 0; i < SpriteCount; i++)
                {
                    var t = offset + (i * step);
                    var raw = GrabRgbFrame(ffmpeg, path, t, SpriteWidth);
                    if (raw == null || raw.Length == 0 || raw.Length % (SpriteWidth * 3) != 0)
                    {
                        Plugin.Info("phash: 第 " + (i + 1) + " 帧抽不出来，跳过 " + path);
                        return null;
                    }

                    var h = raw.Length / (SpriteWidth * 3);
                    if (frameHeight == 0)
                    {
                        frameHeight = h;
                    }

                    frames.Add(raw);

                    // 云盘挂载上 seek 很慢，整体超过 3 分钟就放弃，不能把刷新拖死
                    if (sw0.Elapsed.TotalSeconds > 180)
                    {
                        Plugin.Info("phash: 抽帧超过 180 秒还没完，放弃 " + path);
                        return null;
                    }
                }

                if (frameHeight <= 0)
                {
                    return null;
                }

                // 拼 5x5 的彩色拼图（与 stash 的 montage 摆放一致：x 用列数、y 用行数）
                var spriteW = SpriteWidth * SpriteCols;
                var spriteH = frameHeight * SpriteRows;
                var sprite = new byte[spriteW * spriteH * 3];
                for (var index = 0; index < frames.Count; index++)
                {
                    var x = SpriteWidth * (index % SpriteCols);
                    var y = frameHeight * (index / SpriteRows);
                    var src = frames[index];
                    for (var row = 0; row < frameHeight; row++)
                    {
                        Buffer.BlockCopy(src, row * SpriteWidth * 3, sprite,
                            (((y + row) * spriteW) + x) * 3, SpriteWidth * 3);
                    }
                }

                // 灰度按 goimagehash 的公式（0.299R + 0.587G + 0.114B，其中 B 那一项分母是 256）
                var gray = new float[spriteW * spriteH];
                for (var i = 0; i < gray.Length; i++)
                {
                    double r = sprite[(i * 3) + 0];
                    double g = sprite[(i * 3) + 1];
                    double b = sprite[(i * 3) + 2];
                    gray[i] = (float)((0.299 * r) + (0.587 * g) + (0.114 * b * 257.0 / 256.0));
                }

                // 缩到 64x64：用 nfnt/resize 的三角滤波（缩小面积权，不是两抽头双线性），
                // Go 那边 PerceptionHash 就是这么缩的，两抽头会引入系统性偏差
                var small = TriangleResample(gray, spriteW, spriteH, 64, 64);
                var coef = Dct8(small);
                var median = Median(coef);

                ulong bits = 0;
                for (var idx = 0; idx < coef.Length; idx++)
                {
                    if (coef[idx] > median)
                    {
                        bits |= 1UL << (64 - idx - 1);
                    }
                }

                sw0.Stop();
                Plugin.Info("phash 计算完成: " + bits.ToString("x16") + "（" + Math.Round(sw0.Elapsed.TotalSeconds, 1) + " 秒）");
                return bits.ToString("x16");
            }
            catch (Exception e)
            {
                Plugin.Error("算 phash 失败 " + path + ": " + e.Message);
                return null;
            }
        }

        /// <summary>带缓存的 phash：同一个文件不重复抽帧。</summary>
        public static string PhashCached(string path, string ffmpegSetting)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    return null;
                }

                var fi = new FileInfo(path);
                var key = path + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks + "|phash";

                lock (Sync)
                {
                    var cache = LoadCache();
                    string hit;
                    if (cache.TryGetValue(key, out hit) && !string.IsNullOrWhiteSpace(hit))
                    {
                        return hit;
                    }

                    var hash = Phash(path, ffmpegSetting);
                    if (!string.IsNullOrWhiteSpace(hash))
                    {
                        cache[key] = hash;
                        SaveCache(cache);
                        Plugin.Info("phash 已写入缓存: " + Path.GetFileName(path));
                    }

                    return hash;
                }
            }
            catch (Exception)
            {
                return Phash(path, ffmpegSetting);
            }
        }

        /// <summary>找 ffmpeg：先用设置里的，其次 PATH，最后几个常见安装位置。</summary>
        private static string ResolveFfmpeg(string setting)
        {
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(setting))
            {
                candidates.Add(setting.Trim());
            }

            candidates.Add("ffmpeg");
            candidates.Add("/usr/bin/ffmpeg");
            candidates.Add("/usr/local/bin/ffmpeg");
            candidates.Add("/usr/lib/emby-server/bin/ffmpeg");
            candidates.Add("/opt/emby-server/bin/ffmpeg");
            candidates.Add("/var/lib/emby/ffmpeg");

            foreach (var c in candidates)
            {
                try
                {
                    if (c.IndexOf('/') < 0 || File.Exists(c))
                    {
                        return c;
                    }
                }
                catch (Exception)
                {
                }
            }

            return null;
        }

        private static double ProbeDuration(string ffmpeg, string path)
        {
            try
            {
                var stdout = Run(ffmpeg, "-hide_banner -i \"" + path + "\"", 30, out var stderr);
                var text = (stderr ?? string.Empty) + (stdout ?? string.Empty);
                var m = System.Text.RegularExpressions.Regex.Match(text, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
                if (!m.Success)
                {
                    return 0;
                }

                return int.Parse(m.Groups[1].Value) * 3600.0
                       + int.Parse(m.Groups[2].Value) * 60.0
                       + double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static byte[] GrabRgbFrame(string ffmpeg, string path, double seconds, int width)
        {
            try
            {
                // 用 rgb24 而不是 gray：ffmpeg 的 gray 走 YUV 亮度，跟 Go 那边「解码成 RGB 再按
                // 0.299/0.587/0.114 算灰度」不是一回事，差值会系统性地带进 phash
                var args = "-v error -ss " + seconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                           + " -i \"" + path + "\" -frames:v 1 -vf scale=" + width + ":-2"
                           + " -pix_fmt rgb24 -f rawvideo -";
                var data = RunBinary(ffmpeg, args, 60);
                return data != null && data.Length > 0 ? data : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string Run(string exe, string args, int timeoutSeconds, out string stderr)
        {
            stderr = string.Empty;
            using (var p = new System.Diagnostics.Process())
            {
                p.StartInfo.FileName = exe;
                p.StartInfo.Arguments = args;
                p.StartInfo.UseShellExecute = false;
                p.StartInfo.RedirectStandardOutput = true;
                p.StartInfo.RedirectStandardError = true;
                p.StartInfo.CreateNoWindow = true;
                p.Start();
                var outTask = p.StandardOutput.ReadToEndAsync();
                var errTask = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(timeoutSeconds * 1000))
                {
                    try
                    {
                        p.Kill();
                    }
                    catch (Exception)
                    {
                    }

                    return string.Empty;
                }

                stderr = errTask.GetAwaiter().GetResult();
                return outTask.GetAwaiter().GetResult();
            }
        }

        private static byte[] RunBinary(string exe, string args, int timeoutSeconds)
        {
            using (var p = new System.Diagnostics.Process())
            {
                p.StartInfo.FileName = exe;
                p.StartInfo.Arguments = args;
                p.StartInfo.UseShellExecute = false;
                p.StartInfo.RedirectStandardOutput = true;
                p.StartInfo.RedirectStandardError = true;
                p.StartInfo.CreateNoWindow = true;
                p.Start();

                using (var ms = new MemoryStream())
                {
                    var copy = p.StandardOutput.BaseStream.CopyToAsync(ms);
                    var errTask = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(timeoutSeconds * 1000))
                    {
                        try
                        {
                            p.Kill();
                        }
                        catch (Exception)
                        {
                        }

                        return null;
                    }

                    copy.GetAwaiter().GetResult();
                    errTask.GetAwaiter().GetResult();
                    return ms.ToArray();
                }
            }
        }

        /// <summary>
        /// 仿 nfnt/resize 的 Bilinear：三角核（1-|x|），缩小按面积展宽核半径，
        /// 每个输出像素对输入做归一化卷积。Go 侧 goimagehash 就是用这个缩到 64x64 的。
        /// </summary>
        private static byte[] TriangleResample(float[] src, int sw, int sh, int dw, int dh)
        {
            var scaleX = (double)sw / dw;
            var scaleY = (double)sh / dh;

            var tmp = new float[dw * sh];
            var wx = BuildWeights(dw, scaleX);
            for (var y = 0; y < sh; y++)
            {
                for (var x = 0; x < dw; x++)
                {
                    double sum = 0;
                    double wsum = 0;
                    var (start, len, weights) = wx[x];
                    for (var i = 0; i < len; i++)
                    {
                        var ix = start + i;
                        if (ix < 0 || ix >= sw)
                        {
                            continue;
                        }

                        sum += src[(y * sw) + ix] * weights[i];
                        wsum += weights[i];
                    }

                    tmp[(y * dw) + x] = wsum > 0 ? (float)(sum / wsum) : 0;
                }
            }

            var dst = new float[dw * dh];
            var wy = BuildWeights(dh, scaleY);
            for (var y = 0; y < dh; y++)
            {
                var (start, len, weights) = wy[y];
                for (var x = 0; x < dw; x++)
                {
                    double sum = 0;
                    double wsum = 0;
                    for (var i = 0; i < len; i++)
                    {
                        var iy = start + i;
                        if (iy < 0 || iy >= sh)
                        {
                            continue;
                        }

                        sum += tmp[(iy * dw) + x] * weights[i];
                        wsum += weights[i];
                    }

                    dst[(y * dw) + x] = wsum > 0 ? (float)(sum / wsum) : 0;
                }
            }

            var bytes = new byte[dw * dh];
            for (var i = 0; i < bytes.Length; i++)
            {
                var v = Math.Round(dst[i]);
                bytes[i] = (byte)Math.Max(0, Math.Min(255, (int)v));
            }

            return bytes;
        }

        private static List<Tuple<int, int, double[]>> BuildWeights(int dstSize, double scale)
        {
            var list = new List<Tuple<int, int, double[]>>(dstSize);
            var filterLength = 2 * Math.Max((int)Math.Ceiling(scale), 1);
            var filterFactor = Math.Min(1.0 / scale, 1.0);

            for (var y = 0; y < dstSize; y++)
            {
                var interp = (scale * (y + 0.5)) - 0.5;
                var start = (int)interp - (filterLength / 2) + 1;
                var local = interp - start;

                var weights = new double[filterLength];
                for (var i = 0; i < filterLength; i++)
                {
                    var v = (local - i) * filterFactor;
                    var a = Math.Abs(v);
                    weights[i] = a <= 1 ? 1 - a : 0;
                }

                list.Add(Tuple.Create(start, filterLength, weights));
            }

            return list;
        }

        /// <summary>64x64 灰度做 2D DCT-II（不可分离地按行、列各做一次），取左上 8x8 低频。</summary>
        private static double[] Dct8(byte[] pixels64)
        {
            var n = 64;
            var rows = new double[n * n];

            // 行 DCT
            for (var y = 0; y < n; y++)
            {
                Dct1D(pixels64, y * n, rows, y * n, n);
            }

            // 列 DCT
            var coef = new double[64];
            var col = new double[n];
            var outCol = new double[n];
            for (var x = 0; x < 8; x++)
            {
                for (var y = 0; y < n; y++)
                {
                    col[y] = rows[y * n + x];
                }

                Dct1D(col, 0, outCol, 0, n);
                for (var y = 0; y < 8; y++)
                {
                    coef[(y * 8) + x] = outCol[y];
                }
            }

            return coef;
        }

        private static void Dct1D(byte[] input, int inOff, double[] output, int outOff, int len)
        {
            for (var k = 0; k < len; k++)
            {
                double sum = 0;
                for (var i = 0; i < len; i++)
                {
                    sum += input[inOff + i] * Math.Cos(Math.PI * ((2 * i) + 1) * k / (2.0 * len));
                }

                output[outOff + k] = 2.0 * sum;
            }
        }

        private static void Dct1D(double[] input, int inOff, double[] output, int outOff, int len)
        {
            for (var k = 0; k < len; k++)
            {
                double sum = 0;
                for (var i = 0; i < len; i++)
                {
                    sum += input[inOff + i] * Math.Cos(Math.PI * ((2 * i) + 1) * k / (2.0 * len));
                }

                output[outOff + k] = 2.0 * sum;
            }
        }

        private static double Median(double[] values)
        {
            var copy = (double[])values.Clone();
            Array.Sort(copy);
            var n = copy.Length;
            return n % 2 == 1 ? copy[n / 2] : (copy[(n / 2) - 1] + copy[n / 2]) / 2.0;
        }

        private static void ReadFull(Stream stream, byte[] buffer)
        {
            var read = 0;
            while (read < buffer.Length)
            {
                var n = stream.Read(buffer, read, buffer.Length - read);
                if (n <= 0)
                {
                    break;
                }

                read += n;
            }
        }

        private static Dictionary<string, string> LoadCache()
        {
            try
            {
                var path = CachePath;
                if (!File.Exists(path))
                {
                    return new Dictionary<string, string>(StringComparer.Ordinal);
                }

                var map = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(path));
                return map == null
                    ? new Dictionary<string, string>(StringComparer.Ordinal)
                    : new Dictionary<string, string>(map, StringComparer.Ordinal);
            }
            catch (Exception)
            {
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }
        }

        private static void SaveCache(Dictionary<string, string> cache)
        {
            try
            {
                var path = CachePath;
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.WriteAllText(path, JsonConvert.SerializeObject(cache, Formatting.None));
            }
            catch (Exception)
            {
                // 缓存写不进去不影响匹配，下次重算就是
            }
        }
    }
}
