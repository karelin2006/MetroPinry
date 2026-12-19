using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using MetroPinry.Models;
using Newtonsoft.Json;

namespace MetroPinry.Services
{
    public partial class PinryApiService
    {
        private string GetBaseUrl()
        {
            string baseServer = (StorageService.ServerUrl ?? string.Empty).TrimEnd('/');
            if (baseServer.EndsWith("/api/v2", StringComparison.OrdinalIgnoreCase))
            {
                baseServer = baseServer.Substring(0, baseServer.Length - 7);
            }
            return baseServer;
        }

        private string NormalizeServerUrl(string serverUrl)
        {
            string safeServer = serverUrl.Trim().TrimEnd('/');
            if (!safeServer.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !safeServer.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                safeServer = "https://" + safeServer;
            }

            if (safeServer.EndsWith("/api/v2", StringComparison.OrdinalIgnoreCase))
            {
                safeServer = safeServer.Substring(0, safeServer.Length - 7);
            }

            return safeServer;
        }

        private void AttachAuthToken(HttpClient client)
        {
            client.DefaultRequestHeaders.Add("Accept", "application/json");
            if (!string.IsNullOrEmpty(StorageService.AuthToken))
            {
                client.DefaultRequestHeaders.Authorization =
                    new AuthenticationHeaderValue("Token", StorageService.AuthToken);
            }
        }

        private async Task<HttpResponseMessage> PostWithRedirectAsync(
            HttpClient client,
            CookieContainer cookieContainer,
            string url,
            string jsonBody,
            int maxRedirects = 5)
        {
            string currentUrl = url;
            for (int i = 0; i < maxRedirects; i++)
            {
                var currentUri = new Uri(currentUrl);
                string origin = currentUri.Scheme + "://" + currentUri.Authority;

                if (client.DefaultRequestHeaders.Contains("Origin"))
                    client.DefaultRequestHeaders.Remove("Origin");
                if (client.DefaultRequestHeaders.Contains("Referer"))
                    client.DefaultRequestHeaders.Remove("Referer");

                client.DefaultRequestHeaders.Add("Origin", origin);
                client.DefaultRequestHeaders.Add("Referer", origin + "/");

                var content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                var response = await client.PostAsync(currentUrl, content);

                int code = (int)response.StatusCode;
                if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308)
                {
                    if (response.Headers.Location != null)
                    {
                        var nextUri = response.Headers.Location.IsAbsoluteUri
                            ? response.Headers.Location
                            : new Uri(currentUri, response.Headers.Location);

                        // Копируем csrftoken на новый домен/схему (например, с http:// на https://)
                        var oldCookies = cookieContainer.GetCookies(currentUri);
                        foreach (Cookie c in oldCookies)
                        {
                            if (string.Equals(c.Name, "csrftoken", StringComparison.OrdinalIgnoreCase))
                            {
                                cookieContainer.Add(nextUri, new Cookie(c.Name, c.Value, "/", nextUri.Host));
                            }
                        }

                        response.Dispose();
                        currentUrl = nextUri.ToString();
                        continue;
                    }
                }

                return response;
            }

            throw new Exception("Слишком много перенаправлений (redirect) от сервера.");
        }

        // ==========================================
        // ПРОФИЛЬ ТЕКУЩЕГО ПОЛЬЗОВАТЕЛЯ
        // ==========================================

