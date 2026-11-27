using SqlSugar;

namespace RanScheduler.Core.Db.Tables;

/// <summary>
/// HTTP 任务的请求配置。
/// </summary>
/// <remarks>
/// 可空属性必须显式标注 <c>IsNullable</c>：SqlSugar 对引用类型与可空值类型默认生成 NOT NULL，
/// 与"可选字段"的语义相反，会让新建的表拒绝任何省略可选字段的插入。
/// </remarks>
[SugarTable("http_job_configs")]
public class HttpJobConfigEntity
{
    [SugarColumn(IsPrimaryKey = true, IsIdentity = true, ColumnName = "config_id")]
    public long ConfigId { get; set; }

    [SugarColumn(ColumnName = "job_id")]
    public long JobId { get; set; }

    [SugarColumn(ColumnName = "url")]
    public string Url { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "method")]
    public string Method { get; set; } = "GET";

    [SugarColumn(ColumnName = "headers", IsNullable = true)]
    public string? Headers { get; set; }

    [SugarColumn(ColumnName = "body_template", IsNullable = true)]
    public string? BodyTemplate { get; set; }

    [SugarColumn(ColumnName = "timeout_seconds")]
    public int TimeoutSeconds { get; set; } = 30;
}

/// <summary>
/// HTTP 任务的认证配置，按 <c>auth_type</c> 只使用其中一组字段。
/// </summary>
/// <remarks>
/// 同 <see cref="HttpJobConfigEntity"/>：未使用的那几组字段必然为空，列必须可空。
/// </remarks>
[SugarTable("http_job_auths")]
public class HttpJobAuthEntity
{
    [SugarColumn(IsPrimaryKey = true, IsIdentity = true, ColumnName = "auth_id")]
    public long AuthId { get; set; }

    [SugarColumn(ColumnName = "job_id")]
    public long JobId { get; set; }

    [SugarColumn(ColumnName = "auth_type")]
    public int AuthType { get; set; } = 0;

    [SugarColumn(ColumnName = "basic_username", IsNullable = true)]
    public string? BasicUsername { get; set; }

    [SugarColumn(ColumnName = "basic_password", IsNullable = true)]
    public string? BasicPassword { get; set; }

    [SugarColumn(ColumnName = "bearer_token", IsNullable = true)]
    public string? BearerToken { get; set; }

    [SugarColumn(ColumnName = "api_key_header", IsNullable = true)]
    public string? ApiKeyHeader { get; set; }

    [SugarColumn(ColumnName = "api_key_value", IsNullable = true)]
    public string? ApiKeyValue { get; set; }

    [SugarColumn(ColumnName = "oauth2_token_url", IsNullable = true)]
    public string? OAuth2TokenUrl { get; set; }

    [SugarColumn(ColumnName = "oauth2_refresh_url", IsNullable = true)]
    public string? OAuth2RefreshUrl { get; set; }

    [SugarColumn(ColumnName = "oauth2_client_id", IsNullable = true)]
    public string? OAuth2ClientId { get; set; }

    [SugarColumn(ColumnName = "oauth2_client_secret", IsNullable = true)]
    public string? OAuth2ClientSecret { get; set; }

    [SugarColumn(ColumnName = "oauth2_scope", IsNullable = true)]
    public string? OAuth2Scope { get; set; }

    [SugarColumn(ColumnName = "oauth2_grant_type", IsNullable = true)]
    public string? OAuth2GrantType { get; set; } = "client_credentials";

    [SugarColumn(ColumnName = "access_token", IsNullable = true)]
    public string? AccessToken { get; set; }

    [SugarColumn(ColumnName = "token_expires_at", IsNullable = true)]
    public DateTime? TokenExpiresAt { get; set; }
}
