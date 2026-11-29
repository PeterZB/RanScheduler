using RanScheduler.Job;
using RanScheduler.Core.Cluster.Storage;
using RanScheduler.Core.Log;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Job
{
    public class AssemblyJobExecutor
    {
        private static readonly Dictionary<string, Assembly> _assemblyCache =
            new Dictionary<string, Assembly>();

        private static readonly Dictionary<string, MethodInfo> _methodCache =
            new Dictionary<string, MethodInfo>();

        private static readonly object _lock = new object();

        /// <summary>
        /// 执行方法（带缓存）
        /// </summary>
        /// <param name="dllPath">程序集名，或 DLL 的绝对路径</param>
        /// <param name="methodName">方法全名（<c>Namespace.Type::Method</c>）</param>
        /// <param name="context">执行上下文</param>
        /// <param name="assemblyHash">钉选的版本（内容哈希）；留空表示跟随当前版本</param>
        /// <remarks>
        /// 缓存键里带文件身份（大小 + 写入时刻）：同一个路径上的文件被替换后，
        /// 只按路径取缓存会一直执行旧程序集，直到进程重启。
        /// </remarks>
        public static JobExecuteResult ExecuteMethodWithCache(
            string dllPath,
            string methodName,
            IJobExecuteContext context,
            string? assemblyHash = null)
        {
            var filePath = ResolveFilePath(dllPath, assemblyHash);
            string cacheKey = $"{filePath}|{methodName}|{FileIdentity(filePath)}";

            MethodInfo method = null;

            // 尝试从缓存获取
            lock (_lock)
            {
                if (_methodCache.ContainsKey(cacheKey))
                {
                    method = _methodCache[cacheKey];
                }
            }

            // 如果缓存中没有，查找并缓存
            if (method == null)
            {
                method = LoadAndCacheMethod(filePath, methodName, cacheKey);
            }

            // 执行方法
            return InvokeMethodWithErrorHandling(method, context);
        }

        /// <summary>
        /// 加载并缓存方法
        /// </summary>
        private static MethodInfo LoadAndCacheMethod(string filePath, string methodFullName, string cacheKey)
        {
            // 加载程序集
            Assembly assembly = LoadAssembly(filePath, cacheKey);

            // 解析方法全名 (Namespace.TypeName::MethodName)
            var (typeName, methodName) = ParseMethodFullName(methodFullName);

            // 查找方法
            MethodInfo method = FindMethodInAssembly(assembly, typeName, methodName);

            if (method == null)
            {
                throw new InvalidOperationException($"Method not found: {methodFullName}. Tried type: {typeName}, method: {methodName}");
            }

            // 缓存结果
            lock (_lock)
            {
                _methodCache[cacheKey] = method;
            }

            return method;
        }

        /// <summary>
        /// 解析方法全名 (Namespace.TypeName::MethodName)
        /// </summary>
        private static (string typeName, string methodName) ParseMethodFullName(string methodFullName)
        {
            if (string.IsNullOrEmpty(methodFullName))
            {
                throw new ArgumentException("Method full name cannot be empty");
            }

            // 尝试解析 :: 分隔的格式
            var parts = methodFullName.Split(new[] { "::" }, StringSplitOptions.None);
            if (parts.Length == 2)
            {
                return (parts[0].Trim(), parts[1].Trim());
            }

            // 尝试解析 . 分隔的最后一个部分（备选格式）
            var lastDotIndex = methodFullName.LastIndexOf('.');
            if (lastDotIndex > 0)
            {
                return (methodFullName.Substring(0, lastDotIndex), methodFullName.Substring(lastDotIndex + 1));
            }

            // 只有方法名，需要在所有类型中搜索
            return (null, methodFullName);
        }

        /// <summary>
        /// 在程序集中查找方法
        /// </summary>
        private static MethodInfo FindMethodInAssembly(Assembly assembly, string typeName, string methodName)
        {
            // 如果提供了类型名，直接查找该类型
            if (!string.IsNullOrEmpty(typeName))
            {
                var type = assembly.GetType(typeName);
                if (type != null)
                {
                    var method = FindMethodInType(type, methodName);
                    if (method != null)
                        return method;
                }

                // 如果没找到，尝试在所有类型中搜索（兼容旧格式）
                LoggerManager.LogSystem(LogLevel.Warning,$"[System] [AssemblyExecutor] Type {typeName} not found, searching all types for method {methodName}");
            }

            // 在所有类型中搜索方法
            foreach (Type type in assembly.GetTypes())
            {
                if (type.IsAbstract || type.IsInterface)
                    continue;

                var method = FindMethodInType(type, methodName);
                if (method != null)
                    return method;
            }

            return null;
        }

        /// <summary>
        /// 在类型中查找方法
        /// </summary>
        private static MethodInfo FindMethodInType(Type type, string methodName)
        {
            return type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                                   BindingFlags.Static | BindingFlags.Instance)
                .FirstOrDefault(m =>
                    m.Name.Equals(methodName, StringComparison.OrdinalIgnoreCase) &&
                    m.ReturnType == typeof(JobExecuteResult) &&
                    m.GetParameters().Length == 1 &&
                    m.GetParameters()[0].ParameterType == typeof(IJobExecuteContext));
        }
        /// <summary>
        /// 解析要加载的文件路径：绝对路径直接用，程序集名则到 dll-store 目录里找。
        /// </summary>
        /// <param name="dllPath">程序集名或 DLL 的绝对路径</param>
        /// <param name="assemblyHash">钉选的版本（内容哈希）；留空表示当前版本</param>
        /// <returns>磁盘上的文件路径</returns>
        /// <exception cref="FileNotFoundException">找不到程序集，或钉选的那个版本不在存储里</exception>
        private static string ResolveFilePath(string dllPath, string? assemblyHash)
        {
            if (Path.IsPathFullyQualified(dllPath) && File.Exists(dllPath))
            {
                return dllPath;
            }

            return FindInDllStore(dllPath, assemblyHash);
        }

        /// <summary>
        /// 文件身份：大小 + 最后写入时刻，用来把"同一个路径上的新文件"与旧缓存区分开。
        /// </summary>
        /// <remarks>
        /// 不用内容哈希：这条路径每次执行都会走到，为了一次缓存命中读整个文件不值得；
        /// 替换文件必然改变大小或写入时刻，两者合起来足够区分。
        /// </remarks>
        private static string FileIdentity(string filePath)
        {
            var file = new FileInfo(filePath);
            return $"{file.Length}:{file.LastWriteTimeUtc.Ticks}";
        }

        /// <summary>
        /// 加载程序集（带缓存）
        /// </summary>
        private static Assembly LoadAssembly(string filePath, string cacheKey)
        {
            lock (_lock)
            {
                if (!_assemblyCache.ContainsKey(cacheKey))
                {
                    LoggerManager.LogSystem(LogLevel.Information,$"[System] [AssemblyExecutor] Loading {filePath}");
                    _assemblyCache[cacheKey] = Assembly.LoadFile(filePath);
                }

                return _assemblyCache[cacheKey];
            }
        }

        /// <summary>
        /// 在 dll-store 目录里定位文件。
        /// </summary>
        /// <param name="assemblyName">程序集名</param>
        /// <param name="assemblyHash">钉选的版本；留空表示当前版本</param>
        /// <returns>文件路径</returns>
        /// <remarks>
        /// 钉选了版本时只认那个哈希对应的文件（存储按内容寻址命名）：目录里两个版本可能带着同一个程序集
        /// 标识（名字与版本号一致），按"最新写入"挑会挑错文件、静默执行另一个版本。挑"当前版本"只发生在
        /// 没有钉选时，规则与存储实现一致：按元数据里的程序集名与目录名匹配，都对不上时才退化成最新写入
        /// 的那一份（目录里通常还放着依赖 DLL）。
        /// </remarks>
        private static string FindInDllStore(string assemblyName, string? assemblyHash)
        {
            // 尝试从 dll-store/node1/{assemblyName}/ 目录查找
            var searchPaths = new[]
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "dll-store", "node1", assemblyName),
                Path.Combine(Directory.GetCurrentDirectory(), "dll-store", "node1", assemblyName),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "dll-store", assemblyName),
            };

            if (!string.IsNullOrWhiteSpace(assemblyHash))
            {
                foreach (var dir in searchPaths)
                {
                    // 存储里的文件名就是内容哈希
                    var pinned = Path.Combine(dir, $"{assemblyHash}.dll");
                    if (File.Exists(pinned))
                    {
                        return pinned;
                    }
                }

                throw new FileNotFoundException(
                    $"Assembly '{assemblyName}' has no version {assemblyHash} in dll-store. " +
                    $"Searched paths: {string.Join(", ", searchPaths)}");
            }

            foreach (var dir in searchPaths)
            {
                if (!Directory.Exists(dir))
                {
                    continue;
                }

                var dllFiles = Directory.GetFiles(dir, "*.dll");
                if (dllFiles.Length > 0)
                {
                    return PickCurrentFile(dllFiles, assemblyName);
                }
            }

            // 如果找不到，尝试从当前目录加载
            var localDll = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, $"{assemblyName}.dll");
            if (File.Exists(localDll))
            {
                LoggerManager.LogSystem(LogLevel.Information,$"[System] [AssemblyExecutor] Loading {assemblyName} from local directory: {localDll}");
                return localDll;
            }

            throw new FileNotFoundException(
                $"Cannot find assembly '{assemblyName}' in dll-store or local directory. Searched paths: {string.Join(", ", searchPaths)}");
        }

        /// <summary>
        /// 从目录里挑出属于该程序集的那一份文件。
        /// </summary>
        /// <param name="dllFiles">目录下的 DLL</param>
        /// <param name="assemblyName">程序集名</param>
        /// <returns>文件路径</returns>
        private static string PickCurrentFile(IEnumerable<string> dllFiles, string assemblyName)
        {
            FileInfo newest = null;
            FileInfo matched = null;

            foreach (var path in dllFiles)
            {
                var file = new FileInfo(path);
                if (newest == null || file.LastWriteTime > newest.LastWriteTime)
                {
                    newest = file;
                }

                var identity = DllAssemblyMetadata.ReadIdentity(path);
                if (identity != null && string.Equals(identity.Name, assemblyName, StringComparison.OrdinalIgnoreCase))
                {
                    if (matched == null || file.LastWriteTime > matched.LastWriteTime)
                    {
                        matched = file;
                    }
                }
            }

            return (matched ?? newest).FullName;
        }

        /// <summary>
        /// 执行方法（
        /// </summary>
        private static JobExecuteResult InvokeMethodWithErrorHandling(MethodInfo method, IJobExecuteContext context)
        {
            object instance = null;
            JobOutputCapture.CaptureScope? capture = null;

            try
            {
                // 创建实例（如果需要）
                if (!method.IsStatic)
                {
                    instance = CreateInstanceWithDependencies(method.DeclaringType);
                }

                // 只捕获插件方法体：目标加载/实例化阶段属于引擎日志，不应混进 Job 输出。
                capture = JobOutputCapture.Begin(context.JobId);

                // 调用方法
                return (JobExecuteResult)method.Invoke(instance, new object[] { context });
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                // 包装并重新抛出原始异常
                throw new JobExecutionException($"方法 {method.Name} 执行失败", ex.InnerException);
            }
            finally
            {
                DisposeInstance(instance);
                if (capture != null)
                {
                    capture.Dispose();
                    JobOutputCapture.LogCaptured(context.JobId, capture);
                }
            }
        }

        /// <summary>
        /// 创建实例（支持构造函数参数）
        /// </summary>
        private static object CreateInstanceWithDependencies(Type type)
        {
            // 查找最简单的构造函数
            var constructors = type.GetConstructors()
                .OrderBy(c => c.GetParameters().Length)
                .ToArray();

            if (constructors.Length == 0)
            {
                // 尝试无参构造函数
                return Activator.CreateInstance(type);
            }

            // 使用参数最少的构造函数
            var constructor = constructors[0];
            var parameters = constructor.GetParameters();
            object[] args = new object[parameters.Length];

            // 为参数提供默认值
            for (int i = 0; i < parameters.Length; i++)
            {
                args[i] = GetParameterDefaultValue(parameters[i]);
            }

            return constructor.Invoke(args);
        }

        /// <summary>
        /// 获取参数默认值
        /// </summary>
        private static object GetParameterDefaultValue(ParameterInfo parameter)
        {
            Type paramType = parameter.ParameterType;

            // 如果是简单类型，提供默认值
            if (paramType == typeof(string))
                return string.Empty;
            if (paramType == typeof(int))
                return 0;
            if (paramType == typeof(bool))
                return false;
            if (paramType == typeof(DateTime))
                return DateTime.MinValue;
            if (paramType.IsValueType)
                return Activator.CreateInstance(paramType);

            // 引用类型返回null
            return null;
        }

        /// <summary>
        /// 释放实例
        /// </summary>
        private static void DisposeInstance(object instance)
        {
            if (instance is IDisposable disposable)
            {
                try
                {
                    disposable.Dispose();
                }
                catch
                {
                    // 忽略释放时的异常
                }
            }
        }
    }

    public class JobExecutionException : Exception
    {
        public JobExecutionException(string message, Exception innerException)
            : base(message, innerException) { }
    }
}