        public async Task<UserProfile> GetCurrentUserAsync()
        {
            try
            {
                using (var client = new HttpClient())
                {
                    AttachAuthToken(client);
                    string url = string.Format("{0}/api/v2/profile/users/?format=json&_nocache={1}", GetBaseUrl(), DateTime.Now.Ticks);

                    string json = await client.GetStringAsync(url);
                    if (string.IsNullOrWhiteSpace(json)) return null;

                    string trimmed = json.Trim();

                    if (trimmed.StartsWith("["))
                    {
                        var usersList = await Task.Run(() => JsonConvert.DeserializeObject<List<UserProfile>>(trimmed));
                        if (usersList != null && usersList.Count > 0)
                        {
                            return usersList[0];
                        }
                    }
                    else
                    {
                        return await Task.Run(() => JsonConvert.DeserializeObject<UserProfile>(trimmed));
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("USER PROFILE ERROR: " + ex.Message);
            }
            return null;
        }

        // ==========================================
        // ВХОД
        // ==========================================

        public async Task<UserProfile> LoginWithCredentialsAsync(string serverUrl, string username, string password)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(serverUrl)) return null;

                string safeServer = NormalizeServerUrl(serverUrl);
                string tokenUrl = safeServer + "/api/v2/profile/login/";
                var serverUri = new Uri(safeServer);

                var cookieContainer = new CookieContainer();
                var handler = new HttpClientHandler
                {
                    AllowAutoRedirect = false,
                    CookieContainer = cookieContainer,
                    UseCookies = true
                };

                using (var client = new HttpClient(handler))
                {
                    client.Timeout = TimeSpan.FromSeconds(60);
                    client.DefaultRequestHeaders.Add("Referer", safeServer + "/");
                    client.DefaultRequestHeaders.Add("Origin", safeServer);
                    client.DefaultRequestHeaders.Add("Accept", "application/json, text/plain, */*");

                    string csrfToken = null;
                    string[] warmupPaths = new string[] { "/admin/login/", "/api-auth/login/", "/api/v2/profile/login/", "/api/v2/profile/", "/" };

                    foreach (var path in warmupPaths)
                    {
                        try
                        {
                            var warmupResp = await client.GetAsync(safeServer + path);
                            var targetUri = serverUri;

                            // Если сервер отдал редирект на warmup — идём за ним (часто это http -> https)
                            int status = (int)warmupResp.StatusCode;
                            if ((status == 301 || status == 302 || status == 307 || status == 308) && warmupResp.Headers.Location != null)
                            {
                                var nextUri = warmupResp.Headers.Location.IsAbsoluteUri
                                    ? warmupResp.Headers.Location
                                    : new Uri(serverUri, warmupResp.Headers.Location);
                                targetUri = nextUri;
                                warmupResp = await client.GetAsync(nextUri);
                            }

                            var cookies = cookieContainer.GetCookies(targetUri);
                            foreach (Cookie c in cookies)
                            {
                                if (string.Equals(c.Name, "csrftoken", StringComparison.OrdinalIgnoreCase))
                                {
                                    csrfToken = c.Value;
                                    break;
                                }
                            }
                            if (!string.IsNullOrEmpty(csrfToken)) break;

                            IEnumerable<string> setCookies;
                            if (warmupResp.Headers.TryGetValues("Set-Cookie", out setCookies))
                            {
                                foreach (var header in setCookies)
                                {
                                    var match = System.Text.RegularExpressions.Regex.Match(header, @"csrftoken=([a-zA-Z0-9]+)");
                                    if (match.Success)
                                    {
                                        csrfToken = match.Groups[1].Value;
                                        cookieContainer.Add(targetUri, new Cookie("csrftoken", csrfToken, "/", targetUri.Host));
                                        break;
                                    }
                                }
                            }
                            if (!string.IsNullOrEmpty(csrfToken)) break;
                        }
                        catch { }
                    }

                    if (string.IsNullOrEmpty(csrfToken))
                    {
                        csrfToken = Guid.NewGuid().ToString("N");
                        cookieContainer.Add(serverUri, new Cookie("csrftoken", csrfToken, "/", serverUri.Host));
                    }

                    client.DefaultRequestHeaders.Add("X-CSRFToken", csrfToken);

                    var payload = new { username = username, password = password };
                    string jsonBody = JsonConvert.SerializeObject(payload);

                    var response = await PostWithRedirectAsync(client, cookieContainer, tokenUrl, jsonBody);
                    string responseBody = await response.Content.ReadAsStringAsync();

                    // Сохраняем финальный URL (если был редирект с http:// на https://)
                    if (response.RequestMessage != null && response.RequestMessage.RequestUri != null)
                    {
                        var finalUri = response.RequestMessage.RequestUri;
                        safeServer = finalUri.Scheme + "://" + finalUri.Authority;
                    }

                    if (response.IsSuccessStatusCode)
                    {
                        var tokenData = await Task.Run(() => JsonConvert.DeserializeObject<TokenResponse>(responseBody));
                        string token = tokenData != null ? tokenData.GetToken() : null;

                        if (!string.IsNullOrEmpty(token))
                        {
                            StorageService.AuthToken = token;
                            StorageService.ServerUrl = safeServer;

                            var profile = await GetCurrentUserAsync();
                            if (profile != null)
                            {
                                profile.Token = token;
                                return profile;
                            }

                            return new UserProfile
                            {
                                Username = username,
                                Token = token
                            };
                        }
                    }
                    else
                    {
                        string userMessage = "Неверное имя пользователя или пароль.";
                        try
                        {
                            var dict = JsonConvert.DeserializeObject<Dictionary<string, object>>(responseBody);
                            if (dict != null)
                            {
                                if (dict.ContainsKey("password")) userMessage = dict["password"].ToString();
                                else if (dict.ContainsKey("detail")) userMessage = dict["detail"].ToString();
                                else if (dict.ContainsKey("non_field_errors")) userMessage = dict["non_field_errors"].ToString();
                            }
                        }
                        catch
                        {
                            if (response.StatusCode == HttpStatusCode.Forbidden)
                            {
                                userMessage = "Ошибка 403: сервер отклонил CSRF токен.";
                            }
                            else if (response.StatusCode != HttpStatusCode.BadRequest &&
                                     response.StatusCode != HttpStatusCode.Unauthorized)
                            {
                                userMessage = string.Format("Ошибка сервера ({0}). Проверьте адрес и настройки SSL.", (int)response.StatusCode);
                            }
                        }

                        throw new Exception(userMessage);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("LOGIN EXCEPTION: " + ex.Message);
                throw;
            }

            return null;
        }

        // ==========================================
        // РЕГИСТРАЦИЯ С CSRF-ЗАЩИТОЙ
        // ==========================================

        public async Task<bool> RegisterWithCredentialsAsync(string serverUrl, string username, string email, string password, string passwordRepeat)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(serverUrl)) return false;

