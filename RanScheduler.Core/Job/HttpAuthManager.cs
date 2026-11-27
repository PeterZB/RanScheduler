using RanScheduler.Core.Db;
using RanScheduler.Core.Db.Tables;
using RanScheduler.Core.Log;
using RanScheduler.Core.Util;
using SqlSugar;
using System.Text;
using System.Text.Json;

namespace RanScheduler.Core.Job
{
    public class HttpAuthManager
    {
        private readonly ISqlSugarClient _db;

        public HttpAuthManager(ISqlSugarClient db)
        {
            _db = db;
        }

        public async Task<(string HeaderName, string HeaderValue)?> GetAuthHeaderAsync(long jobId)
        {
            var auth = await _db.Queryable<HttpJobAuthEntity>()
                .FirstAsync(x => x.JobId == jobId);

            if (auth == null) return null;

            return auth.AuthType switch
            {
                1 => await BuildBasicAuthAsync(auth),
                2 => await BuildBearerAuthAsync(auth),
                3 => BuildApiKeyAuth(auth),
                4 => await BuildOAuth2AuthAsync(auth),
                _ => null
            };
        }

        private async Task<(string, string)> BuildBasicAuthAsync(HttpJobAuthEntity auth)
        {
            var username = auth.BasicUsername ?? "";
            var password = SimpleEncryptor.Decrypt(auth.BasicPassword ?? "");
            var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
            return ("Authorization", $"Basic {credentials}");
        }

        private async Task<(string, string)> BuildBearerAuthAsync(HttpJobAuthEntity auth)
        {
            var token = SimpleEncryptor.Decrypt(auth.BearerToken ?? "");
            return ("Authorization", $"Bearer {token}");
        }

        private (string, string) BuildApiKeyAuth(HttpJobAuthEntity auth)
        {
            var value = SimpleEncryptor.Decrypt(auth.ApiKeyValue ?? "");
            return (auth.ApiKeyHeader ?? "X-API-Key", value);
        }

        private async Task<(string, string)> BuildOAuth2AuthAsync(HttpJobAuthEntity auth)
        {
            if (string.IsNullOrEmpty(auth.AccessToken) ||
                auth.TokenExpiresAt == null || 
                auth.TokenExpiresAt.Value <= DateTime.UtcNow.AddMinutes(1))
            {
                await RefreshOAuth2TokenAsync(auth);
            }

            var token = SimpleEncryptor.Decrypt(auth.AccessToken ?? "");
            return ("Authorization", $"Bearer {token}");
        }

        private async Task RefreshOAuth2TokenAsync(HttpJobAuthEntity auth)
        {
            try
            {
                var tokenUrl = auth.OAuth2TokenUrl;
                var clientId = auth.OAuth2ClientId;
                var clientSecret = SimpleEncryptor.Decrypt(auth.OAuth2ClientSecret ?? "");

                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

                var requestBody = new Dictionary<string, string>
                {
                    ["grant_type"] = auth.OAuth2GrantType ?? "client_credentials",
                    ["client_id"] = clientId ?? "",
                    ["client_secret"] = clientSecret
                };

                if (!string.IsNullOrEmpty(auth.OAuth2Scope))
                    requestBody["scope"] = auth.OAuth2Scope;

                var response = await client.PostAsync(tokenUrl, new FormUrlEncodedContent(requestBody));
                var responseBody = await response.Content.ReadAsStringAsync();

                if (!response.IsSuccessStatusCode)
                {
                    LoggerManager.LogSystem(LogLevel.Error,$"[System] OAuth2 token refresh failed: {responseBody}");
                    return;
                }

                var tokenData = JsonSerializer.Deserialize<OAuth2TokenResponse>(responseBody);
                if (tokenData?.access_token == null)
                {
                    LoggerManager.LogSystem(LogLevel.Error,"[System] OAuth2 response missing access_token");
                    return;
                }

                auth.AccessToken = SimpleEncryptor.Encrypt(tokenData.access_token);
                auth.TokenExpiresAt = DateTime.UtcNow.AddSeconds(tokenData.expires_in > 0 ? tokenData.expires_in : 3600);

                await _db.Updateable(auth)
                    .SetColumns(x => new HttpJobAuthEntity
                    {
                        AccessToken = auth.AccessToken,
                        TokenExpiresAt = auth.TokenExpiresAt
                    })
                    .Where(x => x.AuthId == auth.AuthId)
                    .ExecuteCommandAsync();

                LoggerManager.LogSystem(LogLevel.Information,$"[System] OAuth2 token refreshed for job {auth.JobId}, expires at {auth.TokenExpiresAt}");
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error,$"[System] Failed to refresh OAuth2 token for job {auth.JobId}", ex);
            }
        }

        private class OAuth2TokenResponse
        {
            public string access_token { get; set; } = "";
            public string token_type { get; set; } = "";
            public int expires_in { get; set; }
        }
    }
}