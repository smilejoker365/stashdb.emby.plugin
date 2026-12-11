using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace StashDb
{
    /// <summary>
    /// 找 ffmpeg：设置里填了就用填的，没填就自己找一次，找到后写回配置，
    /// 以后设置页里就能直接看到实际路径，不用每次现找。
    /// </summary>
    public static class FfmpegLocator
    {
        private static readonly object Sync = new object();

        private static string _resolved;

        private static DateTime _probedAt = DateTime.MinValue;

        /// <summary>找到可用的 ffmpeg 路径；找不到返回 null。找到且 persist=true 时写回配置。</summary>
        public static string Resolve(string configured, bool persist)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(configured))
                {
                    var cfg = configured.Trim();
                    if (Works(cfg))
                    {
                        return cfg;
                    }

                    Plugin.Info("设置的 ffmpeg 路径不可用，改为自动查找: " + cfg);
                }

                lock (Sync)
                {
                    // 探测结果缓存 30 分钟：找不到时不要每个文件都重新扫一遍
                    if (_resolved != null && (DateTime.UtcNow - _probedAt).TotalMinutes < 30 && Works(_resolved))
                    {
                        return _resolved;
                    }

                    var found = Search();
                    _resolved = found;
                    _probedAt = DateTime.UtcNow;

                    if (found == null)
                    {
                        Plugin.Info("ffmpeg: 没找到，phash 会跳过（可在设置里手填路径）");
                        return null;
                    }

                    var saved = persist && Persist(found);
                    Plugin.Info("ffmpeg: 使用 " + found + (persist ? (saved ? "（已写回配置）" : "（写回配置失败，本次照常用）") : string.Empty));
                    return found;
                }
            }
            catch (Exception e)
            {
                Plugin.Error("查找 ffmpeg 失败: " + e.Message);
                return null;
            }
        }

        private static string Search()
        {
            var candidates = new[]
            {
                "ffmpeg",
                "/usr/bin/ffmpeg",
                "/usr/local/bin/ffmpeg",
                "/usr/lib/emby-server/bin/ffmpeg",
                "/opt/emby-server/bin/ffmpeg",
                "/var/lib/emby/ffmpeg",
                "/usr/bin/ffmpeg5",
                "/usr/bin/ffmpeg4",
            };

            foreach (var c in candidates)
            {
                if (c.IndexOf('/') >= 0 && !File.Exists(c))
                {
                    continue;
                }

                if (!Works(c))
                {
                    continue;
                }

                // PATH 里的相对名字换成绝对路径，填进设置才稳定
                return c.IndexOf('/') >= 0 ? c : (Which(c) ?? c);
            }

            return null;
        }

        /// <summary>真的跑一次 -version：只看文件存不存在不够，权限/架构不对也会失败。</summary>
        private static bool Works(string exe)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(exe))
                {
                    return false;
                }

                if (exe.IndexOf('/') >= 0 && !File.Exists(exe))
                {
                    return false;
                }

                using (var p = new Process())
                {
                    p.StartInfo.FileName = exe;
                    p.StartInfo.Arguments = "-version";
                    p.StartInfo.UseShellExecute = false;
                    p.StartInfo.RedirectStandardOutput = true;
                    p.StartInfo.RedirectStandardError = true;
                    p.StartInfo.CreateNoWindow = true;
                    p.Start();
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(5000))
                    {
                        try
                        {
                            p.Kill();
                        }
                        catch (Exception)
                        {
                        }

                        return false;
                    }

                    return p.ExitCode == 0;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string Which(string name)
        {
            try
            {
                using (var p = new Process())
                {
                    p.StartInfo.FileName = "/bin/sh";
                    p.StartInfo.Arguments = "-c \"command -v " + name + "\"";
                    p.StartInfo.UseShellExecute = false;
                    p.StartInfo.RedirectStandardOutput = true;
                    p.StartInfo.RedirectStandardError = true;
                    p.StartInfo.CreateNoWindow = true;
                    p.Start();
                    var output = p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(5000))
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

                    var path = (output ?? string.Empty).Trim();
                    return path.Length > 0 && File.Exists(path) ? path : null;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>把找到的路径写回 configurations/StashDB.json，设置页里就能看到。返回是否写成功。</summary>
        private static bool Persist(string path)
        {
            try
            {
                var file = Path.Combine(Plugin.PluginDir ?? ".", "configurations", "StashDB.json");
                if (!File.Exists(file))
                {
                    return false;
                }

                var cfg = Config.Load();
                if (string.Equals(cfg.FfmpegPath, path, StringComparison.Ordinal))
                {
                    return true;
                }

                cfg.FfmpegPath = path;
                Config.Save(cfg);

                var check = Config.Load();
                return string.Equals(check.FfmpegPath, path, StringComparison.Ordinal);
            }
            catch (Exception e)
            {
                Plugin.Error("写回 ffmpeg 路径失败: " + e.Message);
                return false;
            }
        }
    }
}
