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
    #region 钉钉通知

    public static class DingTalk
    {
        public async static Task<bool> SendAsync(string accessToken, string secret, string info, CancellationToken cancellationToken = default)
        {
            var timestamp = GetTimestamp();
            var sign = CalculateSignature(timestamp, secret);
            var message = new
            {
                msgtype = "text",
                text = new
                {
                    content = info
                }
            };

            try
            {
                var apiUrl = string.IsNullOrWhiteSpace(secret) ? $"https://oapi.dingtalk.com/robot/send?access_token={accessToken}" : $"https://oapi.dingtalk.com/robot/send?access_token={accessToken}&timestamp={timestamp}&sign={sign}";
                using var client = VersionChecker.CreateHttpClientWithProxy();
                var content = new StringContent(JsonConvert.SerializeObject(message), Encoding.UTF8, "application/json");
                var response = await client.PostAsync(apiUrl, content, cancellationToken);

                if (response.IsSuccessStatusCode)
                {
                    LoggerHelper.Info("钉钉消息发送成功");
                    return true;
                }

                LoggerHelper.Error($"钉钉消息发送失败: {response.StatusCode} {await response.Content.ReadAsStringAsync(cancellationToken)}");
                return false;
            }
            catch (OperationCanceledException)
            {
                LoggerHelper.Warning("钉钉消息发送操作已取消");
                return false;
            }
            catch (Exception ex)
            {
                LoggerHelper.Error($"钉钉消息发送错误: {ex.Message}");
                return false;
            }
        }

        private static string GetTimestamp()
        {
            return ((DateTimeOffset)DateTime.UtcNow).ToUnixTimeMilliseconds().ToString();
        }

        private static string CalculateSignature(string timestamp, string secret)
        {
            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
            var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes($"{timestamp}\n{secret}"));
            return WebUtility.UrlEncode(Convert.ToBase64String(hash))
                .Replace("+", "%20")
                .Replace("/", "%2F")
                .Replace("=", "%3D");
        }
    }

    #endregion

    #region 飞书通知

    public static class Lark
    {
        public async static Task<bool> SendAsync(string webhookUrl, string appId, string appSecret, string info, CancellationToken cancellationToken = default)
        {
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
            var sign = GenerateSignature(timestamp, appSecret);

            var message = new
            {
                msg_type = "text",
                content = new
                {
                    text = info
                }
            };
            var jsonContent = new StringContent(
                JsonConvert.SerializeObject(message),
                Encoding.UTF8,
                "application/json"
            );
            try
            {
                using var client = VersionChecker.CreateHttpClientWithProxy();

                // 分支1：如果webhookUrl不为空，直接使用该地址发送（通用WebHook）
                if (!string.IsNullOrWhiteSpace(webhookUrl))
                {
                    if (!IsValidWebHookUrl(webhookUrl))
                    {
                        LoggerHelper.Warning($"传入的WebHook URL不合法：{webhookUrl}（仅支持http/https协议的绝对URL）");
                    }
                    else
                    {
                        var webhookResponse = await client.PostAsync(
                            webhookUrl, // 直接使用传入的webhookUrl，无额外参数
                            jsonContent,
                            cancellationToken
                        );
                        return webhookResponse.IsSuccessStatusCode;
                    }
                }

                var response = await client.PostAsync(
                    $"https://open.feishu.cn/open-apis/bot/v2/hook/{appId}?timestamp={timestamp}&sign={sign}",
                    jsonContent,
                    cancellationToken
                );
                return response.IsSuccessStatusCode;
            }
            catch (OperationCanceledException)
            {
                LoggerHelper.Warning("飞书通知已取消");
                return false;
            }
        }

        private static bool IsValidWebHookUrl(string url)
        {
            // 1. 验证是否为绝对URL（包含协议、域名/IP）
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                return false;
            }

            // 2. 仅允许http或https协议（WebHook通用要求，避免非法协议风险）
            return uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;
        }

        private static string GenerateSignature(string timestamp, string secret)
        {
            var stringToSign = $"{timestamp}\n{secret}";
            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
            var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(stringToSign));
            return Convert.ToBase64String(hash);
        }
    }

    #endregion

    #region DiscordWebhook通知

    public static class DiscordWebhook
    {
        public async static Task<bool> SendAsync(
            string webhookName,
            string webhookUrl,
            string info,
            CancellationToken cancellationToken = default)
        {
            try
            {
                using var client = VersionChecker.CreateHttpClientWithProxy();

                var payload = new
                {
                    username = string.IsNullOrWhiteSpace(webhookName) ? "Notifier" : webhookName,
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
                    webhookUrl,
                    new StringContent(JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json"),
                    cancellationToken
                );

                if (response.IsSuccessStatusCode)
                {
                    LoggerHelper.Info("Discord Webhook 訊息發送成功");
                    return true;
                }

                var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
                LoggerHelper.Error($"Discord Webhook 發送失敗: {errorContent}");
                return false;
            }
            catch (OperationCanceledException)
            {
                LoggerHelper.Warning("Discord Webhook 訊息發送已取消");
                return false;
            }
            catch (Exception ex)
            {
                LoggerHelper.Error($"Discord Webhook 發送異常: {ex.Message}");
                return false;
            }
        }
    }

    #endregion

    #region 通用Webhook通知

    public static class CustomWebhook
    {
        public async static Task<bool> SendAsync(
            string webhookUrl,
            string contentType,
            string payloadTemplate,
            string info,
            CancellationToken cancellationToken = default)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(webhookUrl))
                {
                    LoggerHelper.Error("通用Webhook URL不能为空");
                    return false;
                }

                if (!IsValidWebHookUrl(webhookUrl))
                {
                    LoggerHelper.Warning($"传入的Webhook URL不合法：{webhookUrl}（仅支持http/https协议的绝对URL）");
                    return false;
                }

                using var client = VersionChecker.CreateHttpClientWithProxy();

                // 确定Content-Type
                var mediaType = string.IsNullOrWhiteSpace(contentType) ? "application/json" : contentType;

                // 处理payload模板，将{message}替换为实际消息（JSON 内容类型下进行完整 JSON 转义）
                var payload = ExternalNotificationMessageBuilder.BuildCustomWebhookPayload(payloadTemplate, info, mediaType);
                var content = new StringContent(payload, Encoding.UTF8, mediaType);

                var response = await client.PostAsync(webhookUrl, content, cancellationToken);

                if (response.IsSuccessStatusCode)
                {
                    LoggerHelper.Info("通用Webhook消息发送成功");
                    return true;
                }

                var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
                LoggerHelper.Error($"通用Webhook消息发送失败: {response.StatusCode} {errorContent}");
                return false;
            }
            catch (OperationCanceledException)
            {
                LoggerHelper.Warning("通用Webhook消息发送已取消");
                return false;
            }
            catch (Exception ex)
            {
                LoggerHelper.Error($"通用Webhook消息发送错误: {ex.Message}");
                return false;
            }
        }

        private static bool IsValidWebHookUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                return false;
            }
            return uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;
        }
    }

    #endregion
}
