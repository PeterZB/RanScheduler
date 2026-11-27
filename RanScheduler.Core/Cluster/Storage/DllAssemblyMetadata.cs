using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace RanScheduler.Core.Cluster.Storage
{
    /// <summary>
    /// 只读程序集元数据：识别程序集身份，并列出其中符合执行入口签名的方法。
    /// </summary>
    /// <remarks>
    /// 全程不加载程序集（<c>Assembly.LoadFrom</c>）：存储里的文件来自运维上传，
    /// 只需要程序集名、类型名、方法名与签名时不该把代码加载进进程。
    /// 存储实现、WebAPI 的入口清单与上传校验共用这一处。
    /// </remarks>
    public static class DllAssemblyMetadata
    {
        /// <summary>执行入口的返回类型。</summary>
        public const string JobResultType = "RanScheduler.Job.JobExecuteResult";

        /// <summary>执行入口的唯一参数类型。</summary>
        public const string JobContextType = "RanScheduler.Job.IJobExecuteContext";

        /// <summary>程序集身份。</summary>
        /// <param name="Name">程序集名</param>
        /// <param name="Version">程序集版本</param>
        public sealed record Identity(string Name, string Version);

        /// <summary>一个可执行入口。</summary>
        /// <param name="TypeName">类型全名</param>
        /// <param name="MethodName">方法名</param>
        public sealed record Entry(string TypeName, string MethodName);

        /// <summary>
        /// 读程序集身份。
        /// </summary>
        /// <param name="path">DLL 路径</param>
        /// <returns>身份；不是托管程序集时为 null</returns>
        public static Identity ReadIdentity(string path)
        {
            try
            {
                using var stream = File.OpenRead(path);
                using var peReader = new PEReader(stream);
                if (!peReader.HasMetadata)
                {
                    return null;
                }

                var reader = peReader.GetMetadataReader();
                var definition = reader.GetAssemblyDefinition();
                return new Identity(reader.GetString(definition.Name), definition.Version.ToString());
            }
            catch (Exception ex) when (ex is BadImageFormatException or IOException)
            {
                return null;
            }
        }

        /// <summary>
        /// 列出程序集里符合入口签名的公开类型与方法。
        /// </summary>
        /// <param name="path">DLL 路径</param>
        /// <returns>入口清单；读不了时为空</returns>
        public static IReadOnlyList<Entry> ReadJobEntries(string path)
        {
            var entries = new List<Entry>();

            try
            {
                using var stream = File.OpenRead(path);
                using var peReader = new PEReader(stream);
                if (!peReader.HasMetadata)
                {
                    return entries;
                }

                var reader = peReader.GetMetadataReader();
                var provider = new TypeNameProvider();

                foreach (var typeHandle in reader.TypeDefinitions)
                {
                    var type = reader.GetTypeDefinition(typeHandle);
                    var typeName = reader.GetString(type.Name);
                    var typeNamespace = reader.GetString(type.Namespace);

                    // 编译器生成类型（<PrivateImplementationDetails> 之类）不是任务入口
                    if (typeName.StartsWith('<') || typeNamespace.StartsWith('<'))
                    {
                        continue;
                    }

                    if ((type.Attributes & TypeAttributes.VisibilityMask) != TypeAttributes.Public)
                    {
                        continue;
                    }

                    var fullTypeName = string.IsNullOrEmpty(typeNamespace) ? typeName : $"{typeNamespace}.{typeName}";

                    foreach (var methodHandle in type.GetMethods())
                    {
                        var method = reader.GetMethodDefinition(methodHandle);
                        if ((method.Attributes & MethodAttributes.Public) == 0)
                        {
                            continue;
                        }

                        var signature = method.DecodeSignature(provider, genericContext: null);
                        if (IsJobEntry(signature))
                        {
                            entries.Add(new Entry(fullTypeName, reader.GetString(method.Name)));
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is BadImageFormatException or IOException or InvalidOperationException)
            {
                // 非托管 DLL、或读到一半被替换的文件：调用方按"没有入口"处理
                return entries;
            }

            return entries;
        }

        /// <summary>
        /// 方法签名是否符合入口要求：<c>JobExecuteResult M(IJobExecuteContext)</c>。
        /// </summary>
        private static bool IsJobEntry(MethodSignature<string> signature)
        {
            return signature.ReturnType == JobResultType
                && signature.ParameterTypes.Length == 1
                && signature.ParameterTypes[0] == JobContextType;
        }

        /// <summary>
        /// 把签名里的类型解码成全名字符串，只用于与入口要求的两个类型比较。
        /// </summary>
        private sealed class TypeNameProvider : ISignatureTypeProvider<string, object?>
        {
            public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();

            public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
            {
                var type = reader.GetTypeDefinition(handle);
                var name = reader.GetString(type.Name);
                var ns = reader.GetString(type.Namespace);
                return string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
            }

            public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
            {
                var type = reader.GetTypeReference(handle);
                var name = reader.GetString(type.Name);
                var ns = reader.GetString(type.Namespace);
                return string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
            }

            public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) => "?";

            public string GetSZArrayType(string elementType) => elementType + "[]";

            public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[]";

            public string GetByReferenceType(string elementType) => elementType + "&";

            public string GetPointerType(string elementType) => elementType + "*";

            public string GetGenericInstantiation(string genericType, System.Collections.Immutable.ImmutableArray<string> typeArguments) =>
                $"{genericType}<{string.Join(",", typeArguments)}>";

            public string GetGenericMethodParameter(object? genericContext, int index) => $"!!{index}";

            public string GetGenericTypeParameter(object? genericContext, int index) => $"!{index}";

            public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";

            public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;

            public string GetPinnedType(string elementType) => elementType;
        }
    }
}
