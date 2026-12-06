using System;
using System.IO;
using System.Reflection;
using System.Threading;

namespace System.Runtime.CompilerServices
{
    /// <summary>netstandard2.1 没有这个特性，自己声明一份让编译器识别 ModuleInitializer。</summary>
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    internal sealed class ModuleInitializerAttribute : Attribute
    {
    }
}

namespace StashDb
{
    /// <summary>
    /// 把 Newtonsoft.Json 直接打进插件程序集。
    /// 这样只装 StashDb.dll 也能跑，不再依赖用户把 Newtonsoft.Json.dll 放到正确目录；
    /// 万一放错了位置，也还有内嵌这份兜底。
    /// </summary>
    internal static class DependencyLoader
    {
        private const string NewtonsoftResource = "StashDb.Resources.Deps.Newtonsoft.Json.dll";
        private static int _registered;

        [System.Runtime.CompilerServices.ModuleInitializer]
        internal static void Init()
        {
            Register();
        }

        internal static void Register()
        {
            if (Interlocked.Exchange(ref _registered, 1) == 1)
            {
                return;
            }

            AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        }

        private static Assembly Resolve(object sender, ResolveEventArgs args)
        {
            string simpleName;
            try
            {
                simpleName = new AssemblyName(args.Name).Name;
            }
            catch (Exception)
            {
                return null;
            }

            if (!string.Equals(simpleName, "Newtonsoft.Json", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            // 1) 插件目录里放了外部 DLL 的话先用它（兼容旧装法）
            try
            {
                var dir = Plugin.PluginDir;
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    var dll = Path.Combine(dir, "Newtonsoft.Json.dll");
                    if (File.Exists(dll))
                    {
                        return Assembly.LoadFrom(dll);
                    }
                }
            }
            catch (Exception)
            {
                // 忽略，继续用内嵌的
            }

            // 2) 内嵌资源兜底
            try
            {
                var assembly = typeof(DependencyLoader).Assembly;
                using (var stream = assembly.GetManifestResourceStream(NewtonsoftResource))
                {
                    if (stream == null)
                    {
                        return null;
                    }

                    var buffer = new byte[stream.Length];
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

                    return Assembly.Load(buffer);
                }
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