                string safeServer = NormalizeServerUrl(serverUrl);
                string regUrl = safeServer + "/api/v2/profile/users/";
                var serverUri = new Uri(safeServer);

                var cookieContainer = new CookieContainer();
                var handler = new HttpClientHandler
                {
                    AllowAutoRedirect = false,
                    CookieContainer = cookieContainer,
                    UseCookies = true
                };

                using (var client = new HttpClient(handler))
                {
                    client.Timeout = TimeSpan.FromSeconds(20);
                    client.DefaultRequestHeaders.Add("Referer", safeServer + "/");
                    client.DefaultRequestHeaders.Add("Origin", safeServer);
                    client.DefaultRequestHeaders.Add("Accept", "application/json, text/plain, */*");

                    string csrfToken = null;
                    string[] warmupPaths = new string[] { "/admin/login/", "/api-auth/login/", "/api/v2/profile/login/", "/api/v2/profile/", "/" };

                    foreach (var path in warmupPaths)
                    {
                        try
                        {
                            var warmupResp = await client.GetAsync(safeServer + path);
                            var targetUri = serverUri;

                            int status = (int)warmupResp.StatusCode;
                            if ((status == 301 || status == 302 || status == 307 || status == 308) && warmupResp.Headers.Location != null)
                            {
                                var nextUri = warmupResp.Headers.Location.IsAbsoluteUri
                                    ? warmupResp.Headers.Location
                                    : new Uri(serverUri, warmupResp.Headers.Location);
                                targetUri = nextUri;
                                warmupResp = await client.GetAsync(nextUri);
                            }

                            var cookies = cookieContainer.GetCookies(targetUri);
                            foreach (Cookie c in cookies)
                            {
                                if (string.Equals(c.Name, "csrftoken", StringComparison.OrdinalIgnoreCase))
                                {
                                    csrfToken = c.Value;
                                    break;
                                }
                            }
                            if (!string.IsNullOrEmpty(csrfToken)) break;
                        }
                        catch { }
                    }

                    if (string.IsNullOrEmpty(csrfToken))
                    {
                        csrfToken = Guid.NewGuid().ToString("N");
                        cookieContainer.Add(serverUri, new Cookie("csrftoken", csrfToken, "/", serverUri.Host));
                    }

                    client.DefaultRequestHeaders.Add("X-CSRFToken", csrfToken);

                    var payload = new
                    {
                        username = username,
                        email = email,
                        password = password,
                        password_repeat = passwordRepeat
                    };

                    string jsonBody = JsonConvert.SerializeObject(payload);
                    var response = await PostWithRedirectAsync(client, cookieContainer, regUrl, jsonBody);
                    string responseBody = await response.Content.ReadAsStringAsync();

                    if (response.IsSuccessStatusCode)
                    {
                        return true;
                    }
                    else
                    {
                        string msg = "Ошибка регистрации на сервере.";
                        try
                        {
                            var dict = JsonConvert.DeserializeObject<Dictionary<string, object>>(responseBody);
                            if (dict != null)
                            {
                                var sb = new StringBuilder();
                                foreach (var kvp in dict)
                                {
                                    sb.AppendLine(string.Format("{0}: {1}", kvp.Key, kvp.Value));
                                }
                                if (sb.Length > 0) msg = sb.ToString().Trim();
                            }
                        }
                        catch { }
                        throw new Exception(msg);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("REGISTRATION EXCEPTION: " + ex.Message);
                throw;
            }
        }

