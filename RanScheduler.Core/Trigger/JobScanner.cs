using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Trigger
{
    using RanScheduler.Core.Log;
    using RanScheduler.Job;
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Reflection;

    public class MethodScanner
    {
        private static readonly Dictionary<string, List<MethodInfo>> _cache =
        new Dictionary<string, List<MethodInfo>>();

        /// <summary>
        /// 查找Job方法，并包装成Func委托
        /// </summary>
        public static List<Func<IJobExecuteContext, JobExecuteResult>> FindAndWrapJobMethods(
            string assemblyPath,
            Func<MethodInfo, bool> filter = null)
        {
            var delegates = new List<Func<IJobExecuteContext, JobExecuteResult>>();

            var methods = FindJobMethods(assemblyPath, true, filter);

            foreach (var method in methods)
            {
                // 尝试创建委托
                var del = CreateDelegateFromMethod(method);
                if (del != null)
                {
                    delegates.Add(del);
                }
            }

            return delegates;
        }
        /// <summary>
        /// 在程序集中查找所有返回JobExecuteResult，参数为IJobExecuteContext的方法
        /// </summary>
        /// <param name="assemblyPath">DLL路径</param>
        /// <param name="useCache">缓存</param>
        /// <returns>方法信息列表</returns>
        public static List<MethodInfo> FindJobMethods(string assemblyPath , bool useCache = true, Func<MethodInfo, bool> filter = null)
        {
            var methods = new List<MethodInfo>();
            try 
            {
                if (useCache && _cache.ContainsKey(assemblyPath))
                    return _cache[assemblyPath];
                var assembly = Assembly.LoadFrom(assemblyPath);

                // 并行扫描提高性能
                var types = assembly.GetTypes().AsParallel()
                    .Where(t => !t.IsAbstract && !t.IsInterface);

                foreach (var type in types)
                {
                    var typeMethods = type.GetMethods(BindingFlags.Public | BindingFlags.Static |BindingFlags.Instance)
                        .Where(m => m.ReturnType == typeof(JobExecuteResult) &&
                                    m.GetParameters().Length == 1 &&
                                    m.GetParameters()[0].ParameterType == typeof(IJobExecuteContext))
                        .ToList();
                    // 应用额外的过滤器
                    if (filter != null)
                    {
                        typeMethods = typeMethods.Where(filter).ToList();
                    }
                    methods.AddRange(typeMethods);
                }

                if (useCache)
                {
                    _cache[assemblyPath] = methods;
                }
                
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error,$"Load Assembly Error: {ex.Message}");
            }
            return methods;
        }
        /// <summary>
        /// 从方法创建委托
        /// </summary>
        private static Func<IJobExecuteContext, JobExecuteResult> CreateDelegateFromMethod(MethodInfo method)
        {
            try
            {
                if (method.IsStatic)
                {
                    // 静态方法
                    return (Func<IJobExecuteContext, JobExecuteResult>)
                        Delegate.CreateDelegate(typeof(Func<IJobExecuteContext, JobExecuteResult>), method);
                }
                else
                {
                    // 实例方法 - 需要创建实例
                    var instance = Activator.CreateInstance(method.DeclaringType);

                    return (Func<IJobExecuteContext, JobExecuteResult>)
                        Delegate.CreateDelegate(typeof(Func<IJobExecuteContext, JobExecuteResult>), instance, method);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"创建委托失败 ({method.DeclaringType?.Name}.{method.Name}): {ex.Message}");
                return null;
            }
        }
        /// <summary>
        /// 检查方法是否符合条件
        /// </summary>
        private static bool IsValidJobMethod(MethodInfo method)
        {
            // 检查返回类型
            if (method.ReturnType != typeof(JobExecuteResult))
                return false;

            // 检查参数
            var parameters = method.GetParameters();

            // 必须有且只有一个参数
            if (parameters.Length != 1)
                return false;

            // 参数类型必须是IJobExecuteContext
            if (parameters[0].ParameterType != typeof(IJobExecuteContext))
                return false;

            return true;
        }
    }
}
