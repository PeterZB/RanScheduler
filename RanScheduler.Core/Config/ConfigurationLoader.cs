using RanScheduler.Core.Config.Validation;
using RanScheduler.Core.Log;
using System;
using System.IO;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace RanScheduler.Core.Config
{
    /// <summary>
    /// 配置加载器（带验证）
    /// </summary>
    public static class ConfigurationLoader
    {
        private static readonly IDeserializer _deserializer;
        private static readonly IConfigValidator _validator;

        static ConfigurationLoader()
        {
            _deserializer = new DeserializerBuilder()
                .WithNamingConvention(UnderscoredNamingConvention.Instance)  // 使用下划线命名约定匹配 YAML
                .Build();

            _validator = new ConfigValidator();
        }

        /// <summary>
        /// 加载并验证配置文件
        /// </summary>
        /// <param name="filePath">配置文件路径</param>
        /// <param name="validate">是否进行验证</param>
        /// <returns>配置对象</returns>
        /// <exception cref="ConfigurationException">配置验证失败时抛出</exception>
        public static AppConfig LoadConfiguration(string filePath, bool validate = true)
        {
            return LoadConfiguration<AppConfig>(filePath, validate);
        }

        /// <summary>
        /// 加载并验证配置文件（泛型版本）
        /// </summary>
        /// <typeparam name="T">配置类型</typeparam>
        /// <param name="filePath">配置文件路径</param>
        /// <param name="validate">是否进行验证</param>
        /// <returns>配置对象</returns>
        /// <exception cref="ConfigurationException">配置验证失败时抛出</exception>
        public static T LoadConfiguration<T>(string filePath, bool validate = true) where T : class
        {
            LoggerManager.LogSystem(LogLevel.Information,$"[System] Loading configuration from: {filePath}");

            // 检查文件是否存在
            if (!File.Exists(filePath))
            {
                throw new ConfigurationException($"Configuration file not found: {Path.GetFullPath(filePath)}");
            }

            // 读取文件内容
            string yamlContent;
            try
            {
                yamlContent = File.ReadAllText(filePath);
            }
            catch (Exception ex)
            {
                throw new ConfigurationException($"Failed to read configuration file: {ex.Message}", ex);
            }

            // 反序列化配置
            T config;
            try
            {
                config = _deserializer.Deserialize<T>(yamlContent);
            }
            catch (Exception ex)
            {
                throw new ConfigurationException($"Failed to parse configuration file. Please check YAML syntax: {ex.Message}", ex);
            }

            // 验证配置（只对 AppConfig 类型进行验证）
            if (validate && config is AppConfig appConfig)
            {
                var validationResult = _validator.Validate(appConfig);
                
                // 打印警告
                validationResult.PrintWarnings();

                // 如果有错误，打印并抛出异常
                if (!validationResult.IsValid)
                {
                    validationResult.PrintErrors();
                    throw new ConfigurationException("Configuration validation failed. Please fix the errors above.");
                }
            }

            LoggerManager.LogSystem(LogLevel.Information,"[System] Configuration loaded and validated successfully");
            return config;
        }

        /// <summary>
        /// 尝试加载配置，失败时返回 null 而不是抛出异常
        /// </summary>
        public static AppConfig TryLoadConfiguration(string filePath, out string errorMessage)
        {
            errorMessage = null;
            try
            {
                return LoadConfiguration(filePath);
            }
            catch (ConfigurationException ex)
            {
                errorMessage = ex.Message;
                return null;
            }
        }

        /// <summary>
        /// 验证现有配置对象
        /// </summary>
        public static ConfigValidationResult ValidateConfiguration(AppConfig config)
        {
            return _validator.Validate(config);
        }
    }

    /// <summary>
    /// 配置异常
    /// </summary>
    public class ConfigurationException : Exception
    {
        public ConfigurationException(string message) : base(message) { }
        public ConfigurationException(string message, Exception innerException) : base(message, innerException) { }
    }
}