        private class TokenResponse
        {
            [JsonProperty("token")]
            public string Token { get; set; }

            [JsonProperty("key")]
            public string Key { get; set; }

            [JsonProperty("auth_token")]
            public string AuthToken { get; set; }

            public string GetToken()
            {
                return Token ?? Key ?? AuthToken;
            }
        }

        public async Task<PinResponse> GetUserPinsAsync(string username, int limit = 20, int offset = 0)
        {
            try
            {
                using (var client = new HttpClient())
                {
                    AttachAuthToken(client);

                    string url = string.Format(
                        "{0}/api/v2/pins/?format=json&ordering=-id&limit={1}&offset={2}&submitter__username={3}&_nocache={4}",
                        GetBaseUrl(), limit, offset, Uri.EscapeDataString(username), DateTime.Now.Ticks);

                    string json = await client.GetStringAsync(url);
                    return await Task.Run(() => JsonConvert.DeserializeObject<PinResponse>(json));
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("GET USER PINS ERROR: " + ex.Message);
                return new PinResponse { Results = new List<Pin>() };
            }
        }

        public async Task<PinResponse> SearchPinsAsync(string query, int limit = 20, int offset = 0)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return new PinResponse { Results = new List<Pin>() };
            }

            try
            {
                using (var client = new HttpClient())
                {
                    AttachAuthToken(client);

                    string cleanQuery = query.Trim().TrimStart('#');
                    string url = string.Format(
                        "{0}/api/v2/pins/?format=json&ordering=-id&limit={1}&offset={2}&search={3}&_nocache={4}",
                        GetBaseUrl(), limit, offset, Uri.EscapeDataString(cleanQuery), DateTime.Now.Ticks);

                    System.Diagnostics.Debug.WriteLine("SEARCHING PINS: " + url);
                    string json = await client.GetStringAsync(url);
                    return await Task.Run(() => JsonConvert.DeserializeObject<PinResponse>(json));
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("SEARCH PINS ERROR: " + ex.Message);
                return new PinResponse { Results = new List<Pin>() };
            }
        }


        public async Task<PinResponse> GetPinsBatchAsync(int limit = 100, int offset = 0)
        {
            try
            {
                using (var client = new HttpClient())
                {
                    AttachAuthToken(client);
                    string url = string.Format(
                        "{0}/api/v2/pins/?format=json&ordering=-id&limit={1}&offset={2}&_nocache={3}",
                        GetBaseUrl(), limit, offset, DateTime.Now.Ticks);

                    string json = await client.GetStringAsync(url);
                    return await Task.Run(() => JsonConvert.DeserializeObject<PinResponse>(json));
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("BATCH PINS ERROR: " + ex.Message);
                return null;
            }
        }


        public class ImageUploadResponse
        {
            [JsonProperty("url")]
            public string Url { get; set; }
        }
    }
}
