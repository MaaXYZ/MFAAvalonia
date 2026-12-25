using MailKit.Net.Smtp;
using MailKit.Security;
using MFAAvalonia.Extensions;
using MFAAvalonia.ViewModels.UsersControls.Settings;
using MFAAvalonia.Helper;
using MimeKit;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MFAAvalonia.Helper;

public static partial class ExternalNotificationHelper
{
    #region 微信公众号通知

    public static class WxPusher
    {
        // 普通推送API地址
        private const string NormalApiUrl = "https://wxpusher.zjiecode.com/api/send/message";
        // 极简推送API地址
        private const string SimpleApiUrl = "https://wxpusher.zjiecode.com/api/send/message/simple-push";

        public async static Task<bool> SendAsync(string appToken, string uid, string info, CancellationToken cancellationToken = default)
        {
            try
            {
                using var client = VersionChecker.CreateHttpClientWithProxy();
                StringContent content;

                if (!string.IsNullOrWhiteSpace(appToken))
                {
                    // 普通推送：使用appToken和uid
                    var normalPayload = new
                    {
                        appToken,
                        content = info,
                        contentType = 1, // 默认文字类型
                        uids = new[]
                        {
                            uid
                        }
                    };
                    content = new StringContent(JsonConvert.SerializeObject(normalPayload), Encoding.UTF8, "application/json");
                    var response = await client.PostAsync(NormalApiUrl, content, cancellationToken);
                    return response.IsSuccessStatusCode;
                }
                else
                {
                    // 极简推送：appToken为空时，uid作为SPT处理
                    if (string.IsNullOrWhiteSpace(uid))
                    {
                        LoggerHelper.Error("极简推送模式下，SPT（uid参数）不能为空");
                        return false;
                    }

                    var simplePayload = new
                    {
                        content = info,
                        contentType = 1, // 默认文字类型
                        summary = info.Substring(0, Math.Min(info.Length, 20)), // 摘要取前20字
                        spt = uid // uid作为SPT传入
                    };
                    content = new StringContent(JsonConvert.SerializeObject(simplePayload), Encoding.UTF8, "application/json");
                    var response = await client.PostAsync(SimpleApiUrl, content, cancellationToken);

                    // 可选：解析响应确认推送结果（按接口文档调整）
                    if (response.IsSuccessStatusCode)
                    {
                        var result = JsonConvert.DeserializeObject<dynamic>(await response.Content.ReadAsStringAsync(cancellationToken));
                        return result?.success ?? true;
                    }
                    else
                    {
                        LoggerHelper.Error($"极简推送失败，状态码：{response.StatusCode}，响应：{await response.Content.ReadAsStringAsync(cancellationToken)}");
                        return false;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                LoggerHelper.Warning("微信推送已取消");
                return false;
            }
            catch (Exception ex)
            {
                LoggerHelper.Error($"推送异常：{ex.Message}", ex);
                return false;
            }
        }
    }

    #endregion

    #region Telegram通知

    public static class Telegram
    {
        public async static Task<bool> SendAsync(string botToken, string chatId, string info, CancellationToken cancellationToken = default)
        {
            var message = WebUtility.UrlEncode(info);
            var apiUrl = $"https://api.telegram.org/bot{botToken}/sendMessage?chat_id={chatId}&text={message}";

            try
            {
                using var client = VersionChecker.CreateHttpClientWithProxy();
                var response = await client.GetAsync(apiUrl, cancellationToken);
                return response.IsSuccessStatusCode;
            }
            catch (OperationCanceledException)
            {
                LoggerHelper.Warning("电报通知已取消");
                return false;
            }
        }
    }

    #endregion

    #region Discord通知

    public static class Discord
    {
        public async static Task<bool> SendAsync(
            string channelId,
            string botToken,
            string info,
            CancellationToken cancellationToken = default)
        {
            const string apiUrl = "https://discord.com/api/v10/channels/{0}/messages";

            try
            {
                using var client = VersionChecker.CreateHttpClientWithProxy();
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bot", botToken);

                var payload = new
                {
                    content = info,
                    allowed_mentions = new
                    {
                        parse = new[]
                        {
                            "users"
                        }
                    }
                };

                var response = await client.PostAsync(
                    string.Format(apiUrl, channelId),
                    new StringContent(JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json"),
                    cancellationToken
                );

                if (response.IsSuccessStatusCode)
                {
                    LoggerHelper.Info("Discord消息发送成功");
                    return true;
                }

                var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
                LoggerHelper.Error($"Discord消息发送失败: {errorContent}");
                return false;
            }
            catch (OperationCanceledException)
            {
                LoggerHelper.Warning("Discord消息发送已取消");
                return false;
            }
            catch (Exception ex)
            {
                LoggerHelper.Error($"Discord通信异常: {ex.Message}");
                return false;
            }
        }
    }

    #endregion

    #region OneBot通知

    public static class OneBot
    {
        public async static Task<bool> SendAsync(
            string serverUrl,
            string apiKey,
            string userQq,
            string info,
            CancellationToken cancellationToken = default)
        {
            var apiEndpoint = $"{serverUrl}/send_msg";

            try
            {

                var content = new Dictionary<string, string>
                {
                    ["message"] = info,
                    ["user_id"] = userQq
                };

                var request = new HttpRequestMessage(HttpMethod.Post, apiEndpoint)
                {
                    Content = new StringContent(JsonConvert.SerializeObject(content), Encoding.UTF8, "application/json")
                };

                request.Headers.Add("Authorization", $"Bearer {apiKey}");

                using var client = VersionChecker.CreateHttpClientWithProxy();
                var response = await client.SendAsync(request, cancellationToken);
                var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

                if (response.IsSuccessStatusCode && responseBody.Contains("\"status\":ok"))
                {
                    LoggerHelper.Info("OneBot消息发送成功");
                    return true;
                }

                LoggerHelper.Error($"OneBot发送失败: {responseBody}");
                return false;
            }
            catch (OperationCanceledException)
            {
                LoggerHelper.Warning("OneBot消息发送已取消");
                return false;
            }
            catch (Exception ex)
            {
                LoggerHelper.Error($"OneBot通信异常: {ex.Message}");
                return false;
            }
        }
    }

    #endregion

    #region QMsg酱通知

    public static class QMsg
    {
        public async static Task<bool> SendAsync(
            string serverUrl,
            string apiKey,
            string userQq,
            string botQq = "",
            string info = "",
            CancellationToken cancellationToken = default)
        {
            var apiEndpoint = $"{serverUrl}/send/{apiKey}";

            try
            {
                using var client = VersionChecker.CreateHttpClientWithProxy();
                var parameters = new Dictionary<string, string>
                {
                    ["msg"] = info,
                    ["qq"] = userQq
                };

                if (!string.IsNullOrEmpty(botQq))
                    parameters["bot"] = botQq;

                var content = new FormUrlEncodedContent(parameters);

                var response = await client.PostAsync(apiEndpoint, content, cancellationToken);
                var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

                if (response.IsSuccessStatusCode && responseBody.Contains("\"success\":true"))
                {
                    LoggerHelper.Info("QMsg消息发送成功");
                    return true;
                }

                LoggerHelper.Error($"QMsg发送失败: {responseBody}");
                return false;
            }
            catch (OperationCanceledException)
            {
                LoggerHelper.Warning("QMsg消息发送已取消");
                return false;
            }
            catch (Exception ex)
            {
                LoggerHelper.Error($"QMsg通信异常: {ex.Message}");
                return false;
            }
        }
    }

    #endregion

    #region ServerChan通知

    public static class ServerChan
    {
        public async static Task<bool> SendAsync(string sendKey, string info, CancellationToken cancellationToken = default)
        {
            try
            {
                string url;

                // 判断 sendkey 是否以 "sctp" 开头并提取数字部分
                if (sendKey.StartsWith("sctp"))
                {
                    var match = System.Text.RegularExpressions.Regex.Match(sendKey, @"^sctp(\d+)t");
                    if (match.Success)
                    {
                        var num = match.Groups[1].Value;
                        url = $"https://{num}.push.ft07.com/send/{sendKey}.send";
                    }
                    else
                    {
                        LoggerHelper.Error("ServerChan: 无效的 sctp 类型 key 格式");
                        return false;
                    }
                }
                else
                {
                    url = $"https://sctapi.ftqq.com/{sendKey}.send";
                }

                var postData = $"title={WebUtility.UrlEncode("[MFA] Notification Service")}&desp={WebUtility.UrlEncode(info)}";

                using var client = VersionChecker.CreateHttpClientWithProxy();
                var content = new StringContent(postData, Encoding.UTF8, "application/x-www-form-urlencoded");
                var response = await client.PostAsync(url, content, cancellationToken);

                if (response.IsSuccessStatusCode)
                {
                    LoggerHelper.Info("ServerChan消息发送成功");
                    return true;
                }

                var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
                LoggerHelper.Error($"ServerChan消息发送失败: {errorContent}");
                return false;
            }
            catch (OperationCanceledException)
            {
                LoggerHelper.Warning("ServerChan消息发送操作已取消");
                return false;
            }
            catch (Exception ex)
            {
                LoggerHelper.Error($"ServerChan消息发送错误: {ex.Message}");
                return false;
            }
        }
    }

    #endregion
}
